using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Network;

namespace Tether.Core.Media.Adb;

/// <summary>
/// A managed implementation of the host side of the ADB wire protocol. It talks
/// straight to <c>adbd</c> over TCP, so Tether needs no external binary.
/// </summary>
/// <remarks>
/// <para>
/// The connection performs the <c>CNXN</c>/<c>AUTH</c> handshake and then opens
/// services such as <c>shell:</c>, <c>exec-out:</c> and <c>sync:</c> as
/// <see cref="AdbStream"/> channels. Writes are split into <c>WRTE</c> packets
/// that the device acknowledges one by one, which is the lock step behaviour of
/// the original daemon.
/// </para>
/// <para>
/// The hot paths allocate as little as possible: the reader reuses one header
/// buffer and takes the body of a message from a pool, the writer reuses one
/// frame buffer. A message therefore costs no garbage at all.
/// </para>
/// </remarks>
public sealed class AdbConnection : IAsyncDisposable
{
    /// <summary>The protocol version the host announces (0x01000000).</summary>
    private const uint ProtocolVersion = 0x01000000u;

    /// <summary>The largest payload the host accepts in a single message (1 MiB).</summary>
    private const uint MaxPayload = 0x00100000u;

    /// <summary>Writes are split into chunks of at most this size.</summary>
    internal const int MaxWriteChunk = 64 * 1024;

    /// <summary>Guards against a corrupt length field announcing an absurd payload.</summary>
    private const int MaxIncomingPayload = 4 * 1024 * 1024;

    /// <summary>The device sends a challenge token that the host has to sign.</summary>
    private const uint AuthToken = 1;

    /// <summary>The host answers a challenge with a signature.</summary>
    private const uint AuthSignature = 2;

    /// <summary>The host hands its public key to the device.</summary>
    private const uint AuthRsaPublicKey = 3;

    /// <summary>How long the whole handshake may take.</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the user has to allow the connection on the tablet. The prompt
    /// stays on the tablet for this whole window, so one prompt is enough even
    /// when the tablet has to be unlocked first.
    /// </summary>
    private static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromMinutes(5);

    /// <summary>How long the device may take to accept an opened service.</summary>
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The identity the host announces, including the shell v2 feature flag.</summary>
    private static readonly byte[] ConnectionBanner = Encoding.ASCII.GetBytes("host::features=shell_v2\0");

    private readonly string _host;
    private readonly int _port;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly Dictionary<uint, AdbStream> _streams = new();
    private readonly object _streamGate = new();
    private readonly object _keyGate = new();

    /// <summary>The buffer the reader fills the header of a message into.</summary>
    private readonly byte[] _headerBuffer = new byte[AdbMessage.HeaderLength];

    /// <summary>The frame buffer the writer uses; it is reused for every message.</summary>
    private byte[]? _sendBuffer;

    private TcpClient? _client;
    private NetworkStream? _socket;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private TaskCompletionSource<bool> _handshake = NewHandshakeSource();
    private AdbKey? _key;
    private bool _ownsKey;
    private bool _signatureSent;
    private int _publicKeySent;
    private long _handshakeDeadlineTicks;
    private uint _nextLocalId;
    private int _broken;
    private int _disposed;

    /// <summary>
    /// Creates a connection to a device. The connection is not opened yet; call
    /// <see cref="ConnectAsync"/> for that.
    /// </summary>
    /// <param name="host">The device address, for example <c>192.168.1.42</c>.</param>
    /// <param name="port">The port the tablet listens on, 5555 by default.</param>
    /// <param name="key">
    /// The RSA key used for the handshake. When it is <c>null</c> the connection
    /// loads or creates a key of its own. A key passed in here stays the property
    /// of the caller and is never disposed by the connection.
    /// </param>
    public AdbConnection(string host, int port = 5555, AdbKey? key = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A device host is required.", nameof(host));
        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "The device port must be between 1 and 65535.");

        _host = host.Trim();
        _port = port;
        _key = key;
    }

    /// <summary>
    /// Opens the TCP socket and performs the <c>CNXN</c>/<c>AUTH</c> handshake.
    /// Calling it again while the connection is up does nothing.
    /// </summary>
    /// <param name="token">Cancels the attempt.</param>
    /// <exception cref="TimeoutException">The device did not answer in time.</exception>
    /// <exception cref="IOException">The device refused or dropped the connection.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="token"/> was cancelled.</exception>
    public async Task ConnectAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _connectGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_socket is not null && Volatile.Read(ref _broken) == 0)
                return;

            // A socket that died is closed before a new one is opened, so no
            // half open connection is left behind.
            if (_socket is not null)
                await TearDownAsync().ConfigureAwait(false);

            // One attempt, one key, one prompt. A retry with a freshly generated
            // key would put a second approval request in front of the person and
            // the tablet would remember the wrong one.
            try
            {
                await OpenSocketAsync(token).ConfigureAwait(false);
                await HandshakeAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                await TearDownAsync().ConfigureAwait(false);
                throw;
            }
            catch
            {
                await TearDownAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    /// <summary>
    /// True once the public key was handed to the device during this handshake.
    /// The device shows its Allow prompt in that window, and the connection has
    /// to stay open so the tap completes it.
    /// </summary>
    public bool WaitingForApproval => Volatile.Read(ref _publicKeySent) != 0;

    /// <summary>
    /// Opens a service on the device, for example <c>shell:ls</c> or
    /// <c>exec-out:cat /sdcard/file</c>.
    /// </summary>
    /// <param name="service">The service name including its command; a trailing colon is added when it is missing.</param>
    /// <param name="token">Cancels the attempt.</param>
    /// <returns>The stream that carries the service channel.</returns>
    /// <exception cref="InvalidOperationException">The connection is not open.</exception>
    /// <exception cref="TimeoutException">The device did not accept the service in time.</exception>
    /// <exception cref="IOException">The device refused or dropped the connection.</exception>
    public async Task<AdbStream> OpenAsync(string service, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrWhiteSpace(service))
            throw new ArgumentException("A service name is required.", nameof(service));
        if (_socket is null)
            throw new InvalidOperationException("The adb connection is not open. Call ConnectAsync first.");
        if (Volatile.Read(ref _broken) != 0)
            throw new IOException($"The adb connection to {_host}:{_port} was closed by the device.");

        var localId = Interlocked.Increment(ref _nextLocalId);
        var stream = new AdbStream(this, localId, service.Trim());
        RegisterStream(stream);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(OpenTimeout);
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(NormalizeService(service) + "\0");
            await SendControlAsync(AdbCommand.Open, localId, 0, payload, timeout.Token).ConfigureAwait(false);
            await stream.WaitForOpenAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw new TimeoutException($"The device did not open the service '{service}' in time.");
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return stream;
    }

    /// <summary>
    /// Closes the socket and ends every open stream. Calling it more than once is safe.
    /// </summary>
    /// <returns>A task that finishes when the socket is closed.</returns>
    public async Task DisconnectAsync()
    {
        await TearDownAsync().ConfigureAwait(false);
        FailAllStreams(new IOException("The adb connection was closed."));
    }

    /// <summary>
    /// Closes the connection and releases everything it owns.
    /// </summary>
    /// <returns>A task that finishes when the connection is gone.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            await DisconnectAsync().ConfigureAwait(false);
        }
        catch
        {
            // The socket is going away anyway.
        }

        lock (_keyGate)
        {
            if (_ownsKey)
            {
                _key?.Dispose();
                _key = null;
                _ownsKey = false;
            }
        }
    }

    /// <summary>
    /// Whether the socket is still usable. It turns <c>false</c> as soon as the
    /// device closed the connection, so the caller can open a new one instead of
    /// writing into a dead socket.
    /// </summary>
    internal bool IsAlive => _socket is not null && Volatile.Read(ref _broken) == 0;

    /// <summary>
    /// Writes the body of a stream to the device. The body is copied into the
    /// frame buffer of the connection, so a chunk costs no garbage.
    /// </summary>
    internal async Task SendWriteAsync(uint localId, uint remoteId, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        var socket = _socket;
        if (socket is null)
            throw new IOException("The adb connection is not open.");

        await _sendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int total = AdbMessage.HeaderLength + payload.Length;
            byte[] buffer = EnsureSendBuffer(total);
            WriteHeader(buffer, AdbCommand.Write, localId, remoteId, payload.Span);
            payload.Span.CopyTo(buffer.AsSpan(AdbMessage.HeaderLength));
            await socket.WriteAsync(buffer.AsMemory(0, total), token).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>Sends a message that is not part of a stream, or the answer to one.</summary>
    internal async Task SendControlAsync(AdbCommand command, uint arg0, uint arg1, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        var socket = _socket;
        if (socket is null)
            throw new IOException("The adb connection is not open.");

        await _sendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int total = AdbMessage.HeaderLength + payload.Length;
            byte[] buffer = EnsureSendBuffer(total);
            WriteHeader(buffer, command, arg0, arg1, payload.Span);
            payload.Span.CopyTo(buffer.AsSpan(AdbMessage.HeaderLength));
            await socket.WriteAsync(buffer.AsMemory(0, total), token).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>Tells the device that a stream is finished.</summary>
    internal async Task SendCloseAsync(uint localId, uint remoteId)
    {
        try
        {
            await SendControlAsync(AdbCommand.Clse, localId, remoteId, ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // The device may already be gone; closing is best effort.
        }
    }

    /// <summary>Remembers a stream so incoming packets can be routed to it.</summary>
    internal void RegisterStream(AdbStream stream)
    {
        lock (_streamGate)
        {
            _streams[stream.LocalId] = stream;
        }
    }

    /// <summary>Forgets a stream that was closed.</summary>
    internal void RemoveStream(uint localId)
    {
        lock (_streamGate)
        {
            _streams.Remove(localId);
        }
    }

    private static TaskCompletionSource<bool> NewHandshakeSource() =>
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Ends a wait with an error. The task is observed here as well, because a
    /// reader that fails after the caller already gave up would otherwise fault
    /// a task nobody reads and be reported as an unhandled error later.
    /// </summary>
    internal static void Fault(TaskCompletionSource<bool> source, Exception error)
    {
        if (!source.TrySetException(error)) return;

        _ = source.Task.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    private static string NormalizeService(string service)
    {
        var trimmed = service.Trim();
        return trimmed.IndexOf(':') >= 0 ? trimmed : trimmed + ":";
    }

    /// <summary>
    /// Grows the frame buffer of the writer so it can hold a message of the
    /// given size. Only the writer touches the buffer and only while it holds
    /// the send gate.
    /// </summary>
    private byte[] EnsureSendBuffer(int size)
    {
        byte[]? buffer = _sendBuffer;
        if (buffer is null || buffer.Length < size)
        {
            buffer = new byte[Math.Max(size, AdbMessage.HeaderLength + MaxWriteChunk)];
            _sendBuffer = buffer;
        }

        return buffer;
    }

    /// <summary>
    /// Writes the 24 byte header of a message. It mirrors
    /// <see cref="AdbMessage.Encode"/>, but into a buffer that is reused.
    /// </summary>
    private static void WriteHeader(byte[] buffer, AdbCommand command, uint arg0, uint arg1, ReadOnlySpan<byte> payload)
    {
        AdbMessage.WriteCommandBytes(buffer.AsSpan(0, 4), command);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), arg1);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), AdbMessage.Crc32(payload));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20, 4), AdbMessage.MagicFor(command));
    }

    private async Task OpenSocketAsync(CancellationToken token)
    {
        var client = new TcpClient();
        try
        {
            client.NoDelay = true;
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            connectTimeout.CancelAfter(HandshakeTimeout);
            await client.SafeConnectAsync(_host, _port, connectTimeout.Token).ConfigureAwait(false);

            var socket = client.GetStream();
            var readerCts = new CancellationTokenSource();
            _client = client;
            _socket = socket;
            _readerCts = readerCts;
            _handshake = NewHandshakeSource();
            _signatureSent = false;
            Volatile.Write(ref _publicKeySent, 0);
            Volatile.Write(ref _broken, 0);
            Interlocked.Exchange(ref _handshakeDeadlineTicks, DateTime.UtcNow.Add(HandshakeTimeout).Ticks);
            _readerTask = ReadLoopAsync(socket, _handshake, readerCts.Token);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task HandshakeAsync(CancellationToken token)
    {
        await SendControlAsync(AdbCommand.Cnxn, ProtocolVersion, MaxPayload, ConnectionBanner, token).ConfigureAwait(false);

        while (true)
        {
            var deadline = new DateTime(Interlocked.Read(ref _handshakeDeadlineTicks), DateTimeKind.Utc);
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"The device {_host}:{_port} did not complete the adb handshake in time.");
            }

            var finished = await Task.WhenAny(_handshake.Task, Task.Delay(remaining, token)).ConfigureAwait(false);
            if (finished == _handshake.Task)
            {
                // Rethrows a transport error when the device dropped the connection.
                await _handshake.Task.ConfigureAwait(false);
                return;
            }

            token.ThrowIfCancellationRequested();

            // While we waited the device may have asked for the public key, which
            // gives the user time to allow the connection on the tablet.
            var extended = new DateTime(Interlocked.Read(ref _handshakeDeadlineTicks), DateTimeKind.Utc);
            if (extended > deadline)
                continue;

            throw new TimeoutException($"The device {_host}:{_port} did not complete the adb handshake in time.");
        }
    }

    /// <summary>
    /// Reads the messages of the device and hands them to their streams. The
    /// header buffer is reused and the body of a message comes from a pool, so
    /// the read path does not allocate per message.
    /// </summary>
    private async Task ReadLoopAsync(NetworkStream socket, TaskCompletionSource<bool> handshake, CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await ReadExactAsync(socket, _headerBuffer, 0, _headerBuffer.Length, token).ConfigureAwait(false))
                    break;

                if (!AdbMessage.TryGetMessageLength(_headerBuffer, out var totalLength))
                    throw new IOException("The device sent an adb header with a broken magic value.");

                int payloadLength = totalLength - AdbMessage.HeaderLength;
                if (payloadLength > MaxIncomingPayload)
                    throw new IOException("The device announced an implausibly large adb message.");

                // The body lives in a pooled buffer that the stream takes over, so
                // a message costs no garbage at all.
                byte[] buffer = ArrayPool<byte>.Shared.Rent(totalLength);
                _headerBuffer.CopyTo(buffer, 0);
                if (payloadLength > 0 &&
                    !await ReadExactAsync(socket, buffer, AdbMessage.HeaderLength, payloadLength, token).ConfigureAwait(false))
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    throw new IOException("The device closed the connection in the middle of an adb message.");
                }

                await DispatchAsync(buffer, payloadLength, handshake, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The connection is being torn down on purpose.
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            var error = failure ?? new IOException("The adb connection was closed by the device.");

            // The socket is dead, no matter how the reader ended. Nobody may
            // write into it any more, so the caller has to open a new one.
            Volatile.Write(ref _broken, 1);
            try
            {
                socket.Dispose();
            }
            catch
            {
                // The socket is going away anyway.
            }

            Fault(handshake, error);
            FailAllStreams(error);
        }
    }

    /// <summary>
    /// Routes one message. The buffer belongs to the message: it is handed to
    /// the stream that takes the body, or it goes back to the pool.
    /// </summary>
    private async ValueTask DispatchAsync(byte[] buffer, int payloadLength, TaskCompletionSource<bool> handshake, CancellationToken token)
    {
        uint raw = AdbMessage.ReadCommandBytes(buffer);
        uint arg0 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4, 4));
        uint arg1 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(8, 4));

        switch (AdbMessage.FromWireValue(raw))
        {
            case AdbCommand.Cnxn:
                ArrayPool<byte>.Shared.Return(buffer);
                handshake.TrySetResult(true);
                break;

            case AdbCommand.Auth:
            {
                // The challenge is small, so it gets a copy of its own.
                byte[] challenge = payloadLength == 0
                    ? Array.Empty<byte>()
                    : buffer.AsSpan(AdbMessage.HeaderLength, payloadLength).ToArray();
                ArrayPool<byte>.Shared.Return(buffer);
                await HandleAuthAsync(arg0, challenge, token).ConfigureAwait(false);
                break;
            }

            case AdbCommand.Okay:
                ArrayPool<byte>.Shared.Return(buffer);
                FindStream(arg0, arg1)?.HandleOkay(arg0, arg1);
                break;

            case AdbCommand.Clse:
                ArrayPool<byte>.Shared.Return(buffer);
                FindStream(arg0, arg1)?.HandleClose();
                break;

            case AdbCommand.Write:
            {
                var stream = FindStream(arg0, arg1);
                if (stream is null)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    break;
                }

                // The stream owns the buffer now and gives it back when it has
                // read the body.
                stream.HandleWrite(buffer, AdbMessage.HeaderLength, payloadLength);

                // The daemon works lock step: it does not send the next chunk
                // before the previous one is acknowledged, so every packet the
                // device sends has to be answered with an OKAY.
                var (ackFirst, ackSecond) = stream.AcknowledgementFor(arg0, arg1);
                await SendControlAsync(AdbCommand.Okay, ackFirst, ackSecond, ReadOnlyMemory<byte>.Empty, token)
                    .ConfigureAwait(false);
                break;
            }

            default:
                // Packets this build does not know are ignored, so a newer device
                // does not break the connection.
                ArrayPool<byte>.Shared.Return(buffer);
                break;
        }
    }

    private async Task HandleAuthAsync(uint type, byte[] challenge, CancellationToken token)
    {
        AdbKey key;
        try
        {
            key = EnsureKey();
        }
        catch (Exception ex)
        {
            throw new IOException("The adb handshake needs a key, but none could be created: " + ex.Message, ex);
        }

        switch (type)
        {
            case AuthToken:
            {
                if (_signatureSent && Volatile.Read(ref _publicKeySent) == 0)
                {
                    // The device did not accept our signature: it does not know the
                    // key yet. Hand over the public key and wait for a fresh
                    // challenge that it will accept.
                    await SendPublicKeyAsync(key, token).ConfigureAwait(false);
                    break;
                }

                // The device wants a signature over its challenge.
                var signature = key.SignToken(challenge);
                await SendControlAsync(AdbCommand.Auth, AuthSignature, 0, signature, token).ConfigureAwait(false);
                _signatureSent = true;
                break;
            }

            case AuthRsaPublicKey:
            {
                // The device asks for our public key so it can trust us from now on.
                await SendPublicKeyAsync(key, token).ConfigureAwait(false);
                break;
            }

            default:
            {
                if (Volatile.Read(ref _publicKeySent) != 0)
                    break;

                // An unknown request is answered with the public key, which is
                // the most useful thing we can offer.
                await SendPublicKeyAsync(key, token).ConfigureAwait(false);
                break;
            }
        }
    }

    /// <summary>Hands the public key to the device and gives the user time to accept it.</summary>
    private async Task SendPublicKeyAsync(AdbKey key, CancellationToken token)
    {
        Volatile.Write(ref _publicKeySent, 1);

        byte[] publicKey = Encoding.ASCII.GetBytes(key.PublicKeyBase64 + "\0");
        await SendControlAsync(AdbCommand.Auth, AuthRsaPublicKey, 0, publicKey, token).ConfigureAwait(false);

        // The tablet asks the user to allow the connection, so the handshake needs
        // more time than usual.
        Interlocked.Exchange(ref _handshakeDeadlineTicks, DateTime.UtcNow.Add(ConfirmationTimeout).Ticks);
    }

    private AdbStream? FindStream(uint arg0, uint arg1)
    {
        lock (_streamGate)
        {
            // The device uses its own local id in the first argument and ours in
            // the second one, but a few implementations swap them, so every
            // combination is accepted.
            foreach (var stream in _streams.Values)
            {
                if (stream.RemoteId != 0 && stream.RemoteId == arg0)
                    return stream;
            }

            foreach (var stream in _streams.Values)
            {
                if (stream.LocalId == arg1)
                    return stream;
            }

            foreach (var stream in _streams.Values)
            {
                if (stream.LocalId == arg0)
                    return stream;
            }

            foreach (var stream in _streams.Values)
            {
                if (stream.RemoteId != 0 && stream.RemoteId == arg1)
                    return stream;
            }

            return null;
        }
    }

    private void FailAllStreams(Exception error)
    {
        AdbStream[] streams;
        lock (_streamGate)
        {
            streams = new AdbStream[_streams.Count];
            _streams.Values.CopyTo(streams, 0);
            _streams.Clear();
        }

        foreach (var stream in streams)
        {
            stream.Fail(error);
        }
    }

    private async Task TearDownAsync()
    {
        var socket = _socket;
        var client = _client;
        var readerCts = _readerCts;
        var reader = _readerTask;

        _socket = null;
        _client = null;
        _readerCts = null;
        _readerTask = null;
        Volatile.Write(ref _broken, 1);

        try
        {
            readerCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already gone.
        }

        try
        {
            socket?.Dispose();
        }
        catch
        {
            // The socket is going away anyway.
        }

        try
        {
            client?.Dispose();
        }
        catch
        {
            // The socket is going away anyway.
        }

        if (reader is not null)
        {
            try
            {
                await reader.ConfigureAwait(false);
            }
            catch
            {
                // The reader reports its failure through the streams.
            }
        }

        readerCts?.Dispose();
    }

    private AdbKey EnsureKey()
    {
        lock (_keyGate)
        {
            if (_key is not null)
                return _key;

            // The key of the android folder is the one the tablets already know,
            // so it is tried first: the device accepts it without a prompt. The
            // key of Tether itself comes next.
            foreach (string directory in KeyDirectories)
            {
                AdbKey? key = TryLoadKey(directory);
                if (key is null)
                    continue;

                _key = key;
                _ownsKey = true;
                return key;
            }

            var created = new AdbKey();
            try
            {
                Directory.CreateDirectory(KeyDirectory);
                created.Save(KeyDirectory);
            }
            catch
            {
                // A key we cannot persist still works for this session.
            }

            _key = created;
            _ownsKey = true;
            return created;
        }
    }

    private static AdbKey? TryLoadKey(string directory)
    {
        try
        {
            if (!File.Exists(Path.Combine(directory, "adbkey")) || !File.Exists(Path.Combine(directory, "adbkey.pub")))
                return null;

            return AdbKey.Load(directory);
        }
        catch
        {
            // A key that cannot be read is simply not used.
            return null;
        }
    }

    /// <summary>The folder where Tether keeps its own adb key pair.</summary>
    private static string KeyDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tether",
        "adb");

    /// <summary>The folder of the android tools, the key the tablets usually know.</summary>
    private static string AndroidKeyDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".android");

    /// <summary>The folders that can hold a key, in the order they are tried.</summary>
    private static IEnumerable<string> KeyDirectories
    {
        get
        {
            yield return AndroidKeyDirectory;
            yield return KeyDirectory;
        }
    }

    /// <summary>
    /// Fills the buffer completely. The reads are done one by one, because the
    /// socket hands out whatever arrived.
    /// </summary>
    private static async Task<bool> ReadExactAsync(NetworkStream socket, byte[] buffer, int offset, int count, CancellationToken token)
    {
        var read = 0;
        while (read < count)
        {
            var chunk = await socket.ReadAsync(buffer.AsMemory(offset + read, count - read), token).ConfigureAwait(false);
            if (chunk == 0)
                return false;

            read += chunk;
        }

        return true;
    }
}

/// <summary>
/// One ADB service channel, for example the <c>shell:</c> or <c>exec-out:</c>
/// service of a device. The stream is readable and writable; reading returns the
/// bytes the device sends, writing hands them to the device in locked step
/// <c>WRTE</c> packets.
/// </summary>
public sealed class AdbStream : IAsyncDisposable
{
    private readonly AdbConnection _connection;
    private readonly string _service;
    private readonly ChannelStream _channel;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly object _gate = new();
    private readonly Queue<Chunk> _chunks = new();
    private readonly TaskCompletionSource<bool> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private TaskCompletionSource<bool>? _pendingAck;
    private uint _remoteId;
    private int _headOffset;
    private bool _closed;
    private Exception? _error;
    private int _disposed;

    internal AdbStream(AdbConnection connection, uint localId, string service)
    {
        _connection = connection;
        LocalId = localId;
        _service = service;
        _channel = new ChannelStream(this);
    }

    /// <summary>
    /// The readable and writable byte channel of the service. Reading returns 0
    /// when the device closed the stream.
    /// </summary>
    public Stream Stream => _channel;

    /// <summary>The id the host uses for this stream.</summary>
    internal uint LocalId { get; }

    /// <summary>The id the device uses for this stream, 0 while it is still unknown.</summary>
    internal uint RemoteId => Volatile.Read(ref _remoteId);

    /// <summary>The service this stream carries, for example <c>shell:ls</c>.</summary>
    internal string Service => _service;

    /// <summary>Waits until the device accepted the stream.</summary>
    internal async Task WaitForOpenAsync(CancellationToken token)
    {
        await _opened.Task.WaitAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Works out the id pair the acknowledgement of a received packet has to use.
    /// ADB names every packet with the id of the sender first and the id of the
    /// receiver second (<c>adb.cpp</c>, <c>send_ready</c>), so the answer names
    /// this side first and the device second. The daemon finds the stream by
    /// the second id; sending the pair back in the order it came makes the
    /// daemon ignore the acknowledgement and the pull stalls.
    /// </summary>
    /// <param name="arg0">The first id of the packet that has to be acknowledged.</param>
    /// <param name="arg1">The second id of the packet that has to be acknowledged.</param>
    /// <returns>The two ids of the acknowledgement, local first.</returns>
    internal (uint First, uint Second) AcknowledgementFor(uint arg0, uint arg1)
    {
        if (RemoteId == 0)
            return (arg0, arg1);

        return (LocalId, RemoteId);
    }

    /// <summary>Ends the stream with an error, for example when the socket dies.</summary>
    internal void Fail(Exception error)
    {
        TaskCompletionSource<bool>? ack;
        lock (_gate)
        {
            if (_closed)
                return;

            _closed = true;
            _error = error;
            ack = _pendingAck;
            _pendingAck = null;
            ReleaseChunks();
        }

        // A stream that dies while it is opened has to say why, so the caller
        // does not wait for an answer that will never come.
        AdbConnection.Fault(_opened, error);
        _signal.Release();
        if (ack is not null) AdbConnection.Fault(ack, error);
    }

    /// <summary>Reads from the device until the buffer is full or the stream ends.</summary>
    internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
    {
        if (buffer.Length == 0)
            return 0;

        while (true)
        {
            lock (_gate)
            {
                if (_chunks.Count > 0)
                {
                    var read = 0;
                    while (read < buffer.Length && _chunks.Count > 0)
                    {
                        var chunk = _chunks.Peek();
                        int take = Math.Min(chunk.Length - _headOffset, buffer.Length - read);
                        chunk.Buffer.AsSpan(chunk.Start + _headOffset, take).CopyTo(buffer.Span.Slice(read));
                        _headOffset += take;
                        read += take;

                        if (_headOffset == chunk.Length)
                        {
                            _chunks.Dequeue();
                            _headOffset = 0;

                            // The body was read, so the buffer goes back to the
                            // pool it came from.
                            ArrayPool<byte>.Shared.Return(chunk.Buffer);
                        }
                    }

                    return read;
                }

                if (_closed)
                {
                    if (_error is not null)
                        throw _error;

                    return 0;
                }
            }

            await _signal.WaitAsync(token).ConfigureAwait(false);
        }
    }

    /// <summary>Writes to the device, one acknowledged chunk after the other.</summary>
    internal async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token)
    {
        if (buffer.Length == 0)
            return;

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                int count = Math.Min(AdbConnection.MaxWriteChunk, buffer.Length - offset);

                var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    if (_closed)
                    {
                        // A stream that died reports why it died.
                        if (_error is not null)
                            throw _error;

                        throw new IOException($"The adb stream '{_service}' is closed.");
                    }

                    _pendingAck = ack;
                }

                // The body is copied into the frame buffer of the connection, so
                // a chunk does not allocate.
                await _connection.SendWriteAsync(LocalId, RemoteId, buffer.Slice(offset, count), token)
                    .ConfigureAwait(false);
                await ack.Task.WaitAsync(token).ConfigureAwait(false);

                offset += count;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Closes the stream and tells the device that it is finished. Calling it more
    /// than once is safe.
    /// </summary>
    /// <returns>A task that finishes when the device was told.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _connection.RemoveStream(LocalId);

        TaskCompletionSource<bool>? ack;
        lock (_gate)
        {
            _closed = true;
            ReleaseChunks();
            ack = _pendingAck;
            _pendingAck = null;
        }

        _signal.Release();
        if (ack is not null) AdbConnection.Fault(ack, new IOException($"The adb stream '{_service}' was closed."));

        try
        {
            await _connection.SendCloseAsync(LocalId, RemoteId).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The socket is already gone, so there is nobody left to tell.
        }
    }

    /// <summary>Takes the acknowledgement of the device over the opening of the stream.</summary>
    internal void HandleOkay(uint arg0, uint arg1)
    {
        TaskCompletionSource<bool>? ack;
        lock (_gate)
        {
            if (_remoteId == 0)
            {
                if (arg0 == LocalId)
                    Volatile.Write(ref _remoteId, arg1);
                else if (arg1 == LocalId)
                    Volatile.Write(ref _remoteId, arg0);
            }

            _opened.TrySetResult(true);

            ack = _pendingAck;
            _pendingAck = null;
        }

        ack?.TrySetResult(true);
    }

    /// <summary>
    /// Takes the body of a packet the device sent. The buffer belongs to the
    /// stream now; it goes back to the pool when it has been read.
    /// </summary>
    internal void HandleWrite(byte[] buffer, int offset, int length)
    {
        if (length <= 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return;
        }

        lock (_gate)
        {
            if (_closed)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                return;
            }

            _chunks.Enqueue(new Chunk(buffer, offset, length));
        }

        _signal.Release();
    }

    /// <summary>The device closed the stream.</summary>
    internal void HandleClose()
    {
        TaskCompletionSource<bool>? ack;
        lock (_gate)
        {
            if (_closed)
                return;

            _closed = true;
            ack = _pendingAck;
            _pendingAck = null;
        }

        _signal.Release();
        if (ack is not null) AdbConnection.Fault(ack, new IOException($"The device closed the adb stream '{_service}'."));
        _connection.RemoveStream(LocalId);
    }

    /// <summary>
    /// Gives the bodies that were never read back to the pool. The caller has
    /// to hold the lock, so no reader can be inside a body any more.
    /// </summary>
    private void ReleaseChunks()
    {
        while (_chunks.Count > 0)
        {
            var chunk = _chunks.Dequeue();
            ArrayPool<byte>.Shared.Return(chunk.Buffer);
        }

        _headOffset = 0;
    }

    /// <summary>One body of a packet the device sent.</summary>
    private readonly struct Chunk
    {
        public Chunk(byte[] buffer, int start, int length)
        {
            Buffer = buffer;
            Start = start;
            Length = length;
        }

        /// <summary>The pooled buffer the body lives in.</summary>
        public byte[] Buffer { get; }

        /// <summary>Where the body starts in the buffer.</summary>
        public int Start { get; }

        /// <summary>How many bytes the body has.</summary>
        public int Length { get; }
    }

    /// <summary>The <see cref="Stream"/> view of an <see cref="AdbStream"/>.</summary>
    private sealed class ChannelStream : Stream
    {
        private readonly AdbStream _owner;

        public ChannelStream(AdbStream owner)
        {
            _owner = owner;
        }

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            // The channel has no buffer of its own.
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            _owner.ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _owner.ReadAsync(buffer, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) =>
            _owner.WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _owner.WriteAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            base.Dispose(disposing);
        }
    }
}
