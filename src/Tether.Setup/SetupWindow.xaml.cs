using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Tether.App.Theme;
using PathShape = System.Windows.Shapes.Path;

namespace Tether.Setup;

public partial class SetupWindow : Window
{
    private enum Stage { Customize, UninstallConfirm, Progress, Complete }

    private readonly SetupCli _cli;
    private readonly SetupDetection _detected;
    private long _payloadBytes;
    private CancellationTokenSource? _work;
    private Stage _stage = Stage.Customize;
    private string? _installedExe;
    private bool _lastWasUninstall;

    private readonly List<(Border Dot, TextBlock Label)> _stepRows = new();

    public SetupWindow(SetupCli cli)
    {
        _cli = cli;
        _detected = SetupEngine.Detect(cli.SourceDir);
        _payloadBytes = _detected.PayloadBytes;

        InitializeComponent();

        WindowState = WindowState.Normal;
        SourceInitialized += (_, _) => WindowGlass.Apply(this, App.IsDark);
        Loaded += (_, _) =>
        {
            BringToForeground();
            if (_detected.HasPayload && _payloadBytes == 0)
            {
                _ = Task.Run(() => SetupEngine.MeasurePayloadBytes(_cli.SourceDir)).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && t.Result > 0)
                    {
                        _payloadBytes = t.Result;
                        Dispatcher.BeginInvoke((Action)UpdateSpaceLabel);
                    }
                });
            }
        };
        ContentRendered += (_, _) => BringToForeground();
        App.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            App.ThemeChanged -= OnThemeChanged;
            try { _work?.Cancel(); } catch { }
            _work?.Dispose();
        };

        InitializeFields();
        UpdateThemeButtons();

        if (_cli.Uninstall || (!_detected.HasPayload && _detected.IsInstalled))
        {
            ShowStage(Stage.UninstallConfirm, animate: false);
        }
        else
        {
            ShowStage(Stage.Customize, animate: false);
        }
    }

    private void InitializeFields()
    {
        string defaultDir = !string.IsNullOrWhiteSpace(_cli.InstallDir)
            ? _cli.InstallDir
            : (_detected.InstalledPath ?? SetupEngine.DefaultInstallDir);

        InstallDirBox.Text = defaultDir;
        OptDesktop.IsChecked = !_cli.NoDesktop;
        OptStartMenu.IsChecked = !_cli.NoStartMenu;
        OptStartup.IsChecked = _cli.StartWithWindows || _detected.HasStartupEntry;
        OptFirewall.IsChecked = !_cli.NoFirewall;
        OptDriver.IsChecked = false;
        OptDriver.IsEnabled = _detected.HasMicDriver;

        if (!string.IsNullOrWhiteSpace(_detected.SavedTabletHost) && _detected.HasTabletApk)
        {
            OptTabletNote.Text = "Push v" + SetupEngine.DisplayVersion + " to " + _detected.SavedTabletHost + ":" + _detected.SavedTabletPort + ".";
            OptPushTablet.IsEnabled = true;
        }
        else
        {
            OptTabletNote.Text = "No saved tablet wireless address found yet.";
            OptPushTablet.IsChecked = false;
            OptPushTablet.IsEnabled = false;
        }

        if (_detected.IsInstalled)
        {
            string ver = string.IsNullOrWhiteSpace(_detected.InstalledVersion) ? "existing copy" : "v" + _detected.InstalledVersion;
            bool same = string.Equals(_detected.InstalledVersion, SetupEngine.ProductVersion, StringComparison.OrdinalIgnoreCase);
            HeadlineText.Text = same ? "Repair or update Tether 1.0" : "Update Tether to 1.0";
            SubheadText.Text = "Found " + ver + " installed. Your saved settings stay untouched.";
            ModeBadgeText.Text = same ? "REPAIR / UPDATE" : "UPDATE FROM " + ver.ToUpperInvariant();
            ModeDot.SetResourceReference(Border.BackgroundProperty, "TetherAccentBrush");
        }
        else
        {
            HeadlineText.Text = "Install Tether 1.0";
            SubheadText.Text = "Your PC screen and sound on your tablet, with no account or cloud.";
            ModeBadgeText.Text = "FRESH INSTALL";
            ModeDot.SetResourceReference(Border.BackgroundProperty, "TetherOkBrush");
        }

        UninstallPathText.Text = "Removes Tether from " + defaultDir + " and cleans its Windows shortcuts.";
        UpdateSpaceLabel();
    }

    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke((Action)(() =>
        {
            WindowGlass.Apply(this, App.IsDark);
            UpdateThemeButtons();
        }));
    }

    private void UpdateThemeButtons()
    {
        ThemeLightBtn.Tag = App.CurrentTheme == SetupThemeMode.Light ? "active" : null;
        ThemeDarkBtn.Tag = App.CurrentTheme == SetupThemeMode.Dark ? "active" : null;
        ThemeSystemBtn.Tag = App.CurrentTheme == SetupThemeMode.System ? "active" : null;
    }

    private void ShowStage(Stage next, bool animate)
    {
        _stage = next;
        CustomizeView.Visibility = next == Stage.Customize ? Visibility.Visible : Visibility.Collapsed;
        UninstallView.Visibility = next == Stage.UninstallConfirm ? Visibility.Visible : Visibility.Collapsed;
        ProgressView.Visibility = next == Stage.Progress ? Visibility.Visible : Visibility.Collapsed;
        CompleteView.Visibility = next == Stage.Complete ? Visibility.Visible : Visibility.Collapsed;

        UninstallModeBtn.Visibility = next == Stage.Customize && _detected.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        BackToCustomizeBtn.Visibility = next == Stage.UninstallConfirm && _detected.HasPayload ? Visibility.Visible : Visibility.Collapsed;

        switch (next)
        {
            case Stage.Customize:
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.Content = "Cancel";
                CancelBtn.IsEnabled = true;
                PrimaryActionBtn.Visibility = Visibility.Visible;
                PrimaryActionBtn.IsEnabled = _detected.HasPayload;
                PrimaryActionIcon.SetResourceReference(PathShape.DataProperty, "GeoDownload");
                PrimaryActionText.Text = _detected.IsInstalled ? "Update Tether 1.0" : "Install Tether 1.0";
                FooterHintText.Text = _detected.HasPayload
                    ? "No account, no cloud — local network only."
                    : "Run TetherSetup-" + SetupEngine.ProductVersion + ".exe to install; payload files are not beside this copy.";
                break;

            case Stage.UninstallConfirm:
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.Content = "Cancel";
                CancelBtn.IsEnabled = true;
                PrimaryActionBtn.Visibility = Visibility.Visible;
                PrimaryActionBtn.IsEnabled = true;
                PrimaryActionIcon.SetResourceReference(PathShape.DataProperty, "GeoTrash");
                PrimaryActionText.Text = "Uninstall Tether";
                FooterHintText.Text = "Running Tether will be stopped before files are removed.";
                break;

            case Stage.Progress:
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.Content = "Cancel";
                CancelBtn.IsEnabled = true;
                PrimaryActionBtn.Visibility = Visibility.Collapsed;
                FooterHintText.Text = "Please wait while Tether Setup completes...";
                break;

            case Stage.Complete:
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.Content = "Close";
                CancelBtn.IsEnabled = true;
                bool canLaunch = !_lastWasUninstall && !string.IsNullOrWhiteSpace(_installedExe) && File.Exists(_installedExe);
                PrimaryActionBtn.Visibility = canLaunch ? Visibility.Visible : Visibility.Collapsed;
                PrimaryActionBtn.IsEnabled = canLaunch;
                PrimaryActionIcon.SetResourceReference(PathShape.DataProperty, "GeoPlay");
                PrimaryActionText.Text = "Launch Tether";
                FooterHintText.Text = canLaunch ? _installedExe! : "Setup finished.";
                break;
        }

        if (animate)
        {
            var move = ViewHost.RenderTransform as TranslateTransform ?? new TranslateTransform();
            ViewHost.RenderTransform = move;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ViewHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        }
    }

    private void BuildProgressChecklist(string[] labels)
    {
        ProgressStepsPanel.Children.Clear();
        _stepRows.Clear();

        foreach (string label in labels)
        {
            var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
            var dot = new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            dot.SetResourceReference(Border.BackgroundProperty, "TetherTrackBrush");

            var text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");

            row.Children.Add(dot);
            row.Children.Add(text);
            ProgressStepsPanel.Children.Add(row);
            _stepRows.Add((dot, text));
        }
    }

    private void ApplyProgress(SetupProgress p)
    {
        ProgressStageText.Text = p.Title.ToUpperInvariant();
        ProgressDetail.Text = p.Detail;
        ProgressPctText.Text = p.Percent + "%";

        double trackWidth = ProgressTrack.ActualWidth > 0 ? ProgressTrack.ActualWidth : 540;
        ProgressFill.Width = Math.Max(0, trackWidth * Math.Clamp(p.Percent, 0, 100) / 100.0);

        for (int i = 0; i < _stepRows.Count; i++)
        {
            var (dot, lbl) = _stepRows[i];
            if (i < p.StepIndex || p.Percent >= 100)
            {
                dot.SetResourceReference(Border.BackgroundProperty, "TetherOkBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
            }
            else if (i == p.StepIndex)
            {
                dot.SetResourceReference(Border.BackgroundProperty, "TetherAccentBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
            }
            else
            {
                dot.SetResourceReference(Border.BackgroundProperty, "TetherTrackBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
            }
        }
    }

    private async Task StartInstallAsync()
    {
        string targetDir = InstallDirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            FooterHintText.Text = "Choose a valid install folder first.";
            return;
        }

        long free = SetupEngine.GetFreeBytes(targetDir);
        if (free >= 0 && _payloadBytes > 0 && free < _payloadBytes + 16 * 1024 * 1024)
        {
            FooterHintText.Text = "Not enough free disk space on the selected drive.";
            return;
        }

        _lastWasUninstall = false;
        ProgressTitle.Text = _detected.IsInstalled ? "Updating Tether 1.0" : "Installing Tether 1.0";
        BuildProgressChecklist(new[]
        {
            "Stop any running Tether process",
            "Install Tether 1.0 and bundled companion assets",
            "Create Windows shortcuts & Installed Apps entry",
            "Configure local-network Windows Firewall rules",
            "Finish optional actions",
        });
        ShowStage(Stage.Progress, animate: true);

        var options = new SetupOptions
        {
            SourceDir = _cli.SourceDir,
            InstallDir = targetDir,
            CreateDesktopShortcut = OptDesktop.IsChecked == true,
            CreateStartMenuShortcut = OptStartMenu.IsChecked == true,
            StartWithWindows = OptStartup.IsChecked == true,
            ConfigureFirewall = OptFirewall.IsChecked == true,
            OpenMicDriverSetup = OptDriver.IsChecked == true,
            PushTabletApk = OptPushTablet.IsChecked == true,
        };

        _work?.Dispose();
        _work = new CancellationTokenSource();
        var progress = new Progress<SetupProgress>(ApplyProgress);

        SetupResult result;
        try
        {
            result = await SetupEngine.InstallAsync(options, progress, _work.Token);
        }
        catch (OperationCanceledException)
        {
            result = new SetupResult(false, "Installation was cancelled.", new[] { "No launch was performed." }, null);
        }
        catch (Exception ex)
        {
            result = new SetupResult(false, "Installation failed: " + ex.Message, new[] { ex.Message }, null);
        }

        ShowComplete(result);
    }

    private async Task StartUninstallAsync()
    {
        string targetDir = InstallDirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir)) targetDir = _detected.InstalledPath ?? SetupEngine.DefaultInstallDir;

        _lastWasUninstall = true;
        ProgressTitle.Text = "Uninstalling Tether";
        BuildProgressChecklist(new[]
        {
            "Stop any running Tether process",
            "Remove Windows shortcuts & startup entry",
            "Delete Tether program files",
            "Complete removal",
        });
        ShowStage(Stage.Progress, animate: true);

        _work?.Dispose();
        _work = new CancellationTokenSource();
        var progress = new Progress<SetupProgress>(ApplyProgress);

        SetupResult result;
        try
        {
            result = await SetupEngine.UninstallAsync(targetDir, OptRemoveData.IsChecked == true, progress, _work.Token);
        }
        catch (Exception ex)
        {
            result = new SetupResult(false, "Uninstall failed: " + ex.Message, new[] { ex.Message }, null);
        }

        ShowComplete(result);
    }

    private void ShowComplete(SetupResult result)
    {
        _installedExe = result.InstalledExe;
        DoneTitle.Text = result.Success
            ? (_lastWasUninstall ? "Tether was removed" : "Tether 1.0 is ready")
            : "Setup did not finish";
        DoneSubtitle.Text = result.Summary;

        DoneBadge.SetResourceReference(Border.BackgroundProperty, result.Success ? "TetherOkSoftBrush" : "TetherRedSoftBrush");
        DoneBadgeIcon.SetResourceReference(PathShape.DataProperty, result.Success ? "GeoCheck" : "GeoCircleAlert");
        DoneBadgeIcon.SetResourceReference(PathShape.StrokeProperty, result.Success ? "TetherOkBrush" : "TetherBadBrush");

        DoneNotesPanel.Children.Clear();
        foreach (string note in result.Notes)
        {
            var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 6, 9, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            dot.SetResourceReference(Border.BackgroundProperty, result.Success ? "TetherOkBrush" : "TetherWarnBrush");

            var text = new TextBlock
            {
                Text = note,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
            row.Children.Add(dot);
            row.Children.Add(text);
            DoneNotesPanel.Children.Add(row);
        }

        ShowStage(Stage.Complete, animate: true);
    }

    private void UpdateSpaceLabel()
    {
        string dir = InstallDirBox.Text.Trim();
        long free = SetupEngine.GetFreeBytes(dir);
        string req = _payloadBytes > 0 ? SetupEngine.FormatBytes(_payloadBytes) : "~155 MB";
        SpaceInfoText.Text = "Required: " + req + "   ·   Available on drive: " + SetupEngine.FormatBytes(free);
    }

    private void BringToForeground()
    {
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, 1); // SW_SHOWNORMAL
                // Briefly raise to topmost and drop back so the window always paints
                // above Explorer / browsers even if the bootstrapper took >2s to unpack.
                SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040); // HWND_TOPMOST | NOSIZE | NOMOVE | SHOWWINDOW
                SwitchToThisWindow(hwnd, true);

                IntPtr fg = GetForegroundWindow();
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
                uint curThread = GetCurrentThreadId();
                bool attached = fgThread != 0 && fgThread != curThread && AttachThreadInput(fgThread, curThread, true);
                try
                {
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attached) AttachThreadInput(fgThread, curThread, false);
                }

                SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040); // HWND_NOTOPMOST
            }

            Topmost = true;
            Activate();
            Focus();
            Topmost = false;
        }
        catch
        {
            // Best-effort foreground promotion.
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    // ----- Event Handlers ----------------------------------------------------

    private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void ThemeLight_Click(object sender, RoutedEventArgs e) => App.SetTheme(SetupThemeMode.Light);
    private void ThemeDark_Click(object sender, RoutedEventArgs e) => App.SetTheme(SetupThemeMode.Dark);
    private void ThemeSystem_Click(object sender, RoutedEventArgs e) => App.SetTheme(SetupThemeMode.System);
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Cancel_Click(sender, e);

    private void InstallDirBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateSpaceLabel();

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Choose where to install Tether",
            SelectedPath = Directory.Exists(InstallDirBox.Text) ? InstallDirBox.Text : SetupEngine.DefaultInstallDir,
            ShowNewFolderButton = true,
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            string picked = dialog.SelectedPath.TrimEnd('\\');
            if (!picked.EndsWith("\\Tether", StringComparison.OrdinalIgnoreCase))
            {
                picked = Path.Combine(picked, "Tether");
            }
            InstallDirBox.Text = picked;
        }
    }

    private void EnterUninstallMode_Click(object sender, RoutedEventArgs e) =>
        ShowStage(Stage.UninstallConfirm, animate: true);

    private void BackToCustomize_Click(object sender, RoutedEventArgs e) =>
        ShowStage(Stage.Customize, animate: true);

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Progress)
        {
            CancelBtn.IsEnabled = false;
            try { _work?.Cancel(); } catch { }
            return;
        }
        Close();
    }

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Customize)
        {
            await StartInstallAsync();
        }
        else if (_stage == Stage.UninstallConfirm)
        {
            await StartUninstallAsync();
        }
        else if (_stage == Stage.Complete && !string.IsNullOrWhiteSpace(_installedExe) && File.Exists(_installedExe))
        {
            try
            {
                Process.Start(new ProcessStartInfo(_installedExe)
                {
                    WorkingDirectory = Path.GetDirectoryName(_installedExe) ?? "",
                    UseShellExecute = true,
                });
            }
            catch { }
            Close();
        }
    }
}
