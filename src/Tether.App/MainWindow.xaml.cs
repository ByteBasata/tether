using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Tether.App.Media;
using Tether.App.Media.Screen;
using Tether.App.Theme;

namespace Tether.App;

/// <summary>
/// The Tether shell: one rail, one page, one job. The media workspace owns the
/// screen stream, the audio engine, the tablet link and their settings; the
/// shell only frames it and keeps the process alive in the tray while it
/// streams.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MediaWorkspace _workspace;
    private TrayHelper? _tray;
    private bool _exitRequested;
    private bool _disposed;
    private bool _trayHintShown;
    private string? _lastNotification;
    private DateTime _lastNotificationAt = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            WindowGlass.Apply(this, ThemeManager.IsDark);
            CaptureExclusion.Apply(this);
        };
        ContentRendered += (_, _) =>
        {
            // The host that launched the process can hand it a maximized show
            // command. The shell opens at its own size regardless.
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        };

        _workspace = new MediaWorkspace();
        _workspace.Notify += OnWorkspaceNotify;
        _workspace.CompletionNotification += OnWorkspaceNotify;
        MediaHost.Content = _workspace;

        Closed += (_, _) => DisposeForExit();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // The shell is a large instrument, not a full-screen takeover: it
        // opens at its working size and keeps the desktop around it.
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
        }

        try
        {
            _tray = new TrayHelper(ShowFromTray, ExitApplication, ThemeManager.IsDark);
        }
        catch (Exception ex)
        {
            // A machine without a notification area must still stream: the
            // window then stays the only way in and closing it exits.
            _tray = null;
            App.Log("Tray icon could not be created: " + ex.Message);
        }

        ThemeManager.Changed += OnThemeChanged;
        App.Log("MainWindow loaded");
    }

    /// <summary>
    /// The palette swapped under the window: repaint the system frame and the
    /// tray menu, which draw outside WPF and do not follow a resource.
    /// </summary>
    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke((Action)(() =>
        {
            WindowGlass.Apply(this, ThemeManager.IsDark);
            _tray?.ApplyTheme(ThemeManager.IsDark);
        }));
    }

    /// <summary>Opens the Device tab; the screenshot flag uses it.</summary>
    public void ShowDeviceTab() => _workspace.ShowDeviceTab();

    /// <summary>Brings the window to the front when a second launch wakes Tether up.</summary>
    public void BringToFront() => ShowFromTray();

    /// <summary>Exits cleanly from Windows shutdown or automation paths.</summary>
    public void ExitFromShell() => ExitApplication();

    /// <summary>Releases workspace resources and tray icon on process exit.</summary>
    public void DisposeForExit()
    {
        DisposeWorkspace();
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>
    /// A Windows balloon is for the person who is not looking at Tether. While
    /// the window is in front the page already says what happened, and the same
    /// words never pop twice: the link asks for approval until the tablet
    /// answers, and one reminder is enough.
    /// </summary>
    private void OnWorkspaceNotify(string message)
    {
        App.Log("Media: " + message);

        if (IsVisible && WindowState != WindowState.Minimized) return;

        // The same words never pop twice in a short window: the link asks for
        // approval until the tablet answers, and one reminder is enough.
        var now = DateTime.UtcNow;
        if (string.Equals(message, _lastNotification, StringComparison.Ordinal) &&
            now - _lastNotificationAt < TimeSpan.FromMinutes(15))
        {
            return;
        }

        _lastNotification = message;
        _lastNotificationAt = now;
        _tray?.Notify(message);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested) return;

        // Without a tray icon a hidden window could never be opened again, so
        // the window stays the only way in and closing it leaves for good.
        if (_tray is null)
        {
            _exitRequested = true;
            return;
        }

        // The streams outlive the window: hide to the tray instead of tearing
        // down the engine a tablet is still watching.
        e.Cancel = true;
        _workspace.SetWindowActive(false);
        Hide();
        if (_trayHintShown) return;
        _trayHintShown = true;
        _tray.Notify("Tether keeps streaming in the tray. Open it from the tray icon.");
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _workspace.SetWindowActive(true);
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _exitRequested = true;
        DisposeForExit();
        System.Windows.Application.Current.Shutdown();
    }

    private void DisposeWorkspace()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeManager.Changed -= OnThemeChanged;
        _workspace.Notify -= OnWorkspaceNotify;
        _workspace.CompletionNotification -= OnWorkspaceNotify;
        _workspace.Dispose();
    }

    private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        try { DragMove(); }
        catch (InvalidOperationException) { /* the button was released mid-drag */ }
    }

    private void TitleMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleMax_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        if (WindowFrame is not null)
        {
            WindowFrame.Margin = maximized ? new Thickness(7) : new Thickness(0);
            WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(7);
        }

        _workspace.SetWindowActive(IsVisible && WindowState != WindowState.Minimized);

        if (TitleMaxIcon is null) return;
        TitleMaxIcon.Data = (Geometry)FindResource(maximized ? "GeoRestore" : "GeoMax");
        TitleMaxButton.ToolTip = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(
            TitleMaxButton, maximized ? "Restore" : "Maximize");
    }

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();
}

