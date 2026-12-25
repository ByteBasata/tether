using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tether.Core.Media.Http;

/// <summary>One piece of a chunked request body: a rented buffer and its valid length.</summary>
/// <remarks>
/// The buffer comes from <see cref="ArrayPool{T}.Shared"/> and the caller
/// returns it as soon as the piece is handled. A frame of the tablet screen is
/// a few hundred kilobytes and arrives many times per second, so allocating a
/// fresh array for every piece would fill the large object heap in seconds.
/// </remarks>
public readonly struct MediaHttpChunk
{
    /// <summary>Creates a piece over a rented buffer.</summary>
    /// <param name="buffer">The rented buffer.</param>
    /// <param name="length">The bytes in the buffer that belong to this piece.</param>
    public MediaHttpChunk(byte[] buffer, int length)
    {
        Buffer = buffer;
        Length = length;
    }

    /// <summary>The rented buffer.</summary>
    public byte[] Buffer { get; }

    /// <summary>How many bytes of the buffer are valid.</summary>
    public int Length { get; }

    /// <summary>Gives the buffer back to the pool.</summary>
    public void Return() => ArrayPool<byte>.Shared.Return(Buffer);
}

/// <summary>
/// The body of an incoming request, read from the same socket the request head
/// arrived on. It understands the two shapes the tablet uses: a fixed length
/// body and a chunked body where every chunk is one complete frame.
/// </summary>
/// <remarks>
/// <para>The socket has already been read into a buffer while the head was
/// parsed, so the bytes that followed the head are handed to this reader and
/// served before anything else is asked of the network.</para>
/// <para>Only what Tether needs is supported: the chunk header may carry an
/// extension, the trailer of a chunked body is skipped, and a body that ends
/// early ends the loop instead of throwing.</para>
/// </remarks>
public sealed class MediaHttpBody
{
    /// <summary>The size of the read buffer. One screen frame arrives in a few reads.</summary>
    private const int BufferSize = 64 * 1024;

    /// <summary>The longest chunk size line that is accepted.</summary>
    private const int MaxLineLength = 128;

    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[BufferSize];
    private readonly bool _chunked;

    private int _start;
    private int _end;
    private long _remaining;
    private bool _done;

    /// <summary>Creates the reader over the request socket.</summary>
    /// <param name="stream">The socket stream, positioned after the request head.</param>
    /// <param name="pending">The buffer the head was read into.</param>
    /// <param name="pendingOffset">Where the body starts in that buffer.</param>
    /// <param name="pendingCount">How many body bytes the head read already carried.</param>
    /// <param name="chunked">True when the request uses <c>Transfer-Encoding: chunked</c>.</param>
    /// <param name="contentLength">The declared length, or -1 when the request has no body.</param>
    internal MediaHttpBody(Stream stream, byte[] pending, int pendingOffset, int pendingCount, bool chunked, long contentLength)
    {
        _stream = stream;
        _chunked = chunked;
        _remaining = chunked ? -1 : Math.Max(0, contentLength);

        if (pendingCount > 0)
        {
            int count = Math.Min(pendingCount, _buffer.Length);
            Buffer.BlockCopy(pending, pendingOffset, _buffer, 0, count);
            _end = count;
        }
    }

    /// <summary>True while the body still has bytes to give.</summary>
    public bool HasBody => _chunked || _remaining > 0;

    /// <summary>True when the body is sent with chunked encoding.</summary>
    public bool IsChunked => _chunked;

    /// <summary>True once every byte of this request body has been read so the socket can be reused.</summary>
    internal bool IsConsumed => _done || (!_chunked && _remaining == 0);

    /// <summary>Any buffered bytes belonging to a subsequent pipelined HTTP request on the same socket.</summary>
    internal ReadOnlyMemory<byte> UnreadBuffer => _start < _end ? _buffer.AsMemory(_start, _end - _start) : ReadOnlyMemory<byte>.Empty;

    /// <summary>
    /// Reads the next whole piece of the body. A chunked body gives one chunk
    /// at a time, which is exactly one frame for the tablet; a fixed length
    /// body gives whatever the socket has. Null means the body ended.
    /// </summary>
    /// <param name="token">Cancels the read when the client leaves or the server stops.</param>
    public async Task<MediaHttpChunk?> ReadChunkAsync(CancellationToken token)
    {
        if (_done) return null;

        if (!_chunked)
        {
            if (_remaining <= 0)
            {
                _done = true;
                return null;
            }

            int want = (int)Math.Min(BufferSize, _remaining);
            if (!await FillAsync(token).ConfigureAwait(false)) return End();
            int take = Math.Min(want, _end - _start);
            byte[] rented = ArrayPool<byte>.Shared.Rent(take);
            Buffer.BlockCopy(_buffer, _start, rented, 0, take);
            _start += take;
            _remaining -= take;
            return new MediaHttpChunk(rented, take);
        }

        while (true)
        {
            string? line = await ReadLineAsync(token).ConfigureAwait(false);
            if (line is null) return End();

            int semicolon = line.IndexOf(';');
            string sizeText = (semicolon >= 0 ? line[..semicolon] : line).Trim();
            if (!long.TryParse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long size) || size < 0)
            {
                return End();
            }

            if (size == 0)
            {
                // The trailer follows the zero chunk: read it away so the
                // socket is left clean, then report the end of the body.
                while (true)
                {
                    string? trailer = await ReadLineAsync(token).ConfigureAwait(false);
                    if (trailer is null || trailer.Length == 0) break;
                }

                return End();
            }

            if (size > 32L * 1024 * 1024)
            {
                // A piece this large is not a screen frame or a sound block.
                return End();
            }

            int length = (int)size;
            byte[] rented = ArrayPool<byte>.Shared.Rent(length);
            if (!await ReadExactAsync(rented.AsMemory(0, length), token).ConfigureAwait(false))
            {
                ArrayPool<byte>.Shared.Return(rented);
                return End();
            }

            // The CRLF after the chunk data belongs to the framing, not to it.
            string? tail = await ReadLineAsync(token).ConfigureAwait(false);
            if (tail is null) _done = true;
            return new MediaHttpChunk(rented, length);
        }
    }

    /// <summary>
    /// Reads the body into one array. Used by the small control routes, where
    /// the body is a short status message and not a stream.
    /// </summary>
    /// <param name="maxBytes">The most that is accepted; a longer body is cut here.</param>
    /// <param name="token">Cancels the read.</param>
    public async Task<byte[]> ReadAllAsync(int maxBytes, CancellationToken token)
    {
        using var collected = new MemoryStream(Math.Min(maxBytes, 4096));
        while (collected.Length < maxBytes)
        {
            MediaHttpChunk? chunk = await ReadChunkAsync(token).ConfigureAwait(false);
            if (chunk is null) break;

            MediaHttpChunk piece = chunk.Value;
            try
            {
                int take = (int)Math.Min(piece.Length, maxBytes - collected.Length);
                collected.Write(piece.Buffer, 0, take);
                if (take < piece.Length) break;
            }
            finally
            {
                piece.Return();
            }
        }

        return collected.ToArray();
    }

    private MediaHttpChunk? End()
    {
        _done = true;
        return null;
    }

    /// <summary>Makes sure the internal buffer has at least one byte.</summary>
    private async ValueTask<bool> FillAsync(CancellationToken token)
    {
        if (_start < _end) return true;
        _start = 0;
        _end = await _stream.ReadAsync(_buffer.AsMemory(), token).ConfigureAwait(false);
        return _end > 0;
    }

    /// <summary>Copies exactly the requested number of bytes, or reports the end.</summary>
    private async ValueTask<bool> ReadExactAsync(Memory<byte> destination, CancellationToken token)
    {
        int filled = 0;
        while (filled < destination.Length)
        {
            if (!await FillAsync(token).ConfigureAwait(false)) return false;
            int take = Math.Min(destination.Length - filled, _end - _start);
            _buffer.AsMemory(_start, take).CopyTo(destination[filled..]);
            _start += take;
            filled += take;
        }

        return true;
    }

    /// <summary>Reads one CRLF terminated line of the chunk framing.</summary>
    private async ValueTask<string?> ReadLineAsync(CancellationToken token)
    {
        var line = new StringBuilder(16);
        while (line.Length <= MaxLineLength)
        {
            if (!await FillAsync(token).ConfigureAwait(false)) return null;
            byte value = _buffer[_start++];
            if (value == (byte)'\n')
            {
                if (line.Length > 0 && line[^1] == '\r') line.Length--;
                return line.ToString();
            }

            if (value != (byte)'\r') line.Append((char)value);
        }

        return null;
    }
}
