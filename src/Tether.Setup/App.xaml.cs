using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Tether.Setup;

public enum SetupThemeMode
{
    System,
    Light,
    Dark,
}

public partial class App : System.Windows.Application
{
    private static readonly Uri LightPalette = new("Theme/Palette.Light.xaml", UriKind.Relative);
    private static readonly Uri DarkPalette = new("Theme/Palette.Dark.xaml", UriKind.Relative);

    public static SetupThemeMode CurrentTheme { get; private set; } = SetupThemeMode.System;
    public static bool IsDark => CurrentTheme == SetupThemeMode.Dark || (CurrentTheme == SetupThemeMode.System && SystemIsDark());
    public static event Action? ThemeChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var cli = SetupCli.Parse(e.Args);
        SetTheme(cli.ThemeOverride ?? SetupThemeMode.System);

        if (cli.Silent)
        {
            RunSilentAsync(cli);
            return;
        }

        var window = new SetupWindow(cli);
        MainWindow = window;
        window.WindowState = WindowState.Normal;
        window.Closed += (_, _) => Shutdown();
        window.Show();
        window.Activate();

        if (!string.IsNullOrWhiteSpace(cli.ScreenshotPath))
        {
            _ = CaptureScreenshotAsync(window, cli.ScreenshotPath);
        }
    }

    public static void SetTheme(SetupThemeMode mode)
    {
        CurrentTheme = mode;
        var app = Current;
        if (app is null) return;

        var palette = new ResourceDictionary { Source = IsDark ? DarkPalette : LightPalette };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = palette;
        else merged.Add(palette);

        ThemeChanged?.Invoke();
    }

    private static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return true;
        }
    }

    private async void RunSilentAsync(SetupCli cli)
    {
        try
        {
            var probe = SetupEngine.Detect(cli.SourceDir);
            if (cli.Uninstall)
            {
                string target = !string.IsNullOrWhiteSpace(cli.InstallDir)
                    ? cli.InstallDir
                    : (probe.InstalledPath ?? SetupEngine.DefaultInstallDir);
                var result = await SetupEngine.UninstallAsync(target, cli.RemoveData, null, CancellationToken.None);
                Shutdown(result.Success ? 0 : 1);
                return;
            }

            var options = new SetupOptions
            {
                SourceDir = cli.SourceDir,
                InstallDir = !string.IsNullOrWhiteSpace(cli.InstallDir)
                    ? cli.InstallDir
                    : (probe.InstalledPath ?? SetupEngine.DefaultInstallDir),
                CreateDesktopShortcut = !cli.NoDesktop,
                CreateStartMenuShortcut = !cli.NoStartMenu,
                StartWithWindows = cli.StartWithWindows,
                ConfigureFirewall = !cli.NoFirewall,
                OpenMicDriverSetup = false,
                PushTabletApk = false,
            };

            var outcome = await SetupEngine.InstallAsync(options, null, CancellationToken.None);
            Shutdown(outcome.Success ? 0 : 1);
        }
        catch
        {
            Shutdown(1);
        }
    }

    private async System.Threading.Tasks.Task CaptureScreenshotAsync(Window window, string path)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(900);
            await Dispatcher.InvokeAsync(() =>
            {
                int width = (int)Math.Ceiling(window.ActualWidth);
                int height = (int)Math.Ceiling(window.ActualHeight);
                if (width <= 0 || height <= 0) return;

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);

                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(path);
                encoder.Save(stream);
            });
        }
        finally
        {
            await Dispatcher.InvokeAsync(Shutdown);
        }
    }
}
