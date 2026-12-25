using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ThreadingTimer = System.Threading.Timer;

namespace Tether.App.Media.Screen;

/// <summary>
/// Captures the primary screen on a background thread and publishes every
/// captured picture as a JPEG payload, ready for the tablet player.
/// </summary>
/// <remarks>
/// <para>The capture never touches the UI thread: a <see cref="System.Threading.Timer"/>
/// drives it and a re-entrancy guard drops ticks that would pile up while a
/// frame is still being encoded. The timer runs its callback on a thread of
/// the thread pool, so a slow encoder never stands in the way of the rest of
/// the program. When the desktop is not available (no screen, locked session)
/// the frame is skipped silently and the next tick tries again.</para>
/// <para>Nothing happens while nobody watches. A capture without a watcher and
/// without a subscriber of <see cref="FrameEncoded"/> does not grab the
/// desktop, does not scale it, does not encode it and holds no memory for it:
/// it only wakes up now and then to look for a watcher.</para>
/// <para>The picture is scaled and encoded again only when the desktop really
/// changed. The compare looks at the pixels of the picture that goes out, not
/// at the pixels of the desktop, so a picture that would encode to the same
/// JPEG is not encoded a second time. An unchanged desktop reuses the JPEG
/// that was encoded before, and a desktop that stays quiet for a while makes
/// the capture slow down to <see cref="IdleFramesPerSecond"/> frames per
/// second until something moves.</para>
/// <para>Every buffer of the capture is made once and used for every frame:
/// the bitmap of the desktop, the bitmap of the picture, the pixels of the
/// last picture and the buffer of the encoder. Nothing that is as big as a
/// picture is made per frame.</para>
/// </remarks>
public sealed class ScreenCapture : IDisposable
{
    private const int MinDimension = 1;
    private const int MaxDimension = 7680;

    /// <summary>
    /// One millisecond timer resolution while the capture runs. Without it the
    /// Windows timer rounds every wait up to 15.6 ms, and a 30 fps capture ends
    /// up at about 19 fps.
    /// </summary>
    private const int TimerResolution = 1;

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);

    /// <summary>How often the capture looks for a watcher while nobody watches.</summary>
    private static readonly TimeSpan WatcherPoll = TimeSpan.FromMilliseconds(250);

    /// <summary>How long the desktop has to stay quiet before the capture slows down.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(2);

    /// <summary>How long the frame rate stays high after a watcher came or went.</summary>
    private static readonly TimeSpan WatchGrace = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly object _frameLock = new();
    private int _width;
    private int _height;
    private int _framesPerSecond;
    private int _quality;
    private int _effectiveQuality;
    private int _adaptiveEnabled = 1;
    private int _slowWriteStreak;
    private int _fastWriteStreak;
    private double _avgNetworkWriteMs;
    private double _lastEncodeMs;
    private string _qualityPresetId = "balanced";
    private readonly ImageCodecInfo? _jpegCodec;
    private EncoderParameters? _encoderParameters;
    private Rectangle _lastCaptureRect;
    private Rectangle _lastFitRect;
    private Rectangle? _boundsCache;
    private int _boundsCacheIndex = -1;
    private long _boundsCacheAt;
    private nint _cursorMetricsHandle;
    private int _cursorHotX;
    private int _cursorHotY;
    private static readonly long BoundsCacheTicks = (long)(Stopwatch.Frequency * 2.0);

    private ThreadingTimer? _timer;
    private Bitmap? _screenBitmap;
    private Graphics? _screenGraphics;
    private Bitmap? _frameBitmap;
    private Graphics? _frameGraphics;
    private MemoryStream? _buffer;
    private byte[]? _previousPixels;
    private byte[]? _lastPayload;
    private Action<byte[]>? _frameEncoded;

    private int _subscribers;
    private int _watched;
    private int _idleFramesPerSecond = 1;
    private int _capturing;
    private int _running;
    private int _hasPicture;
    private int _wakePending;
    private int _timerRaised;
    private long _grabs;
    private long _encoded;
    private long _published;
    private long _reused;
    private long _lastChange;
    private long _watchChanged;
    private bool _disposed;
    private CaptureSourceKind _targetKind = CaptureSourceKind.Monitor;
    private int _targetMonitorIndex;
    private nint _targetWindowHandle;
    private string _targetId = CaptureSourceItem.PrimaryMonitor.Id;
    private string _targetLabel = CaptureSourceItem.PrimaryMonitor.Label;

    /// <summary>
    /// Creates a capture that renders the primary screen at the given size.
    /// </summary>
    /// <param name="width">Width of the rendered frames in pixels.</param>
    /// <param name="height">Height of the rendered frames in pixels.</param>
    /// <param name="framesPerSecond">How many frames to produce per second, at least one.</param>
    /// <param name="jpegQuality">JPEG quality, clamped into 1..100.</param>
    /// <exception cref="ArgumentOutOfRangeException">The frame rate is below one frame per second.</exception>
    public ScreenCapture(int width = 960, int height = 540, int framesPerSecond = 12, int jpegQuality = 60)
    {
        if (framesPerSecond < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(framesPerSecond),
                framesPerSecond,
                "At least one frame per second is required.");
        }

        _width = Math.Clamp(width, MinDimension, MaxDimension);
        _height = Math.Clamp(height, MinDimension, MaxDimension);
        _framesPerSecond = framesPerSecond;
        _quality = Math.Clamp(jpegQuality, 1, 100);
        _effectiveQuality = _quality;
        _qualityPresetId = InferPresetId(_height, _framesPerSecond);
        _lastCaptureRect = TryGetTargetMonitorBounds(0) ?? new Rectangle(0, 0, _width, _height);
        _lastFitRect = new Rectangle(0, 0, _width, _height);

        _jpegCodec = FindJpegCodec();
        if (_jpegCodec is not null)
        {
            _encoderParameters = new EncoderParameters(1);
            _encoderParameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)_quality);
        }
    }

    /// <summary>
    /// Raised on a background thread for every picture the capture publishes.
    /// The payload is the JPEG of the picture and must not be changed.
    /// </summary>
    public event Action<byte[]>? FrameEncoded
    {
        add
        {
            if (value is null) return;

            while (true)
            {
                var current = Volatile.Read(ref _frameEncoded);
                Action<byte[]>? next = current is null ? value : current + value;
                if (Interlocked.CompareExchange(ref _frameEncoded, next, current) == current)
                {
                    Interlocked.Increment(ref _subscribers);
                    return;
                }
            }
        }
        remove
        {
            if (value is null) return;

            while (true)
            {
                var current = Volatile.Read(ref _frameEncoded);
                if (current is null) return;

                Action<byte[]>? next = Delegate.Remove(current, value) as Action<byte[]>;
                if (Interlocked.CompareExchange(ref _frameEncoded, next, current) == current)
                {
                    Interlocked.Decrement(ref _subscribers);
                    return;
                }
            }
        }
    }

    /// <summary>Width of the rendered frames in pixels.</summary>
    public int Width => Volatile.Read(ref _width);

    /// <summary>Height of the rendered frames in pixels.</summary>
    public int Height => Volatile.Read(ref _height);

    /// <summary>Number of frames produced per second while running.</summary>
    public int FramesPerSecond => Volatile.Read(ref _framesPerSecond);

    /// <summary>JPEG quality target used by the active preset, clamped into 1..100.</summary>
    public int Quality => Volatile.Read(ref _quality);

    /// <summary>Actual live JPEG quality currently encoding (may step down temporarily under Wi-Fi congestion).</summary>
    public int EffectiveQuality => Volatile.Read(ref _effectiveQuality);

    /// <summary>Smoothed frame socket write time reported by active stream clients (ms).</summary>
    public double AverageNetworkWriteMs => Volatile.Read(ref _avgNetworkWriteMs);

    /// <summary>Duration of the last JPEG encode in milliseconds.</summary>
    public double LastEncodeMs => Volatile.Read(ref _lastEncodeMs);

    /// <summary>Enables or disables automatic Wi-Fi congestion quality adaptation.</summary>
    public bool AdaptiveQualityEnabled
    {
        get => Volatile.Read(ref _adaptiveEnabled) != 0;
        set
        {
            int next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _adaptiveEnabled, next) == next) return;
            if (!value)
            {
                lock (_frameLock)
                {
                    _slowWriteStreak = 0;
                    _fastWriteStreak = 0;
                    ApplyEffectiveQualityLocked(_quality);
                }
            }
        }
    }

    /// <summary>
    /// Feeds live TCP frame-write duration back from the stream server so Tether can
    /// trim JPEG quality temporarily on congested Wi-Fi and climb back once clear.
    /// </summary>
    public void ReportNetworkWrite(double writeMs)
    {
        if (!double.IsFinite(writeMs) || writeMs < 0) return;

        double prev = Volatile.Read(ref _avgNetworkWriteMs);
        double smoothed = prev <= 0.01 ? writeMs : (prev * 0.75 + writeMs * 0.25);
        Volatile.Write(ref _avgNetworkWriteMs, smoothed);

        if (Volatile.Read(ref _adaptiveEnabled) == 0) return;

        lock (_frameLock)
        {
            if (_disposed) return;
            int target = _quality;
            int current = _effectiveQuality;
            if (writeMs > 75.0)
            {
                _fastWriteStreak = 0;
                _slowWriteStreak++;
                if (_slowWriteStreak >= 3)
                {
                    _slowWriteStreak = 0;
                    int floor = Math.Min(42, target);
                    int nextQ = Math.Max(floor, current - 8);
                    if (nextQ != current) ApplyEffectiveQualityLocked(nextQ);
                }
            }
            else if (writeMs < 30.0)
            {
                _slowWriteStreak = 0;
                if (current < target)
                {
                    _fastWriteStreak++;
                    if (_fastWriteStreak >= 10)
                    {
                        _fastWriteStreak = 0;
                        int nextQ = Math.Min(target, current + 4);
                        if (nextQ != current) ApplyEffectiveQualityLocked(nextQ);
                    }
                }
            }
            else
            {
                _slowWriteStreak = 0;
                _fastWriteStreak = 0;
            }
        }
    }

    private void ApplyEffectiveQualityLocked(int nextQuality)
    {
        int clamped = Math.Clamp(nextQuality, 1, 100);
        Volatile.Write(ref _effectiveQuality, clamped);
        if (_jpegCodec is null) return;

        var nextParams = new EncoderParameters(1);
        nextParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)clamped);
        EncoderParameters? oldParams = _encoderParameters;
        _encoderParameters = nextParams;
        try { oldParams?.Dispose(); } catch (Exception) { }
    }

    /// <summary>
    /// Captures a crisp full-resolution PNG snapshot of the currently selected monitor or app window,
    /// independent of the live stream's downscaled resolution.
    /// </summary>
    public byte[]? CaptureScreenshotPng()
    {
        lock (_frameLock)
        {
            if (_disposed) return null;
            try
            {
                if (_targetKind == CaptureSourceKind.Window && CaptureSourceCatalog.IsWindowAlive(_targetWindowHandle))
                {
                    nint hwnd = _targetWindowHandle;
                    if (!CaptureSourceCatalog.IsWindowMinimized(hwnd)
                        && !IsHungAppWindow(hwnd)
                        && SendMessageTimeout(hwnd, 0, 0, 0, SmtoAbortIfHung, 150, out _) != 0
                        && CaptureSourceCatalog.TryGetWindowRects(hwnd, out Rectangle fullRect, out Rectangle visibleRect)
                        && fullRect.Width > 0 && fullRect.Height > 0)
                    {
                        using var raw = new Bitmap(fullRect.Width, fullRect.Height, PixelFormat.Format32bppArgb);
                        using (var g = Graphics.FromImage(raw))
                        {
                            IntPtr hdc = g.GetHdc();
                            bool ok;
                            try
                            {
                                ok = PrintWindow(hwnd, hdc, PwRenderFullContent) || PrintWindow(hwnd, hdc, 0);
                            }
                            finally
                            {
                                g.ReleaseHdc(hdc);
                            }
                            if (!ok) return null;
                        }

                        var crop = new Rectangle(
                            Math.Max(0, visibleRect.X - fullRect.X),
                            Math.Max(0, visibleRect.Y - fullRect.Y),
                            Math.Clamp(visibleRect.Width, 1, fullRect.Width),
                            Math.Clamp(visibleRect.Height, 1, fullRect.Height));
                        if (crop.X + crop.Width > fullRect.Width) crop.Width = Math.Max(1, fullRect.Width - crop.X);
                        if (crop.Y + crop.Height > fullRect.Height) crop.Height = Math.Max(1, fullRect.Height - crop.Y);

                        using var cropped = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
                        using (var cg = Graphics.FromImage(cropped))
                        {
                            cg.DrawImage(raw, new Rectangle(0, 0, crop.Width, crop.Height), crop, GraphicsUnit.Pixel);
                        }
                        using var ms = new MemoryStream();
                        cropped.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }

                Rectangle? bounds = TryGetTargetMonitorBounds(_targetMonitorIndex);
                if (bounds is null || bounds.Value.Width <= 0 || bounds.Value.Height <= 0) return null;
                Rectangle area = bounds.Value;
                using var shot = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(shot))
                {
                    g.CopyFromScreen(area.X, area.Y, 0, 0, area.Size, CopyPixelOperation.SourceCopy);
                    TryDrawCursor(g, area);
                }
                using var png = new MemoryStream();
                shot.Save(png, ImageFormat.Png);
                return png.ToArray();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Active quality preset id ("sharp", "balanced", "smooth", or "low").</summary>
    public string QualityPresetId => Volatile.Read(ref _qualityPresetId);

    /// <summary>The real desktop pixel rectangle of the source currently being captured.</summary>
    public Rectangle LastCaptureRect
    {
        get
        {
            lock (_frameLock) return _lastCaptureRect;
        }
    }

    /// <summary>The target rectangle inside the encoded JPEG frame where the source image sits.</summary>
    public Rectangle LastFitRect
    {
        get
        {
            lock (_frameLock) return _lastFitRect;
        }
    }

    /// <summary>Raised whenever the live quality preset changes.</summary>
    public event Action<string>? QualityChanged;

    /// <summary>
    /// Switches resolution, frame rate, and JPEG quality live without stopping the stream
    /// or dropping connected tablets.
    /// </summary>
    public bool SetQualityPreset(string? presetId)
    {
        string normalized = (presetId ?? string.Empty).Trim().ToLowerInvariant();
        int maxW;
        int maxH;
        int fps;
        int quality;
        switch (normalized)
        {
            case "sharp":
                maxW = 1920; maxH = 1080; fps = 30; quality = 90;
                break;
            case "balanced":
                maxW = 1280; maxH = 720; fps = 30; quality = 86;
                break;
            case "smooth":
                maxW = 1280; maxH = 720; fps = 60; quality = 72;
                break;
            case "low":
                maxW = 960; maxH = 540; fps = 20; quality = 65;
                break;
            default:
                return false;
        }

        Rectangle? monitorBounds = TryGetTargetMonitorBounds(_targetMonitorIndex);
        (int nextW, int nextH) = ComputeScaledSize(maxW, maxH, monitorBounds);

        lock (_frameLock)
        {
            if (_disposed) return false;
            Volatile.Write(ref _width, Math.Clamp(nextW, MinDimension, MaxDimension));
            Volatile.Write(ref _height, Math.Clamp(nextH, MinDimension, MaxDimension));
            Volatile.Write(ref _framesPerSecond, fps);
            Volatile.Write(ref _quality, quality);
            Volatile.Write(ref _qualityPresetId, normalized);
            _slowWriteStreak = 0;
            _fastWriteStreak = 0;
            _lastFitRect = new Rectangle(0, 0, _width, _height);
            _boundsCache = null;
            _boundsCacheIndex = -1;
            _boundsCacheAt = 0;
            ApplyEffectiveQualityLocked(quality);

            ReleaseScreenBuffer();
            ResetFrameBuffer();
            _previousPixels = null;
            Volatile.Write(ref _hasPicture, 0);
        }

        try { QualityChanged?.Invoke(normalized); } catch (Exception) { }
        if (Volatile.Read(ref _running) != 0)
        {
            Interlocked.Exchange(ref _watchChanged, Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _wakePending, 1);
            Schedule(TimeSpan.Zero);
        }
        return true;
    }

    private static string InferPresetId(int height, int fps)
    {
        if (fps >= 50) return "smooth";
        if (height >= 1000) return "sharp";
        if (height <= 600) return "low";
        return "balanced";
    }

    private static (int Width, int Height) ComputeScaledSize(int maxWidth, int maxHeight, Rectangle? referenceBounds)
    {
        int srcW = referenceBounds is { Width: > 0 } b ? b.Width : 1920;
        int srcH = referenceBounds is { Height: > 0 } b2 ? b2.Height : 1080;
        double scale = Math.Min(1.0, Math.Min((double)maxWidth / srcW, (double)maxHeight / srcH));
        int w = Math.Max(320, (int)Math.Round(srcW * scale));
        int h = Math.Max(180, (int)Math.Round(srcH * scale));
        w &= ~1;
        h &= ~1;
        return (Math.Max(320, w), Math.Max(180, h));
    }

    /// <summary>True while the capture timer is running.</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <summary>
    /// True while somebody watches the pictures. A capture that nobody watches
    /// does no work at all: no grab, no scale, no encode and no memory for it.
    /// The stream server keeps this in step with the number of connected
    /// clients; a direct subscriber of <see cref="FrameEncoded"/> also counts
    /// as a watcher.
    /// </summary>
    public bool IsWatched
    {
        get => Volatile.Read(ref _watched) != 0;
        set
        {
            var next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _watched, next) == next) return;

            // Somebody came or went: look at the desktop right away.
            Interlocked.Exchange(ref _watchChanged, Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _wakePending, 1);
            Schedule(TimeSpan.Zero);
        }
    }

    /// <summary>
    /// The frame rate the capture falls back to while the desktop stays quiet,
    /// one frame per second by default. The capture speeds up again as soon as
    /// something on the desktop moves.
    /// </summary>
    public int IdleFramesPerSecond
    {
        get => Volatile.Read(ref _idleFramesPerSecond);
        set => Volatile.Write(ref _idleFramesPerSecond, Math.Max(1, value));
    }

    /// <summary>True while the desktop stays quiet and the capture runs slowly.</summary>
    private bool IsIdle => QuietFor() >= QuietAfter;

    /// <summary>How many times the desktop was grabbed since the capture was created.</summary>
    public long Grabs => Interlocked.Read(ref _grabs);

    /// <summary>How many pictures were encoded since the capture was created.</summary>
    public long EncodedFrames => Interlocked.Read(ref _encoded);

    /// <summary>
    /// The JPEG of the last picture, or null when nothing was captured yet.
    /// A client that connects right now can show it without waiting for the
    /// next grab.
    /// </summary>
    public byte[]? LastFrame => Volatile.Read(ref _lastPayload);

    /// <summary>Starts capturing. Safe to call more than once and from any thread.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running != 0) return;

            _running = 1;
            _lastChange = Stopwatch.GetTimestamp();
            _timer = new ThreadingTimer(OnTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (Interlocked.Exchange(ref _timerRaised, 1) == 0) TimeBeginPeriod(TimerResolution);
        }

        Schedule(TimeSpan.Zero);
    }

    /// <summary>Stops capturing and releases the imaging resources. Safe to call more than once.</summary>
    public void Stop()
    {
        ThreadingTimer? timer;
        lock (_gate)
        {
            if (_timer is null && _running == 0) return;
            _running = 0;
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
        ReleaseBuffers();

        if (Interlocked.Exchange(ref _timerRaised, 0) != 0) TimeEndPeriod(TimerResolution);
    }

    /// <summary>The stable ID of the currently selected capture source (e.g. monitor:0 or window:0x...).</summary>
    public string SourceId => Volatile.Read(ref _targetId);

    /// <summary>The human-readable label of the currently selected capture source.</summary>
    public string SourceLabel => Volatile.Read(ref _targetLabel);

    /// <summary>Raised when the active capture source changes (including fallback if a shared window closes).</summary>
    public event Action<string, string>? SourceChanged;

    /// <summary>Switches capture to a specific monitor or application window immediately.</summary>
    public bool SetSource(CaptureSourceItem source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind == CaptureSourceKind.Window && !CaptureSourceCatalog.IsWindowAlive(source.WindowHandle))
        {
            return false;
        }

        lock (_frameLock)
        {
            _targetKind = source.Kind;
            _targetMonitorIndex = Math.Max(0, source.MonitorIndex);
            _targetWindowHandle = source.Kind == CaptureSourceKind.Window ? source.WindowHandle : 0;
            Volatile.Write(ref _targetId, source.Id);
            Volatile.Write(ref _targetLabel, source.Label);
            ReleaseScreenBuffer();
            ResetFrameBuffer();
            _previousPixels = null;
            Volatile.Write(ref _hasPicture, 0);
            _boundsCache = null;
            _boundsCacheIndex = -1;
            _boundsCacheAt = 0;
        }

        NotifySourceChanged(source.Id, source.Label);
        if (Volatile.Read(ref _running) != 0)
        {
            Interlocked.Exchange(ref _watchChanged, Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _wakePending, 1);
            Schedule(TimeSpan.Zero);
        }
        return true;
    }

    /// <summary>Selects a source by ID from the current catalog; returns false if not found.</summary>
    public bool SetSourceById(string? id)
    {
        CaptureSourceItem? found = CaptureSourceCatalog.FindById(id);
        return found is not null && SetSource(found);
    }

    /// <summary>Falls back to the primary monitor (for example when a shared app window closes).</summary>
    public void ResetToPrimaryScreen()
    {
        SetSource(CaptureSourceItem.PrimaryMonitor);
    }

    private void NotifySourceChanged(string id, string label)
    {
        try { SourceChanged?.Invoke(id, label); } catch (Exception) { }
    }

    /// <summary>
    /// Drops cached GDI+ buffers and nudges the capture timer so a monitor wake,
    /// desktop unlock, or Windows sleep resume immediately produces a fresh frame.
    /// </summary>
    public void ResetForWake()
    {
        ReleaseBuffers();
        _boundsCacheAt = 0;
        if (Volatile.Read(ref _running) == 0) return;
        Interlocked.Exchange(ref _watchChanged, Stopwatch.GetTimestamp());
        Interlocked.Exchange(ref _wakePending, 1);
        Schedule(TimeSpan.Zero);
    }

    /// <summary>Stops the capture and frees every resource the instance owns.</summary>
    public void Dispose()
    {
        Stop();

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Volatile.Write(ref _frameEncoded, null);
            Volatile.Write(ref _subscribers, 0);
        }

        ReleaseBuffers();
        lock (_frameLock)
        {
            try { _encoderParameters?.Dispose(); } catch (Exception) { }
            _encoderParameters = null;
        }
    }

    /// <summary>One cycle of the capture loop. It runs on a thread of the pool.</summary>
    private void OnTick(object? state)
    {
        if (Volatile.Read(ref _running) == 0) return;

        // A slow encode must not stack frames: keep one capture in flight.
        if (Interlocked.Exchange(ref _capturing, 1) != 0) return;

        Interlocked.Exchange(ref _wakePending, 0);
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (!ShouldCapture())
            {
                // Nobody watches: give the memory back and wait for a watcher.
                ReleaseBuffers();
                return;
            }

            byte[]? payload;
            lock (_frameLock)
            {
                if (Volatile.Read(ref _running) == 0) return;
                payload = CaptureFrame();
            }

            if (payload is null) return;
            Publish(payload);
        }
        catch (Exception)
        {
            // No desktop, locked session, monitor sleep or a broken GDI+ handle:
            // drop the buffers so the next tick rebuilds them cleanly on wake.
            ReleaseBuffers();
        }
        finally
        {
            Interlocked.Exchange(ref _capturing, 0);

            var delay = NextDelay(Stopwatch.GetTimestamp() - started);

            // A watcher that came while the cycle was running wants a picture
            // right away, not at the end of the slow rate.
            if (Volatile.Read(ref _wakePending) != 0) delay = TimeSpan.Zero;

            Schedule(delay);
        }
    }

    /// <summary>True while somebody wants the pictures.</summary>
    private bool ShouldCapture()
    {
        if (Volatile.Read(ref _watched) != 0) return true;
        return Volatile.Read(ref _subscribers) > 0;
    }

    /// <summary>
    /// Grabs the active source (selected monitor or specific application window)
    /// and returns the JPEG of the picture. Re-encodes only when pixels changed.
    /// </summary>
    private byte[]? CaptureFrame()
    {
        if (_jpegCodec is null || _encoderParameters is null) return null;

        if (_targetKind == CaptureSourceKind.Window)
        {
            return CaptureWindowFrame();
        }

        var bounds = GetTargetMonitorBounds(_targetMonitorIndex);
        if (bounds is null) return null;
        var area = bounds.Value;
        if (area.Width <= 0 || area.Height <= 0) return null;

        EnsureBuffers(area.Size);

        if (area.Width == _width && area.Height == _height)
        {
            // Direct 1:1 screen grab into frame buffer: eliminates intermediate bitmap copy & DrawImage CPU overhead
            _frameGraphics!.CopyFromScreen(
                area.X,
                area.Y,
                0,
                0,
                area.Size,
                CopyPixelOperation.SourceCopy);
            Interlocked.Increment(ref _grabs);
            TryDrawCursor(_frameGraphics, area);
            _lastCaptureRect = area;
            _lastFitRect = new Rectangle(0, 0, _width, _height);
        }
        else
        {
            _screenGraphics!.CopyFromScreen(
                area.X,
                area.Y,
                0,
                0,
                area.Size,
                CopyPixelOperation.SourceCopy);
            Interlocked.Increment(ref _grabs);

            TryDrawCursor(_screenGraphics, area);

            // The picture is scaled into one bitmap that is used for every frame.
            // Skip clearing when the scaled image fills the entire canvas.
            var target = FitInside(area.Size);
            if (target.X > 0 || target.Y > 0 || target.Width < _width || target.Height < _height)
            {
                _frameGraphics!.Clear(Color.Black);
            }
            _frameGraphics!.DrawImage(
                _screenBitmap!,
                target,
                0,
                0,
                _screenBitmap!.Width,
                _screenBitmap!.Height,
                GraphicsUnit.Pixel);
            _lastCaptureRect = area;
            _lastFitRect = target;
        }

        return EncodeIfChanged();
    }

    private byte[]? CaptureWindowFrame()
    {
        nint hwnd = _targetWindowHandle;
        if (!CaptureSourceCatalog.IsWindowAlive(hwnd))
        {
            // The shared app window was closed: return seamlessly to Primary screen
            // so the tablet never freezes on a dead black frame.
            _targetKind = CaptureSourceKind.Monitor;
            _targetMonitorIndex = 0;
            _targetWindowHandle = 0;
            Volatile.Write(ref _targetId, CaptureSourceItem.PrimaryMonitor.Id);
            Volatile.Write(ref _targetLabel, CaptureSourceItem.PrimaryMonitor.Label);
            ReleaseScreenBuffer();
            ResetFrameBuffer();
            _previousPixels = null;
            Volatile.Write(ref _hasPicture, 0);
            ThreadPool.QueueUserWorkItem(_ => NotifySourceChanged(
                CaptureSourceItem.PrimaryMonitor.Id,
                CaptureSourceItem.PrimaryMonitor.Label));
            return CaptureFrame();
        }

        if (CaptureSourceCatalog.IsWindowMinimized(hwnd))
        {
            return _lastPayload;
        }

        if (!CaptureSourceCatalog.TryGetWindowRects(hwnd, out Rectangle fullRect, out Rectangle visibleRect)
            || fullRect.Width <= 0 || fullRect.Height <= 0)
        {
            return _lastPayload;
        }

        // Never let a hung / Not Responding target app deadlock Tether's capture thread.
        if (IsHungAppWindow(hwnd) || SendMessageTimeout(hwnd, 0, 0, 0, SmtoAbortIfHung, 150, out _) == 0)
        {
            return _lastPayload;
        }

        EnsureWindowBuffer(fullRect.Size);
        EnsureFrameBuffer();
        EnsurePixelCompareBuffer();

        bool captured = false;
        IntPtr hdc = _screenGraphics!.GetHdc();
        try
        {
            // PW_RENDERFULLCONTENT (2) captures Chromium, Electron, WPF and DWM-composed windows even when occluded.
            captured = PrintWindow(hwnd, hdc, PwRenderFullContent);
            if (!captured) captured = PrintWindow(hwnd, hdc, 0);
        }
        finally
        {
            _screenGraphics.ReleaseHdc(hdc);
        }

        if (!captured) return _lastPayload;

        Interlocked.Increment(ref _grabs);
        TryDrawCursorInside(_screenGraphics, fullRect);

        // Crop away the invisible Windows 10/11 7px shadow frame so the shared app fills the stage cleanly.
        var crop = new Rectangle(
            Math.Max(0, visibleRect.X - fullRect.X),
            Math.Max(0, visibleRect.Y - fullRect.Y),
            Math.Clamp(visibleRect.Width, 1, fullRect.Width),
            Math.Clamp(visibleRect.Height, 1, fullRect.Height));
        if (crop.X + crop.Width > fullRect.Width) crop.Width = Math.Max(1, fullRect.Width - crop.X);
        if (crop.Y + crop.Height > fullRect.Height) crop.Height = Math.Max(1, fullRect.Height - crop.Y);

        var target = FitInside(crop.Size);
        if (target.X > 0 || target.Y > 0 || target.Width < _width || target.Height < _height)
        {
            _frameGraphics!.Clear(Color.Black);
        }
        _frameGraphics!.DrawImage(
            _screenBitmap!,
            target,
            crop.X,
            crop.Y,
            crop.Width,
            crop.Height,
            GraphicsUnit.Pixel);
        _lastCaptureRect = new Rectangle(fullRect.X + crop.X, fullRect.Y + crop.Y, crop.Width, crop.Height);
        _lastFitRect = target;

        return EncodeIfChanged();
    }

    private byte[]? EncodeIfChanged()
    {
        if (!PictureChanged())
        {
            // Same picture as before: the JPEG that was encoded before is still good.
            Interlocked.Increment(ref _reused);
            return _lastPayload;
        }

        _buffer ??= new MemoryStream(256 * 1024);
        _buffer.Position = 0;
        _buffer.SetLength(0);
        long encodeStart = Stopwatch.GetTimestamp();
        try
        {
            _frameBitmap!.Save(_buffer, _jpegCodec!, _encoderParameters!);
        }
        catch (Exception)
        {
            // The frame bitmap can go bad after a failed save: rebuild it next time.
            ResetFrameBuffer();
            throw;
        }

        double encodeMs = (double)(Stopwatch.GetTimestamp() - encodeStart) * 1000.0 / Stopwatch.Frequency;
        Volatile.Write(ref _lastEncodeMs, encodeMs);
        Interlocked.Increment(ref _encoded);
        _lastPayload = _buffer.ToArray();
        _lastChange = Stopwatch.GetTimestamp();
        return _lastPayload;
    }

    private void EnsureWindowBuffer(Size size)
    {
        if (_screenBitmap is not null &&
            _screenGraphics is not null &&
            _screenBitmap.Width == size.Width &&
            _screenBitmap.Height == size.Height)
        {
            return;
        }

        ReleaseScreenBuffer();
        _screenBitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        _screenGraphics = Graphics.FromImage(_screenBitmap);
    }

    private void EnsurePixelCompareBuffer()
    {
        var pixels = _width * _height * 4;
        if (_previousPixels is null || _previousPixels.Length != pixels)
        {
            _previousPixels = new byte[pixels];
            Volatile.Write(ref _hasPicture, 0);
        }
    }

    /// <summary>
    /// Compares the pixels of the picture that goes out with the pixels of the
    /// picture before it. The comparison looks at the picture that is encoded
    /// and not at the whole desktop, so it walks over far less data than the
    /// desktop has and it answers the question that matters: would the next
    /// JPEG be a different one?
    /// </summary>
    /// <returns>True when the picture changed since the last grab.</returns>
    private unsafe bool PictureChanged()
    {
        var bitmap = _frameBitmap!;
        var previous = _previousPixels!;

        var data = bitmap.LockBits(
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            int totalBytes = stride * bitmap.Height;
            if (stride != bitmap.Width * 4 || previous.Length < totalBytes)
            {
                // Padded rows cannot be compared byte by byte: treat it as a change.
                return true;
            }

            var span = new ReadOnlySpan<byte>((void*)data.Scan0, totalBytes);
            if (Volatile.Read(ref _hasPicture) == 0)
            {
                span.CopyTo(previous);
                Volatile.Write(ref _hasPicture, 1);
                return true;
            }

            if (span.SequenceEqual(previous)) return false;

            // Picture changed: copy in-place directly from scan pointer to previous
            span.CopyTo(previous);
            return true;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>Hands the picture over to everybody who listens.</summary>
    private void Publish(byte[] payload)
    {
        var handler = Volatile.Read(ref _frameEncoded);
        if (handler is null) return;

        Interlocked.Increment(ref _published);
        try
        {
            handler(payload);
        }
        catch (Exception)
        {
            // A broken subscriber must never take the capture loop down.
        }
    }

    /// <summary>
    /// How long to wait before the next cycle. The time the last cycle needed
    /// is taken off, so a slow grab does not slow the frame rate down.
    /// </summary>
    /// <param name="spentTicks">The ticks the last cycle needed.</param>
    private TimeSpan NextDelay(long spentTicks)
    {
        if (!ShouldCapture()) return WatcherPoll;

        var period = IsSlow() ? IdleDelay() : FastDelay();
        var spent = TimeSpan.FromSeconds((double)spentTicks / Stopwatch.Frequency);
        var left = period - spent;
        return left > TimeSpan.FromMilliseconds(1) ? left : TimeSpan.FromMilliseconds(1);
    }

    /// <summary>
    /// True while the capture may run slowly: the desktop has been quiet for
    /// a while, or a watcher came and the picture still has to be refreshed.
    /// </summary>
    private bool IsSlow()
    {
        if (QuietFor() < QuietAfter) return false;

        var watched = Interlocked.Read(ref _watchChanged);
        if (watched == 0) return true;

        var since = Stopwatch.GetTimestamp() - watched;
        return since >= (long)(WatchGrace.TotalSeconds * Stopwatch.Frequency);
    }

    /// <summary>How long the desktop has been quiet.</summary>
    private TimeSpan QuietFor()
    {
        var ticks = Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastChange);
        if (ticks <= 0) return TimeSpan.Zero;
        return TimeSpan.FromSeconds((double)ticks / Stopwatch.Frequency);
    }

    /// <summary>The delay of a running capture.</summary>
    private TimeSpan FastDelay() =>
        TimeSpan.FromMilliseconds(Math.Max(1.0, 1000.0 / Math.Max(1, Volatile.Read(ref _framesPerSecond))));

    /// <summary>The delay of a capture whose desktop stays quiet.</summary>
    private TimeSpan IdleDelay() =>
        TimeSpan.FromMilliseconds(Math.Max(1.0, 1000.0 / Math.Max(1, IdleFramesPerSecond)));

    /// <summary>Arms the timer for the next cycle.</summary>
    private void Schedule(TimeSpan delay)
    {
        lock (_gate)
        {
            var timer = _timer;
            if (timer is null) return;

            try
            {
                timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // The capture was stopped while the delay was computed.
            }
        }
    }

    /// <summary>
    /// Makes sure the buffers for the current desktop and for the picture are
    /// there. Every buffer is reused for the whole life of the capture.
    /// </summary>
    private void EnsureBuffers(Size size)
    {
        if (size.Width != _width || size.Height != _height)
        {
            if (_screenBitmap is null ||
                _screenGraphics is null ||
                _screenBitmap.Width != size.Width ||
                _screenBitmap.Height != size.Height)
            {
                ReleaseScreenBuffer();
                _screenBitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                _screenGraphics = Graphics.FromImage(_screenBitmap);
            }
        }
        else
        {
            ReleaseScreenBuffer();
        }

        EnsureFrameBuffer();

        var pixels = _width * _height * 4;
        if (_previousPixels is null || _previousPixels.Length != pixels)
        {
            _previousPixels = new byte[pixels];

            // The old pixels belong to a picture of another size.
            Volatile.Write(ref _hasPicture, 0);
        }
    }

    /// <summary>Makes sure the bitmap that holds the picture is there.</summary>
    private void EnsureFrameBuffer()
    {
        if (_frameBitmap is not null &&
            _frameGraphics is not null &&
            _frameBitmap.Width == _width &&
            _frameBitmap.Height == _height)
        {
            return;
        }

        ResetFrameBuffer();
        _frameBitmap = new Bitmap(_width, _height, PixelFormat.Format32bppArgb);
        _frameGraphics = Graphics.FromImage(_frameBitmap);

        // Fast bilinear downscale keeps text crisp at 720p while doubling
        // capture throughput compared to HighQualityBicubic on GDI+.
        _frameGraphics.InterpolationMode = InterpolationMode.Bilinear;
        _frameGraphics.PixelOffsetMode = PixelOffsetMode.Half;
        _frameGraphics.SmoothingMode = SmoothingMode.HighSpeed;
        _frameGraphics.CompositingMode = CompositingMode.SourceCopy;
        _frameGraphics.CompositingQuality = CompositingQuality.HighSpeed;
    }

    /// <summary>The rectangle the desktop is drawn into.</summary>
    private Rectangle FitInside(Size source)
    {
        var scale = Math.Min((double)_width / source.Width, (double)_height / source.Height);
        var drawWidth = Math.Clamp((int)Math.Round(source.Width * scale), 1, _width);
        var drawHeight = Math.Clamp((int)Math.Round(source.Height * scale), 1, _height);
        return new Rectangle((_width - drawWidth) / 2, (_height - drawHeight) / 2, drawWidth, drawHeight);
    }

    /// <summary>Gives every buffer back to the machine.</summary>
    private void ReleaseBuffers()
    {
        lock (_frameLock)
        {
            ReleaseScreenBuffer();
            ResetFrameBuffer();
            _buffer?.Dispose();
            _buffer = null;
            _previousPixels = null;
            Volatile.Write(ref _hasPicture, 0);
        }
    }

    /// <summary>Gives the bitmap of the desktop back to the machine.</summary>
    private void ReleaseScreenBuffer()
    {
        _screenGraphics?.Dispose();
        _screenGraphics = null;
        _screenBitmap?.Dispose();
        _screenBitmap = null;
    }

    /// <summary>Gives the bitmap of the picture back to the machine.</summary>
    private void ResetFrameBuffer()
    {
        _frameGraphics?.Dispose();
        _frameGraphics = null;
        _frameBitmap?.Dispose();
        _frameBitmap = null;
    }

    /// <summary>
    /// The bounds of the selected monitor, cached briefly: the desktop layout
    /// rarely changes, so a frame does not need to enumerate every display.
    /// </summary>
    private Rectangle? GetTargetMonitorBounds(int monitorIndex)
    {
        long now = Stopwatch.GetTimestamp();
        if (_boundsCacheIndex == monitorIndex && _boundsCache is not null && now - _boundsCacheAt < BoundsCacheTicks)
        {
            return _boundsCache;
        }

        var bounds = TryGetTargetMonitorBounds(monitorIndex);
        _boundsCache = bounds;
        _boundsCacheIndex = monitorIndex;
        _boundsCacheAt = now;
        return bounds;
    }

        /// <summary>The bounds of the selected display monitor, falling back to primary.</summary>
        private static Rectangle? TryGetTargetMonitorBounds(int monitorIndex)
    {
        try
        {
            var screens = CaptureSourceCatalog.OrderedScreens();
            if (screens.Length > 0)
            {
                int idx = monitorIndex >= 0 && monitorIndex < screens.Length ? monitorIndex : 0;
                return screens[idx].Bounds;
            }
            return System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The JPEG encoder of the system, or null when there is none.</summary>
    private static ImageCodecInfo? FindJpegCodec()
    {
        try
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.FormatID == ImageFormat.Jpeg.Guid && string.Equals(codec.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    return codec;
                }
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    private const int CURSOR_SHOWING = 0x00000001;
    private const uint PwRenderFullContent = 0x00000002;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeout(
        nint hWnd, uint msg, nint wParam, nint lParam, uint fuFlags, uint uTimeout, out nint lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(out CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIcon(IntPtr hDC, int X, int Y, IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>Draws the cursor only when it actually hovers inside the shared window.</summary>
    private void TryDrawCursorInside(Graphics g, Rectangle windowArea)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(out ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
            if (!windowArea.Contains(ci.ptScreenPos.x, ci.ptScreenPos.y)) return;
            TryDrawCursor(g, windowArea);
        }
        catch
        {
        }
    }

    /// <summary>
    /// Draws the current Windows mouse cursor on the captured screen bitmap,
    /// aligned to its hotspot, so the user sees cursor movement in real time.
    /// </summary>
    private void TryDrawCursor(Graphics g, Rectangle screenArea)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(out ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            {
                return;
            }

            var cursorX = ci.ptScreenPos.x - screenArea.X;
            var cursorY = ci.ptScreenPos.y - screenArea.Y;

            if (cursorX < -64 || cursorX > screenArea.Width + 64 ||
                cursorY < -64 || cursorY > screenArea.Height + 64)
            {
                return;
            }

            // The hotspot only depends on the cursor handle: query it once per
            // handle instead of creating and deleting two GDI bitmaps every frame.
            if (_cursorMetricsHandle != ci.hCursor)
            {
                int hotX = 0;
                int hotY = 0;
                if (GetIconInfo(ci.hCursor, out var info))
                {
                    hotX = info.xHotspot;
                    hotY = info.yHotspot;
                    if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
                    if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
                }
                _cursorMetricsHandle = ci.hCursor;
                _cursorHotX = hotX;
                _cursorHotY = hotY;
            }

            var drawX = cursorX - _cursorHotX;
            var drawY = cursorY - _cursorHotY;

            var hdc = g.GetHdc();
            try
            {
                DrawIcon(hdc, drawX, drawY, ci.hCursor);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        catch
        {
            // Cursor drawing is best-effort and must never disrupt capture.
        }
    }
}
