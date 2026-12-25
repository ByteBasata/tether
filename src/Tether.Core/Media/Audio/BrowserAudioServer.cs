using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Http;

namespace Tether.Core.Media.Audio;

/// <summary>
/// Publishes the sound of the PC on the one media server. The tablet opens
/// <c>/audio</c>, gets a small self-contained page
/// (<see cref="BrowserAudioPage.Html"/>) and that page pulls the live audio
/// from <c>/audio/stream</c>. The tablet app reads <c>/audio/pcm</c> when it
/// wants the raw frames.
/// </summary>
/// <remarks>
/// <para>
/// This type owns no socket. <c>ScreenStreamServer</c> owns the only listener
/// and hands the audio routes over here, so the screen, the sound and the app
/// download all answer on one port. That keeps one firewall hole, one link to
/// remember and one server to stop.
/// </para>
/// <para>
/// The capture is not owned by the routes: it is only listened to. The routes
/// keep answering while the capture is stopped - they send silence - so a
/// tablet that is already connected does not lose its stream when the person
/// pauses the session.
/// </para>
/// </remarks>
public sealed class BrowserAudioServer : IDisposable
{
    /// <summary>The sample rate of the streamed audio.</summary>
    public const int SampleRate = 48000;

    /// <summary>The channel count of the streamed audio.</summary>
    public const int Channels = 2;

    /// <summary>The bit depth of the streamed samples.</summary>
    public const int BitsPerSample = 16;

    /// <summary>The length of the WAV header that starts the stream.</summary>
    public const int WavHeaderLength = 44;

    /// <summary>How much PCM is written to a socket in one go.</summary>
    private const int PcmWriteBytes = 4096;

    /// <summary>Bytes per stereo frame at 16 bit: two channels of two bytes.</summary>
    private const int BytesPerFrame = Channels * (BitsPerSample / 8);

    /// <summary>
    /// How much audio one listener keeps when it is slower than the PC. One
    /// second is enough to ride out a Wi-Fi hiccup without adding a delay the
    /// person would notice.
    /// </summary>
    /// <summary>How much PCM a listener may hold: a quarter second, so the sound stays live.</summary>
    private const int MaxBufferedBytes = SampleRate * BytesPerFrame / 4;

    /// <summary>How much is written to the socket in one go.</summary>
    private const int WriteChunkBytes = 3840;

    /// <summary>How long a stream waits for fresh samples before it looks again.</summary>
    private const int WaitMilliseconds = 40;

    /// <summary>
    /// Bounded write deadline for streaming audio sockets: forgiving enough to
    /// survive mobile Wi-Fi power-save bursts, bounded so dead peers still clear.
    /// </summary>
    private static readonly TimeSpan StreamWriteTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long an active sound stream may stay silent before emitting a 1 ms
    /// silent heartbeat frame (192 bytes) to prove the TCP link is still alive
    /// to both the server and the tablet's stall watchdog without adding delay.
    /// </summary>
    private const int KeepAliveSilenceMilliseconds = 2000;

    /// <summary>1 ms of 48 kHz 16-bit stereo silence (48 frames = 192 bytes).</summary>
    private static readonly byte[] KeepAliveSilenceChunk = new byte[(SampleRate / 1000) * BytesPerFrame];

    /// <summary>
    /// How many float samples the conversion buffer holds. A capture block of
    /// ten milliseconds at 48 kHz stereo is 960 samples, so the buffer is big
    /// enough for the usual block and is reused for every one of them.
    /// </summary>
    private const int ScratchFloats = 8192;

    /// <summary>
    /// How many bytes the conversion buffer holds. The scratch holds twice
    /// the floats, because every sample becomes two bytes.
    /// </summary>
    private const int ScratchBytes = ScratchFloats * 2;

    private readonly object _gate = new();
    private readonly object _audioGate = new();
    private readonly WasapiLoopbackCapture _capture;

    /// <summary>
    /// Every open stream has its own buffer. The capture copies the same PCM
    /// into all of them, so two tablets, the browser of the PC and a check can
    /// listen at the same time without stealing each other's samples - which
    /// is what made the sound stutter before.
    /// </summary>
    private readonly ConcurrentDictionary<AudioListener, byte> _listeners = new();
    private readonly byte[] _wavHeader = BuildWavHeader();
    private readonly float[] _scratch = new float[ScratchFloats];
    private readonly byte[] _pcmBytes = new byte[ScratchBytes];

    private int _pcmClients;
    private long _blocks;
    private long _clipped;
    private StereoResampler? _resampler;
    private volatile bool _running;
    private bool _disposed;
    private string? _startError;

    /// <summary>Creates the publisher for the given capture.</summary>
    /// <param name="capture">The loopback capture that holds the PC's sound.</param>
    /// <exception cref="ArgumentNullException"><paramref name="capture"/> is null.</exception>
    public BrowserAudioServer(WasapiLoopbackCapture capture)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
    }

    /// <summary>True while the capture is running and fresh samples arrive.</summary>
    public bool IsRunning => _running && _capture.IsRunning;

    /// <summary>
    /// How many tablets play the raw stream (<c>/audio/pcm</c>) right now.
    /// While one does, the browser stream takes nothing, so the app of the
    /// tablet gets every frame.
    /// </summary>
    public int PcmClients => Volatile.Read(ref _pcmClients);

    /// <summary>How many audio stream listeners (browser + raw PCM) are currently connected.</summary>
    public int ListenerCount => _listeners.Count;

    /// <summary>
    /// The last problem the capture ran into, or <c>null</c> when it is
    /// healthy. A missing sound device is reported here instead of being
    /// thrown, so the rest of the session keeps working.
    /// </summary>
    public string? LastError => _startError ?? _capture.LastError;

    /// <summary>
    /// Starts listening to the capture. Calling it twice is harmless. The
    /// call never throws: a missing device is reported through
    /// <see cref="LastError"/> and <see cref="IsRunning"/> stays false.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _running) return;

            _capture.SamplesAvailable += OnSamplesAvailable;
            _startError = null;
        }

        // Opening a device can take a moment and must not block the caller.
        try
        {
            _capture.Start();
            lock (_gate)
            {
                // The device is only live when it really opened: a failure
                // must not leave the app claiming sound while nothing arrives.
                _running = _capture.IsRunning;
                if (!_running)
                {
                    _capture.SamplesAvailable -= OnSamplesAvailable;
                    _startError = _capture.LastError ?? "The sound capture did not start.";
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _running = false;
                _capture.SamplesAvailable -= OnSamplesAvailable;
                _startError = "The sound capture did not start: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Stops listening to the capture. The routes keep answering with silence.
    /// Calling it twice, or before <see cref="Start"/>, is harmless.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
            _capture.SamplesAvailable -= OnSamplesAvailable;
        }

        try { _capture.Stop(); }
        catch (Exception) { /* the device may already be gone */ }

        lock (_audioGate)
        {
            _resampler = null;
        }

        foreach (AudioListener listener in _listeners.Keys) listener.Clear();
    }

    /// <summary>Stops the publisher and releases everything it owns.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
    }

    /// <summary>
    /// Answers one audio route. The caller owns the socket; this method only
    /// writes the answer.
    /// </summary>
    /// <param name="request">The request that arrived.</param>
    /// <param name="response">The answer to fill.</param>
    /// <param name="token">Cancels the stream.</param>
    /// <returns>True when the path belonged to the audio routes.</returns>
    public async Task<bool> HandleAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        string path = request.Path;
        if (path.Equals("/audio/stream", StringComparison.OrdinalIgnoreCase))
        {
            await ServeStream(response, token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/audio/pcm", StringComparison.OrdinalIgnoreCase))
        {
            await ServePcm(response, token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/audio/health", StringComparison.OrdinalIgnoreCase))
        {
            response.StatusCode = 200;
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteBodyAsync("ok"u8.ToArray(), token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/audio/status", StringComparison.OrdinalIgnoreCase))
        {
            string statusJson = JsonSerializer.Serialize(new
            {
                audio = IsRunning,
                pcmClients = PcmClients,
                rate = (int)Math.Round(_capture.SampleRate),
                channels = _capture.Channels,
                device = _capture.DeviceName,
                blocks = Interlocked.Read(ref _blocks),
                clipped = Interlocked.Read(ref _clipped),
                error = LastError,
            });
            response.StatusCode = 200;
            response.ContentType = "application/json; charset=utf-8";
            await response.WriteBodyAsync(System.Text.Encoding.UTF8.GetBytes(statusJson), token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/audio", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/audio/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/audio/index.html", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/sound", StringComparison.OrdinalIgnoreCase))
        {
            byte[] body = System.Text.Encoding.UTF8.GetBytes(BrowserAudioPage.Html);
            response.StatusCode = 200;
            response.ContentType = "text/html; charset=utf-8";
            await response.WriteBodyAsync(body, token).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Plays the sound into one plain socket: 16 bit little endian stereo
    /// frames at 48 kHz, as many as the capture makes, with no chunked
    /// encoding and no header in front of them.
    /// </summary>
    private async Task ServePcm(MediaHttpResponse response, CancellationToken token)
    {
        Interlocked.Increment(ref _pcmClients);
        var listener = new AudioListener();
        _listeners[listener] = 0;
        try
        {
            response.StatusCode = 200;
            response.ContentType = "application/octet-stream";
            response.Chunked = true;
            response.WriteTimeout = StreamWriteTimeout;
            response.AddHeader("Cache-Control", "no-store");
            response.AddHeader("X-Accel-Buffering", "no");

            await response.FlushHeadAsync(token).ConfigureAwait(false);
            await PumpAsync(response, listener, null, () => IsRunning, token).ConfigureAwait(false);
        }
        catch
        {
            // The tablet left or the server stopped: nothing to do.
        }
        finally
        {
            _listeners.TryRemove(listener, out _);
            listener.Dispose();
            Interlocked.Decrement(ref _pcmClients);
            response.Abort();
        }
    }

    /// <summary>
    /// Streams the audio to one tablet: a WAV header first, then the samples
    /// as they arrive. The response never ends on its own, so the browser
    /// keeps receiving audio until the server stops or the tablet leaves.
    /// </summary>
    private async Task ServeStream(MediaHttpResponse response, CancellationToken token)
    {
        var listener = new AudioListener();
        _listeners[listener] = 0;
        try
        {
            response.StatusCode = 200;
            response.ContentType = "audio/wav";
            response.Chunked = true;
            response.WriteTimeout = StreamWriteTimeout;
            response.AddHeader("Cache-Control", "no-store");
            response.AddHeader("X-Accel-Buffering", "no");

            await response.FlushHeadAsync(token).ConfigureAwait(false);
            await PumpAsync(response, listener, _wavHeader, () => IsRunning, token).ConfigureAwait(false);
        }
        catch
        {
            // The tablet left or the server stopped: nothing to do.
        }
        finally
        {
            _listeners.TryRemove(listener, out _);
            listener.Dispose();
            response.Abort();
        }
    }

    /// <summary>
    /// Writes one listener's samples to its socket as fast as they arrive.
    /// When the PC is silent while sound capture is enabled, a 1 ms silent
    /// heartbeat is sent every 2 seconds so half-open sockets are detected on
    /// both server and tablet sides without adding perceptible latency.
    /// </summary>
    private static async Task PumpAsync(
        MediaHttpResponse response,
        AudioListener listener,
        byte[]? header,
        Func<bool> isSoundRunning,
        CancellationToken token)
    {
        if (header is not null)
        {
            await response.WriteAsync(header, token).ConfigureAwait(false);
        }

        var chunk = new byte[WriteChunkBytes];
        long lastWriteAt = Environment.TickCount64;
        while (!token.IsCancellationRequested && !response.IsDisconnected)
        {
            var got = listener.Read(chunk, 0, chunk.Length);
            if (got <= 0)
            {
                if (response.IsDisconnected) return;
                if (isSoundRunning() && Environment.TickCount64 - lastWriteAt >= KeepAliveSilenceMilliseconds)
                {
                    await response.WriteAsync(KeepAliveSilenceChunk, token).ConfigureAwait(false);
                    lastWriteAt = Environment.TickCount64;
                    continue;
                }

                await listener.WaitAsync(token, WaitMilliseconds).ConfigureAwait(false);
                continue;
            }

            await response.WriteAsync(chunk.AsMemory(0, got), token).ConfigureAwait(false);
            lastWriteAt = Environment.TickCount64;
        }
    }

    /// <summary>
    /// Turns the captured samples into 48 kHz stereo PCM and puts them in the
    /// ring the stream handlers read from.
    /// </summary>
    /// <remarks>
    /// The buffers are reused and the ring is bounded: when the tablet is
    /// slower than the PC the oldest audio is dropped instead of growing the
    /// buffer, so a slow client can never make the server eat memory.
    /// </remarks>
    private void OnSamplesAvailable(float[] buffer, int count)
    {
        if (!_running) return;

        try
        {
            var rate = (int)Math.Round(_capture.SampleRate);
            var channels = _capture.Channels;
            if (rate <= 0) rate = SampleRate;
            if (channels <= 0) channels = Channels;

            var total = ResolveSampleCount(buffer, count);
            if (total <= 0) return;
            Interlocked.Increment(ref _blocks);

            lock (_audioGate)
            {
                if (_resampler is null || _resampler.SourceRate != rate)
                {
                    _resampler = new StereoResampler(rate);
                }

                // The scratch holds a fixed number of output frames. Input
                // frames are bigger when the endpoint runs below 48 kHz, so
                // the chunk is sized from the resampler step: a chunk that
                // produced more than the scratch could hold would silently
                // lose the tail and crackle every few milliseconds.
                var capacity = ScratchFloats / 2;
                var maxInputFrames = Math.Max(1, (int)Math.Floor((capacity - 1) * _resampler.Step));
                var offset = 0;
                while (offset < total)
                {
                    var chunk = Math.Min(total - offset, maxInputFrames * channels);
                    chunk -= chunk % channels;
                    if (chunk <= 0) break;
                    var frames = _resampler.Process(buffer, offset, chunk, channels, _scratch);
                    if (frames <= 0) break;

                    var needed = frames * BytesPerFrame;
                    var clipped = 0;
                    for (var i = 0; i < frames; i++)
                    {
                        var sampleLeft = _scratch[i * 2];
                        var sampleRight = _scratch[i * 2 + 1];
                        if (sampleLeft > 1f || sampleLeft < -1f) clipped++;
                        if (sampleRight > 1f || sampleRight < -1f) clipped++;

                        var left = ToPcm16(sampleLeft);
                        var right = ToPcm16(sampleRight);
                        _pcmBytes[i * 4] = (byte)(left & 0xFF);
                        _pcmBytes[i * 4 + 1] = (byte)((left >> 8) & 0xFF);
                        _pcmBytes[i * 4 + 2] = (byte)(right & 0xFF);
                        _pcmBytes[i * 4 + 3] = (byte)((right >> 8) & 0xFF);
                    }

                    if (clipped > 0) Interlocked.Add(ref _clipped, clipped);

                    foreach (AudioListener listener in _listeners.Keys)
                    {
                        try
                        {
                            listener.Push(_pcmBytes, 0, needed);
                        }
                        catch (ObjectDisposedException)
                        {
                            // The tablet left between the snapshot and the
                            // write. Only its own buffer is gone; the sound of
                            // every other listener keeps going.
                        }
                        catch (Exception)
                        {
                            // One broken listener must never silence the rest.
                        }
                    }

                    offset += chunk;
                }
            }
        }
        catch
        {
            // Never let the capture thread die because of the stream.
        }
    }

    /// <summary>
    /// Clamps the real sample count to the reusable capture buffer. The count
    /// is already the number of interleaved samples, never the capacity.
    /// </summary>
    private static int ResolveSampleCount(float[] buffer, int count)
    {
        if (buffer.Length == 0 || count <= 0) return 0;
        return Math.Min(count, buffer.Length);
    }

    /// <summary>
    /// Converts one float sample into a 16 bit PCM value. The conversion is
    /// linear: only a value that is already outside full scale is clamped.
    /// Shaping the peaks of a loud mix would add harmonics to every peak,
    /// which is heard as harsh distortion on loud music.
    /// </summary>
    internal static short ToPcm16(float sample)
    {
        if (!float.IsFinite(sample)) return 0;

        var scaled = sample * 32767f;
        if (scaled > 32767f) return short.MaxValue;
        if (scaled < -32768f) return short.MinValue;
        return (short)Math.Round(scaled);
    }

    /// <summary>
    /// Builds the WAV header that starts the stream. The lengths are unknown
    /// while the stream runs, so they are set to the largest value a 32 bit
    /// field can hold.
    /// </summary>
    private static byte[] BuildWavHeader()
    {
        var header = new byte[WavHeaderLength];
        var unknown = uint.MaxValue;

        WriteText(header, 0, "RIFF");
        WriteUInt32(header, 4, unknown);
        WriteText(header, 8, "WAVE");
        WriteText(header, 12, "fmt ");
        WriteUInt32(header, 16, 16);
        WriteUInt16(header, 20, 1);
        WriteUInt16(header, 22, Channels);
        WriteUInt32(header, 24, SampleRate);
        WriteUInt32(header, 28, SampleRate * BytesPerFrame);
        WriteUInt16(header, 32, BytesPerFrame);
        WriteUInt16(header, 34, BitsPerSample);
        WriteText(header, 36, "data");
        WriteUInt32(header, 40, unknown);

        return header;
    }

    /// <summary>Writes four ASCII characters into the header.</summary>
    private static void WriteText(byte[] buffer, int offset, string text)
    {
        for (var i = 0; i < 4; i++)
        {
            buffer[offset + i] = (byte)text[i];
        }
    }

    /// <summary>Writes a little endian 16 bit value into the header.</summary>
    private static void WriteUInt16(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    /// <summary>Writes a little endian 32 bit value into the header.</summary>
    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
        buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
    }

    /// <summary>
    /// One open stream and the samples it has not written yet. Every listener
    /// gets its own buffer, so a slow tablet drops only its own audio.
    /// </summary>
    private sealed class AudioListener : IDisposable
    {
        private readonly PcmRing _ring = new(MaxBufferedBytes);

        public void Push(byte[] data, int offset, int count) => _ring.Push(data, offset, count);

        public int Read(byte[] destination, int offset, int count) => _ring.Read(destination, offset, count);

        public Task<bool> WaitAsync(CancellationToken token, int milliseconds) =>
            _ring.WaitForDataAsync(token, milliseconds);

        public void Clear() => _ring.Clear();

        public void Dispose() => _ring.Dispose();
    }

    /// <summary>
    /// A small ring of PCM bytes. The oldest samples are dropped when the
    /// tablet is slower than the PC, so the sound stays live.
    /// </summary>
    private sealed class PcmRing : IDisposable
    {
        /// <summary>One stereo 16 bit frame: left and right, two bytes each.</summary>
        private const int FrameBytes = 4;

        private readonly object _gate = new();
        private readonly SemaphoreSlim _signal = new(0, 1);
        private byte[] _buffer;
        private int _head;
        private int _count;
        private int _disposed;

        public PcmRing(int capacity)
        {
            // A whole number of stereo frames, so a dropped byte can never
            // swap the two channels of the sound that follows it.
            int whole = Math.Max(4096, capacity);
            whole -= whole % FrameBytes;
            _buffer = new byte[whole];
        }

        /// <summary>Adds PCM bytes to the ring.</summary>
        public void Push(byte[] data, int offset, int count)
        {
            if (count <= 0) return;

            lock (_gate)
            {
                if (count >= _buffer.Length)
                {
                    // Only the newest samples matter for a live stream. Cut on
                    // a frame edge so left stays left and right stays right.
                    int skip = (count - _buffer.Length) / FrameBytes * FrameBytes;
                    Buffer.BlockCopy(data, offset + skip, _buffer, 0, _buffer.Length);
                    _head = 0;
                    _count = _buffer.Length;
                }
                else
                {
                    while (_count + count > _buffer.Length)
                    {
                        // Drop whole frames only. A partial frame would make
                        // the rest of the ring play as swapped channels and
                        // noise, which sounds like a broken stream.
                        int drop = _count + count - _buffer.Length;
                        drop -= drop % FrameBytes;
                        if (drop <= 0) drop = FrameBytes;
                        drop = Math.Min(drop, _count);
                        _head = (_head + drop) % _buffer.Length;
                        _count -= drop;
                    }

                    var tail = (_head + _count) % _buffer.Length;
                    var first = Math.Min(count, _buffer.Length - tail);
                    Buffer.BlockCopy(data, offset, _buffer, tail, first);
                    if (first < count) Buffer.BlockCopy(data, offset + first, _buffer, 0, count - first);
                    _count += count;
                }
                if (Volatile.Read(ref _disposed) != 0) return;
            }

            if (_signal.CurrentCount == 0)
            {
                try { _signal.Release(); }
                catch (SemaphoreFullException) { }
                catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Reads the PCM bytes that are ready, as many as fit.</summary>
        public int Read(byte[] destination, int offset, int count)
        {
            lock (_gate)
            {
                var take = Math.Min(count, _count);
                if (take <= 0)
                {
                    return 0;
                }

                var first = Math.Min(take, _buffer.Length - _head);
                Buffer.BlockCopy(_buffer, _head, destination, offset, first);
                if (first < take) Buffer.BlockCopy(_buffer, 0, destination, offset + first, take - first);
                _head = (_head + take) % _buffer.Length;
                _count -= take;
                return take;
            }
        }

        /// <summary>Waits asynchronously until fresh samples arrive or the wait times out.</summary>
        public async Task<bool> WaitForDataAsync(CancellationToken token, int milliseconds)
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            try
            {
                return await _signal.WaitAsync(milliseconds, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        /// <summary>Throws the buffered audio away.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _head = 0;
                _count = 0;
            }
        }

        /// <summary>Releases the wait handle of the ring.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (_gate)
            {
                _head = 0;
                _count = 0;
            }

            _signal.Dispose();
        }
    }

    /// <summary>
    /// Turns the samples of the capture endpoint into 48 kHz stereo. A linear
    /// interpolator is used, the fractional position is kept between calls,
    /// so the output rate matches the input rate over time.
    /// </summary>
    private sealed class StereoResampler
    {
        private readonly double _step;
        private float _previousLeft;
        private float _previousRight;
        private long _index;
        private double _position;

        public int SourceRate { get; }

        /// <summary>
        /// Input frames consumed for one output frame. The caller sizes its
        /// chunk from this so one call never produces more than the output
        /// buffer holds.
        /// </summary>
        public double Step => _step;

        public StereoResampler(int sourceRate)
        {
            SourceRate = sourceRate;
            _step = sourceRate <= 0 ? 1.0 : (double)sourceRate / SampleRate;
        }

        /// <summary>
        /// Reads the interleaved samples of the capture and writes the
        /// resampled stereo samples into <paramref name="output"/>.
        /// </summary>
        public int Process(float[] source, int offset, int count, int channels, float[] output)
        {
            if (channels <= 0) channels = 1;

            var frames = count / channels;
            var produced = 0;
            var capacity = output.Length / 2;

            for (var frame = 0; frame < frames; frame++)
            {
                var at = offset + frame * channels;
                float left;
                float right;
                if (channels == 1)
                {
                    left = source[at];
                    right = left;
                }
                else
                {
                    left = source[at];
                    right = source[at + 1];
                }

                if (_index == 0)
                {
                    _previousLeft = left;
                    _previousRight = right;
                    _index = 1;
                    continue;
                }

                while (_position < _index)
                {
                    if (produced >= capacity) return produced;
                    var fraction = (float)(_position - (_index - 1));
                    output[produced * 2] = _previousLeft + (left - _previousLeft) * fraction;
                    output[produced * 2 + 1] = _previousRight + (right - _previousRight) * fraction;
                    produced++;
                    _position += _step;
                }

                _previousLeft = left;
                _previousRight = right;
                _index++;
            }

            return produced;
        }
    }
}
