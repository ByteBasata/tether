using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Adb;

namespace Tether.Media.Tests;

/// <summary>
/// Tests for the ADB sync service. There is no real device in CI, so a small
/// in-memory fake plays the device side of the protocol. The fake speaks the
/// framing the Android daemon speaks: a four byte command word, a four byte
/// little endian length and the body of that length.
/// </summary>
public static class AdbSyncTests
{
    /// <summary>The cases the runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("push stores the exact bytes and the mode", PushStoresBytesAndMode),
        ("the request header carries the path length and the raw path", RequestCarriesPathLength),
        ("push larger than 64 KiB uses several DATA chunks", PushSplitsLargeFile),
        ("pull returns the exact bytes", PullReturnsExactBytes),
        ("list parses the dent records", ListParsesEntries),
        ("a device FAIL surfaces as an exception", FailSurfacesAsException),
        ("a device that mirrors the command words is understood", MirroredWordsAreUnderstood),
        ("the device answers the push only after the whole body", PushIsAnsweredAfterTheBody),
        ("the DONE that ends the body carries no body", DoneEndsTheBody),
        ("a push from a stream stores the exact bytes", PushFromStreamStoresBytes),
        ("a push from a stream reads the file in chunks", PushFromStreamUsesChunks),
    };

    /// <summary>A push of a small file reaches the device byte for byte.</summary>
    private static void PushStoresBytesAndMode()
    {
        byte[] payload = Encoding.UTF8.GetBytes("hello swap");
        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;

        AdbSyncService.PushAsync(client, "/sdcard/hello.txt", payload).GetAwaiter().GetResult();

        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        Upload upload = device.Uploads[0];
        AssertTrue(upload.Path == "/sdcard/hello.txt", "the path was " + upload.Path);
        AssertTrue(upload.Mode == 420, "the mode was " + upload.Mode);
        AssertTrue(upload.Data.Length == payload.Length, "the length was " + upload.Data.Length);
        AssertTrue(upload.Data.SequenceEqual(payload), "the bytes differ");
    }

    /// <summary>
    /// A request is the command word, the length of the path and the path bytes.
    /// The path carries no NUL terminator.
    /// </summary>
    private static void RequestCarriesPathLength()
    {
        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;

        AdbSyncService.PushAsync(client, "/sdcard/some/file.bin", new byte[] { 7 }).GetAwaiter().GetResult();

        AssertTrue(device.Requests.Count == 1, "the device saw " + device.Requests.Count + " requests");
        Request request = device.Requests[0];

        // The command word is the four ASCII characters, in order.
        AssertTrue(request.Word.SequenceEqual("SEND"u8), "the command word was " + Encoding.ASCII.GetString(request.Word));

        // The path field of a SEND request carries the path and the mode.
        const string expected = "/sdcard/some/file.bin,420";
        AssertTrue(request.PathLength == (uint)Encoding.UTF8.GetByteCount(expected),
            "the path length was " + request.PathLength);
        AssertTrue(request.Path.SequenceEqual(Encoding.UTF8.GetBytes(expected)),
            "the path was " + Encoding.UTF8.GetString(request.Path));

        // The path is not NUL terminated, so the byte behind it belongs to the
        // next message.
        AssertTrue(request.Path.Length == request.PathLength, "the path had a different length than it announced");
        AssertTrue(!request.Path.Contains((byte)0), "the path was NUL terminated");
    }

    /// <summary>A push above 64 KiB is split into more than one DATA message.</summary>
    private static void PushSplitsLargeFile()
    {
        byte[] payload = new byte[200_000];
        new Random(1234).NextBytes(payload);

        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;

        AdbSyncService.PushAsync(client, "/sdcard/big.bin", payload).GetAwaiter().GetResult();

        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        Upload upload = device.Uploads[0];
        AssertTrue(upload.Data.Length == payload.Length, "the length was " + upload.Data.Length);
        AssertTrue(upload.Data.SequenceEqual(payload), "the bytes differ");
        AssertTrue(device.ChunkSizes.Count > 1, "the file went in " + device.ChunkSizes.Count + " chunks");
        AssertTrue(device.ChunkSizes.All(size => size <= 64 * 1024), "a DATA chunk was too large");
    }

    /// <summary>A pull returns exactly the bytes the device holds.</summary>
    private static void PullReturnsExactBytes()
    {
        byte[] payload = Enumerable.Range(0, 150_000).Select(i => (byte)(i % 251)).ToArray();

        using FakeDevice device = new FakeDevice();
        device.Files["/sdcard/movie.mp4"] = payload;
        using DuplexStream client = device.Client;

        byte[]? pulled = AdbSyncService.PullAsync(client, "/sdcard/movie.mp4").GetAwaiter().GetResult();

        AssertTrue(pulled is not null, "the pull returned null");
        AssertTrue(pulled!.Length == payload.Length, "the length was " + pulled.Length);
        AssertTrue(pulled.SequenceEqual(payload), "the bytes differ");
    }

    /// <summary>A listing arrives as dent records and is parsed into entries.</summary>
    private static void ListParsesEntries()
    {
        using FakeDevice device = new FakeDevice();
        device.Files["/sdcard/a.txt"] = new byte[] { 1, 2, 3 };
        device.Files["/sdcard/b.bin"] = new byte[] { 4, 5, 6, 7 };
        device.Files["/sdcard/c.dat"] = Array.Empty<byte>();
        using DuplexStream client = device.Client;

        IReadOnlyList<AdbFileEntry> entries = AdbSyncService.ListAsync(client, "/sdcard").GetAwaiter().GetResult();

        AssertTrue(entries.Count == 3, "the listing had " + entries.Count + " entries");
        AssertTrue(entries[0].Name == "a.txt", "the first name was " + entries[0].Name);
        AssertTrue(entries[0].Size == 3, "the first size was " + entries[0].Size);
        AssertTrue(entries[0].Mode == 0644, "the first mode was " + entries[0].Mode);
        AssertTrue(entries[1].Name == "b.bin", "the second name was " + entries[1].Name);
        AssertTrue(entries[1].Size == 4, "the second size was " + entries[1].Size);
        AssertTrue(entries[1].Mode == 0755, "the second mode was " + entries[1].Mode);
        AssertTrue(entries[2].Name == "c.dat", "the third name was " + entries[2].Name);
        AssertTrue(entries[2].Size == 0, "the third size was " + entries[2].Size);
        AssertTrue(entries[2].Mode == 0600, "the third mode was " + entries[2].Mode);
        AssertTrue(entries[2].Modified == 1_700_000_000, "the third time was " + entries[2].Modified);
    }

    /// <summary>A FAIL from the device becomes an IOException with the device's message.</summary>
    private static void FailSurfacesAsException()
    {
        using FakeDevice device = new FakeDevice { FailWith = "No such file or directory" };
        using DuplexStream client = device.Client;

        bool threw = false;
        try
        {
            AdbSyncService.PullAsync(client, "/sdcard/missing.bin").GetAwaiter().GetResult();
        }
        catch (IOException ex)
        {
            threw = true;
            AssertTrue(ex.Message.Contains("No such file or directory", StringComparison.Ordinal),
                "the message was: " + ex.Message);
        }

        AssertTrue(threw, "the pull did not throw");
    }

    /// <summary>
    /// A device that spells its command words the mirrored way round is still
    /// understood, so a host that packs the characters wrongly does not break
    /// the transfer.
    /// </summary>
    private static void MirroredWordsAreUnderstood()
    {
        byte[] payload = Encoding.UTF8.GetBytes("mirrored words");

        using FakeDevice device = new FakeDevice { MirrorWords = true };
        using DuplexStream client = device.Client;

        AdbSyncService.PushAsync(client, "/sdcard/mirrored.txt", payload).GetAwaiter().GetResult();

        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        AssertTrue(device.Uploads[0].Data.SequenceEqual(payload), "the bytes differ");

        device.Files["/sdcard/mirrored.txt"] = payload;
        byte[]? pulled = AdbSyncService.PullAsync(client, "/sdcard/mirrored.txt").GetAwaiter().GetResult();
        AssertTrue(pulled is not null, "the pull returned null");
        AssertTrue(pulled!.SequenceEqual(payload), "the pulled bytes differ");
    }

    /// <summary>
    /// The daemon answers a push once it has the whole body, never before. A
    /// host that waited for the answer before sending the body would wait
    /// forever, so the push has to finish on its own.
    /// </summary>
    private static void PushIsAnsweredAfterTheBody()
    {
        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;

        Task push = Task.Run(() => AdbSyncService.PushAsync(client, "/sdcard/slow.bin", new byte[] { 1, 2, 3 })
            .GetAwaiter()
            .GetResult());

        if (!push.Wait(TimeSpan.FromSeconds(20)))
        {
            _ = push.ContinueWith(static task => { _ = task.Exception; }, TaskScheduler.Default);
            throw new InvalidOperationException("the push never finished, the device answered too late");
        }

        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        AssertTrue(device.Uploads[0].Data.Length == 3, "the length was " + device.Uploads[0].Data.Length);
    }

    /// <summary>
    /// The DONE that ends the body is eight bytes: the command word and the
    /// time the daemon puts on the file, which is zero here. It carries no
    /// body, so the device must not read one after it.
    /// </summary>
    private static void DoneEndsTheBody()
    {
        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;

        AdbSyncService.PushAsync(client, "/sdcard/stamp.bin", new byte[] { 1, 2, 3 }).GetAwaiter().GetResult();

        byte[]? done = device.DoneFrame;
        AssertTrue(done is not null, "the device saw no DONE");
        AssertTrue(done!.Length == 8, "the DONE was " + done.Length + " bytes");
        AssertTrue(done.AsSpan(0, 4).SequenceEqual("DONE"u8), "the DONE word was " + Encoding.ASCII.GetString(done, 0, 4));
        AssertTrue(BinaryPrimitives.ReadUInt32LittleEndian(done.AsSpan(4, 4)) == 0,
            "the DONE carried a body length of " + BinaryPrimitives.ReadUInt32LittleEndian(done.AsSpan(4, 4)));
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>
    /// A file that is pushed from a stream reaches the device byte for byte.
    /// The body is never held in memory as a whole.
    /// </summary>
    private static void PushFromStreamStoresBytes()
    {
        byte[] payload = Enumerable.Range(0, 300_000).Select(index => (byte)(index % 253)).ToArray();

        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;
        using var source = new MemoryStream(payload, writable: false);

        AdbSyncService.PushAsync(client, "/sdcard/stream.bin", source, payload.Length).GetAwaiter().GetResult();

        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        Upload upload = device.Uploads[0];
        AssertTrue(upload.Path == "/sdcard/stream.bin", "the path was " + upload.Path);
        AssertTrue(upload.Mode == 420, "the mode was " + upload.Mode);
        AssertTrue(upload.Data.Length == payload.Length, "the length was " + upload.Data.Length);
        AssertTrue(upload.Data.SequenceEqual(payload), "the bytes differ");
    }

    /// <summary>
    /// A file that is pushed from a stream travels in chunks, so the memory of
    /// the machine does not have to hold the whole file.
    /// </summary>
    private static void PushFromStreamUsesChunks()
    {
        byte[] payload = new byte[400_000];
        new Random(99).NextBytes(payload);

        using FakeDevice device = new FakeDevice();
        using DuplexStream client = device.Client;
        using var source = new MemoryStream(payload, writable: false);

        AdbSyncService.PushAsync(client, "/sdcard/stream-big.bin", source, payload.Length).GetAwaiter().GetResult();

        AssertTrue(device.ChunkSizes.Count > 1, "the file went in " + device.ChunkSizes.Count + " chunks");
        AssertTrue(device.ChunkSizes.All(size => size <= 64 * 1024), "a DATA chunk was too large");
        AssertTrue(device.Uploads.Count == 1, "the device saw " + device.Uploads.Count + " uploads");
        AssertTrue(device.Uploads[0].Data.SequenceEqual(payload), "the bytes differ");
    }

    /// <summary>A request the fake device received.</summary>
    private sealed class Request
    {
        public Request(byte[] word, uint pathLength, byte[] path)
        {
            Word = word;
            PathLength = pathLength;
            Path = path;
        }

        public byte[] Word { get; }
        public uint PathLength { get; }
        public byte[] Path { get; }
    }

    /// <summary>A file the fake device received.</summary>
    private sealed class Upload
    {
        public Upload(string path, int mode, byte[] data)
        {
            Path = path;
            Mode = mode;
            Data = data;
        }

        public string Path { get; }
        public int Mode { get; }
        public byte[] Data { get; }
    }

    /// <summary>
    /// The device side of the sync protocol. It answers on a background task
    /// and keeps the files it was given in memory.
    /// </summary>
    private sealed class FakeDevice : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly DuplexPair _pair = new();
        private readonly Task _loop;

        public FakeDevice()
        {
            _loop = Task.Run(RunAsync);
        }

        /// <summary>The files the device holds, keyed by their full path.</summary>
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        /// <summary>The requests the device received.</summary>
        public List<Request> Requests { get; } = new();

        /// <summary>The uploads the device received.</summary>
        public List<Upload> Uploads { get; } = new();

        /// <summary>When set, the device answers every request with a FAIL.</summary>
        public string? FailWith { get; set; }

        /// <summary>
        /// When set, the device spells its command words the mirrored way round,
        /// the way a host that packs the characters wrongly would.
        /// </summary>
        public bool MirrorWords { get; set; }

        /// <summary>The size of every DATA message of the last upload.</summary>
        public List<int> ChunkSizes { get; } = new();

        /// <summary>The DONE frame that ended the last body.</summary>
        public byte[]? DoneFrame { get; private set; }

        /// <summary>The client end of the sync channel.</summary>
        public DuplexStream Client => _pair.Client;

        /// <summary>Stops the device loop.</summary>
        public void Dispose()
        {
            _stop.Cancel();
            _pair.Dispose();
            _stop.Dispose();
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The loop was cancelled, which is the normal way to end it.
            }
        }

        private async Task RunAsync()
        {
            try
            {
                await ServeAsync(_pair.Device).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                // The device was shut down.
            }
            catch (IOException)
            {
                // The client went away.
            }
        }

        private async Task ServeAsync(DuplexStream stream)
        {
            while (!_stop.IsCancellationRequested)
            {
                // A request is the command word, the length of the path and the
                // path bytes.
                byte[] header = await ReadExactAsync(stream, 8).ConfigureAwait(false);
                byte[] word = header.AsSpan(0, 4).ToArray();
                uint pathLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
                byte[] path = pathLength == 0
                    ? Array.Empty<byte>()
                    : await ReadExactAsync(stream, (int)pathLength).ConfigureAwait(false);

                Requests.Add(new Request(word, pathLength, path));

                if (Name(word) == "SEND")
                    await HandleSendAsync(stream, path).ConfigureAwait(false);
                else if (Name(word) == "RECV")
                    await HandleRecvAsync(stream, path).ConfigureAwait(false);
                else if (Name(word) == "LIST")
                    await HandleListAsync(stream, path).ConfigureAwait(false);
                else
                    return;
            }
        }

        private async Task HandleSendAsync(DuplexStream stream, byte[] path)
        {
            string spec = Encoding.UTF8.GetString(path);
            int comma = spec.LastIndexOf(',');
            if (comma < 0) throw new InvalidOperationException("Bad SEND spec: " + spec);

            string remotePath = spec[..comma];
            int mode = Convert.ToInt32(spec[(comma + 1)..], 10);

            if (FailWith is not null)
            {
                await WriteStatusAsync(stream, "FAIL", FailWith).ConfigureAwait(false);
                await DrainBodyAsync(stream).ConfigureAwait(false);
                return;
            }

            using MemoryStream body = new();
            while (true)
            {
                byte[] chunkHeader = await ReadExactAsync(stream, 8).ConfigureAwait(false);
                byte[] chunkWord = chunkHeader.AsSpan(0, 4).ToArray();
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.AsSpan(4, 4));
                if (Name(chunkWord) == "DONE")
                {
                    // The DONE of a file body carries no body, the daemon takes
                    // the timestamp from the length word.
                    DoneFrame = chunkHeader;
                    break;
                }

                if (Name(chunkWord) != "DATA")
                    throw new InvalidOperationException("Expected DATA, got '" + Encoding.ASCII.GetString(chunkWord) + "'.");

                byte[] chunk = size == 0 ? Array.Empty<byte>() : await ReadExactAsync(stream, (int)size).ConfigureAwait(false);
                body.Write(chunk, 0, chunk.Length);
                ChunkSizes.Add(chunk.Length);
            }

            byte[] content = body.ToArray();
            Uploads.Add(new Upload(remotePath, mode, content));
            Files[remotePath] = content;

            // The daemon answers once it has the whole body.
            await WriteStatusAsync(stream, "OKAY", string.Empty).ConfigureAwait(false);
        }

        private async Task HandleRecvAsync(DuplexStream stream, byte[] path)
        {
            string remotePath = Encoding.UTF8.GetString(path);

            if (FailWith is not null)
            {
                await WriteStatusAsync(stream, "FAIL", FailWith).ConfigureAwait(false);
                return;
            }

            if (!Files.TryGetValue(remotePath, out byte[]? data))
            {
                await WriteStatusAsync(stream, "FAIL", "No such file or directory").ConfigureAwait(false);
                return;
            }

            const int chunkSize = 64 * 1024;
            int offset = 0;
            while (offset < data.Length)
            {
                int count = Math.Min(chunkSize, data.Length - offset);
                await WriteFrameAsync(stream, "DATA", data.AsMemory(offset, count)).ConfigureAwait(false);
                offset += count;
            }

            // The DONE that ends a file body carries no body.
            await WriteFrameAsync(stream, "DONE", ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        }

        private async Task HandleListAsync(DuplexStream stream, byte[] path)
        {
            string remotePath = Encoding.UTF8.GetString(path);

            if (FailWith is not null)
            {
                await WriteStatusAsync(stream, "FAIL", FailWith).ConfigureAwait(false);
                return;
            }

            string prefix = remotePath.EndsWith('/') ? remotePath : remotePath + "/";
            foreach (string file in Files.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!file.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string name = file[prefix.Length..];
                byte[] data = Files[file];
                uint mode = name.EndsWith(".bin", StringComparison.Ordinal)
                    ? 0755u
                    : name.EndsWith(".dat", StringComparison.Ordinal) ? 0600u : 0644u;

                // A dent record is the command word, the mode, the size, the
                // time and the length of the name, followed by the name.
                byte[] nameBytes = Encoding.UTF8.GetBytes(name);
                byte[] record = new byte[20 + nameBytes.Length];
                WriteWord(record, 0, "DENT");
                WriteUInt32(record, 4, mode);
                WriteUInt32(record, 8, (uint)data.Length);
                WriteUInt32(record, 12, 1_700_000_000);
                WriteUInt32(record, 16, (uint)nameBytes.Length);
                nameBytes.CopyTo(record, 20);
                await stream.WriteAsync(record).ConfigureAwait(false);
            }

            // The DONE that ends a listing has the size of a dent record, the
            // rest of it zero.
            byte[] done = new byte[20];
            WriteWord(done, 0, "DONE");
            await stream.WriteAsync(done).ConfigureAwait(false);
        }

        /// <summary>Reads and throws away a file body, the way the daemon does after a failure.</summary>
        private async Task DrainBodyAsync(DuplexStream stream)
        {
            while (true)
            {
                byte[] header = await ReadExactAsync(stream, 8).ConfigureAwait(false);
                byte[] word = header.AsSpan(0, 4).ToArray();
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
                if (Name(word) == "DONE") return;
                if (Name(word) != "DATA") return;
                if (size > 0) await ReadExactAsync(stream, (int)size).ConfigureAwait(false);
            }
        }

        /// <summary>Writes an OKAY or a FAIL, the answer of the device to a request.</summary>
        private async Task WriteStatusAsync(DuplexStream stream, string word, string message)
        {
            byte[] payload = Encoding.UTF8.GetBytes(message);
            await WriteFrameAsync(stream, word, payload).ConfigureAwait(false);
        }

        /// <summary>Writes a message: the command word, the length and the body.</summary>
        private async Task WriteFrameAsync(DuplexStream stream, string word, ReadOnlyMemory<byte> payload)
        {
            byte[] frame = new byte[8 + payload.Length];
            WriteWord(frame, 0, word);
            WriteUInt32(frame, 4, (uint)payload.Length);
            payload.Span.CopyTo(frame.AsSpan(8));
            await stream.WriteAsync(frame).ConfigureAwait(false);
        }

        /// <summary>Writes the four characters of a command word.</summary>
        private void WriteWord(byte[] frame, int offset, string word)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(word);
            if (MirrorWords) Array.Reverse(bytes);
            bytes.CopyTo(frame, offset);
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), value);
        }

        /// <summary>The name of a command word, mirrored words included.</summary>
        private static string Name(byte[] word)
        {
            string text = Encoding.ASCII.GetString(word);
            var reversed = new byte[word.Length];
            for (int i = 0; i < word.Length; i++) reversed[i] = word[word.Length - 1 - i];
            string mirror = Encoding.ASCII.GetString(reversed);
            return mirror switch
            {
                "SEND" or "DNES" => "SEND",
                "RECV" or "VCER" => "RECV",
                "LIST" or "TSIL" => "LIST",
                "STAT" or "TATS" => "STAT",
                "DENT" or "TNED" => "DENT",
                "DATA" or "ATAD" => "DATA",
                "DONE" or "ENOD" => "DONE",
                "OKAY" or "YAKO" => "OKAY",
                "FAIL" or "LIAF" => "FAIL",
                "QUIT" or "TIUQ" => "QUIT",
                _ => text,
            };
        }

        private static async Task<byte[]> ReadExactAsync(DuplexStream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int got = await stream.ReadAsync(buffer.AsMemory(read, count - read)).ConfigureAwait(false);
                if (got <= 0) throw new IOException("The client closed the channel.");
                read += got;
            }

            return buffer;
        }
    }

    /// <summary>Two pipes that cross each other, so both ends can talk.</summary>
    private sealed class DuplexPair : IDisposable
    {
        private readonly System.IO.Pipelines.Pipe _up = new();
        private readonly System.IO.Pipelines.Pipe _down = new();

        public DuplexPair()
        {
            Client = new DuplexStream(_down.Reader.AsStream(), _up.Writer.AsStream());
            Device = new DuplexStream(_up.Reader.AsStream(), _down.Writer.AsStream());
        }

        public DuplexStream Client { get; }
        public DuplexStream Device { get; }

        public void Dispose()
        {
            try
            {
                _up.Writer.Complete();
                _down.Writer.Complete();
            }
            catch (Exception)
            {
                // The pipes may already be closed.
            }
        }
    }

    /// <summary>
    /// A duplex channel in memory. The bytes written to one end show up on the
    /// other end, so the fake device can read what the client sends.
    /// </summary>
    private sealed class DuplexStream : Stream
    {
        private readonly Stream _read;
        private readonly Stream _write;

        public DuplexStream(Stream read, Stream write)
        {
            _read = read;
            _write = write;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _write.Flush();

        public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _write.Write(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _read.ReadAsync(buffer, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _write.WriteAsync(buffer, cancellationToken);
        }
    }
}
