using System;
using System.Buffers;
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
/// Tests for <see cref="AdbClient"/>.
///
/// There is no tablet in CI, so the tests talk to a fake adbd: a small TCP
/// server that speaks the ADB wire protocol (CNXN handshake, OPEN/OKAY/WRTE
/// streams and the sync service) and answers with canned output.
/// </summary>
public static class AdbClientTests
{
    /// <summary>The checks the runner picks up.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("ConnectAsync sets IsConnected", ConnectSetsIsConnected),
        ("ShellAsync returns the canned output", ShellReturnsCannedOutput),
        ("ShellBinaryAsync returns the raw bytes", ShellBinaryReturnsRawBytes),
        ("GetPropAsync trims the value", GetPropTrimsValue),
        ("GetPropAsync returns null for an empty property", GetPropReturnsNull),
        ("InstallAsync returns true when pm prints Success", InstallSucceeds),
        ("InstallAsync returns false when pm fails", InstallFails),
        ("InstallAsync pushes the apk over the sync service", InstallPushesTheApk),
        ("InstallAsync removes the pushed file again", InstallCleansUp),
        ("InstallAsync without reinstall uses pm install", InstallWithoutReinstall),
        ("UninstallAsync returns true when pm prints Success", UninstallSucceeds),
        ("UninstallAsync returns false when pm fails", UninstallFails),
        ("DescribeAsync contains the model", DescribeContainsModel),
        ("DescribeAsync reads the model and the version in one round trip", DescribeUsesOneRoundTrip),
        ("ShellAsync times out with a clear message", ShellTimesOut),
        ("DisposeAsync is idempotent and closes the connection", DisposeIsIdempotent),
        ("the client reconnects exactly once after the device dropped the connection", ReconnectsOnceAfterDrop),
        ("the client does not knock on the door again when the device is absent", NoRetryStormWithoutDevice),
        ("InstallAsync streams the apk in chunks", InstallStreamsTheApk)
    };

    private static void ConnectSetsIsConnected()
    {
        using var fake = new FakeAdbd();

        WithClient(fake, client =>
        {
            Assert(!client.IsConnected, "a fresh client is not connected");
            client.ConnectAsync().GetAwaiter().GetResult();
            Assert(client.IsConnected, "IsConnected is true after ConnectAsync");
        });
    }

    private static void ShellReturnsCannedOutput()
    {
        using var fake = new FakeAdbd(command => command == "echo hello"
            ? Encoding.UTF8.GetBytes("hello from the fake adbd")
            : Array.Empty<byte>());

        WithClient(fake, client =>
        {
            string output = client.ShellAsync("echo hello").GetAwaiter().GetResult();
            AssertEqual("hello from the fake adbd", output);
            Assert(fake.Commands.Contains("echo hello"), "the fake device saw the command");

            // ADB finds a stream by the second id of an acknowledgement. A
            // device that gets its own id first cannot answer a pull.
            Assert(fake.HostAckCount > 0, "the host acknowledged the chunk the device sent");
            AssertEqual(0, fake.BadAckCount);
        });
    }

    private static void ShellBinaryReturnsRawBytes()
    {
        byte[] payload = { 0x00, 0xFF, 0x01, 0x7F, 0x80 };
        using var fake = new FakeAdbd(_ => payload);

        WithClient(fake, client =>
        {
            byte[] output = client.ShellBinaryAsync("cat /sdcard/blob.bin").GetAwaiter().GetResult();
            AssertEqual(payload.Length, output.Length);
            for (int index = 0; index < payload.Length; index++)
                AssertEqual(payload[index], output[index]);
        });
    }

    private static void GetPropTrimsValue()
    {
        using var fake = new FakeAdbd(command => command == "getprop ro.product.model"
            ? Encoding.UTF8.GetBytes("  Pixel Tablet  \n")
            : Array.Empty<byte>());

        WithClient(fake, client =>
        {
            string? value = client.GetPropAsync("ro.product.model").GetAwaiter().GetResult();
            AssertEqual("Pixel Tablet", value ?? "<null>");
        });
    }

    private static void GetPropReturnsNull()
    {
        using var fake = new FakeAdbd(_ => Encoding.UTF8.GetBytes("\n"));

        WithClient(fake, client =>
        {
            string? value = client.GetPropAsync("ro.serialno").GetAwaiter().GetResult();
            Assert(value is null, "an empty property is null, not an empty string");
        });
    }

    private static void InstallSucceeds()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);
        string apk = WriteTempApk();
        try
        {
            WithClient(fake, client =>
            {
                bool installed = client.InstallAsync(apk).GetAwaiter().GetResult();
                Assert(installed, "InstallAsync is true when pm prints Success");
            });
        }
        finally
        {
            File.Delete(apk);
        }
    }

    private static void InstallFails()
    {
        using var fake = new FakeAdbd(command => command.StartsWith("pm install", StringComparison.Ordinal)
            ? Encoding.UTF8.GetBytes("Failure [INSTALL_FAILED_ALREADY_EXISTS]\n")
            : Array.Empty<byte>());

        string apk = WriteTempApk();
        try
        {
            WithClient(fake, client =>
            {
                bool installed = client.InstallAsync(apk).GetAwaiter().GetResult();
                Assert(!installed, "InstallAsync is false when pm reports a failure");
            });
        }
        finally
        {
            File.Delete(apk);
        }
    }

    private static void InstallPushesTheApk()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);
        string apk = WriteTempApk();
        try
        {
            WithClient(fake, client => client.InstallAsync(apk).GetAwaiter().GetResult());

            Assert(fake.SyncPushCount > 0, "the apk was pushed over the sync service");
            Assert(fake.PushedPaths.Count > 0, "the sync service received a remote path");
            string pushed = fake.PushedPaths[0];
            Assert(pushed.StartsWith("/data/local/tmp/", StringComparison.Ordinal), "the apk lands in /data/local/tmp: " + pushed);
            Assert(pushed.EndsWith(".apk", StringComparison.Ordinal), "the pushed file is an apk: " + pushed);
        }
        finally
        {
            File.Delete(apk);
        }
    }

    private static void InstallCleansUp()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);
        string apk = WriteTempApk();
        try
        {
            WithClient(fake, client => client.InstallAsync(apk).GetAwaiter().GetResult());

            string? removal = fake.Commands.FirstOrDefault(command => command.StartsWith("rm -f ", StringComparison.Ordinal));
            Assert(removal is not null, "the pushed file is removed again");
            Assert(removal!.Contains("/data/local/tmp/", StringComparison.Ordinal), "the removal targets the temp folder: " + removal);
        }
        finally
        {
            File.Delete(apk);
        }
    }

    private static void InstallWithoutReinstall()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);
        string apk = WriteTempApk();
        try
        {
            WithClient(fake, client => client.InstallAsync(apk, reinstall: false).GetAwaiter().GetResult());

            string? install = fake.Commands.FirstOrDefault(command => command.StartsWith("pm install", StringComparison.Ordinal));
            Assert(install is not null, "pm install ran");
            Assert(!install!.Contains(" -r ", StringComparison.Ordinal), "a fresh install does not pass -r: " + install);
        }
        finally
        {
            File.Delete(apk);
        }
    }

    private static void UninstallSucceeds()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);

        WithClient(fake, client =>
        {
            bool removed = client.UninstallAsync("com.example.swap").GetAwaiter().GetResult();
            Assert(removed, "UninstallAsync is true when pm prints Success");
            Assert(fake.Commands.Contains("pm uninstall com.example.swap"), "pm uninstall ran with the package name");
        });
    }

    private static void UninstallFails()
    {
        using var fake = new FakeAdbd(command => command.StartsWith("pm uninstall", StringComparison.Ordinal)
            ? Encoding.UTF8.GetBytes("Failure [DELETE_FAILED_INTERNAL_ERROR]\n")
            : Array.Empty<byte>());

        WithClient(fake, client =>
        {
            bool removed = client.UninstallAsync("com.example.swap").GetAwaiter().GetResult();
            Assert(!removed, "UninstallAsync is false when pm reports a failure");
        });
    }

    private static void DescribeContainsModel()
    {
        using var fake = new FakeAdbd(DescribeAnswers);

        WithClient(fake, client =>
        {
            string description = client.DescribeAsync().GetAwaiter().GetResult();
            Assert(description.Contains("Pixel Tablet", StringComparison.Ordinal), "the description names the model: " + description);
            Assert(description.Contains("14", StringComparison.Ordinal), "the description names the android version: " + description);
        });
    }

    /// <summary>
    /// The model and the Android version are read with one shell command, so a
    /// lookup of the device costs one round trip and not two. The tablet is
    /// only woken once for it.
    /// </summary>
    private static void DescribeUsesOneRoundTrip()
    {
        using var fake = new FakeAdbd(DescribeAnswers);

        WithClient(fake, client =>
        {
            string description = client.DescribeAsync().GetAwaiter().GetResult();
            Assert(description.Contains("Pixel Tablet", StringComparison.Ordinal), "the description names the model: " + description);
            Assert(description.Contains("14", StringComparison.Ordinal), "the description names the android version: " + description);

            AssertEqual(1, fake.Commands.Count);
            AssertEqual(1, fake.ConnectionCount);
        });
    }

    private static void ShellTimesOut()
    {
        using var fake = new FakeAdbd(_ => Array.Empty<byte>(), _ => TimeSpan.FromSeconds(30));

        WithClient(fake, client =>
        {
            try
            {
                client.ShellAsync("sleep 30", timeoutSeconds: 1).GetAwaiter().GetResult();
                throw new InvalidOperationException("the slow command should have timed out");
            }
            catch (TimeoutException ex)
            {
                Assert(ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase), "the timeout explains itself: " + ex.Message);
            }
        });
    }

    private static void DisposeIsIdempotent()
    {
        using var fake = new FakeAdbd();
        AdbClient client = new AdbClient(fake.Host, fake.Port);

        client.ConnectAsync().GetAwaiter().GetResult();
        Assert(client.IsConnected, "the client is connected");

        client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        client.DisposeAsync().AsTask().GetAwaiter().GetResult();

        Assert(!client.IsConnected, "a disposed client is not connected");
    }

    /// <summary>
    /// When the socket of the tablet dies, the client opens one new connection
    /// and the command works right away. It does not reconnect again and again
    /// and it leaves no half open connection behind.
    /// </summary>
    private static void ReconnectsOnceAfterDrop()
    {
        using var fake = new FakeAdbd(_ => Encoding.UTF8.GetBytes("hello again"));

        AdbClient client = new AdbClient(fake.Host, fake.Port);
        try
        {
            client.ConnectAsync().GetAwaiter().GetResult();
            AssertEqual(1, fake.ConnectionCount);

            // The tablet went to sleep and dropped the socket.
            fake.DropConnections();

            string output = client.ShellAsync("echo again").GetAwaiter().GetResult();
            AssertEqual("hello again", output);

            // Exactly one new connection, no more.
            AssertEqual(2, fake.ConnectionCount);
            AssertEqual(2, client.ConnectAttempts);

            // The connection is kept, so the next command does not open one.
            string second = client.ShellAsync("echo once more").GetAwaiter().GetResult();
            AssertEqual("hello again", second);
            AssertEqual(2, fake.ConnectionCount);
        }
        finally
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// A tablet that is switched off is not knocked on again and again: after
    /// the first failed connect the client waits before it tries again.
    /// </summary>
    private static void NoRetryStormWithoutDevice()
    {
        // A port that nothing listens on: the tablet is off. The address is a
        // second loopback address, so the port cannot be the one the fake
        // device of another check listens on.
        int port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        AdbClient client = new AdbClient("127.0.0.2", port);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string secondMessage = string.Empty;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    client.ShellAsync("echo hello", timeoutSeconds: 5).GetAwaiter().GetResult();
                    throw new InvalidOperationException("the command should not have reached a tablet that is off");
                }
                catch (IOException ex)
                {
                    // The tablet is off, so the command fails.
                    if (attempt == 1)
                        secondMessage = ex.Message;
                }
            }

            watch.Stop();
            Assert(
                client.ConnectAttempts <= 2,
                "the client tried to connect " + client.ConnectAttempts + " times instead of waiting for the backoff.");
            Assert(watch.Elapsed < TimeSpan.FromSeconds(5), "the five attempts took " + watch.Elapsed + ".");
            Assert(
                secondMessage.Contains("next attempt", StringComparison.OrdinalIgnoreCase),
                "the client did not say that it waits: " + secondMessage);
        }
        finally
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// The apk travels in chunks, so a big file does not have to fit into the
    /// memory of the machine.
    /// </summary>
    private static void InstallStreamsTheApk()
    {
        using var fake = new FakeAdbd(PackageManagerAnswers);
        string apk = WriteTempApk(300 * 1024);
        try
        {
            WithClient(fake, client => client.InstallAsync(apk).GetAwaiter().GetResult());

            Assert(fake.SyncPushCount > 0, "the apk was pushed over the sync service");
            Assert(fake.SyncDataFrames > 1, "the apk went in " + fake.SyncDataFrames + " chunks");
        }
        finally
        {
            File.Delete(apk);
        }
    }

    /// <summary>Runs a check against a client and closes the client afterwards.</summary>
    private static void WithClient(FakeAdbd fake, Action<AdbClient> body)
    {
        AdbClient client = new AdbClient(fake.Host, fake.Port);
        try
        {
            body(client);
        }
        finally
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static byte[] PackageManagerAnswers(string command)
    {
        if (command.StartsWith("pm install -r ", StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes("Performing Streamed Install\nSuccess\n");
        if (command.StartsWith("pm install ", StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes("Success\n");
        if (command.StartsWith("pm uninstall ", StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes("Success\n");
        return Array.Empty<byte>();
    }

    /// <summary>
    /// The answer of the fake device to the command that reads the model and
    /// the Android version. The client asks for both in one command and the
    /// device answers with one marked value per property.
    /// </summary>
    private static byte[] DescribeAnswers(string command)
    {
        if (command.StartsWith("getprop ", StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes("Pixel Tablet\n--tether--\n14\n");

        return Array.Empty<byte>();
    }

    private static string WriteTempApk(int size = 0)
    {
        string path = Path.Combine(Path.GetTempPath(), "swap-adb-test-" + Guid.NewGuid().ToString("N") + ".apk");
        if (size <= 0)
        {
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("PK-not-a-real-apk-but-the-fake-device-does-not-care"));
            return path;
        }

        byte[] block = new byte[Math.Min(size, 64 * 1024)];
        new Random(11).NextBytes(block);
        using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            for (int written = 0; written < size; written += block.Length)
                file.Write(block, 0, Math.Min(block.Length, size - written));
        }

        return path;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"expected <{expected}> but was <{actual}>");
    }
}

/// <summary>
/// A tiny fake adbd: it accepts one TCP connection, answers the CNXN handshake
/// and then serves the <c>shell:</c>, <c>exec-out:</c> and <c>sync:</c>
/// services with canned answers. It speaks the ADB wire protocol directly, so it
/// does not depend on the code under test.
/// </summary>
internal sealed class FakeAdbd : IDisposable
{
    private const string Banner = "device::ro.product.name=fake;ro.product.model=Pixel Tablet;ro.product.device=fake;features=cmd,shell_v2\0";
    private const uint ProtocolVersion = 0x01000000;
    private const uint MaxPayload = 1024 * 1024;
    private const uint MaxFramePayload = 64u * 1024u * 1024u;

    private readonly TcpListener _listener;
    private readonly Func<string, byte[]> _responder;
    private readonly Func<string, TimeSpan> _delay;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpClient> _clients = new();
    private readonly List<string> _commands = new();
    private readonly List<string> _pushedPaths = new();
    private readonly object _sync = new();

    private uint _nextChannelId;
    private int _syncPushCount;
    private int _syncDataFrames;
    private int _connectionCount;
    private int _hostAcks;
    private int _badAcks;
    private bool _disposed;

    public FakeAdbd(Func<string, byte[]>? responder = null, Func<string, TimeSpan>? delay = null)
    {
        _responder = responder ?? (_ => Array.Empty<byte>());
        _delay = delay ?? (_ => TimeSpan.Zero);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    public string Host => "127.0.0.1";

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Every command the fake device received, in order.</summary>
    public IReadOnlyList<string> Commands
    {
        get { lock (_sync) return _commands.ToArray(); }
    }

    /// <summary>The remote paths the sync service was asked to write.</summary>
    public IReadOnlyList<string> PushedPaths
    {
        get { lock (_sync) return _pushedPaths.ToArray(); }
    }

    /// <summary>How many files the sync service was asked to push.</summary>
    public int SyncPushCount => Volatile.Read(ref _syncPushCount);

    /// <summary>How many DATA frames the last push was made of.</summary>
    public int SyncDataFrames => Volatile.Read(ref _syncDataFrames);

    /// <summary>How many TCP connections the fake accepted.</summary>
    public int ConnectionCount => Volatile.Read(ref _connectionCount);

    /// <summary>How many acknowledgements the host sent for a chunk of the fake.</summary>
    public int HostAckCount => Volatile.Read(ref _hostAcks);

    /// <summary>How many acknowledgements named the stream in the order the daemon rejects.</summary>
    public int BadAckCount => Volatile.Read(ref _badAcks);

    /// <summary>Drops every open connection, the way a tablet that went to sleep does.</summary>
    public void DropConnections()
    {
        TcpClient[] clients;
        lock (_sync) clients = _clients.ToArray();
        foreach (TcpClient client in clients)
        {
            try
            {
                client.LingerState = new LingerOption(true, 0);
                client.Close();
            }
            catch
            {
                // The socket is going away anyway.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _stop.Cancel();
        DropConnections();
        try
        {
            _listener.Stop();
        }
        catch
        {
            // Already stopped.
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        CancellationToken token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            lock (_sync) _clients.Add(client);
            Interlocked.Increment(ref _connectionCount);

            // The daemon answers every packet at once, so the fake may not
            // wait for the delayed acknowledgement of the operating system.
            client.NoDelay = true;
            _ = Task.Run(() => HandleConnectionAsync(client, token));
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken token)
    {
        SemaphoreSlim writeGate = new(1, 1);
        List<FakeChannel> channels = new();
        using CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(token);

        try
        {
            NetworkStream stream = client.GetStream();
            FakeMessage? first = await ReadMessageAsync(stream, token).ConfigureAwait(false);
            if (first is null || first.Value.Command != "CNXN") return;

            await WriteMessageAsync(stream, writeGate, AdbCommand.Cnxn, ProtocolVersion, MaxPayload, Encoding.UTF8.GetBytes(Banner), token).ConfigureAwait(false);

            while (true)
            {
                FakeMessage? message = await ReadMessageAsync(stream, token).ConfigureAwait(false);
                if (message is null) break;

                string command = message.Value.Command;
                uint arg0 = message.Value.Arg0;
                uint arg1 = message.Value.Arg1;
                byte[] payload = message.Value.Payload;
                int payloadLength = message.Value.PayloadLength;

                switch (command)
                {
                    case "OPEN":
                    {
                        string service = Encoding.UTF8.GetString(payload, 0, payloadLength).TrimEnd('\0');
                        uint channelId = Interlocked.Increment(ref _nextChannelId);
                        var channel = new FakeChannel(this, stream, writeGate, service, arg0, channelId, connection.Token);
                        channels.Add(channel);
                        await WriteMessageAsync(stream, writeGate, AdbCommand.Okay, channelId, arg0, Array.Empty<byte>(), token).ConfigureAwait(false);
                        channel.Start();
                        ReturnPayload(payload, payloadLength);
                        break;
                    }

                    case "WRTE":
                    {
                        FakeChannel? channel = FindChannel(channels, arg0, arg1);
                        if (channel is not null)
                        {
                            // The channel owns the body now and gives it back when
                            // it has been read.
                            channel.Deliver(payload, payloadLength);

                            // The host waits for an acknowledgement for every chunk
                            // it sends, so the device has to answer each one.
                            await WriteMessageAsync(stream, writeGate, AdbCommand.Okay, channel.ChannelId, channel.ClientId, Array.Empty<byte>(), token).ConfigureAwait(false);
                        }
                        else
                        {
                            ReturnPayload(payload, payloadLength);
                        }

                        break;
                    }

                    case "OKAY":
                    {
                        // A chunk travels from the device to the host, so the
                        // host answers with its own id first and the channel
                        // id of the device second.
                        bool namesTheChannel =
                            channels.Exists(channel => channel.ClientId == arg0 && channel.ChannelId == arg1);
                        if (!namesTheChannel) Interlocked.Increment(ref _badAcks);
                        Interlocked.Increment(ref _hostAcks);
                        ReturnPayload(payload, payloadLength);
                        break;
                    }

                    case "CLSE":
                    {
                        FakeChannel? channel = FindChannel(channels, arg0, arg1);
                        channel?.Close();
                        ReturnPayload(payload, payloadLength);
                        break;
                    }

                    default:
                    {
                        ReturnPayload(payload, payloadLength);
                        break;
                    }
                }
            }
        }
        catch (Exception)
        {
            // A fake device that breaks off is fine.
        }
        finally
        {
            connection.Cancel();
            foreach (FakeChannel channel in channels) channel.Close();
            try { client.Close(); } catch { }
            lock (_sync) _clients.Remove(client);
            writeGate.Dispose();
        }
    }

    private static FakeChannel? FindChannel(List<FakeChannel> channels, uint arg0, uint arg1)
    {
        // The first argument carries the sender and the second one the receiver,
        // but a few implementations swap them, so every combination is accepted.
        foreach (FakeChannel channel in channels)
            if (channel.ChannelId == arg1)
                return channel;
        foreach (FakeChannel channel in channels)
            if (channel.ChannelId == arg0)
                return channel;
        foreach (FakeChannel channel in channels)
            if (channel.ClientId == arg0)
                return channel;
        foreach (FakeChannel channel in channels)
            if (channel.ClientId == arg1)
                return channel;
        return channels.Count == 1 ? channels[0] : null;
    }

    private byte[] OutputFor(string command)
    {
        lock (_sync) _commands.Add(command);
        try
        {
            return _responder(command);
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    private TimeSpan DelayFor(string command) => _delay(command);

    private void RecordPush(string path)
    {
        Interlocked.Increment(ref _syncPushCount);
        lock (_sync) _pushedPaths.Add(path);
    }

    private void RecordDataFrame()
    {
        Interlocked.Increment(ref _syncDataFrames);
    }

    /// <summary>
    /// Serves the sync service the way the Android daemon does. Every frame is
    /// a 4 byte command word, a 4 byte length and then that many bytes of
    /// body. A request carries the path in the body. The body of a file is a
    /// series of DATA frames that ends with a DONE frame, and the daemon
    /// answers with an OKAY once it has the whole body.
    /// </summary>
    private async Task ServeSyncAsync(FakeChannel channel, CancellationToken token)
    {
        byte[] header = new byte[8];

        while (await channel.ReadExactAsync(header, header.Length, token).ConfigureAwait(false))
        {
            string? word = SyncWordName(ReadUInt32(header, 0));
            if (word is null) return;
            uint length = ReadUInt32(header, 4);

            switch (word)
            {
                case "SEND":
                {
                    string spec = await channel.ReadTextAsync(length, token).ConfigureAwait(false);
                    RecordPush(spec.Split(',')[0]);

                    // The daemon takes the whole body before it answers, so the
                    // OKAY comes after the DATA frames and the DONE.
                    await channel.DrainFileBodyAsync(token).ConfigureAwait(false);
                    await channel.SendSyncMessageAsync("OKAY", Array.Empty<byte>(), token).ConfigureAwait(false);
                    break;
                }

                case "RECV":
                {
                    await channel.ReadTextAsync(length, token).ConfigureAwait(false);
                    await channel.SendSyncMessageAsync("DONE", Array.Empty<byte>(), token).ConfigureAwait(false);
                    break;
                }

                case "LIST":
                {
                    await channel.ReadTextAsync(length, token).ConfigureAwait(false);

                    // The listing ends with a DONE that has the size of a dent
                    // record, the rest of it zero.
                    byte[] done = new byte[20];
                    WriteSyncWord(done, 0, "DONE");
                    await channel.SendSyncRawAsync(done, token).ConfigureAwait(false);
                    break;
                }

                case "STAT":
                {
                    await channel.ReadTextAsync(length, token).ConfigureAwait(false);

                    // The answer is a stat record: the command word, the mode,
                    // the size and the time.
                    byte[] stat = new byte[16];
                    WriteSyncWord(stat, 0, "STAT");
                    WriteUInt32(stat, 4, 33188);
                    WriteUInt32(stat, 8, 0);
                    WriteUInt32(stat, 12, 0);
                    await channel.SendSyncRawAsync(stat, token).ConfigureAwait(false);
                    break;
                }

                case "QUIT":
                    return;

                default:
                    return;
            }
        }
    }

    internal async Task WriteMessageAsync(Stream transport, SemaphoreSlim writeGate, AdbCommand command, uint arg0, uint arg1, byte[] payload, CancellationToken token)
    {
        byte[] frame = EncodeMessage(command, arg0, arg1, payload);
        await WriteFrameAsync(transport, writeGate, frame, token).ConfigureAwait(false);
    }

    private static async Task WriteFrameAsync(Stream transport, SemaphoreSlim writeGate, byte[] frame, CancellationToken token)
    {
        await writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await transport.WriteAsync(frame.AsMemory(), token).ConfigureAwait(false);
            await transport.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private static async Task<FakeMessage?> ReadMessageAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[24];
        if (!await ReadExactAsync(stream, header, header.Length, token).ConfigureAwait(false))
            return null;

        string command = CommandName(Encoding.ASCII.GetString(header, 0, 4));
        uint arg0 = ReadUInt32(header, 4);
        uint arg1 = ReadUInt32(header, 8);
        uint length = ReadUInt32(header, 12);
        if (length > MaxFramePayload)
            return null;

        // The body comes from the pool, so the fake device does not need the
        // memory of the file that is pushed to it.
        byte[] payload = length == 0 ? Array.Empty<byte>() : ArrayPool<byte>.Shared.Rent((int)length);
        if (length > 0 && !await ReadExactAsync(stream, payload, (int)length, token).ConfigureAwait(false))
        {
            ReturnPayload(payload, (int)length);
            return null;
        }

        return new FakeMessage(command, arg0, arg1, payload, (int)length);
    }

    /// <summary>Gives a body back to the pool it came from.</summary>
    private static void ReturnPayload(byte[] payload, int length)
    {
        if (length > 0)
            ArrayPool<byte>.Shared.Return(payload);
    }

    /// <summary>
    /// Maps the four command bytes to a name. The command id travels as a little
    /// endian word, so the bytes can spell the command or its mirror; both are
    /// accepted so the fake keeps working when the encoding is fixed.
    /// </summary>
    private static string CommandName(string ascii) => ascii switch
    {
        "CNXN" or "NXNC" => "CNXN",
        "OKAY" or "YAKO" => "OKAY",
        "CLSE" or "ESLC" => "CLSE",
        "WRTE" or "ETRW" => "WRTE",
        "AUTH" or "HTUA" => "AUTH",
        "OPEN" or "NEPO" => "OPEN",
        "SYNC" or "CNYS" => "SYNC",
        _ => ascii
    };

    /// <summary>One message of the ADB wire protocol.</summary>
    private readonly record struct FakeMessage(string Command, uint Arg0, uint Arg1, byte[] Payload, int PayloadLength);

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken token)
    {
        int read = 0;
        while (read < count)
        {
            int chunk = await stream.ReadAsync(buffer.AsMemory(read, count - read), token).ConfigureAwait(false);
            if (chunk == 0) return false;
            read += chunk;
        }

        return true;
    }

    /// <summary>
    /// Builds one ADB message. Only the four command bytes are taken from the
    /// implementation, because the command id is a little endian word there; the
    /// header layout, the checksum and the magic are built here.
    /// </summary>
    private static byte[] EncodeMessage(AdbCommand command, uint arg0, uint arg1, byte[] payload)
    {
        byte[] buffer = new byte[24 + payload.Length];
        AdbMessage.WriteCommandBytes(buffer.AsSpan(0, 4), command);
        WriteUInt32(buffer, 4, arg0);
        WriteUInt32(buffer, 8, arg1);
        WriteUInt32(buffer, 12, (uint)payload.Length);
        WriteUInt32(buffer, 16, Crc32(payload));
        WriteUInt32(buffer, 20, ReadUInt32(buffer, 0) ^ 0xFFFFFFFFu);
        payload.CopyTo(buffer, 24);
        return buffer;
    }

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static uint ReadUInt32(byte[] buffer, int offset) =>
        (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));

    /// <summary>
    /// The four bytes of a sync command word. The sync service identifies its
    /// commands with four ASCII characters, and AOSP packs them with
    /// MKID(a,b,c,d) = a | b&lt;&lt;8 | c&lt;&lt;16 | d&lt;&lt;24, so the characters
    /// travel on the wire in order.
    /// </summary>
    private static byte[] SyncWordBytes(string word) => Encoding.ASCII.GetBytes(word);

    /// <summary>Writes the four characters of a sync command word.</summary>
    private static void WriteSyncWord(byte[] frame, int offset, string word) =>
        Encoding.ASCII.GetBytes(word).CopyTo(frame, offset);

    /// <summary>
    /// Maps a sync command word back to its name. Both the mirrored form the
    /// implementation uses and the plain ASCII form a device sends are accepted.
    /// </summary>
    private static string? SyncWordName(uint value) => value switch
    {
        0x53454e44u or 0x444e4553u => "SEND",
        0x52454356u or 0x56434552u => "RECV",
        0x54544154u or 0x54415454u => "STAT",
        0x4c495354u or 0x5453494cu => "LIST",
        0x51554954u or 0x54554951u => "QUIT",
        0x4f4b4159u or 0x59414b4fu => "OKAY",
        0x4641494cu or 0x4c494146u => "FAIL",
        0x444f4e45u or 0x454e4f44u => "DONE",
        0x44415441u or 0x41544144u => "DATA",
        0x544e4544u or 0x44454e54u => "DENT",
        _ => null
    };

    /// <summary>The zlib CRC-32 the ADB header carries.</summary>
    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[index] = value;
        }

        return table;
    }

    /// <summary>One open service stream.</summary>
    private sealed class FakeChannel
    {
        private readonly FakeAdbd _owner;
        private readonly Stream _transport;
        private readonly SemaphoreSlim _writeGate;
        private readonly FakeChannelBuffer _incoming = new();
        private readonly CancellationTokenSource _stop;

        public FakeChannel(FakeAdbd owner, Stream transport, SemaphoreSlim writeGate, string service, uint clientId, uint channelId, CancellationToken connectionToken)
        {
            _owner = owner;
            _transport = transport;
            _writeGate = writeGate;
            Service = service;
            ClientId = clientId;
            ChannelId = channelId;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(connectionToken);
        }

        public string Service { get; }

        public uint ClientId { get; }

        public uint ChannelId { get; }

        public void Start() => _ = Task.Run(() => RunAsync(_stop.Token));

        public void Deliver(byte[] data) => _incoming.Append(data);

        public void Deliver(byte[] data, int length) => _incoming.Append(data, length);

        public void Close()
        {
            _incoming.Complete();
            try
            {
                _stop.Cancel();
            }
            catch
            {
                // Already cancelled.
            }
        }

        public Task<bool> ReadExactAsync(byte[] buffer, int count, CancellationToken token) =>
            _incoming.ReadExactAsync(buffer, count, token);

        /// <summary>Reads the body of a request frame of the given length.</summary>
        public async Task<string> ReadTextAsync(uint length, CancellationToken token)
        {
            if (length == 0) return string.Empty;
            if (length > MaxFramePayload) return string.Empty;

            byte[] path = new byte[length];
            await ReadExactAsync(path, path.Length, token).ConfigureAwait(false);
            return Encoding.UTF8.GetString(path);
        }

        /// <summary>Reads a payload of the given length and throws the bytes away.</summary>
        public async Task ReadDataAsync(uint count, CancellationToken token)
        {
            if (count == 0) return;
            if (count > MaxFramePayload) return;

            // The body is thrown away, so it is read into a buffer of the pool:
            // a big push does not need the memory of the file.
            byte[] data = ArrayPool<byte>.Shared.Rent((int)count);
            try
            {
                await ReadExactAsync(data, (int)count, token).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(data);
            }
        }

        /// <summary>
        /// Answers with one sync frame: the command word, the length of the body
        /// and then the body. That is the shape a real device reads.
        /// </summary>
        public async Task SendSyncMessageAsync(string word, byte[] payload, CancellationToken token)
        {
            byte[] frame = new byte[8 + payload.Length];
            SyncWordBytes(word).CopyTo(frame, 0);
            WriteUInt32(frame, 4, (uint)payload.Length);
            payload.CopyTo(frame, 8);

            // The sync frames travel as the payload of an ADB write.
            await _owner.WriteMessageAsync(_transport, _writeGate, AdbCommand.Write, ChannelId, ClientId, frame, token).ConfigureAwait(false);
        }

        /// <summary>Answers with a sync frame that is already built.</summary>
        public async Task SendSyncRawAsync(byte[] frame, CancellationToken token)
        {
            // The sync frames travel as the payload of an ADB write.
            await _owner.WriteMessageAsync(_transport, _writeGate, AdbCommand.Write, ChannelId, ClientId, frame, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the body of a file: a series of DATA frames that ends with a
        /// DONE frame, the way the daemon takes it before it answers.
        /// </summary>
        public async Task DrainFileBodyAsync(CancellationToken token)
        {
            byte[] header = new byte[8];

            while (await ReadExactAsync(header, header.Length, token).ConfigureAwait(false))
            {
                string? word = SyncWordName(ReadUInt32(header, 0));
                uint length = ReadUInt32(header, 4);
                if (word == "DONE") return;
                if (word != "DATA") return;
                _owner.RecordDataFrame();
                if (length > 0) await ReadDataAsync(length, token).ConfigureAwait(false);
            }
        }

        private async Task RunAsync(CancellationToken token)
        {
            try
            {
                if (Service.StartsWith("sync:", StringComparison.Ordinal))
                {
                    await _owner.ServeSyncAsync(this, token).ConfigureAwait(false);
                    return;
                }

                string command = Service.StartsWith("shell:", StringComparison.Ordinal)
                    ? Service["shell:".Length..]
                    : Service.StartsWith("exec-out:", StringComparison.Ordinal)
                        ? Service["exec-out:".Length..]
                        : Service;

                byte[] output = _owner.OutputFor(command);
                TimeSpan delay = _owner.DelayFor(command);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, token).ConfigureAwait(false);

                if (output.Length > 0)
                    await _owner.WriteMessageAsync(_transport, _writeGate, AdbCommand.Write, ChannelId, ClientId, output, token).ConfigureAwait(false);

                await _owner.WriteMessageAsync(_transport, _writeGate, AdbCommand.Clse, ChannelId, ClientId, Array.Empty<byte>(), token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The client hung up or the fake is done.
            }
        }
    }

    /// <summary>
    /// A byte buffer a service stream reads from. The bytes are kept in the
    /// blocks they arrived in, so a big transfer does not need a buffer per
    /// byte.
    /// </summary>
    private sealed class FakeChannelBuffer
    {
        private readonly Queue<Chunk> _chunks = new();
        private readonly object _gate = new();
        private TaskCompletionSource<bool> _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _completed;

        public void Append(byte[] data)
        {
            if (data.Length == 0)
                return;

            Append(data, data.Length);
        }

        /// <summary>
        /// Takes a block of bytes. The block comes from the pool, so it goes
        /// back to the pool when it has been read.
        /// </summary>
        public void Append(byte[] data, int length)
        {
            if (length <= 0)
                return;

            TaskCompletionSource<bool> signal;
            lock (_gate)
            {
                _chunks.Enqueue(new Chunk(data, 0, length));

                // The waiting reader is woken, and the next one gets a fresh
                // signal to wait for.
                signal = _signal;
                _signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            signal.TrySetResult(true);
        }

        public void Complete()
        {
            TaskCompletionSource<bool> signal;
            lock (_gate)
            {
                _completed = true;
                signal = _signal;
                _signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            signal.TrySetResult(true);
        }

        public async Task<bool> ReadExactAsync(byte[] target, int count, CancellationToken token)
        {
            int filled = 0;
            while (filled < count)
            {
                Task wait;
                lock (_gate)
                {
                    while (filled < count && _chunks.Count > 0)
                    {
                        Chunk chunk = _chunks.Peek();
                        int available = chunk.Length - chunk.Offset;
                        int take = Math.Min(available, count - filled);
                        chunk.Buffer.AsSpan(chunk.Offset, take).CopyTo(target.AsSpan(filled));
                        chunk.Offset += take;
                        filled += take;

                        if (chunk.Offset == chunk.Length)
                        {
                            _chunks.Dequeue();

                            // The block was read, so it goes back to the pool.
                            ArrayPool<byte>.Shared.Return(chunk.Buffer);
                        }
                    }

                    if (filled == count) return true;
                    if (_completed) return false;

                    wait = _signal.Task;
                }

                await wait.WaitAsync(token).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>One block of bytes that arrived.</summary>
        private sealed class Chunk
        {
            public Chunk(byte[] buffer, int offset, int length)
            {
                Buffer = buffer;
                Offset = offset;
                Length = length;
            }

            /// <summary>The block the bytes arrived in.</summary>
            public byte[] Buffer { get; }

            /// <summary>Where the unread bytes start.</summary>
            public int Offset { get; set; }

            /// <summary>How many bytes the block has.</summary>
            public int Length { get; }
        }
    }
}





