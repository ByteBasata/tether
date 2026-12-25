using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Adb;

namespace Tether.Media.Tests;

/// <summary>
/// Tests for the managed ADB transport. A tiny in-process fake adbd speaks the
/// same framing as the real daemon, so the handshake, the service channels, the
/// locked step writes and the end of stream handling are covered without a
/// device being attached.
/// </summary>
public static class AdbTransportTests
{
    /// <summary>The device sends a challenge token that the host has to sign.</summary>
    private const uint AuthToken = 1;

    /// <summary>The host answers a challenge with a signature.</summary>
    private const uint AuthSignature = 2;

    /// <summary>The host hands its public key to the device.</summary>
    private const uint AuthRsaPublicKey = 3;

    private static readonly byte[] Challenge = Enumerable.Range(0, 20).Select(index => (byte)(index * 7 + 3)).ToArray();
    private static readonly byte[] SecondChallenge = Enumerable.Range(0, 20).Select(index => (byte)(index * 11 + 5)).ToArray();
    private static readonly byte[] DeviceBanner = Encoding.ASCII.GetBytes("device::ro.product.name=test_device\0");

    /// <summary>
    /// The checks the media test runner executes.
    /// </summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("completes the CNXN handshake with a device that trusts the host", HandshakeSucceeds),
        ("answers an AUTH challenge with a signature and then completes the handshake", AuthChallengeIsSigned),
        ("keeps answering challenges until the device sends CNXN", RepeatedChallengeIsSigned),
        ("offers the public key when the device does not accept the signature", PublicKeyIsOffered),
        ("opens a shell service and reads what the device sends", ShellServiceCarriesPayload),
        ("a large payload arrives in acknowledged chunks", LargePayloadArrivesCompletely),
        ("a device side CLSE ends the stream cleanly", DeviceCloseEndsStream),
        ("a closed socket ends the stream with an IOException", ClosedSocketEndsStream),
        ("writes to the device in locked step chunks", WriteIsAcknowledged),
    };

    private static void HandshakeSucceeds() => Run(async () =>
    {
        using var device = new FakeDevice(new FakeOptions());
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        AdbMessage hello = device.Received.First(message => message.Command == AdbCommand.Cnxn);
        string banner = Encoding.ASCII.GetString(hello.Payload).TrimEnd('\0');
        Assert(banner == "host::features=shell_v2", "the host announced the wrong banner: " + banner);
        Assert(hello.Arg0 == 0x01000000u, "the host announced the wrong protocol version.");
        Assert(hello.Arg1 == 0x00100000u, "the host announced the wrong maximum payload.");
    });

    private static void AuthChallengeIsSigned() => Run(async () =>
    {
        using var device = new FakeDevice(new FakeOptions { Challenge = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        AdbMessage answer = device.Received.First(message => message.Command == AdbCommand.Auth);
        Assert(answer.Arg0 == AuthSignature, "the challenge was not answered with a signature but with arg0 " + answer.Arg0);
        Assert(answer.Payload.Length > 20, "the signature looks empty.");
        Assert(device.Received.Any(message => message.Command == AdbCommand.Cnxn), "the device never sent CNXN.");
    });

    private static void RepeatedChallengeIsSigned() => Run(async () =>
    {
        using var device = new FakeDevice(new FakeOptions { Challenge = true, RequestPublicKey = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        List<AdbMessage> answers = device.Received.Where(message => message.Command == AdbCommand.Auth).ToList();
        Assert(answers.Count >= 3, "the host stopped answering the challenges: " + answers.Count + " answers");
        Assert(answers.Any(message => message.Arg0 == AuthRsaPublicKey), "the host never sent its public key.");
        Assert(answers.Count(message => message.Arg0 == AuthSignature) >= 2, "the host did not sign the repeated challenge.");
        Assert(device.Received.Any(message => message.Command == AdbCommand.Cnxn), "the device never sent CNXN.");
    });

    private static void PublicKeyIsOffered() => Run(async () =>
    {
        using var device = new FakeDevice(new FakeOptions { Challenge = true, RejectFirstSignature = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        List<AdbMessage> answers = device.Received.Where(message => message.Command == AdbCommand.Auth).ToList();
        Assert(answers.Any(message => message.Arg0 == AuthRsaPublicKey), "the host did not offer its public key.");
        Assert(answers.Count(message => message.Arg0 == AuthSignature) >= 2, "the host did not sign the fresh challenge.");
        Assert(device.Received.Any(message => message.Command == AdbCommand.Cnxn), "the device never sent CNXN.");
    });

    private static void ShellServiceCarriesPayload() => Run(async () =>
    {
        byte[] payload = Encoding.UTF8.GetBytes("hello from the device\n");
        using var device = new FakeDevice(new FakeOptions { Payload = payload, CloseAfterPayload = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        await using AdbStream stream = await connection.OpenAsync("shell:echo hi");
        byte[] received = await ReadAllAsync(stream.Stream, TestTimeout.Token);

        Assert(Encoding.UTF8.GetString(received) == "hello from the device\n", "the payload did not arrive intact.");

        AdbMessage open = device.Received.First(message => message.Command == AdbCommand.Open);
        string service = Encoding.UTF8.GetString(open.Payload).TrimEnd('\0');
        Assert(service == "shell:echo hi", "the service was opened as '" + service + "'.");
    });

    private static void LargePayloadArrivesCompletely() => Run(async () =>
    {
        // Larger than one chunk: the daemon sends it in pieces and waits for the
        // acknowledgement of every piece before it sends the next one.
        byte[] payload = new byte[200 * 1024];
        Random random = new Random(7);
        random.NextBytes(payload);

        using var device = new FakeDevice(new FakeOptions { Payload = payload, CloseAfterPayload = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        await using AdbStream stream = await connection.OpenAsync("exec-out:cat bigfile");
        byte[] received = await ReadAllAsync(stream.Stream, TestTimeout.Token);

        Assert(received.Length == payload.Length, "the payload was " + received.Length + " bytes instead of " + payload.Length + ".");
        Assert(received.AsSpan().SequenceEqual(payload), "the payload did not arrive intact.");
    });

    private static void DeviceCloseEndsStream() => Run(async () =>
    {
        byte[] payload = Encoding.UTF8.GetBytes("bye");
        using var device = new FakeDevice(new FakeOptions { Payload = payload, CloseAfterPayload = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        await using AdbStream stream = await connection.OpenAsync("shell:echo bye");

        byte[] buffer = new byte[64];
        int first = await ReadOnceAsync(stream.Stream, buffer, TestTimeout.Token);
        Assert(first == payload.Length, "the first read returned " + first + " bytes.");

        int second = await ReadOnceAsync(stream.Stream, buffer, TestTimeout.Token);
        Assert(second == 0, "a closed stream has to report the end of the stream, but it returned " + second + ".");
    });

    private static void ClosedSocketEndsStream() => Run(async () =>
    {
        byte[] payload = Encoding.UTF8.GetBytes("partial");
        using var device = new FakeDevice(new FakeOptions { Payload = payload, DropSocket = true });
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        await using AdbStream stream = await connection.OpenAsync("shell:echo partial");

        byte[] buffer = new byte[64];
        bool failed = false;
        try
        {
            await ReadOnceAsync(stream.Stream, buffer, TestTimeout.Token);
            await ReadOnceAsync(stream.Stream, buffer, TestTimeout.Token);
        }
        catch (IOException)
        {
            // The reset can land before the payload is read or after it; both
            // are the same dropped socket and both end the stream.
            failed = true;
        }

        Assert(failed, "a dropped socket has to end the stream with an IOException.");
    });

    private static void WriteIsAcknowledged() => Run(async () =>
    {
        using var device = new FakeDevice(new FakeOptions());
        await using var connection = new AdbConnection("127.0.0.1", device.Port);
        await connection.ConnectAsync();

        await using AdbStream stream = await connection.OpenAsync("shell:cat");
        byte[] message = Encoding.UTF8.GetBytes("ping\n");
        await stream.Stream.WriteAsync(message, TestTimeout.Token);

        byte[] received = device.HostWrites;
        Assert(received.SequenceEqual(message), "the device did not receive the bytes that were written.");
        Assert(device.Received.Any(packet => packet.Command == AdbCommand.Write), "the host did not send a WRTE packet.");
    });

    private static void Run(Func<Task> body)
    {
        Task.Run(body).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read == 0)
                return buffer.ToArray();

            await buffer.WriteAsync(chunk.AsMemory(0, read), token).ConfigureAwait(false);
        }
    }

    private static async Task<int> ReadOnceAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        // One single read on purpose: the test wants to know how many bytes the
        // device delivered in one packet and not a filled buffer.
#pragma warning disable CA2022
        return await stream.ReadAsync(buffer, token).ConfigureAwait(false);
#pragma warning restore CA2022
    }

    /// <summary>The deadline every test works under.</summary>
    private static readonly CancellationTokenSource TestTimeout = new(TimeSpan.FromSeconds(20));

    /// <summary>What the fake device does during the handshake and after an OPEN.</summary>
    private sealed class FakeOptions
    {
        /// <summary>Send an AUTH challenge before the CNXN.</summary>
        public bool Challenge { get; set; }

        /// <summary>Ask for the public key after the first signature.</summary>
        public bool RequestPublicKey { get; set; }

        /// <summary>Do not accept the first signature, challenge the host again.</summary>
        public bool RejectFirstSignature { get; set; }

        /// <summary>The bytes the device sends once the service is open.</summary>
        public byte[]? Payload { get; set; }

        /// <summary>Close the stream after the payload.</summary>
        public bool CloseAfterPayload { get; set; }

        /// <summary>Drop the TCP connection after the payload.</summary>
        public bool DropSocket { get; set; }
    }

    /// <summary>A fake adbd that listens on the loopback interface.</summary>
    private sealed class FakeDevice : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly FakeOptions _options;
        private readonly List<AdbMessage> _received = new();
        private readonly List<byte> _hostWrites = new();
        private readonly object _gate = new();
        private int _deviceId = 100;

        public FakeDevice(FakeOptions options)
        {
            _options = options;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        /// <summary>The port the fake device listens on.</summary>
        public int Port { get; }

        /// <summary>Every packet the host sent.</summary>
        public IReadOnlyList<AdbMessage> Received
        {
            get
            {
                lock (_gate)
                    return _received.ToArray();
            }
        }

        /// <summary>The bytes the host wrote into an opened service.</summary>
        public byte[] HostWrites
        {
            get
            {
                lock (_gate)
                    return _hostWrites.ToArray();
            }
        }

        public void Dispose()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already gone.
            }

            try
            {
                _listener.Stop();
            }
            catch
            {
                // The listener is going away anyway.
            }

            _cts.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    return;
                }

                _ = HandleAsync(client);
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                uint deviceId = (uint)Interlocked.Increment(ref _deviceId);
                byte[] challenge = Challenge;
                bool publicKeySeen = false;

                while (!_cts.IsCancellationRequested)
                {
                    AdbMessage? message;
                    try
                    {
                        message = await ReadMessageAsync(stream, _cts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        return;
                    }

                    if (message is null)
                        return;

                    lock (_gate)
                        _received.Add(message.Value);

                    switch (message.Value.Command)
                {
                    case AdbCommand.Cnxn:
                        if (_options.Challenge)
                        {
                            await SendAsync(stream, new AdbMessage(AdbCommand.Auth, AuthToken, 0, challenge), _cts.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            await SendAsync(stream, new AdbMessage(AdbCommand.Cnxn, 0x01000000u, 0x00100000u, DeviceBanner), _cts.Token).ConfigureAwait(false);
                        }

                        break;

                    case AdbCommand.Auth:
                        if (message.Value.Arg0 == AuthRsaPublicKey)
                        {
                            // The host handed over its public key: challenge again.
                            publicKeySeen = true;
                            challenge = SecondChallenge;
                            await SendAsync(stream, new AdbMessage(AdbCommand.Auth, AuthToken, 0, challenge), _cts.Token).ConfigureAwait(false);
                        }
                        else if (_options.RequestPublicKey && !publicKeySeen)
                        {
                            // Ask the host for its public key first.
                            await SendAsync(stream, new AdbMessage(AdbCommand.Auth, AuthRsaPublicKey, 0, Array.Empty<byte>()), _cts.Token).ConfigureAwait(false);
                        }
                        else if (_options.RejectFirstSignature && !publicKeySeen)
                        {
                            // The signature is not trusted yet: challenge again.
                            publicKeySeen = true;
                            challenge = SecondChallenge;
                            await SendAsync(stream, new AdbMessage(AdbCommand.Auth, AuthToken, 0, challenge), _cts.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            // The signature is good, the device accepts the host.
                            await SendAsync(stream, new AdbMessage(AdbCommand.Cnxn, 0x01000000u, 0x00100000u, DeviceBanner), _cts.Token).ConfigureAwait(false);
                        }

                        break;

                    case AdbCommand.Open:
                        await SendAsync(stream, new AdbMessage(AdbCommand.Okay, message.Value.Arg0, deviceId, Array.Empty<byte>()), _cts.Token).ConfigureAwait(false);
                        if (_options.Payload is not null)
                        {
                            await SendPayloadAsync(stream, deviceId, message.Value.Arg0, _options.Payload, _cts.Token).ConfigureAwait(false);
                        }

                        if (_options.CloseAfterPayload)
                        {
                            await SendAsync(stream, new AdbMessage(AdbCommand.Clse, deviceId, message.Value.Arg0, Array.Empty<byte>()), _cts.Token).ConfigureAwait(false);
                        }

                        if (_options.DropSocket)
                            return;

                        break;

                    case AdbCommand.Write:
                        lock (_gate)
                            _hostWrites.AddRange(message.Value.Payload);
                        await SendAsync(stream, new AdbMessage(AdbCommand.Okay, message.Value.Arg0, deviceId, Array.Empty<byte>()), _cts.Token).ConfigureAwait(false);
                        break;

                    case AdbCommand.Clse:
                        // The host finished with this stream.
                        break;
                }
                }
            }
        }

        private static async Task SendAsync(NetworkStream stream, AdbMessage message, CancellationToken token)
        {
            byte[] bytes = message.Encode();
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends the payload the way the daemon does: in chunks that the host has
        /// to acknowledge one by one, because the daemon waits for the OKAY
        /// before it sends the next chunk.
        /// </summary>
        private async Task SendPayloadAsync(NetworkStream stream, uint deviceId, uint hostId, byte[] payload, CancellationToken token)
        {
            const int chunkSize = 16 * 1024;
            var offset = 0;
            while (offset < payload.Length)
            {
                int count = Math.Min(chunkSize, payload.Length - offset);
                byte[] chunk = payload.AsSpan(offset, count).ToArray();
                await SendAsync(stream, new AdbMessage(AdbCommand.Write, deviceId, hostId, chunk), token).ConfigureAwait(false);
                offset += count;

                if (offset >= payload.Length)
                    break;

                // The next chunk may only follow after the host acknowledged this one.
                await WaitForOkayAsync(stream, hostId, token).ConfigureAwait(false);
            }
        }

        /// <summary>Reads packets until the host acknowledges the stream.</summary>
        private async Task WaitForOkayAsync(NetworkStream stream, uint hostId, CancellationToken token)
        {
            while (true)
            {
                AdbMessage? message;
                try
                {
                    message = await ReadMessageAsync(stream, token).ConfigureAwait(false);
                }
                catch
                {
                    return;
                }

                if (message is null)
                    return;

                lock (_gate)
                    _received.Add(message.Value);

                if (message.Value.Command == AdbCommand.Okay && (message.Value.Arg0 == hostId || message.Value.Arg1 == hostId))
                    return;
            }
        }

        private static async Task<AdbMessage?> ReadMessageAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] header = new byte[AdbMessage.HeaderLength];
            if (!await ReadExactAsync(stream, header, 0, header.Length, token).ConfigureAwait(false))
                return null;

            if (!AdbMessage.TryGetMessageLength(header, out int totalLength))
                throw new IOException("The host sent a broken header.");

            byte[] buffer = new byte[totalLength];
            header.CopyTo(buffer, 0);
            int payloadLength = totalLength - AdbMessage.HeaderLength;
            if (payloadLength > 0 &&
                !await ReadExactAsync(stream, buffer, AdbMessage.HeaderLength, payloadLength, token).ConfigureAwait(false))
            {
                throw new IOException("The host closed the connection in the middle of a message.");
            }

            if (AdbMessage.TryRead(buffer, out AdbMessage message, out _))
                return message;

            throw new IOException("The host sent a message that could not be decoded.");
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken token)
        {
            int read = 0;
            while (read < count)
            {
                int chunk = await stream.ReadAsync(buffer.AsMemory(offset + read, count - read), token).ConfigureAwait(false);
                if (chunk == 0)
                    return false;

                read += chunk;
            }

            return true;
        }
    }
}
