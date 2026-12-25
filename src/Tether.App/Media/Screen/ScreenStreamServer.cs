using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Tether.App.Media.Control;
using Tether.App.Media.Reverse;
using Tether.Core.Media.Audio;
using Tether.Core.Media.Http;
using Tether.Core.Network;

namespace Tether.App.Media.Screen;

/// <summary>
/// Serves the PC screen to a tablet over plain HTTP. The tablet opens
/// <see cref="Url"/> in its own browser, so nothing has to be installed on it.
/// </summary>
/// <remarks>
/// <para>One HTTP server answers everything: <c>/</c> with the player page
/// (<see cref="ScreenPlayer.Html"/>), <c>/stream</c> with a
/// <c>multipart/x-mixed-replace</c> stream of the JPEG pictures the
/// <see cref="ScreenCapture"/> produces, <c>/audio</c> with the sound page,
/// <c>/audio/stream</c> and <c>/audio/pcm</c> with the live sound, <c>/apk</c>
/// with the tablet app and <c>/health</c> with <c>ok</c>. Every client that
/// opens <c>/stream</c> gets every frame, so the tablet and a second device can
/// watch at the same time; a client that goes away is dropped without
/// disturbing the others.</para>
/// <para>The socket is a plain <see cref="TcpListener"/> on every interface,
/// so no administrator is needed to reach the tablet. The address the tablet
/// opens is the one <see cref="Url"/> shows; <see cref="LastError"/> carries
/// the reason when the port cannot be opened at all.</para>
/// <para>The capture only works while somebody watches. As long as no client
/// is connected the server tells the <see cref="ScreenCapture"/> that nobody
/// is there, and the capture leaves the machine alone: no grab, no scale, no
/// encode, no memory.</para>
/// </remarks>
public sealed partial class ScreenStreamServer : IDisposable
{
    /// <summary>The multipart boundary of the picture stream.</summary>
    private const string Boundary = "frame";

    /// <summary>The content type the picture stream answers with.</summary>
    private const string StreamContentType = "multipart/x-mixed-replace; boundary=" + Boundary;

    /// <summary>How long a fresh client waits for the first real picture before a placeholder is sent.</summary>
    private static readonly TimeSpan FirstFrameWait = TimeSpan.FromMilliseconds(250);

    /// <summary>How many pictures are buffered for one client before the oldest one is dropped.</summary>
    private const int FrameQueueDepth = 1;

    /// <summary>The head of every part of the multipart stream. It never changes.</summary>
    private static readonly byte[] PartPrefix = Encoding.ASCII.GetBytes(
        "--" + Boundary + "\r\n" +
        "Content-Type: image/jpeg\r\n" +
        "Content-Length: ");

    /// <summary>The tail of every part of the multipart stream. It never changes.</summary>
    private static readonly byte[] PartTail = Encoding.ASCII.GetBytes("\r\n\r\n");

    /// <summary>The one pixel picture that keeps the browser from waiting on an empty frame.</summary>
    private static readonly Lazy<byte[]?> PlaceholderFrame = new(CreatePlaceholderFrame, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The standby frame that keeps clients connected while the screen is paused, without disconnecting or killing audio.</summary>
    private static readonly Lazy<byte[]?> StandbyFrame = new(CreateStandbyFrame, LazyThreadSafetyMode.ExecutionAndPublication);

    private static byte[]? CreateStandbyFrame()
    {
        try
        {
            using var bitmap = new Bitmap(16, 16);
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.FromArgb(10, 12, 18));
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, ImageFormat.Jpeg);
            return buffer.ToArray();
        }
        catch
        {
            return PlaceholderFrame.Value;
        }
    }

    private readonly object _gate = new();
    private readonly ScreenCapture _capture;
    private readonly BrowserAudioServer? _audio;
    private readonly int _port;
    private readonly ConcurrentDictionary<long, StreamClient> _clients = new();
    private readonly TabletReverseServer _reverse = new();
    private readonly RemoteControlEngine _remoteControl;
    private readonly FileDropStore _files;
    private readonly PinGuard _pinGuard = new();
    private readonly SystemMonitor _systemMonitor = new();
    private readonly PcVolumeController _volume = new();
    private readonly string _bootId = Guid.NewGuid().ToString("N")[..12];

    private MediaHttpServer? _server;
    private string? _serverError;
    private string? _captureError;
    private long _clientId;
    private int _subscribed;
    private bool _disposed;
    private volatile bool _isStreaming;
    private volatile bool _previewActive;

    private long _totalBytesSent;
    private long _intervalBytesSent;
    private long _totalFramesSent;
    private long _intervalFramesSent;
    private long _lastRateCalcTick = System.Diagnostics.Stopwatch.GetTimestamp();
    private double _liveBytesPerSec;
    private double _liveFramesPerSec;

    /// <summary>Total bytes sent through the screen stream during the current session.</summary>
    public long TotalBytesSent => Volatile.Read(ref _totalBytesSent);

    /// <summary>Current transfer rate in bytes per second.</summary>
    public double LiveBytesPerSec
    {
        get
        {
            UpdateRate();
            return _liveBytesPerSec;
        }
    }

    /// <summary>Current picture rate in frames per second, per watching client.</summary>
    public double LiveFramesPerSec
    {
        get
        {
            UpdateRate();
            int clients = Math.Max(1, _clients.Count);
            return _liveFramesPerSec / clients;
        }
    }

    /// <summary>Total pictures sent through the screen stream during the current session.</summary>
    public long TotalFramesSent => Volatile.Read(ref _totalFramesSent);

    /// <summary>Optional hook invoked when a LAN tablet toggles PC screen capture via POST /control.</summary>
    public Action<bool>? OnRemoteScreenToggle { get; set; }

    /// <summary>Optional hook invoked when a LAN tablet toggles PC sound capture via POST /control.</summary>
    public Action<bool>? OnRemoteSoundToggle { get; set; }

    /// <summary>Optional hook invoked when a LAN tablet switches the PC mic route ("off", "cable", "speakers").</summary>
    public Action<string>? OnRemoteMicRoute { get; set; }

    /// <summary>Optional hook invoked when a LAN tablet picks a monitor or app window source by ID.</summary>
    public Func<string, bool>? OnRemoteSourceSelect { get; set; }

    /// <summary>Optional hook invoked when a LAN tablet switches stream quality preset ("sharp", "balanced", "smooth", "low").</summary>
    public Func<string, bool>? OnRemoteQualityChange { get; set; }

    /// <summary>Optional hook invoked when a LAN tablet toggles adaptive Wi-Fi quality.</summary>
    public Action<bool>? OnRemoteAdaptiveToggle { get; set; }

    /// <summary>Optional provider returning the Desktop app's active resolved theme ("dark" or "light").</summary>
    public Func<string>? GetTheme { get; set; }

    /// <summary>
    /// True while the desktop preview in the local window is visible. Combined
    /// with <see cref="ClientCount"/> so capture drops to zero work whenever
    /// the window is hidden in the tray and no tablet is watching.
    /// </summary>
    public bool PreviewActive
    {
        get => _previewActive;
        set
        {
            if (_previewActive == value) return;
            _previewActive = value;
            UpdateWatchState();
        }
    }

    internal void RecordBytesSent(long count)
    {
        Interlocked.Add(ref _totalBytesSent, count);
        Interlocked.Add(ref _intervalBytesSent, count);
    }

    internal void RecordFrameSent()
    {
        Interlocked.Increment(ref _totalFramesSent);
        Interlocked.Increment(ref _intervalFramesSent);
    }

    private void UpdateRate()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsed = (double)(now - Volatile.Read(ref _lastRateCalcTick)) / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed >= 0.75)
        {
            long bytes = Interlocked.Exchange(ref _intervalBytesSent, 0);
            long frames = Interlocked.Exchange(ref _intervalFramesSent, 0);
            _liveBytesPerSec = bytes / Math.Max(0.1, elapsed);
            _liveFramesPerSec = frames / Math.Max(0.1, elapsed);
            Volatile.Write(ref _lastRateCalcTick, now);
        }
    }

    /// <summary>Creates the server; nothing listens until <see cref="Listen"/> or <see cref="Start"/> is called.</summary>
    /// <param name="capture">The capture that produces the JPEG pictures; the server starts and stops it with itself.</param>
    /// <param name="port">The port to listen on.</param>
    /// <param name="audio">The sound publisher that shares this listener.</param>
    /// <exception cref="ArgumentNullException">The capture is missing.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The port is outside 1..65535.</exception>
    public ScreenStreamServer(ScreenCapture capture, int port = 8099, BrowserAudioServer? audio = null, FileDropStore? files = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "The port must be between 1 and 65535.");
        }

        _audio = audio;
        _port = port;
        _remoteControl = new RemoteControlEngine(
            () => _capture.LastCaptureRect,
            () => _capture.LastFitRect,
            () => (_capture.Width, _capture.Height));
        _files = files ?? new FileDropStore();
    }

    /// <summary>True while the listener answers, even when the picture is paused.</summary>
    public bool IsListening => _server is { IsRunning: true };

    /// <summary>The reverse link: the tablet screen and microphone coming to this PC.</summary>
    public TabletReverseServer Reverse => _reverse;

    /// <summary>The pure Win32 remote input engine (touch-to-mouse, Unicode keyboard, shortcuts).</summary>
    public RemoteControlEngine RemoteControl => _remoteControl;

    /// <summary>The LAN file drop store under Downloads\Tether.</summary>
    public FileDropStore Files => _files;

    /// <summary>Optional 4-digit pairing PIN guard for shared or public Wi-Fi networks.</summary>
    public PinGuard Security => _pinGuard;

    /// <summary>Pure Win32 live PC CPU, RAM, battery and uptime monitor.</summary>
    public SystemMonitor Telemetry => _systemMonitor;

    /// <summary>Live Windows PC master volume controller exposed to LAN tablets.</summary>
    public PcVolumeController Volume => _volume;

    /// <summary>How many tablets watch the picture stream right now.</summary>
    public int ClientCount => _clients.Count;

    /// <summary>True while the listener is up and the pictures are being served.</summary>
    /// <summary>True while desktop capture and screen streaming are active.</summary>
    public bool IsRunning
    {
        get
        {
            return _isStreaming && _server is { IsRunning: true };
        }
    }

    /// <summary>
    /// The address the tablet opens: <c>http://&lt;lan-ip&gt;:&lt;port&gt;/</c>,
    /// or the loopback address when this PC has no network.
    /// </summary>
    public string Url => _server?.Url
        ?? "http://" + (LanAddress() ?? "localhost") + ":" + _port.ToString(CultureInfo.InvariantCulture) + "/";

    /// <summary>
    /// The prefix the listener stands for while it runs, for example
    /// <c>http://+:8099/</c>, or <c>null</c> while the server is not running.
    /// </summary>
    public string? Prefix => _server?.Prefix;

    /// <summary>
    /// True while the listener is open on every interface, so a tablet on
    /// the local network can reach it. A plain socket needs no administrator,
    /// so this is true whenever the server runs.
    /// </summary>
    public bool IsNetworkReachable => _server is { IsNetworkReachable: true };

    /// <summary>
    /// Why the port could not be opened, or why the capture did not start.
    /// Null when everything is the way it should be.
    /// </summary>
    public string? LastError => _captureError ?? _server?.LastError ?? _serverError;

    /// <summary>
    /// Opens the listener without starting the picture. The links and the
    /// health probe answer from this moment on, so the tablet can reach the
    /// sound and the app download before anyone presses Start.
    /// </summary>
    public void Listen()
    {
        lock (_gate)
        {
            if (_disposed) return;
            EnsureListeningLocked();
        }
    }

    /// <summary>
    /// Starts listening and the capture with it. A second call does nothing.
    /// A port that cannot be bound leaves the server stopped and the reason
    /// in <see cref="LastError"/> instead of throwing, so the product always
    /// starts.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!EnsureListeningLocked()) return;

            _isStreaming = true;
            _captureError = null;

            try
            {
                _capture.Start();
            }
            catch (Exception ex)
            {
                _captureError = "The screen capture did not start: " + ex.Message;
            }

            UpdateWatchState();
        }
    }

    /// <summary>Opens the one HTTP listener when it is not open yet.</summary>
    private bool EnsureListeningLocked()
    {
        if (_server is { IsRunning: true }) return true;

        var server = new MediaHttpServer(_port);
        _server = server;
        _serverError = null;
        _captureError = null;
        server.Start(HandleAsync);

        if (!server.IsRunning)
        {
            _serverError = server.LastError ?? ("The server could not listen on port " + _port.ToString(CultureInfo.InvariantCulture) + ".");
            server.Dispose();
            _server = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Pauses desktop capture and streaming to clients, but keeps the HTTP server
    /// listening so /health and companion connection remain active without interrupting audio.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            _isStreaming = false;
            _captureError = null;
        }

        // Nobody watches any more: the capture stops working for the desktop.
        _capture.IsWatched = false;
        if (Interlocked.Exchange(ref _subscribed, 0) == 1)
        {
            _capture.FrameEncoded -= OnFrameEncoded;
        }

        try
        {
            _capture.Stop();
        }
        catch (Exception)
        {
        }

        // Send a standby frame so tablet screen gracefully pauses instead of freezing or disconnecting
        var standby = StandbyFrame.Value;
        if (standby is not null)
        {
            foreach (StreamClient client in _clients.Values)
            {
                client.Enqueue(standby);
            }
        }
    }

    /// <summary>Stops the server completely, disconnects clients, and frees the port.</summary>
    public void Dispose()
    {
        MediaHttpServer? server;

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _isStreaming = false;
            server = _server;
            _server = null;
            _captureError = null;
        }

        _capture.IsWatched = false;
        if (Interlocked.Exchange(ref _subscribed, 0) == 1)
        {
            _capture.FrameEncoded -= OnFrameEncoded;
        }

        try { _capture.Stop(); } catch (Exception) { }

        foreach (StreamClient client in _clients.Values)
        {
            client.Close();
        }
        _clients.Clear();

        try { server?.Stop(); } catch (Exception) { }
        try { server?.Dispose(); } catch (Exception) { }
        try { _reverse.Dispose(); } catch (Exception) { }
    }

    /// <summary>Answers one request.</summary>
    private async Task HandleAsync(MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        string path = request.Path;

        // Public unauthenticated endpoints (health, ultra-fast ping, PIN pairing, APK installer, HTML player shell)
        if (path.Equals("/health", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/ping", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 200, "text/plain; charset=utf-8", "ok", token).ConfigureAwait(false);
            return;
        }
        if (path.Equals("/auth", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/auth/status", StringComparison.OrdinalIgnoreCase))
        {
            await HandleAuthAsync(request, response, token).ConfigureAwait(false);
            return;
        }
        if (path.Equals("/install", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/setup", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 200, "text/html; charset=utf-8", InstallPageHtml, token).ConfigureAwait(false);
            return;
        }
        if (path.Equals("/apk", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/tether-tablet.apk", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/download", StringComparison.OrdinalIgnoreCase))
        {
            await WriteApkAsync(response, token).ConfigureAwait(false);
            return;
        }
        if (path.Length == 0 || path == "/" ||
            path.Equals("/audio", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/audio/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/audio/index.html", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/sound", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 200, "text/html; charset=utf-8", BuildThemedPlayerHtml(), token).ConfigureAwait(false);
            return;
        }

        // Enforce optional 4-digit LAN pairing PIN on all live streams, status, control, input, clipboard, and files.
        // Wrong header PINs share the /auth brute-force window and answer 429 while locked out.
        if (!_pinGuard.IsAuthorized(request, out bool pinRateLimited))
        {
            if (pinRateLimited)
            {
                response.AddHeader("Retry-After", _pinGuard.RetryAfterSeconds(request.RemoteAddress).ToString(System.Globalization.CultureInfo.InvariantCulture));
                await WriteTextAsync(response, 429, "application/json; charset=utf-8",
                    "{\"ok\":false,\"error\":\"too_many_attempts\",\"pinRequired\":true}", token).ConfigureAwait(false);
            }
            else
            {
                await WriteTextAsync(response, 401, "application/json; charset=utf-8",
                    "{\"ok\":false,\"error\":\"pin_required\",\"pinRequired\":true}", token).ConfigureAwait(false);
            }
            return;
        }

        // The sound lives on the same listener, so the tablet needs one link
        // and Windows needs one firewall hole for screen and sound together.
        if (_audio is not null && await _audio.HandleAsync(request, response, token).ConfigureAwait(false))
        {
            return;
        }

        if (await _reverse.HandleAsync(request, response, token).ConfigureAwait(false))
        {
            return;
        }

        if (path.Equals("/stream", StringComparison.OrdinalIgnoreCase))
        {
            await WriteStreamAsync(response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/frame", StringComparison.OrdinalIgnoreCase))
        {
            await WriteFrameAsync(response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/status", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", BuildStatusJson(), token).ConfigureAwait(false);
        }
        else if (path.Equals("/sources", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", BuildSourcesJson(), token).ConfigureAwait(false);
        }
        else if (path.Equals("/control", StringComparison.OrdinalIgnoreCase))
        {
            await HandleControlAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/input", StringComparison.OrdinalIgnoreCase))
        {
            await HandleInputAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/clipboard", StringComparison.OrdinalIgnoreCase))
        {
            await HandleClipboardAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/screenshot", StringComparison.OrdinalIgnoreCase))
        {
            await HandleScreenshotAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/windows", StringComparison.OrdinalIgnoreCase))
        {
            await HandleWindowsListAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/window", StringComparison.OrdinalIgnoreCase))
        {
            await HandleWindowActionAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/open-url", StringComparison.OrdinalIgnoreCase))
        {
            await HandleOpenUrlAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/volume", StringComparison.OrdinalIgnoreCase))
        {
            await HandleVolumeAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/files", StringComparison.OrdinalIgnoreCase))
        {
            await HandleFilesListAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/files/upload", StringComparison.OrdinalIgnoreCase))
        {
            await HandleFileUploadAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/files/download", StringComparison.OrdinalIgnoreCase))
        {
            await HandleFileDownloadAsync(request, response, token).ConfigureAwait(false);
        }
        else if (path.Equals("/files/delete", StringComparison.OrdinalIgnoreCase))
        {
            await HandleFileDeleteAsync(request, response, token).ConfigureAwait(false);
        }
        else
        {
            await WriteTextAsync(response, 404, "text/plain; charset=utf-8", "not found", token).ConfigureAwait(false);
        }
    }

    private string BuildStatusJson()
    {
        double fps = LiveFramesPerSec;
        double kbps = LiveBytesPerSec / 1024;
        string micRoute = _reverse.Mic.Route switch
        {
            TabletMicOutput.VirtualCable => "cable",
            TabletMicOutput.Speakers => "speakers",
            _ => "off",
        };
        SystemTelemetrySnapshot sys = _systemMonitor.Read();
        PcVolumeSnapshot vol = _volume.Read();
        return JsonSerializer.Serialize(new
        {
            screen = _isStreaming,
            clients = _clients.Count,
            fps = Math.Round(fps, 1),
            kbPerSecond = Math.Round(kbps, 0),
            sound = _audio?.IsRunning == true,
            tabletScreen = _reverse.Screen.IsReceiving,
            tabletMic = _reverse.Mic.IsReceiving,
            tabletFps = Math.Round(_reverse.Screen.FramesPerSecond, 1),
            micLevel = Math.Round(_reverse.Mic.Level, 3),
            hostName = Environment.MachineName,
            screenHeight = _capture.Height,
            micRoute,
            micDevice = _reverse.Mic.DeviceName,
            micHasCable = TabletMicReceiver.HasVirtualCable,
            sourceId = _capture.SourceId,
            sourceLabel = _capture.SourceLabel,
            quality = _capture.QualityPresetId,
            effectiveQuality = _capture.EffectiveQuality,
            adaptiveQuality = _capture.AdaptiveQualityEnabled,
            latencyMs = Math.Round(_capture.AverageNetworkWriteMs, 1),
            encodeMs = Math.Round(_capture.LastEncodeMs, 1),
            cpuPct = sys.CpuPercent,
            ramPct = sys.RamPercent,
            ramUsedGb = sys.RamUsedGb,
            ramTotalGb = sys.RamTotalGb,
            batteryPct = sys.BatteryPercent,
            onAc = sys.OnAcPower,
            uptimeMin = sys.UptimeMinutes,
            pcVol = vol.Volume,
            pcMuted = vol.Muted,
            inputEnabled = _remoteControl.InputEnabled,
            pinRequired = _pinGuard.Enabled,
            fileCount = _files.ListFiles().Count,
            theme = ResolveTheme(),
            bootId = _bootId,
            version = "1.0",
        });
    }

    private string BuildSourcesJson()
    {
        var items = CaptureSourceCatalog.ListSources();
        var list = new List<object>(items.Count);
        foreach (CaptureSourceItem item in items)
        {
            list.Add(new
            {
                id = item.Id,
                kind = item.Kind == CaptureSourceKind.Window ? "window" : "monitor",
                label = item.Label,
                detail = item.Detail,
            });
        }

        return JsonSerializer.Serialize(new
        {
            activeId = _capture.SourceId,
            activeLabel = _capture.SourceLabel,
            sources = list,
        });
    }

    private string? ResolveTheme()
    {
        string? raw = GetTheme?.Invoke();
        if (string.Equals(raw, "dark", StringComparison.OrdinalIgnoreCase)) return "dark";
        if (string.Equals(raw, "light", StringComparison.OrdinalIgnoreCase)) return "light";
        return null;
    }

    private string BuildThemedPlayerHtml()
    {
        string? theme = ResolveTheme();
        if (theme is null) return ScreenPlayer.Html;
        return ScreenPlayer.Html.Replace("<html lang=\"en\">", "<html lang=\"en\" data-theme=\"" + theme + "\">", StringComparison.Ordinal);
    }


    /// <summary>Writes a short text answer.</summary>
    private static async Task WriteTextAsync(
        MediaHttpResponse response, int status, string contentType, string text, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        response.StatusCode = status;
        response.ContentType = contentType;
        await response.WriteBodyAsync(bytes, token).ConfigureAwait(false);
    }

    /// <summary>Serves the latest single JPEG frame for lightweight previews, or 204 while screen is off.</summary>
    private async Task WriteFrameAsync(MediaHttpResponse response, CancellationToken token)
    {
        if (!_isStreaming)
        {
            response.StatusCode = 204;
            response.ContentType = "text/plain; charset=utf-8";
            response.AddHeader("Cache-Control", "no-store");
            await response.WriteBodyAsync(Array.Empty<byte>(), token).ConfigureAwait(false);
            return;
        }

        if (!_capture.IsRunning)
        {
            try { _capture.Start(); } catch { }
        }

        byte[]? frame = _capture.LastFrame;
        if (frame is null)
        {
            var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFirst(byte[] f) => tcs.TrySetResult(f);
            _capture.FrameEncoded += OnFirst;
            _capture.IsWatched = true;
            try
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                waitCts.CancelAfter(450);
                using var reg = waitCts.Token.Register(() => tcs.TrySetResult(null));
                frame = await tcs.Task.ConfigureAwait(false) ?? _capture.LastFrame;
            }
            finally
            {
                _capture.FrameEncoded -= OnFirst;
                UpdateWatchState();
            }
        }

        if (frame is null || frame.Length == 0)
        {
            frame = PlaceholderFrame.Value;
        }

        if (frame is null)
        {
            response.StatusCode = 204;
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteBodyAsync(Array.Empty<byte>(), token).ConfigureAwait(false);
            return;
        }

        response.StatusCode = 200;
        response.ContentType = "image/jpeg";
        response.AddHeader("Cache-Control", "no-cache, no-store, must-revalidate");
        await response.WriteBodyAsync(frame, token).ConfigureAwait(false);
    }

    /// <summary>Streams the pictures to one client until it goes away.</summary>
    private async Task WriteStreamAsync(MediaHttpResponse response, CancellationToken token)
    {
        var client = new StreamClient(this, response, () => _isStreaming);
        var id = Interlocked.Increment(ref _clientId);

        var standby = StandbyFrame.Value;
        if (!_isStreaming)
        {
            if (standby is not null) client.Enqueue(standby);
        }
        else
        {
            if (!_capture.IsRunning)
            {
                try { _capture.Start(); } catch { }
            }

            // A client that joins right now gets the picture that is on the screen
            // at once instead of waiting for the next grab.
            var last = _capture.LastFrame;
            if (last is not null)
            {
                client.Enqueue(last);
            }
        }

        _clients[id] = client;
        UpdateWatchState();

        try
        {
            response.StatusCode = 200;
            response.ContentType = StreamContentType;
            response.Chunked = true;
            response.WriteTimeout = TimeSpan.FromSeconds(12);
            response.AddHeader("Cache-Control", "no-cache, no-store, must-revalidate");
            response.AddHeader("Pragma", "no-cache");
            await client.PumpAsync(token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The client is gone: it is dropped below, the server keeps running.
        }
        finally
        {
            _clients.TryRemove(id, out _);
            client.Close();
            UpdateWatchState();
        }
    }

    /// <summary>
    /// Keeps the capture in step with real demand. When no tablet is connected
    /// and the local preview is hidden (tray or Tablet tab), the capture rests
    /// completely so Tether uses no CPU while idle.
    /// </summary>
    private void UpdateWatchState()
    {
        bool hasClients = !_clients.IsEmpty;
        bool needCapture = _isStreaming && (hasClients || _previewActive);

        if (!needCapture)
        {
            _capture.IsWatched = false;
            if (Interlocked.Exchange(ref _subscribed, 0) == 1)
            {
                _capture.FrameEncoded -= OnFrameEncoded;
            }
            return;
        }

        if (hasClients && Interlocked.Exchange(ref _subscribed, 1) == 0)
        {
            _capture.FrameEncoded += OnFrameEncoded;
        }
        else if (!hasClients && Interlocked.Exchange(ref _subscribed, 0) == 1)
        {
            _capture.FrameEncoded -= OnFrameEncoded;
        }

        _capture.IsWatched = true;
    }

    /// <summary>Hands every new picture to every client that watches.</summary>
    private void OnFrameEncoded(byte[] frame)
    {
        foreach (var client in _clients.Values)
        {
            client.Enqueue(frame);
        }
    }

    /// <summary>
    /// The LAN address the tablet can reach. The rule lives in
    /// <see cref="LocalOnly"/>, so every link of Tether names one address.
    /// </summary>
    private static string? LanAddress() => LocalOnly.LanAddress();

    /// <summary>Builds the tiny black picture that keeps the browser from waiting for the first frame.</summary>
    private static byte[]? CreatePlaceholderFrame()
    {
        try
        {
            using var bitmap = new Bitmap(2, 2);
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, ImageFormat.Jpeg);
            return buffer.ToArray();
        }
        catch (Exception)
        {
            // No JPEG encoder: the stream simply waits for the first real frame.
            return null;
        }
    }

    /// <summary>One watcher of the picture stream.</summary>
    private sealed class StreamClient
    {
        /// <summary>How often the paused picture is repeated to keep the image element reading.</summary>
        private const int IdleFrameMilliseconds = 1000;

        private readonly ScreenStreamServer _owner;
        private readonly MediaHttpResponse _response;
        private readonly Func<bool> _screenLive;
        private readonly byte[]? _idleFrame = StandbyFrame.Value;
        private readonly Channel<byte[]> _queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(FrameQueueDepth)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        private readonly byte[] _partHead = new byte[PartPrefix.Length + 24 + PartTail.Length];
        private byte[]? _lastSent;
        private int _closed;

        /// <summary>Creates the client for one open stream.</summary>
        public StreamClient(ScreenStreamServer owner, MediaHttpResponse response, Func<bool> screenLive)
        {
            _owner = owner;
            _response = response;
            _screenLive = screenLive;
        }

        /// <summary>Hands a picture over; the oldest one goes when the client cannot keep up.</summary>
        public void Enqueue(byte[] frame)
        {
            if (Volatile.Read(ref _closed) != 0) return;
            _queue.Writer.TryWrite(frame);
        }

        /// <summary>Writes every picture as one part of the multipart stream without blocking a thread pool thread.</summary>
        public async Task PumpAsync(CancellationToken token)
        {
            var sent = false;
            var lastWrite = Environment.TickCount64;
            while (!token.IsCancellationRequested && !_response.IsDisconnected)
            {
                byte[]? frame = null;
                if (!_queue.Reader.TryRead(out frame))
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                    wait.CancelAfter(FirstFrameWait);
                    try
                    {
                        if (!await _queue.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false))
                        {
                            return;
                        }

                        _queue.Reader.TryRead(out frame);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // Timeout waiting for a new frame: check disconnect or send keepalive.
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }

                if (_response.IsDisconnected) return;

                if (frame is null)
                {
                    if (!sent)
                    {
                        var initial = _screenLive() ? PlaceholderFrame.Value : (_idleFrame ?? PlaceholderFrame.Value);
                        if (initial is not null)
                        {
                            await WritePartAsync(initial, token, countAsFrame: false).ConfigureAwait(false);
                            sent = true;
                            lastWrite = Environment.TickCount64;
                        }
                    }
                    else if (Environment.TickCount64 - lastWrite >= IdleFrameMilliseconds)
                    {
                        var keepalive = _screenLive() ? (_lastSent ?? PlaceholderFrame.Value) : _idleFrame;
                        if (keepalive is not null)
                        {
                            await WritePartAsync(keepalive, token, countAsFrame: false).ConfigureAwait(false);
                            lastWrite = Environment.TickCount64;
                        }
                    }

                    continue;
                }

                // Always drain down to the freshest frame if another arrived while preparing.
                while (_queue.Reader.TryRead(out var fresher))
                {
                    frame = fresher;
                }

                await WritePartAsync(frame, token, countAsFrame: true).ConfigureAwait(false);
                _lastSent = frame;
                sent = true;
                lastWrite = Environment.TickCount64;
            }
        }

        /// <summary>Writes one part: the boundary, the picture type, the picture and the length.</summary>
        private async Task WritePartAsync(byte[] frame, CancellationToken token, bool countAsFrame)
        {
            string text = frame.Length.ToString(CultureInfo.InvariantCulture);
            PartPrefix.CopyTo(_partHead, 0);
            int at = PartPrefix.Length;
            for (var i = 0; i < text.Length; i++)
            {
                _partHead[at++] = (byte)text[i];
            }

            PartTail.CopyTo(_partHead, at);
            at += PartTail.Length;

            // The head and the picture are one chunk: the stream carries one
            // length word for the part and not four small packets.
            long writeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            await _response.WriteChunkAsync(_partHead.AsMemory(0, at), frame, token).ConfigureAwait(false);
            double writeMs = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - writeStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _owner.RecordBytesSent(at + frame.Length);
            if (countAsFrame)
            {
                _owner.RecordFrameSent();
                _owner._capture.ReportNetworkWrite(writeMs);
            }
        }

        /// <summary>Ends the stream and releases the client.</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _queue.Writer.TryComplete();
            _response.Abort();
        }
    }
}
