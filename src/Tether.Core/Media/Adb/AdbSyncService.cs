using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tether.Core.Media.Adb;

/// <summary>One entry of a remote directory listing.</summary>
/// <param name="Name">The file name, without its directory part.</param>
/// <param name="Mode">The mode the device reported for the file, the st_mode value.</param>
/// <param name="Size">The file size in bytes.</param>
/// <param name="Modified">The last change time, in seconds since the Unix epoch.</param>
public readonly record struct AdbFileEntry(string Name, int Mode, int Size, long Modified);

/// <summary>
/// The ADB "sync" service: pushes, pulls and directory listings over an already
/// opened sync stream, so Tether does not need the external adb executable.
/// </summary>
/// <remarks>
/// <para>
/// The wire format is the one the Android daemon speaks. A message is a four
/// byte command word, a four byte little endian length and the body of that
/// length. The command word is the four ASCII characters of the command: AOSP
/// packs them with <c>MKID(a,b,c,d) = a | b&lt;&lt;8 | c&lt;&lt;16 | d&lt;&lt;24</c>,
/// so the bytes that reach the wire are the characters in order and "SEND"
/// travels as <c>53 45 4E 44</c>, which is the number <c>0x444E4553</c> read as
/// a little endian integer. The words are built from their characters here and
/// never from a hand written constant, so the endianness of the host cannot
/// change them. A device that mirrors the characters is still understood.
/// </para>
/// <para>
/// The messages are:
/// </para>
/// <list type="bullet">
/// <item>
/// <description>
/// A request is <c>{ command, path_length }</c> followed by the path bytes. The
/// path is <b>not</b> NUL terminated. A SEND request carries <c>path,mode</c> in
/// that field, with the mode in decimal, the way the AOSP client writes it.
/// </description>
/// </item>
/// <item>
/// <description>
/// A DATA message is <c>{ command, size }</c> followed by the raw bytes. The
/// body of a push is a series of DATA messages and ends with a DONE message,
/// which carries no body.
/// </description>
/// </item>
/// <item>
/// <description>
/// An OKAY or FAIL message is <c>{ command, msglen }</c> followed by the
/// message bytes, which are empty for OKAY. The device sends it once it has
/// taken the whole body.
/// </description>
/// </item>
/// <item>
/// <description>
/// A dent record of a listing is <c>{ command, mode, size, mtime, namelen }</c>
/// followed by the name bytes, which are not NUL terminated. The listing ends
/// with a DONE that has the size of a dent record, the rest of it zero.
/// </description>
/// </item>
/// <item>
/// <description>
/// A STAT answer is <c>{ command, mode, size, mtime }</c>.
/// </description>
/// </item>
/// </list>
/// <para>
/// The methods never take ownership of <c>sync</c>; the caller closes it.
/// </para>
/// </remarks>
public static class AdbSyncService
{
    /// <summary>The STAT command word, the request for the attributes of a file.</summary>
    private static readonly byte[] StatId = "STAT"u8.ToArray();

    /// <summary>The LIST command word, the request for the content of a directory.</summary>
    private static readonly byte[] ListId = "LIST"u8.ToArray();

    /// <summary>The SEND command word, the request to write a file.</summary>
    private static readonly byte[] SendId = "SEND"u8.ToArray();

    /// <summary>The RECV command word, the request to read a file.</summary>
    private static readonly byte[] RecvId = "RECV"u8.ToArray();

    /// <summary>The QUIT command word, which ends the sync session.</summary>
    private static readonly byte[] QuitId = "QUIT"u8.ToArray();

    /// <summary>The OKAY command word, the answer that a request was accepted.</summary>
    private static readonly byte[] OkayId = "OKAY"u8.ToArray();

    /// <summary>The FAIL command word, the answer that a request was refused.</summary>
    private static readonly byte[] FailId = "FAIL"u8.ToArray();

    /// <summary>The DONE command word, which ends a file body or a listing.</summary>
    private static readonly byte[] DoneId = "DONE"u8.ToArray();

    /// <summary>The DATA command word, a piece of a file body.</summary>
    private static readonly byte[] DataId = "DATA"u8.ToArray();

    /// <summary>The DENT command word, one entry of a directory listing.</summary>
    private static readonly byte[] DentId = "DENT"u8.ToArray();

    /// <summary>
    /// The largest file body that travels inside a single DATA message. The
    /// frame around it is eight bytes, so the whole frame still fits into one
    /// WRTE packet and the device acknowledges every chunk only once.
    /// </summary>
    private const int MaxChunkSize = 64 * 1024 - 8;

    /// <summary>The size of the frame header: the command word and the length.</summary>
    private const int FrameHeaderLength = 8;

    /// <summary>
    /// The size of the block the file is read in. It is bigger than one
    /// message, so the source is asked once for many chunks.
    /// </summary>
    private const int ReadBlockSize = 1024 * 1024;

    /// <summary>A sanity limit for a length, so a broken device cannot make us allocate wildly.</summary>
    private const int MaxPayloadSize = 16 * 1024 * 1024;

    /// <summary>The longest path the daemon accepts.</summary>
    private const int MaxPathLength = 1024;

    /// <summary>The longest file name a Linux file system accepts, without the terminator.</summary>
    private const int MaxNameLength = 255;

    /// <summary>The number of words a dent record has, the command word included.</summary>
    private const int DentWordCount = 5;

    /// <summary>Copies a file to the device.</summary>
    /// <param name="sync">The open sync stream of an ADB connection.</param>
    /// <param name="remotePath">The absolute path of the file on the device.</param>
    /// <param name="data">The bytes to write.</param>
    /// <param name="mode">The permission bits in decimal, 420 for 0644.</param>
    /// <param name="token">Cancels the transfer.</param>
    /// <exception cref="IOException">The device refused the upload or could not store the file.</exception>
    /// <exception cref="OperationCanceledException">The transfer was cancelled.</exception>
    public static Task PushAsync(Stream sync, string remotePath, ReadOnlyMemory<byte> data, int mode = 420, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        // A block of memory travels the same way as a file, so both behave
        // exactly the same.
        return PushAsync(sync, remotePath, CreateSource(data), data.Length, mode, token);
    }

    /// <summary>
    /// Copies a file to the device without holding it in memory. The body is
    /// read from the stream in chunks, so a big file costs the memory of one
    /// chunk and not of the whole file.
    /// </summary>
    /// <param name="sync">The open sync stream of an ADB connection.</param>
    /// <param name="remotePath">The absolute path of the file on the device.</param>
    /// <param name="source">The stream that holds the bytes to write.</param>
    /// <param name="length">How many bytes of the stream belong to the file.</param>
    /// <param name="mode">The permission bits in decimal, 420 for 0644.</param>
    /// <param name="token">Cancels the transfer.</param>
    /// <exception cref="IOException">The device refused the upload or could not store the file.</exception>
    /// <exception cref="OperationCanceledException">The transfer was cancelled.</exception>
    public static async Task PushAsync(Stream sync, string remotePath, Stream source, long length, int mode = 420, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length of the file cannot be negative.");

        // The daemon splits the spec at the last comma and reads the mode with
        // strtoul(.., 0), so a plain decimal number is what it expects, the
        // way the AOSP client writes it.
        string spec = remotePath + "," + mode.ToString(CultureInfo.InvariantCulture);
        byte[] path = Encoding.UTF8.GetBytes(spec);
        if (path.Length > MaxPathLength)
            throw new IOException($"The path is too long for the device: {spec}");

        await WriteFrameAsync(sync, BuildFrame(SendId, path), token).ConfigureAwait(false);

        // One buffer for the whole body: the frame of a chunk is built in it,
        // so a push of any size needs the memory of a single chunk. The source
        // is read in bigger blocks, so the disk is not asked for every chunk.
        byte[] frame = ArrayPool<byte>.Shared.Rent(FrameHeaderLength + MaxChunkSize);
        byte[] block = ArrayPool<byte>.Shared.Rent(ReadBlockSize);
        try
        {
            long sent = 0;
            while (sent < length)
            {
                token.ThrowIfCancellationRequested();

                int wanted = (int)Math.Min(block.Length, length - sent);
                int read = await ReadWithCancellationAsync(source, block.AsMemory(0, wanted), token).ConfigureAwait(false);
                if (read <= 0)
                    throw new IOException($"The file ended before the announced length of {length} bytes.");

                int offset = 0;
                while (offset < read)
                {
                    int count = Math.Min(MaxChunkSize, read - offset);
                    block.AsMemory(offset, count).CopyTo(frame.AsMemory(FrameHeaderLength));

                    BuildFrame(frame.AsSpan(0, FrameHeaderLength + count), DataId, count);
                    await WriteFrameAsync(sync, frame.AsMemory(0, FrameHeaderLength + count), token).ConfigureAwait(false);
                    offset += count;
                }

                sent += read;
            }

            // The DONE carries no body. Its length word is the time the daemon
            // puts on the file, and it is zero here, so the file keeps the
            // time the device gives it.
            byte[] done = new byte[FrameHeaderLength];
            DoneId.CopyTo(done, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(done.AsSpan(4, 4), 0);
            await WriteFrameAsync(sync, done, token).ConfigureAwait(false);
        }
        catch (IOException writeError)
        {
            // The device may have refused the upload and closed the channel
            // while we were still writing. Its reason is worth more than the
            // broken pipe, so read it if it is there.
            string? reason = await TryReadFailureAsync(sync, token).ConfigureAwait(false);
            throw reason is null
                ? writeError
                : new IOException("The device could not store " + remotePath + ": " + reason, writeError);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
            ArrayPool<byte>.Shared.Return(block);
        }

        // The device answers once it has the whole body.
        StatusMessage status = await ReadStatusAsync(sync, token).ConfigureAwait(false);
        if (status.Failed)
            throw new IOException("The device could not store " + remotePath + ": " + status.Message);
    }

    /// <summary>Fetches a file from the device.</summary>
    /// <param name="sync">The open sync stream of an ADB connection.</param>
    /// <param name="remotePath">The absolute path of the file on the device.</param>
    /// <param name="token">Cancels the transfer.</param>
    /// <returns>
    /// The file content, or <c>null</c> when the device closed the sync connection
    /// before it sent anything.
    /// </returns>
    /// <exception cref="IOException">The device refused the download or the connection broke halfway.</exception>
    /// <exception cref="OperationCanceledException">The transfer was cancelled.</exception>
    public static async Task<byte[]?> PullAsync(Stream sync, string remotePath, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        byte[] path = Encoding.UTF8.GetBytes(remotePath);
        if (path.Length > MaxPathLength)
            throw new IOException("The path is too long for the device: " + remotePath);

        await WriteFrameAsync(sync, BuildFrame(RecvId, path), token).ConfigureAwait(false);

        using MemoryStream buffer = new();
        while (true)
        {
            token.ThrowIfCancellationRequested();

            byte[]? header = await TryReadExactAsync(sync, 4, token).ConfigureAwait(false);
            if (header is null)
            {
                if (buffer.Length == 0) return null;
                throw new IOException("The device closed the sync connection while sending " + remotePath + ".");
            }

            SyncWord word = ParseWord(header);
            if (word == SyncWord.Data)
            {
                uint size = await ReadUInt32Async(sync, token).ConfigureAwait(false);
                if (size > MaxPayloadSize)
                    throw new IOException($"The device announced a sync payload of {size} bytes, which is too large.");
                if (size > 0)
                {
                    // The body is read into a pooled buffer, so a long download
                    // does not allocate a block per chunk.
                    byte[] chunk = ArrayPool<byte>.Shared.Rent((int)size);
                    try
                    {
                        await ReadExactIntoAsync(sync, chunk.AsMemory(0, (int)size), token).ConfigureAwait(false);
                        buffer.Write(chunk, 0, (int)size);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(chunk);
                    }
                }

                continue;
            }

            if (word == SyncWord.Done)
            {
                // The DONE of a file body is a plain length word, it is zero.
                await ReadUInt32Async(sync, token).ConfigureAwait(false);
                return buffer.ToArray();
            }

            if (word == SyncWord.Fail)
                throw new IOException("The device refused to send " + remotePath + ": " + await ReadStatusMessageAsync(sync, token).ConfigureAwait(false));

            throw new IOException($"The device answered the download of {remotePath} with {word}.");
        }
    }

    /// <summary>Lists a remote directory.</summary>
    /// <param name="sync">The open sync stream of an ADB connection.</param>
    /// <param name="remotePath">The absolute path of the directory on the device.</param>
    /// <param name="token">Cancels the request.</param>
    /// <returns>The entries of the directory, in the order the device listed them.</returns>
    /// <exception cref="IOException">The device refused the listing or answered something unexpected.</exception>
    /// <exception cref="OperationCanceledException">The request was cancelled.</exception>
    public static async Task<IReadOnlyList<AdbFileEntry>> ListAsync(Stream sync, string remotePath, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        byte[] path = Encoding.UTF8.GetBytes(remotePath);
        if (path.Length > MaxPathLength)
            throw new IOException("The path is too long for the device: " + remotePath);

        await WriteFrameAsync(sync, BuildFrame(ListId, path), token).ConfigureAwait(false);

        List<AdbFileEntry> entries = new();
        while (true)
        {
            token.ThrowIfCancellationRequested();

            byte[]? header = await TryReadExactAsync(sync, 4, token).ConfigureAwait(false);
            if (header is null)
                throw new IOException("The device closed the sync connection while listing " + remotePath + ".");

            SyncWord word = ParseWord(header);
            if (word == SyncWord.Dent)
            {
                uint mode = await ReadUInt32Async(sync, token).ConfigureAwait(false);
                uint size = await ReadUInt32Async(sync, token).ConfigureAwait(false);
                uint mtime = await ReadUInt32Async(sync, token).ConfigureAwait(false);
                uint nameLength = await ReadUInt32Async(sync, token).ConfigureAwait(false);
                if (nameLength > MaxNameLength)
                    throw new IOException($"The device sent a file name of {nameLength} bytes, which is too long.");

                byte[] name = nameLength == 0
                    ? Array.Empty<byte>()
                    : await ReadExactAsync(sync, (int)nameLength, token).ConfigureAwait(false);
                entries.Add(new AdbFileEntry(Encoding.UTF8.GetString(name), (int)mode, (int)size, mtime));
                continue;
            }

            if (word == SyncWord.Done)
            {
                // The DONE that ends a listing has the size of a dent record,
                // so the rest of it follows and is zero.
                byte[]? rest = await TryReadExactAsync(sync, (DentWordCount - 1) * 4, token).ConfigureAwait(false);
                if (rest is null)
                    throw new IOException("The device closed the sync connection while listing " + remotePath + ".");
                return entries;
            }

            if (word == SyncWord.Fail)
                throw new IOException("The device refused the listing of " + remotePath + ": " + await ReadStatusMessageAsync(sync, token).ConfigureAwait(false));

            throw new IOException($"The device answered the listing of {remotePath} with {word}.");
        }
    }

    /// <summary>The command words of the sync protocol.</summary>
    private enum SyncWord
    {
        /// <summary>A word the service does not know.</summary>
        Unknown,

        /// <summary>The request for the attributes of a file.</summary>
        Stat,

        /// <summary>The request for the content of a directory.</summary>
        List,

        /// <summary>The request to write a file.</summary>
        Send,

        /// <summary>The request to read a file.</summary>
        Recv,

        /// <summary>Ends the sync session.</summary>
        Quit,

        /// <summary>The answer that a request was accepted.</summary>
        Okay,

        /// <summary>The answer that a request was refused.</summary>
        Fail,

        /// <summary>Ends a file body or a listing.</summary>
        Done,

        /// <summary>A piece of a file body.</summary>
        Data,

        /// <summary>One entry of a directory listing.</summary>
        Dent,
    }

    /// <summary>The answer of the device to a request.</summary>
    private readonly record struct StatusMessage(bool Failed, string Message);

    /// <summary>
    /// Tells whether a word on the wire is the given command. A device that
    /// mirrors the four characters is accepted as well.
    /// </summary>
    private static bool IsCommand(ReadOnlySpan<byte> word, ReadOnlySpan<byte> canonical)
    {
        if (word.SequenceEqual(canonical)) return true;

        // The mirrored form: the characters in the opposite order.
        return word.Length == canonical.Length
            && word[0] == canonical[canonical.Length - 1]
            && word[1] == canonical[canonical.Length - 2]
            && word[2] == canonical[canonical.Length - 3]
            && word[3] == canonical[canonical.Length - 4];
    }

    /// <summary>Reads the command word of a message.</summary>
    private static SyncWord ParseWord(byte[] word)
    {
        ReadOnlySpan<byte> value = word;
        if (IsCommand(value, StatId)) return SyncWord.Stat;
        if (IsCommand(value, ListId)) return SyncWord.List;
        if (IsCommand(value, SendId)) return SyncWord.Send;
        if (IsCommand(value, RecvId)) return SyncWord.Recv;
        if (IsCommand(value, QuitId)) return SyncWord.Quit;
        if (IsCommand(value, OkayId)) return SyncWord.Okay;
        if (IsCommand(value, FailId)) return SyncWord.Fail;
        if (IsCommand(value, DoneId)) return SyncWord.Done;
        if (IsCommand(value, DataId)) return SyncWord.Data;
        if (IsCommand(value, DentId)) return SyncWord.Dent;
        return SyncWord.Unknown;
    }

    /// <summary>
    /// Builds a frame: the four characters of the command word, the length of the
    /// body and the body itself.
    /// </summary>
    private static byte[] BuildFrame(byte[] command, ReadOnlyMemory<byte> body)
    {
        byte[] frame = new byte[FrameHeaderLength + body.Length];
        command.CopyTo(frame, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), (uint)body.Length);
        body.Span.CopyTo(frame.AsSpan(FrameHeaderLength));
        return frame;
    }

    /// <summary>
    /// Builds a frame in a buffer that is reused, so a long transfer does not
    /// allocate a frame per chunk.
    /// </summary>
    private static void BuildFrame(Span<byte> frame, byte[] command, int bodyLength)
    {
        command.AsSpan().CopyTo(frame);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(4, 4), (uint)bodyLength);
    }

    /// <summary>Writes a frame to the device.</summary>
    private static async Task WriteFrameAsync(Stream sync, ReadOnlyMemory<byte> frame, CancellationToken token)
    {
        await WriteWithCancellationAsync(sync, frame, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Wraps a block of memory in a stream without copying it.
    /// </summary>
    private static Stream CreateSource(ReadOnlyMemory<byte> data)
    {
        if (MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment))
            return new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);

        return new MemoryStream(data.ToArray(), writable: false);
    }

    /// <summary>
    /// Reads the answer of the device to a request. The answer is an OKAY or a
    /// FAIL, and a FAIL carries the reason the device gave.
    /// </summary>
    private static async Task<StatusMessage> ReadStatusAsync(Stream sync, CancellationToken token)
    {
        byte[] header = await ReadExactAsync(sync, 4, token).ConfigureAwait(false);
        SyncWord word = ParseWord(header);
        if (word == SyncWord.Fail)
            return new StatusMessage(true, await ReadStatusMessageAsync(sync, token).ConfigureAwait(false));

        if (word != SyncWord.Okay)
            throw new IOException($"The device answered with {word}.");

        // The OKAY carries a message length that is zero.
        uint length = await ReadUInt32Async(sync, token).ConfigureAwait(false);
        if (length > MaxPayloadSize)
            throw new IOException($"The device announced a message of {length} bytes, which is too large.");
        if (length > 0)
            await ReadExactAsync(sync, (int)length, token).ConfigureAwait(false);
        return new StatusMessage(false, string.Empty);
    }

    /// <summary>Reads the message a FAIL carries.</summary>
    private static async Task<string> ReadStatusMessageAsync(Stream sync, CancellationToken token)
    {
        uint length = await ReadUInt32Async(sync, token).ConfigureAwait(false);
        if (length > MaxPayloadSize)
            throw new IOException($"The device announced an error message of {length} bytes, which is too large.");
        if (length == 0) return string.Empty;
        byte[] message = await ReadExactAsync(sync, (int)length, token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(message).TrimEnd('\0');
    }

    /// <summary>
    /// Reads the reason of a failure that the device left behind, if there is
    /// one. Used when a write failed because the device closed the channel.
    /// </summary>
    private static async Task<string?> TryReadFailureAsync(Stream sync, CancellationToken token)
    {
        try
        {
            byte[]? header = await TryReadExactAsync(sync, 4, token).ConfigureAwait(false);
            if (header is null) return null;
            if (ParseWord(header) != SyncWord.Fail) return null;
            return await ReadStatusMessageAsync(sync, token).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Reads a little endian 32 bit word.</summary>
    private static async Task<uint> ReadUInt32Async(Stream sync, CancellationToken token)
    {
        byte[] buffer = await ReadExactAsync(sync, 4, token).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32LittleEndian(buffer);
    }

    /// <summary>Fills the buffer completely.</summary>
    private static async Task<byte[]> ReadExactAsync(Stream sync, int count, CancellationToken token)
    {
        byte[] buffer = new byte[count];
        await ReadExactIntoAsync(sync, buffer, token).ConfigureAwait(false);
        return buffer;
    }

    /// <summary>Fills the given buffer completely.</summary>
    private static async Task ReadExactIntoAsync(Stream sync, Memory<byte> buffer, CancellationToken token)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            int got = await ReadWithCancellationAsync(sync, buffer.Slice(read), token).ConfigureAwait(false);
            if (got <= 0) throw new IOException("The device closed the sync connection.");
            read += got;
        }
    }

    /// <summary>
    /// Reads exactly the requested number of bytes, or returns null when the
    /// device closed the connection before the first byte arrived.
    /// </summary>
    private static async Task<byte[]?> TryReadExactAsync(Stream sync, int count, CancellationToken token)
    {
        byte[] buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int got = await ReadWithCancellationAsync(sync, buffer.AsMemory(read, count - read), token).ConfigureAwait(false);
            if (got <= 0)
            {
                if (read == 0) return null;
                throw new IOException("The device closed the sync connection.");
            }

            read += got;
        }

        return buffer;
    }

    /// <summary>
    /// Reads from the stream and races the read against the token, because a
    /// blocking read would otherwise ignore a cancellation.
    /// </summary>
    private static async Task<int> ReadWithCancellationAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        Task<int> read = stream.ReadAsync(buffer, token).AsTask();
        if (read.IsCompleted || !token.CanBeCanceled)
            return await read.ConfigureAwait(false);

        TaskCompletionSource<bool> cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = token.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), cancelled);

        Task finished = await Task.WhenAny(read, cancelled.Task).ConfigureAwait(false);
        if (finished == read)
            return await read.ConfigureAwait(false);

        Observe(read);
        token.ThrowIfCancellationRequested();
        throw new OperationCanceledException(token);
    }

    /// <summary>
    /// Writes to the stream and races the write against the token, because a
    /// blocking write would otherwise ignore a cancellation.
    /// </summary>
    private static async Task WriteWithCancellationAsync(Stream stream, ReadOnlyMemory<byte> data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        Task write = stream.WriteAsync(data, token).AsTask();
        if (write.IsCompleted || !token.CanBeCanceled)
        {
            await write.ConfigureAwait(false);
            return;
        }

        TaskCompletionSource<bool> cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = token.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), cancelled);

        Task finished = await Task.WhenAny(write, cancelled.Task).ConfigureAwait(false);
        if (finished == write)
        {
            await write.ConfigureAwait(false);
            return;
        }

        Observe(write);
        token.ThrowIfCancellationRequested();
        throw new OperationCanceledException(token);
    }

    /// <summary>Swallows the exception of an abandoned task, so it never becomes unobserved.</summary>
    private static void Observe(Task task) => _ = task.ContinueWith(
        static t => { _ = t.Exception; },
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
}
