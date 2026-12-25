using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tether.App.Theme;
using Tether.Core.Media;

namespace Tether.App;

/// <summary>One Tether at a time; closing the window leaves it streaming in the tray.</summary>
public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    private static EventWaitHandle? _showSignal;
    private static RegisteredWaitHandle? _showWait;
    private static MainWindow? _window;

    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "tether_debug.log");
    private static readonly string OldLogFile = Path.Combine(Path.GetTempPath(), "tether_debug.old.log");
    private const long MaxLogBytes = 1024 * 1024;
    private static readonly object LogLock = new();

    public static void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [PID {Environment.ProcessId}] {message}";
        try
        {
            lock (LogLock)
            {
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > MaxLogBytes)
                {
                    File.Move(LogFile, OldLogFile, overwrite: true);
                }

                File.AppendAllText(LogFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging is a diagnostic aid, never a reason to fail.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Log($"OnStartup. Args: {string.Join(" ", e.Args)}");

        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log($"UnhandledException: {ev.ExceptionObject}");
        DispatcherUnhandledException += (_, ev) =>
        {
            Log($"DispatcherUnhandledException: {ev.Exception}");
            ev.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log($"UnobservedTaskException: {ev.Exception}");
            ev.SetObserved();
        };
        SessionEnding += (_, _) =>
        {
            if (_window is not null) _window.ExitFromShell();
            else Shutdown();
        };

        // The firewall is part of the app, not of an installer: a non elevated
        // Tether starts this same program with the administrator token, this
        // short path writes the rules and leaves again.
        var firewallIndex = Array.FindIndex(e.Args, a =>
            string.Equals(a, "--firewall", StringComparison.OrdinalIgnoreCase));
        if (firewallIndex >= 0)
        {
            var devicePort = MediaFirewall.DefaultDevicePort;
            if (firewallIndex + 1 < e.Args.Length &&
                int.TryParse(e.Args[firewallIndex + 1], out var parsedPort) &&
                parsedPort is >= 1 and <= 65535)
            {
                devicePort = parsedPort;
            }

            var result = MediaFirewall
                .EnsureAsync(MediaFirewall.DefaultScreenPort, devicePort)
                .GetAwaiter()
                .GetResult();
            Log("Firewall helper: " + result.Message);
            Shutdown(result.Success ? 0 : 1);
            return;
        }

        if (!ClaimSingleInstance()) return;

        // The palette is picked before the window exists, so the first frame is
        // already in the saved colour instead of flashing the night one.
        try
        {
            ThemeManager.Initialize(new MediaStore());
            Log("Theme ready: " + ThemeManager.Mode);
        }
        catch (Exception ex)
        {
            Log("Theme could not start: " + ex);
        }

        _window = new MainWindow();
        MainWindow = _window;
        _window.Show();

        var shotIndex = Array.FindIndex(e.Args, a =>
            string.Equals(a, "--screenshot", StringComparison.OrdinalIgnoreCase));
        if (Array.Exists(e.Args, a => string.Equals(a, "--tab", StringComparison.OrdinalIgnoreCase) &&
                                      Array.IndexOf(e.Args, a) + 1 < e.Args.Length &&
                                      string.Equals(e.Args[Array.IndexOf(e.Args, a) + 1], "device", StringComparison.OrdinalIgnoreCase)))
        {
            _window?.ShowDeviceTab();
        }
        if (shotIndex >= 0)
        {
            var path = shotIndex + 1 < e.Args.Length
                ? e.Args[shotIndex + 1]
                : Path.Combine(Path.GetTempPath(), "opencode", "tether_screenshot.png");
            _ = CaptureWhenReadyAsync(path);
        }
    }

    private bool ClaimSingleInstance()
    {
        _mutex = new Mutex(true, @"Local\Tether.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(@"Local\Tether.Show");
                signal.Set();
            }
            catch
            {
                // The other instance is on its way out; this launch still ends.
            }
            Shutdown();
            return false;
        }

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Tether.Show");
        _showWait = ThreadPool.RegisterWaitForSingleObject(
            _showSignal,
            (_, _) => Dispatcher.BeginInvoke((Action)(() =>
            {
                _window?.BringToFront();
            })),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        return true;
    }

    private async System.Threading.Tasks.Task CaptureWhenReadyAsync(string path)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(3200);
            if (_window is null) return;
            await Dispatcher.InvokeAsync(() =>
            {
                var width = (int)Math.Max(_window.ActualWidth, 1200);
                var height = (int)Math.Max(_window.ActualHeight, 800);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(_window);

                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(path);
                encoder.Save(stream);
                Log($"Screenshot written to {path}");
            });
        }
        catch (Exception ex)
        {
            Log($"Screenshot failed: {ex}");
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (_window is not null) _window.ExitFromShell();
                else Shutdown();
            });
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _window?.DisposeForExit();
        ThemeManager.Shutdown();
        _showWait?.Unregister(null);
        _showSignal?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
