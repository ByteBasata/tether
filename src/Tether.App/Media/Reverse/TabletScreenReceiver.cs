using System;
using System.Diagnostics;
using System.Threading;

namespace Tether.App.Media.Reverse;

/// <summary>
/// Holds the most recent picture the tablet sent and counts what arrives. The
/// window draws from <see cref="FrameArrived"/> while the receiver keeps the
/// last frame for a panel that opens later.
/// </summary>
/// <remarks>
/// The tablet sends one JPEG per chunk of a single long request, so the
/// receiver never opens a socket of its own and the picture arrives as fast as
/// the tablet can encode it. A frame that arrives while the previous one is
/// still being drawn replaces it: an old picture is never worth a delay.
/// </remarks>
public sealed class TabletScreenReceiver : IDisposable
{
    /// <summary>How long the tablet may stay quiet before the picture counts as stopped.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(3);

    /// <summary>The largest picture that is accepted, well above a 4K JPEG.</summary>
    public const int MaxFrameBytes = 8 * 1024 * 1024;

    private readonly object _gate = new();

    private byte[]? _last;
    private long _lastTicks;
    private long _frames;
    private long _bytes;
    private long _intervalFrames;
    private long _intervalBytes;
    private long _rateTicks = Stopwatch.GetTimestamp();

    private double _framesPerSecond;
    private double _bytesPerSecond;
    private bool _disposed;

    /// <summary>Raised for every picture, on the thread that read it.</summary>
    public event Action<byte[], int>? FrameArrived;

    /// <summary>True while pictures are still arriving.</summary>
    public bool IsReceiving
    {
        get
        {
            long last = Interlocked.Read(ref _lastTicks);
            return last != 0
                && Stopwatch.GetElapsedTime(last) < QuietAfter;
        }
    }

    /// <summary>The last picture, or null before the first one.</summary>
    public byte[]? LastFrame
    {
        get
        {
            lock (_gate)
            {
                return _last;
            }
        }
    }

    /// <summary>How many pictures arrived since the app started.</summary>
    public long TotalFrames => Interlocked.Read(ref _frames);

    /// <summary>How many pictures per second arrive now.</summary>
    public double FramesPerSecond
    {
        get
        {
            UpdateRate();
            return _framesPerSecond;
        }
    }

    /// <summary>How many bytes per second arrive now.</summary>
    public double BytesPerSecond
    {
        get
        {
            UpdateRate();
            return _bytesPerSecond;
        }
    }

    /// <summary>Takes the bytes of one JPEG picture.</summary>
    /// <param name="data">The chunk buffer; it belongs to the caller.</param>
    /// <param name="length">How many bytes of the buffer are the picture.</param>
    public void Push(byte[] data, int length)
    {
        if (_disposed || length <= 0) return;
        if (length > MaxFrameBytes) return;

        // JPEG pictures start with FFD8. A chunk that does not is a fragment
        // or a stray write, and drawing it would only show a broken image.
        if (length < 4 || data[0] != 0xFF || data[1] != 0xD8) return;

        var frame = new byte[length];
        Buffer.BlockCopy(data, 0, frame, 0, length);

        long now = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            if (_disposed) return;
            _last = frame;
        }

        Interlocked.Exchange(ref _lastTicks, now);
        Interlocked.Increment(ref _frames);
        Interlocked.Add(ref _bytes, length);
        Interlocked.Increment(ref _intervalFrames);
        Interlocked.Add(ref _intervalBytes, length);

        try
        {
            FrameArrived?.Invoke(frame, length);
        }
        catch (Exception)
        {
            // A window that closes mid-frame must not stop the receiver.
        }
    }

    /// <summary>Forgets the last picture, for example when the tablet stops sharing.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _last = null;
        }

        Interlocked.Exchange(ref _lastTicks, 0);
    }

    private void UpdateRate()
    {
        long now = Stopwatch.GetTimestamp();
        long since = Interlocked.Read(ref _rateTicks);
        double seconds = (now - since) / (double)Stopwatch.Frequency;
        if (seconds < 0.75) return;
        if (Interlocked.CompareExchange(ref _rateTicks, now, since) != since) return;

        long frames = Interlocked.Exchange(ref _intervalFrames, 0);
        long bytes = Interlocked.Exchange(ref _intervalBytes, 0);
        _framesPerSecond = frames / Math.Max(0.1, seconds);
        _bytesPerSecond = bytes / Math.Max(0.1, seconds);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _last = null;
        }
    }
}
