using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Network;

namespace Tether.Core.Media.Http;

/// <summary>One request the tablet, the browser or a check sent to a media server.</summary>
public sealed class MediaHttpRequest
{
    private readonly Dictionary<string, string> _headers;

    /// <summary>Creates a request.</summary>
    /// <param name="method">The method, for example <c>GET</c>.</param>
    /// <param name="path">The path, without the query string.</param>
    public MediaHttpRequest(string method, string path)
        : this(method, path, string.Empty, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null, "127.0.0.1")
    {
    }

    internal MediaHttpRequest(string method, string path, string query, Dictionary<string, string> headers, MediaHttpBody? body, string remoteAddress = "")
    {
        Method = method;
        Path = path;
        Query = query;
        _headers = headers;
        Body = body;
        RemoteAddress = remoteAddress;
    }

    /// <summary>The method the client used.</summary>
    public string Method { get; }

    /// <summary>The path the client asked for.</summary>
    public string Path { get; }

    /// <summary>The raw query string without the leading question mark, or empty.</summary>
    public string Query { get; }

    /// <summary>The remote peer IP address of this request.</summary>
    public string RemoteAddress { get; }

    /// <summary>The body of a request that carries one, or null for a plain GET.</summary>
    public MediaHttpBody? Body { get; }

    /// <summary>True when the request is a <c>POST</c> or <c>PUT</c> with a body.</summary>
    public bool HasBody => Body is { HasBody: true };

    /// <summary>Reads one header of the request, or null when it was not sent.</summary>
    /// <param name="name">The header name, compared without case.</param>
    public string? Header(string name) => _headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>
/// The answer of a media server. A short answer is written with
/// <see cref="WriteBodyAsync"/> and carries its length. A live stream sets
/// <see cref="Chunked"/> and writes with <see cref="WriteAsync"/> until it
/// ends or the client leaves.
/// </summary>
public sealed class MediaHttpResponse
{
    private static readonly byte[] LastChunk = Encoding.ASCII.GetBytes("0\r\n\r\n");

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);

    private bool _headWritten;
    private bool _completed;
    private bool _aborted;
    private CancellationTokenSource? _writeTimeout;
    private const string HexDigits = "0123456789ABCDEF";

    internal MediaHttpResponse(TcpClient client, NetworkStream stream)
    {
        _client = client;
        _stream = stream;
    }

    /// <summary>The status code of the answer, 200 unless the handler changes it.</summary>
    public int StatusCode { get; set; } = 200;

    /// <summary>The content type of the answer.</summary>
    public string ContentType { get; set; } = "application/octet-stream";

    /// <summary>True when the body has no end and is sent chunk by chunk.</summary>
    public bool Chunked { get; set; }

    /// <summary>
    /// True when the TCP connection may be kept open for subsequent HTTP/1.1 requests
    /// (fixed-length responses only; live chunked streams always close when done).
    /// </summary>
    public bool KeepAlive { get; set; }

    internal bool CanReuseConnection => KeepAlive && !Chunked && !_aborted && _headWritten && _completed;

    /// <summary>
    /// Optional per-write deadline for live streaming responses. Zero disables
    /// the write timeout; when set, a stalled half-open socket is aborted as
    /// soon as the deadline expires instead of blocking indefinitely.
    /// </summary>
    public TimeSpan WriteTimeout { get; set; }

    /// <summary>Adds a header to the answer. A header set after the body started is ignored.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">The value of the header.</param>
    public void AddHeader(string name, string value)
    {
        if (_headWritten) return;
        _headers[name] = value;
    }

    /// <summary>Forces sending the response headers immediately so the client connection is verified.</summary>
    public async Task FlushHeadAsync(CancellationToken token = default)
    {
        if (_aborted) throw new IOException("The client is gone.");
        await WriteTimedAsync(async writeToken =>
        {
            await EnsureHeadAsync(null, writeToken).ConfigureAwait(false);
            await _stream.FlushAsync(writeToken).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    /// <summary>Writes one piece of a live stream.</summary>
    /// <param name="data">The bytes to write.</param>
    /// <param name="token">Cancels the write.</param>
    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        await WriteChunkAsync(data, ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes two pieces as one chunk, so a multipart part costs one length
    /// word and not four small packets.
    /// </summary>
    /// <param name="first">The first piece.</param>
    /// <param name="second">The second piece.</param>
    /// <param name="token">Cancels the write.</param>
    public async Task WriteChunkAsync(ReadOnlyMemory<byte> first, ReadOnlyMemory<byte> second, CancellationToken token)
    {
        if (_aborted) throw new IOException("The client is gone.");
        await WriteTimedAsync(async writeToken =>
        {
            await EnsureHeadAsync(null, writeToken).ConfigureAwait(false);

            if (!Chunked)
            {
                if (first.Length > 0) await _stream.WriteAsync(first, writeToken).ConfigureAwait(false);
                if (second.Length > 0) await _stream.WriteAsync(second, writeToken).ConfigureAwait(false);
                return;
            }

            int size = first.Length + second.Length;
            if (size == 0) return;

            // One pooled buffer holds "SIZE\r\n" + first + second + "\r\n" so a
            // whole part leaves in a single socket write instead of four tiny
            // segments, and the heap sees no per-frame allocation.
            int hexDigits = ChunkSizeDigits(size);
            int total = hexDigits + 2 + size + 2;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(total);
            try
            {
                int at = FormatChunkSize(buffer, size, hexDigits);
                if (first.Length > 0)
                {
                    first.Span.CopyTo(buffer.AsSpan(at, first.Length));
                    at += first.Length;
                }
                if (second.Length > 0)
                {
                    second.Span.CopyTo(buffer.AsSpan(at, second.Length));
                    at += second.Length;
                }
                buffer[at++] = (byte)'\r';
                buffer[at++] = (byte)'\n';
                await _stream.WriteAsync(buffer.AsMemory(0, at), writeToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }, token).ConfigureAwait(false);
    }

    private static int ChunkSizeDigits(int size)
    {
        int digits = 1;
        uint value = (uint)size;
        while (value >= 16)
        {
            value >>= 4;
            digits++;
        }
        return digits;
    }

    private static int FormatChunkSize(byte[] target, int size, int digits)
    {
        uint value = (uint)size;
        for (int i = digits - 1; i >= 0; i--)
        {
            target[i] = (byte)HexDigits[(int)(value & 0xF)];
            value >>= 4;
        }
        target[digits] = (byte)'\r';
        target[digits + 1] = (byte)'\n';
        return digits + 2;
    }

    private async Task WriteTimedAsync(Func<CancellationToken, Task> write, CancellationToken token)
    {
        TimeSpan limit = WriteTimeout;
        if (limit <= TimeSpan.Zero)
        {
            await write(token).ConfigureAwait(false);
            return;
        }

        // One timer source per response, re-armed per write: streaming a frame
        // or an audio chunk must not allocate a linked CTS every time.
        CancellationTokenSource timed;
        try
        {
            timed = _writeTimeout ??= CancellationTokenSource.CreateLinkedTokenSource(token);
            timed.CancelAfter(limit);
        }
        catch (ObjectDisposedException)
        {
            throw new IOException("The client is gone.");
        }

        try
        {
            await write(timed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            bool wasAborted = _aborted;
            Abort();
            throw new IOException(wasAborted ? "The client is gone." : "The client write timed out.");
        }
        finally
        {
            // Disarm the deadline so an idle stream (for example silent audio)
            // never times out between chunks; the next write re-arms it.
            if (!_aborted)
            {
                try { timed.CancelAfter(Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private void ReleaseWriteTimeout()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _writeTimeout, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch (Exception) { /* already cancelled */ }
        try { cts.Dispose(); } catch (Exception) { /* already disposed */ }
    }

    /// <summary>Writes a complete answer with its length and ends the response.</summary>
    /// <param name="body">The body of the answer.</param>
    /// <param name="token">Cancels the write.</param>
    public async Task WriteBodyAsync(ReadOnlyMemory<byte> body, CancellationToken token)
    {
        Chunked = false;
        await EnsureHeadAsync(body.Length, token).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await _stream.WriteAsync(body, token).ConfigureAwait(false);
        }

        await CompleteAsync(token).ConfigureAwait(false);
    }

    /// <summary>Streams a known-length body from a stream in 64 KB chunks without buffering it in RAM.</summary>
    public async Task WriteStreamAsync(Stream source, long contentLength, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        Chunked = false;
        await EnsureHeadAsync(contentLength, token).ConfigureAwait(false);
        if (contentLength > 0)
        {
            byte[] buffer = new byte[64 * 1024];
            long remaining = contentLength;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = await source.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                if (read <= 0) break;
                await _stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }
        }

        await CompleteAsync(token).ConfigureAwait(false);
    }

    /// <summary>Ends the response: the last chunk of a live stream and the socket.</summary>
    /// <param name="token">Cancels the write.</param>
    public async Task CompleteAsync(CancellationToken token)
    {
        if (_completed || _aborted)
        {
            ReleaseWriteTimeout();
            return;
        }
        _completed = true;

        try
        {
            if (!_headWritten) await EnsureHeadAsync(0, token).ConfigureAwait(false);
            if (Chunked) await _stream.WriteAsync(LastChunk, token).ConfigureAwait(false);
            await _stream.FlushAsync(token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The client left while the answer was ending.
        }
        finally
        {
            ReleaseWriteTimeout();
        }
    }

    /// <summary>True when the remote peer has already closed its end of the TCP connection.</summary>
    public bool IsDisconnected
    {
        get
        {
            if (_aborted) return true;
            try
            {
                Socket? socket = _client.Client;
                if (socket is null || !socket.Connected) return true;
                return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>Drops the client at once, for example when the stream is stopped.</summary>
    public void Abort()
    {
        if (_aborted) return;
        _aborted = true;
        try { _client.Close(); } catch (Exception) { /* already gone */ }
        ReleaseWriteTimeout();
    }

    private async Task EnsureHeadAsync(long? contentLength, CancellationToken token)
    {
        if (_headWritten) return;
        _headWritten = true;

        var head = new StringBuilder(256);
        head.Append("HTTP/1.1 ").Append(StatusCode.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(Reason(StatusCode)).Append("\r\n");
        head.Append("Content-Type: ").Append(ContentType).Append("\r\n");
        foreach (KeyValuePair<string, string> header in _headers)
        {
            head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }

        if (!_headers.ContainsKey("Cache-Control"))
        {
            head.Append("Cache-Control: no-store\r\n");
        }

        if (Chunked)
        {
            head.Append("Transfer-Encoding: chunked\r\n");
            head.Append("Connection: close\r\n\r\n");
        }
        else
        {
            head.Append("Content-Length: ")
                .Append((contentLength ?? 0).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            if (KeepAlive && contentLength.HasValue && !_aborted)
            {
                head.Append("Connection: keep-alive\r\nKeep-Alive: timeout=15, max=200\r\n\r\n");
            }
            else
            {
                head.Append("Connection: close\r\n\r\n");
            }
        }

        await _stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), token).ConfigureAwait(false);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        411 => "Length Required",
        413 => "Payload Too Large",
        429 => "Too Many Requests",
        503 => "Service Unavailable",
        _ => "OK"
    };
}

/// <summary>
/// A small HTTP/1.1 server for the media stack, built on a plain TCP socket.
/// <see cref="HttpListener"/> needs an administrator for a prefix that every
/// interface can reach; a socket bound to <see cref="IPAddress.Any"/> does
/// not, so the tablet can open the links however Tether was started.
/// </summary>
/// <remarks>
/// <para>Small answers are written for any method. A live answer, in either
/// direction, is sent with <c>Transfer-Encoding: chunked</c>: the player page,
/// the browser audio page, the app of the tablet and its two reverse streams
/// all read the same framing.</para>
/// <para>The captured screen and the sound are expensive: the routes that
/// produce them stay quiet until a client asks, so an idle server costs one
/// blocked accept and nothing else.</para>
/// </remarks>
public sealed class MediaHttpServer : IDisposable
{
    /// <summary>The longest request head that is read before the client is dropped.</summary>
    private const int MaxHeadLength = 8192;

    /// <summary>How long a client has to send its request head.</summary>
    private static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long an idle keep-alive socket waits for the next HTTP/1.1 request.</summary>
    private static readonly TimeSpan KeepAliveIdleTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Maximum number of sequential HTTP/1.1 requests served on one persistent TCP socket.</summary>
    private const int MaxKeepAliveRequests = 200;

    /// <summary>How long the last chunk of a finished answer may take.</summary>
    private static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Fires whenever a non-loopback LAN client connects to this media server.</summary>
    public static event Action<string>? ClientConnectedIp;

    private readonly object _gate = new();
    private readonly int _port;
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cancel;
    private Task? _accept;
    private Func<MediaHttpRequest, MediaHttpResponse, CancellationToken, Task>? _handler;
    private volatile bool _running;
    private bool _disposed;

    /// <summary>Creates the server; nothing listens until <see cref="Start"/> is called.</summary>
    /// <param name="port">The TCP port of the server.</param>
    /// <exception cref="ArgumentOutOfRangeException">The port is outside 1..65535.</exception>
    public MediaHttpServer(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "The port must be between 1 and 65535.");
        }

        _port = port;
    }

    /// <summary>True while the socket is open and requests are served.</summary>
    public bool IsRunning => _running;

    /// <summary>
    /// The prefix the server stands for while it runs. The socket is bound to
    /// every interface, so the wide prefix is the honest answer; null while
    /// the server is stopped.
    /// </summary>
    public string? Prefix => _running
        ? "http://+:" + _port.ToString(CultureInfo.InvariantCulture) + "/"
        : null;

    /// <summary>True while the server listens on every interface, the tablet included.</summary>
    public bool IsNetworkReachable => _running;

    /// <summary>The LAN address the tablet opens, or the loopback address when this PC has no network.</summary>
    public string Url => "http://" + (LocalOnly.LanAddress() ?? "localhost") + ":" +
        _port.ToString(CultureInfo.InvariantCulture) + "/";

    /// <summary>Why the socket could not be opened, or null while the server runs.</summary>
    public string? LastError { get; private set; }

    /// <summary>Opens the socket and starts answering. A second call does nothing.</summary>
    /// <param name="handler">The answer of one request.</param>
    /// <exception cref="ArgumentNullException">The handler is missing.</exception>
    public void Start(Func<MediaHttpRequest, MediaHttpResponse, CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            if (_disposed || _running) return;

            var listener = new TcpListener(IPAddress.Any, _port);
            try
            {
                // An exclusive socket: a second process that tries the same
                // port fails instead of silently sharing it, so "listening"
                // always means this instance owns the tablet's link.
                if (OperatingSystem.IsWindows()) listener.Server
                    .SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
                listener.Start();
            }
            catch (Exception ex)
            {
                LastError = "The server could not listen on port "
                    + _port.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message;
                try { listener.Stop(); } catch (Exception) { /* nothing to stop */ }
                return;
            }

            _listener = listener;
            _handler = handler;
            _cancel = new CancellationTokenSource();
            _running = true;
            LastError = null;
            _accept = Task.Run(() => AcceptLoopAsync(listener, _cancel.Token));
        }
    }

    /// <summary>Closes the socket, drops every client and stops the handlers. A second call does nothing.</summary>
    public void Stop()
    {
        TcpListener? listener;
        CancellationTokenSource? cancel;
        Task? accept;

        lock (_gate)
        {
            if (!_running && _listener is null) return;
            _running = false;
            listener = _listener;
            _listener = null;
            cancel = _cancel;
            _cancel = null;
            accept = _accept;
            _accept = null;
            _handler = null;
        }

        try { cancel?.Cancel(); } catch (Exception) { /* already cancelled */ }
        try { listener?.Stop(); } catch (Exception) { /* already stopped */ }

        foreach (TcpClient client in _clients.Keys)
        {
            try { client.Close(); } catch (Exception) { /* already gone */ }
        }

        _clients.Clear();

        if (accept is not null)
        {
            try { accept.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { /* the loop is gone */ }
        }

        cancel?.Dispose();
    }

    /// <summary>Stops the server and releases the socket.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            _clients[client] = 1;
            _ = Task.Run(() => HandleClientAsync(client, token), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            // One server, one neighbourhood: a client from another network is
            // dropped before it can ask for a frame or a sample. Loopback and
            // the subnets of the local adapters are the only allowed sources,
            // so a forwarded port cannot turn the stream into an internet
            // service.
            if (client.Client.RemoteEndPoint is IPEndPoint remote && !IsSameLan(remote.Address))
            {
                try { client.Close(); } catch (Exception) { /* already gone */ }
                return;
            }

            if (client.Client.RemoteEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
            {
                var ipStr = ep.Address.ToString();
                if (!ipStr.StartsWith("127."))
                {
                    try { ClientConnectedIp?.Invoke(ipStr); } catch { }
                }
            }

            client.NoDelay = true;
            // Small enough that a burst of stale pictures cannot sit in the
            // kernel: NoDelay only turns off Nagle, it does not bound the
            // send buffer.
            try { client.SendBufferSize = 64 * 1024; } catch (Exception) { /* the system owns the size */ }
            // Tolerant TCP keepalive detects genuinely dead tablets without
            // dropping healthy ones during brief mobile Wi-Fi power-save naps.
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 15);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
            }
            catch (Exception) { /* optional socket tuning */ }
            string remoteIp = client.Client.RemoteEndPoint is IPEndPoint remoteEp
                ? remoteEp.Address.ToString()
                : string.Empty;

            using (client)
            {
                NetworkStream stream = client.GetStream();
                byte[] carry = Array.Empty<byte>();
                int carryLength = 0;

                for (int handled = 0; handled < MaxKeepAliveRequests && !token.IsCancellationRequested; handled++)
                {
                    TimeSpan waitLimit = handled == 0 ? HeadTimeout : KeepAliveIdleTimeout;
                    (MediaHttpRequest? request, byte[] nextCarry, int nextCarryLen, bool clientWantsKeepAlive) =
                        await ReadRequestAsync(stream, remoteIp, carry, carryLength, waitLimit, token).ConfigureAwait(false);
                    if (request is null) return;

                    Func<MediaHttpRequest, MediaHttpResponse, CancellationToken, Task>? handler = _handler;
                    if (handler is null) return;

                    var response = new MediaHttpResponse(client, stream)
                    {
                        KeepAlive = clientWantsKeepAlive && (handled + 1 < MaxKeepAliveRequests),
                    };

                    response.AddHeader("Server", "Tether");
                    ApplySecurityHeaders(response);

                    // A page on the internet must not drive this server through a
                    // browser: DNS rebinding sends a foreign Host header, and a
                    // cross-site fetch carries a foreign Origin header.
                    if (!IsAllowedHost(request) || !IsAllowedOrigin(request))
                    {
                        response.StatusCode = 403;
                        response.ContentType = "application/json; charset=utf-8";
                        await response.WriteBodyAsync(
                            Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"forbidden_origin\"}"), token).ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        await handler(request, response, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (IOException)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        response.Abort();
                        return;
                    }

                    using var finish = new CancellationTokenSource(FinishTimeout);
                    await response.CompleteAsync(finish.Token).ConfigureAwait(false);

                    // Only keep the TCP socket alive if the response was fixed-length and the request body was fully read.
                    if (!response.CanReuseConnection || response.IsDisconnected) return;
                    if (request.Body is not null)
                    {
                        if (!request.Body.IsConsumed) return;
                        ReadOnlyMemory<byte> unread = request.Body.UnreadBuffer;
                        if (unread.Length > 0)
                        {
                            carry = unread.ToArray();
                            carryLength = carry.Length;
                        }
                        else
                        {
                            carry = Array.Empty<byte>();
                            carryLength = 0;
                        }
                    }
                    else
                    {
                        carry = nextCarry;
                        carryLength = nextCarryLen;
                    }
                }
            }
        }
        catch (Exception)
        {
            // A client that breaks off is not a server problem.
        }
        finally
        {
            _clients.TryRemove(client, out _);
        }
    }

    private static async Task<(MediaHttpRequest? Request, byte[] Carry, int CarryLength, bool KeepAlive)> ReadRequestAsync(
        NetworkStream stream,
        string remoteIp,
        byte[] carry,
        int carryLength,
        TimeSpan headLimit,
        CancellationToken token)
    {
        var buffer = new byte[MaxHeadLength];
        var filled = 0;
        if (carryLength > 0)
        {
            int copy = Math.Min(carryLength, buffer.Length);
            Buffer.BlockCopy(carry, 0, buffer, 0, copy);
            filled = copy;
        }
        var headLength = -1;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(headLimit);

        while (filled < buffer.Length)
        {
            headLength = FindHeadEnd(buffer, filled);
            if (headLength >= 0) break;

            int read = await stream.ReadAsync(buffer.AsMemory(filled), timeout.Token).ConfigureAwait(false);
            if (read <= 0) return (null, Array.Empty<byte>(), 0, false);
            filled += read;
        }

        headLength = headLength >= 0 ? headLength : FindHeadEnd(buffer, filled);
        if (headLength < 0 || filled == 0) return (null, Array.Empty<byte>(), 0, false);

        string head = Encoding.ASCII.GetString(buffer, 0, headLength);
        int firstBreak = head.IndexOf("\r\n", StringComparison.Ordinal);
        string line = firstBreak >= 0 ? head[..firstBreak] : head;
        string[] parts = line.Split(' ');
        if (parts.Length < 2) return (null, Array.Empty<byte>(), 0, false);

        string method = parts[0];
        string target = parts[1];
        string version = parts.Length >= 3 ? parts[2] : "HTTP/1.0";
        string queryString = string.Empty;
        int query = target.IndexOf('?');
        if (query >= 0)
        {
            queryString = target[(query + 1)..];
            target = target[..query];
        }

        // A proxy may send the whole address instead of the path.
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                target = new Uri(target).AbsolutePath;
            }
            catch (UriFormatException)
            {
                return (null, Array.Empty<byte>(), 0, false);
            }
        }

        if (target.Length == 0) target = "/";

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int at = firstBreak < 0 ? head.Length : firstBreak + 2;
        while (at < head.Length)
        {
            int next = head.IndexOf("\r\n", at, StringComparison.Ordinal);
            int end = next < 0 ? head.Length : next;
            string header = head[at..end];
            int colon = header.IndexOf(':');
            if (colon > 0)
            {
                headers[header[..colon].Trim()] = header[(colon + 1)..].Trim();
            }

            if (next < 0) break;
            at = next + 2;
        }

        bool chunked = headers.TryGetValue("Transfer-Encoding", out string? encoding)
            && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase);

        bool isHttp11 = version.Equals("HTTP/1.1", StringComparison.OrdinalIgnoreCase);
        bool keepAlive = isHttp11 && !chunked;
        if (headers.TryGetValue("Connection", out string? connVal))
        {
            if (connVal.Contains("close", StringComparison.OrdinalIgnoreCase)) keepAlive = false;
            else if (connVal.Contains("keep-alive", StringComparison.OrdinalIgnoreCase) && !chunked) keepAlive = true;
        }

        long length = 0;
        if (!chunked
            && headers.TryGetValue("Content-Length", out string? declared)
            && long.TryParse(declared, out long parsed)
            && parsed > 0)
        {
            length = parsed;
        }

        int extraBytes = filled - headLength;
        MediaHttpBody? body = chunked || length > 0
            ? new MediaHttpBody(stream, buffer, headLength, extraBytes, chunked, length)
            : null;

        byte[] trailing = Array.Empty<byte>();
        int trailingLen = 0;
        if (body is null && extraBytes > 0)
        {
            trailing = new byte[extraBytes];
            Buffer.BlockCopy(buffer, headLength, trailing, 0, extraBytes);
            trailingLen = extraBytes;
        }

        return (new MediaHttpRequest(method, target, queryString, headers, body, remoteIp), trailing, trailingLen, keepAlive);
    }

    /// <summary>The index just past the empty line that ends the request head, or -1.</summary>
    private static int FindHeadEnd(byte[] buffer, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (buffer[i] == (byte)'\r' && buffer[i + 1] == (byte)'\n'
                && buffer[i + 2] == (byte)'\r' && buffer[i + 3] == (byte)'\n')
            {
                return i + 4;
            }
        }

        return -1;
    }

    /// <summary>
    /// True when the address belongs to this machine or to the exact subnet a
    /// local adapter is attached to. Nothing else is answered - not a routed
    /// address, not another private network and never the internet - so the
    /// only path into the stream is the same local network the tablet sits on.
    /// The rule lives in <see cref="LocalOnly"/>, so the listener and every
    /// outbound socket of Tether cannot disagree.
    /// </summary>
    private static readonly (string Name, string Value)[] SecurityHeaders =
    {
        ("X-Content-Type-Options", "nosniff"),
        ("X-Frame-Options", "DENY"),
        ("Referrer-Policy", "no-referrer"),
        ("Permissions-Policy", "camera=(), microphone=(), geolocation=()"),
        ("Cross-Origin-Opener-Policy", "same-origin"),
        ("Cross-Origin-Resource-Policy", "same-origin"),
        ("Content-Security-Policy",
            "default-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; " +
            "style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; " +
            "connect-src 'self'; font-src 'self' data:; frame-ancestors 'none'; " +
            "base-uri 'none'; form-action 'self'"),
    };

    private static void ApplySecurityHeaders(MediaHttpResponse response)
    {
        foreach ((string name, string value) in SecurityHeaders)
        {
            response.AddHeader(name, value);
        }
    }

    private static bool IsAllowedHost(MediaHttpRequest request)
    {
        string? host = request.Header("Host");
        if (string.IsNullOrWhiteSpace(host)) return true;
        return IsLocalHostName(ExtractHostName(host));
    }

    private static bool IsAllowedOrigin(MediaHttpRequest request)
    {
        string? origin = request.Header("Origin");
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (origin.Trim().Equals("null", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        return IsLocalHostName(uri.Host);
    }

    private static string ExtractHostName(string hostHeader)
    {
        string value = hostHeader.Trim();
        if (value.StartsWith("[", StringComparison.Ordinal))
        {
            int end = value.IndexOf(']');
            return end > 1 ? value[1..end] : value;
        }

        int colon = value.IndexOf(':');
        if (colon >= 0) value = value[..colon];
        return value.TrimEnd('.');
    }

    private static bool IsLocalHostName(string hostName)
    {
        string name = hostName.Trim().Trim('[', ']').TrimEnd('.');
        if (name.Length == 0) return false;
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || name.Equals("::1", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string machine = Environment.MachineName;
        if (name.Equals(machine, StringComparison.OrdinalIgnoreCase)
            || name.Equals(machine + ".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(name, out IPAddress? address) && LocalOnly.IsLocal(address);
    }

    private static bool IsSameLan(IPAddress remote) => LocalOnly.IsLocal(remote);
}
