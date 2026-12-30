using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tether.App.Media.Control;
using Tether.App.Media.Reverse;
using Tether.App.Media.Screen;
using Tether.App.Setup;
using Tether.App.Theme;
using Tether.Core.Media;
using Tether.Core.Media.Adb;
using Tether.Core.Media.Audio;
using Tether.Core.Media.Http;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Tether.App.Media;

/// <summary>
/// The whole product in one workspace: live desktop capture, audio loopback,
/// single-port HTTP media server, UDP discovery and wireless tablet link.
/// Layout lives in <c>MediaWorkspace.StreamView.cs</c> and
/// <c>MediaWorkspace.TabletView.cs</c>; device link commands live in
/// <c>MediaWorkspace.Device.cs</c>.
/// </summary>
public sealed partial class MediaWorkspace : UserControl, IDisposable
{
    private const int CaptureFramesPerSecond = 30;
    private const int CaptureQuality = 86;
    private const int MaxCaptureWidth = 1280;
    private const int MaxCaptureHeight = 720;
    private const int FallbackCaptureWidth = 1280;
    private const int FallbackCaptureHeight = 720;

    private static readonly TimeSpan StatusTick = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan AdbBudget = TimeSpan.FromSeconds(8);

    private readonly MediaStore _store;
    private readonly MediaOptions _options;
    private readonly AdbService _adb = new();
    private readonly ScreenCapture? _capture;
    private readonly ScreenStreamServer? _stream;
    private readonly WasapiLoopbackCapture? _browserCapture;
    private readonly BrowserAudioServer? _browserAudio;
    private readonly MediaDiscovery? _discovery;
    private readonly DispatcherTimer _timer = new() { Interval = StatusTick };
    private readonly TextBlock _feedback = new()
    {
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 15,
        FontSize = 11.5,
        Margin = new Thickness(0),
    };

    private readonly ContentControl _pageHost = new() { Focusable = false };
    private readonly Grid _streamPage = new();
    private readonly StackPanel _tabletPage = new();
    private readonly ScrollViewer _tabletScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(0, 0, 10, 8),
    };
    private readonly Button _streamTab = new();
    private readonly Button _tabletTab = new();
    private readonly Button _themeLight = new();
    private readonly Button _themeDark = new();
    private readonly Button _themeSystem = new();
    private readonly Button _sfxButton = new();
    private readonly TextBlock _pageTitle = new();
    private readonly TextBlock _pageSubtitle = new();
    private readonly Border _feedbackBar = new() { Visibility = Visibility.Collapsed };

    private readonly Image _previewImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _previewStatus = new()
    {
        Text = "Preparing the desktop...",
        FontSize = 12.5,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _stateLabel = new()
    {
        FontSize = 30,
        FontWeight = FontWeights.SemiBold,
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
    };
    private readonly TextBlock _stateDotText = new() { Text = "READY", FontSize = 9.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stateDetail = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0),
        MaxWidth = 520,
    };
    private readonly Border _stateDot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 7, 1), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _urlText = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _clientsValue = new();
    private readonly TextBlock _rateValue = new();
    private readonly TextBlock _screenValue = new();
    private readonly TextBlock _soundValue = new();
    private readonly TextBlock _systemValue = new();
    private readonly CheckBox _screenSwitch = new();
    private readonly CheckBox _soundSwitch = new();
    private readonly CheckBox _remoteSwitch = new();
    private readonly CheckBox _adaptiveSwitch = new();
    private readonly CheckBox _pinSwitch = new();
    private readonly TextBlock _pinCodeText = new();
    private readonly Button _pinRegenButton = new();
    private readonly ComboBox _sourceBox = new();
    private readonly ComboBox _qualityBox = new();
    private readonly Button _vibeGaming = new();
    private readonly Button _vibeCinema = new();
    private readonly Button _vibeBalanced = new();
    private readonly Button _vibeEco = new();
    private readonly Button _sourceRefreshButton = new();
    private readonly TextBlock _screenRowNote = new();
    private readonly TextBlock _fileDropStatus = new();
    private readonly TextBlock _fileDropLatest = new();
    private bool _syncingSwitches;
    private bool _syncingSource;
    private bool _syncingQuality;
    private readonly Button _openButton = new();
    private readonly Button _copyButton;
    private readonly Image _qrImage = new() { Width = 150, Height = 150, Stretch = Stretch.Uniform };
    private readonly TextBlock _qrHint = new() { FontSize = 9.5, Margin = new Thickness(0, 5, 0, 0) };
    private Window? _qrWindow;
    private string _qrUrl = string.Empty;
    private readonly TextBlock _deviceStatus = new() { FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _linkStatus = new() { FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBox _deviceHostBox = new();
    private readonly TextBox _devicePortBox = new();

    private readonly Image _tabletImage = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    private readonly TextBlock _tabletImageStatus = new()
    {
        FontSize = 10.5,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24, 0, 24, 0),
    };
    private readonly TextBlock _tabletLiveText = new() { FontSize = 10, Margin = new Thickness(0, 1, 0, 0) };
    private readonly Button _tabletFullButton = new();
    private readonly Border _micLevelFill = new() { HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Border _micLevelTrack = new() { Height = 4, CornerRadius = new CornerRadius(2), ClipToBounds = true };
    private readonly ComboBox _micRouteBox = new();
    private readonly Button _micDriverButton = new();
    private readonly TextBlock _micNote = new() { FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly DispatcherTimer _levelTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    private readonly Border _soundOnly = new() { Visibility = Visibility.Collapsed };
    private readonly Border _imageScrim = new()
    {
        VerticalAlignment = VerticalAlignment.Bottom,
        Height = 280,
        IsHitTestVisible = false,
    };
    private readonly Border _stateChip = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(20),
        Padding = new Thickness(10, 6, 11, 6),
        CornerRadius = new CornerRadius(12),
    };
    private readonly StackPanel _heroCaption = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(24, 0, 24, 104),
    };

    private Window? _tabletWindow;
    private Image? _tabletWindowImage;
    private int _tabletPanelBusy;
    private long _tabletShownAt;
    private BitmapSource? _tabletBitmap;
    private TabletMicOutput _micRoute = TabletMicOutput.Off;

    private CancellationTokenSource? _work;
    private bool _sessionStarted;
    private bool _previewSubscribed;
    private bool _firewallAsked;
    private bool _windowActive = true;
    private bool _onTabletPage;
    private bool _disposed;

    private string? _cableAddress;
    private DateTime _addressesReadAtUtc = DateTime.MinValue;

    private bool? _shownLive;
    private bool? _shownSoundLive;
    private bool? _shownListening;
    private string? _shownUrl;
    private string? _shownProblem;
    private string _shownTabletText = string.Empty;
    private int _shownClients = -1;
    private long _shownBytes = -1;
    private TabletLinkState _shownLinkState = (TabletLinkState)(-1);

    private long _lastPreviewTick;
    private int _previewRendering;
    private bool _previewPaused;

    /// <summary>Raised for tray notifications.</summary>
    public event Action<string>? Notify;

    /// <summary>Raised when a longer action finished, for the tray balloon.</summary>
    public event Action<string>? CompletionNotification;

    /// <summary>Builds the workspace, its captures and the one media server.</summary>
    public MediaWorkspace()
    {
        _store = new MediaStore();
        _options = _store.Load();
        TetherSoundFx.Enabled = _options.UiSoundsEnabled;
        _adb.Host = _options.DeviceHost;
        _adb.Port = _options.DevicePort;

        _work = new CancellationTokenSource();
        _copyButton = CreateCompactCopyButton(CopyLinksAsync, "Copy the link");
        ThemeManager.Changed += OnThemeChanged;

        var (width, height) = ResolveCaptureResolution();
        try
        {
            _capture = new ScreenCapture(width, height, CaptureFramesPerSecond, CaptureQuality);
            _capture.IdleFramesPerSecond = 1;
            _capture.AdaptiveQualityEnabled = _options.AdaptiveQuality;
            if (!string.Equals(_options.QualityPreset, "balanced", StringComparison.OrdinalIgnoreCase))
            {
                _capture.SetQualityPreset(_options.QualityPreset);
            }
        }
        catch (Exception ex)
        {
            _capture = null;
            App.Log("Screen capture could not be created: " + ex.Message);
        }

        try
        {
            _browserCapture = new WasapiLoopbackCapture();
            _browserAudio = new BrowserAudioServer(_browserCapture);
        }
        catch (Exception ex)
        {
            _browserCapture = null;
            _browserAudio = null;
            App.Log("Sound capture could not be created: " + ex.Message);
        }

        if (_capture is not null)
        {
            try
            {
                _stream = new ScreenStreamServer(_capture, MediaFirewall.DefaultScreenPort, _browserAudio);
            }
            catch (Exception ex)
            {
                _stream = null;
                App.Log("Media server could not be created: " + ex.Message);
            }
        }

        try
        {
            _discovery = new MediaDiscovery(MediaFirewall.DefaultScreenPort);
        }
        catch (Exception ex)
        {
            _discovery = null;
            App.Log("Discovery could not be created: " + ex.Message);
        }

        BuildLayout();
        MediaHttpServer.ClientConnectedIp += OnTabletAddressSeen;
        if (_discovery is not null) _discovery.TabletSeen += OnTabletAddressSeen;
        if (_stream is not null)
        {
            _stream.RemoteControl.InputEnabled = _options.RemoteControlEnabled;
            string effectivePin = _stream.Security.Configure(_options.RequirePin, _options.SecurityPin);
            if (_options.RequirePin && !string.Equals(_options.SecurityPin, effectivePin, StringComparison.Ordinal))
            {
                _options.SecurityPin = effectivePin;
                _store.Save(_options);
            }
            _stream.Reverse.Screen.FrameArrived += OnTabletFrame;
            _stream.OnRemoteScreenToggle = on =>
                Dispatcher.Invoke(() => { if (!_disposed) SetScreen(on); });
            _stream.OnRemoteSoundToggle = on =>
                Dispatcher.Invoke(() => { if (!_disposed) SetSound(on); });
            _stream.OnRemoteMicRoute = route =>
                Dispatcher.Invoke(() => { if (!_disposed) SetMicRouteFromRemote(route); });
            _stream.OnRemoteSourceSelect = sourceId =>
                Dispatcher.Invoke(() => !_disposed && SelectCaptureSourceById(sourceId));
            _stream.OnRemoteQualityChange = preset =>
                Dispatcher.Invoke(() => !_disposed && SelectQualityPreset(preset));
            _stream.OnRemoteAdaptiveToggle = on =>
                Dispatcher.Invoke(() => { if (!_disposed) SetAdaptiveQuality(on); });
            _stream.Files.FileReceived += OnFileReceivedFromTablet;
            _stream.GetTheme = () => ThemeManager.IsDark ? "dark" : "light";
        }
        if (_capture is not null)
        {
            _capture.SourceChanged += OnCaptureSourceChanged;
            _capture.QualityChanged += OnCaptureQualityChanged;
        }
        _levelTimer.Tick += (_, _) => UpdateMicLevel();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
        _timer.Tick += (_, _) => UpdateStatus();
        try { SystemEvents.PowerModeChanged += OnPowerModeChanged; } catch (Exception) { }
        try { NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged; } catch (Exception) { }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || _disposed) return;
        App.Log("Windows resumed from sleep: refreshing media services.");
        RefreshAfterSystemWake();
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        RefreshAfterSystemWake();
    }

    private void RefreshAfterSystemWake()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (_disposed) return;
            try
            {
                if (_discovery is not null)
                {
                    _discovery.Stop();
                    _discovery.Start();
                }
            }
            catch (Exception) { }

            try
            {
                if (_stream?.IsRunning == true) _capture?.ResetForWake();
            }
            catch (Exception) { }

            try
            {
                _stream?.Reverse.Mic.RefreshRoute();
            }
            catch (Exception) { }

            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed) UpdateStatus(force: true);
                });
            }
            catch (Exception) { }
        });
    }

    private bool Listening => _stream?.IsListening == true;
    private bool ScreenLive => _stream?.IsRunning == true;
    private bool SoundLive => _browserAudio?.IsRunning == true;
    private string StreamUrl() => _stream?.Url ?? "";
    private CancellationToken WorkToken => _work?.Token ?? CancellationToken.None;

    /// <summary>
    /// Tells the workspace whether the desktop shell is currently shown on screen
    /// so the local preview pauses when minimized or hidden in the tray.
    /// </summary>
    public void SetWindowActive(bool active)
    {
        if (_windowActive == active) return;
        _windowActive = active;
        SyncPreviewState();
        if (active) UpdateStatus(force: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SyncPreviewState();
        if (_sessionStarted) { UpdateStatus(); return; }
        _sessionStarted = true;
        StartSession();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _levelTimer.Stop();
        DetachPreview();
        if (_stream is not null) _stream.PreviewActive = false;
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SyncPreviewState();
        if (e.NewValue is true) UpdateStatus();
    }

    private void SyncPreviewState()
    {
        bool windowShown = !_disposed && _windowActive && IsVisible;
        if (windowShown)
        {
            if (!_levelTimer.IsEnabled) _levelTimer.Start();
        }
        else
        {
            if (_levelTimer.IsEnabled) _levelTimer.Stop();
        }

        bool wantPreview = windowShown && !_onTabletPage && !_previewPaused;
        if (_stream is not null) _stream.PreviewActive = wantPreview;

        if (wantPreview) AttachPreview();
        else DetachPreview();
    }

    private void StartSession()
    {
        if (_disposed) return;

        _stream?.Listen();
        _stream?.Start();
        StartSound();
        RestoreSavedMicRoute();
        _discovery?.Start();
        _timer.Start();
        SyncPreviewState();
        UpdateStatus(force: true);

        if (!_firewallAsked)
        {
            _firewallAsked = true;
            _ = EnsureFirewallAsync();
        }

        StartLink();
    }

    private async Task EnsureFirewallAsync()
    {
        try
        {
            MediaFirewallResult result = await FirewallLaunch
                .EnsureAsync(MediaFirewall.DefaultScreenPort, _options.DevicePort, WorkToken)
                .ConfigureAwait(true);
            App.Log("Firewall: " + result.Message);
            bool publicProfile = MediaFirewall.IsPublicProfileActive();
            if (publicProfile) App.Log("Firewall: a Public network profile is active; tablet may be blocked.");
            if (!_disposed)
            {
                if (!result.Success)
                {
                    Feedback("Firewall: " + result.Message);
                }
                else if (publicProfile)
                {
                    Feedback("Firewall: " + MediaFirewall.PublicProfileWarning);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closing while the prompt was open.
        }
        catch (Exception ex)
        {
            App.Log("Firewall: " + ex.Message);
            if (!_disposed) Feedback("Firewall: " + ex.Message);
        }
    }

    private void StartSound() => _browserAudio?.Start();
    private void StopSound() => _browserAudio?.Stop();

    private void SetScreen(bool on)
    {
        if (_stream is null)
        {
            Feedback("The media server is not available on this machine.");
            UpdateStatus(force: true);
            return;
        }

        if (on)
        {
            _stream.Start();
            _previewPaused = false;
        }
        else
        {
            _stream.Stop();
            _previewPaused = true;
            _previewStatus.Text = "Screen off";
            _previewStatus.Visibility = Visibility.Visible;
        }

        SyncPreviewState();
        UpdateStatus(force: true);
    }

    private void SetSound(bool on)
    {
        if (on) StartSound();
        else StopSound();

        UpdateStatus(force: true);
    }

    private void UpdateStatus(bool force = false)
    {
        if (_disposed) return;

        bool listening = Listening;
        bool live = ScreenLive;
        bool soundLive = SoundLive;
        int clients = _stream?.ClientCount ?? 0;
        string url = listening ? StreamUrl() : "";
        string? problem = _stream?.LastError ?? (_stream is null ? "The media server could not be created." : null);

        if (force || _shownListening != listening || _shownLive != live || _shownSoundLive != soundLive ||
            _shownClients != clients ||
            !string.Equals(_shownUrl, url, StringComparison.Ordinal) ||
            !string.Equals(_shownProblem, problem, StringComparison.Ordinal))
        {
            _shownListening = listening;
            _shownLive = live;
            _shownSoundLive = soundLive;
            _shownClients = clients;
            _shownUrl = url;
            _shownProblem = problem;

            if (!listening && problem is not null)
            {
                _stateLabel.Text = "Port 8099 is busy";
                _stateDetail.Text = problem;
                _stateDotText.Text = "OFFLINE";
                SetTone(_stateDot, "TetherBadBrush");
                _previewStatus.Text = "The stream is not serving";
                _previewStatus.Visibility = Visibility.Visible;
            }
            else if (!live && !soundLive)
            {
                _stateLabel.Text = "Paused";
                _stateDetail.Text = "The link still answers. Turn on the screen or the sound.";
                _stateDotText.Text = "PAUSED";
                SetTone(_stateDot, "TetherWarnBrush");
            }
            else if (!live)
            {
                _stateLabel.Text = "Sound only";
                _stateDetail.Text = "The sound plays. Turn on the screen to send the picture.";
                _stateDotText.Text = "SOUND";
                SetTone(_stateDot, "TetherWarnBrush");
            }
            else if (clients > 0)
            {
                _stateLabel.Text = "Live";
                _stateDetail.Text = clients == 1
                    ? "One tablet is watching this PC."
                    : clients.ToString(CultureInfo.InvariantCulture) + " tablets are watching this PC.";
                _stateDotText.Text = "LIVE";
                SetTone(_stateDot, "TetherOkBrush");
            }
            else
            {
                _stateLabel.Text = "Ready to connect";
                _stateDetail.Text = "Open the link on your tablet. Screen and sound share it.";
                _stateDotText.Text = "READY";
                SetTone(_stateDot, "TetherOkBrush");
            }

            SyncSwitches(live, soundLive);

            _urlText.Text = string.IsNullOrEmpty(url) ? "Not serving on the network" : url;
            _clientsValue.Text = clients.ToString(CultureInfo.InvariantCulture);
            _screenValue.Text = _capture is null ? "\u2014" : _capture.Height.ToString(CultureInfo.InvariantCulture) + "p";
            _soundValue.Text = soundLive ? "48 kHz" : "\u2014";

            if (_previewStatus.Visibility == Visibility.Visible && live && !_previewPaused)
            {
                _previewStatus.Text = "Waiting for the first picture...";
            }

            UpdateQrCode(url);
        }

        UpdateSoundOnly(live);

        long totalBytes = _stream?.TotalBytesSent ?? 0;
        if (_shownBytes != totalBytes || force)
        {
            _shownBytes = totalBytes;
            _rateValue.Text = FormatRate(_stream?.LiveBytesPerSec ?? 0);

            double fps = _stream?.LiveFramesPerSec ?? 0;
            if (_capture is not null)
            {
                string size = _capture.Height.ToString(CultureInfo.InvariantCulture) + "p";
                _screenValue.Text = fps >= 1
                    ? size + " \u00b7 " + Math.Round(fps).ToString(CultureInfo.InvariantCulture) + " fps"
                    : size;
            }
        }

        if (_stream is not null)
        {
            UpdateReverseState(_stream.Reverse);
            SystemTelemetrySnapshot sys = _stream.Telemetry.Read();
            _systemValue.Text = $"CPU {sys.CpuPercent}% \u00b7 RAM {sys.RamPercent}%";
        }

        TabletLinkState linkState = _adb.Link.State;
        if (force || _shownLinkState != linkState)
        {
            _shownLinkState = linkState;
            (string text, string tone) = linkState switch
            {
                TabletLinkState.Ready => ("Connected to the tablet.", "TetherOkBrush"),
                TabletLinkState.WaitingForApproval => ("On the tablet, tick 'Always allow' and tap Allow.", "TetherWarnBrush"),
                TabletLinkState.ApprovalIgnored => ("The tablet ignored the approval. Press 'Try again' when it is ready.", "TetherMutedBrush"),
                TabletLinkState.Connecting => ("Looking for the tablet...", "TetherMutedBrush"),
                TabletLinkState.Unreachable => ("No tablet answered at the saved address.", "TetherMutedBrush"),
                _ => ("Device link idle.", "TetherMutedBrush"),
            };
            _linkStatus.Text = text;
            SetTone(_linkStatus, tone);
        }
    }

    private void Feedback(string message)
    {
        _feedback.Text = message;
        _feedbackBar.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
        Notify?.Invoke(message);
    }

    private void AttachPreview()
    {
        if (_previewSubscribed || _capture is null) return;
        _capture.FrameEncoded += OnFrameEncodedForPreview;
        _previewSubscribed = true;
        if (_capture.LastFrame is { } last) OnFrameEncodedForPreview(last);
    }

    private void DetachPreview()
    {
        if (!_previewSubscribed || _capture is null) return;
        _capture.FrameEncoded -= OnFrameEncodedForPreview;
        _previewSubscribed = false;
    }

    private void OnFrameEncodedForPreview(byte[] jpegBytes)
    {
        if (_previewPaused || _disposed) return;

        long now = Stopwatch.GetTimestamp();
        if ((double)(now - Interlocked.Read(ref _lastPreviewTick)) / Stopwatch.Frequency < 0.050) return;
        if (Interlocked.Exchange(ref _previewRendering, 1) != 0) return;
        Interlocked.Exchange(ref _lastPreviewTick, now);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                BitmapImage bitmap = DecodeJpegByHeight(jpegBytes, 420);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_disposed || _previewPaused) return;
                    _previewImage.Source = bitmap;
                    _previewStatus.Visibility = Visibility.Collapsed;
                });
            }
            catch (Exception)
            {
                // A single bad frame must not stop the stream.
            }
            finally
            {
                Interlocked.Exchange(ref _previewRendering, 0);
            }
        });
    }

    private static (int Width, int Height) ResolveCaptureResolution()
    {
        try
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
            if (bounds is { Width: > 0, Height: > 0 })
            {
                int width = bounds.Value.Width;
                int height = bounds.Value.Height;
                if (width > MaxCaptureWidth || height > MaxCaptureHeight)
                {
                    double ratio = Math.Min((double)MaxCaptureWidth / width, (double)MaxCaptureHeight / height);
                    width = (int)Math.Round(width * ratio);
                    height = (int)Math.Round(height * ratio);
                }

                return (Math.Max(320, width & ~1), Math.Max(180, height & ~1));
            }
        }
        catch
        {
            // The fallback below is good enough for any screen.
        }

        return (FallbackCaptureWidth, FallbackCaptureHeight);
    }

    /// <summary>Ends the session and releases every capture, window and server.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Stop();
        _levelTimer.Stop();
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch (Exception) { }
        try { NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged; } catch (Exception) { }
        ThemeManager.Changed -= OnThemeChanged;
        DetachPreview();
        if (_stream is not null) _stream.PreviewActive = false;
        StopLink();
        MediaHttpServer.ClientConnectedIp -= OnTabletAddressSeen;
        if (_discovery is not null) _discovery.TabletSeen -= OnTabletAddressSeen;
        if (_stream is not null)
        {
            _stream.Reverse.Screen.FrameArrived -= OnTabletFrame;
            _stream.Files.FileReceived -= OnFileReceivedFromTablet;
        }
        if (_capture is not null)
        {
            _capture.SourceChanged -= OnCaptureSourceChanged;
            _capture.QualityChanged -= OnCaptureQualityChanged;
        }

        try { _qrWindow?.Close(); } catch (Exception) { }
        try { _tabletWindow?.Close(); } catch (Exception) { }
        try { _discovery?.Dispose(); } catch (Exception) { }

        try { _work?.Cancel(); } catch (Exception) { }
        _work?.Dispose();
        _work = null;

        try { _stream?.Dispose(); } catch (Exception) { }
        try { _browserAudio?.Dispose(); } catch (Exception) { }
        try { _browserCapture?.Dispose(); } catch (Exception) { }
        try { _capture?.Dispose(); } catch (Exception) { }
        try { Task.Run(() => _adb.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }
}
