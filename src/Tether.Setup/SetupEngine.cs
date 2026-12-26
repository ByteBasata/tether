using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Tether.Core.Media;

namespace Tether.Setup;

public sealed class SetupCli
{
    public string SourceDir { get; init; } = AppContext.BaseDirectory.TrimEnd('\\', '/');
    public string? InstallDir { get; init; }
    public bool Uninstall { get; init; }
    public bool Silent { get; init; }
    public bool NoDesktop { get; init; }
    public bool NoStartMenu { get; init; }
    public bool StartWithWindows { get; init; }
    public bool NoFirewall { get; init; }
    public bool RemoveData { get; init; }
    public SetupThemeMode? ThemeOverride { get; init; }
    public string? ScreenshotPath { get; init; }

    public static SetupCli Parse(string[] args)
    {
        string source = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string? dir = null;
        bool uninstall = false;
        bool silent = false;
        bool noDesktop = false;
        bool noStartMenu = false;
        bool startup = false;
        bool noFirewall = false;
        bool removeData = false;
        SetupThemeMode? theme = null;
        string? shot = null;

        string? procName = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (string.Equals(procName, "Uninstall", StringComparison.OrdinalIgnoreCase))
        {
            uninstall = true;
        }

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--source", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                source = args[++i].Trim('"').TrimEnd('\\', '/');
            else if ((a.Equals("--dir", StringComparison.OrdinalIgnoreCase) || a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)))
            {
                dir = a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)
                    ? a[3..].Trim('"')
                    : (i + 1 < args.Length ? args[++i].Trim('"') : dir);
            }
            else if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            else if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("--no-desktop", StringComparison.OrdinalIgnoreCase)) noDesktop = true;
            else if (a.Equals("--no-startmenu", StringComparison.OrdinalIgnoreCase)) noStartMenu = true;
            else if (a.Equals("--startup", StringComparison.OrdinalIgnoreCase)) startup = true;
            else if (a.Equals("--no-firewall", StringComparison.OrdinalIgnoreCase)) noFirewall = true;
            else if (a.Equals("--remove-data", StringComparison.OrdinalIgnoreCase)) removeData = true;
            else if (a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                shot = args[++i].Trim('"');
            else if (a.Equals("--theme", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                theme = args[++i].Trim().ToLowerInvariant() switch
                {
                    "light" => SetupThemeMode.Light,
                    "dark" => SetupThemeMode.Dark,
                    _ => SetupThemeMode.System,
                };
            }
        }

        return new SetupCli
        {
            SourceDir = source,
            InstallDir = dir,
            Uninstall = uninstall,
            Silent = silent,
            NoDesktop = noDesktop,
            NoStartMenu = noStartMenu,
            StartWithWindows = startup,
            NoFirewall = noFirewall,
            RemoveData = removeData,
            ThemeOverride = theme,
            ScreenshotPath = shot,
        };
    }
}

public sealed record SetupDetection(
    bool IsInstalled,
    string? InstalledPath,
    string? InstalledVersion,
    bool HasStartupEntry,
    bool HasDesktopShortcut,
    bool HasPayload,
    long PayloadBytes,
    string? SavedTabletHost,
    int SavedTabletPort,
    bool HasTabletApk,
    bool HasMicDriver);

public sealed class SetupOptions
{
    public string SourceDir { get; set; } = "";
    public string InstallDir { get; set; } = SetupEngine.DefaultInstallDir;
    public bool CreateDesktopShortcut { get; set; } = true;
    public bool CreateStartMenuShortcut { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool ConfigureFirewall { get; set; } = true;
    public bool OpenMicDriverSetup { get; set; }
    public bool PushTabletApk { get; set; }
}

public sealed record SetupProgress(int StepIndex, int Percent, string Title, string Detail);

public sealed record SetupResult(bool Success, string Summary, IReadOnlyList<string> Notes, string? InstalledExe);

/// <summary>
/// Full install, update, repair and uninstall engine for Tether on Windows.
/// </summary>
public static class SetupEngine
{
    public const string ProductVersion = "1.0.1";
    public const string DisplayVersion = "1.0.1";
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Tether";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Tether");

    public static SetupDetection Detect(string sourceDir)
    {
        string? installedPath = null;
        string? installedVersion = null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
            if (key?.GetValue("InstallLocation") is string regLoc && !string.IsNullOrWhiteSpace(regLoc))
            {
                installedPath = regLoc.TrimEnd('\\', '/');
            }
            if (key?.GetValue("DisplayVersion") is string regVer && !string.IsNullOrWhiteSpace(regVer))
            {
                installedVersion = regVer.Trim();
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(installedPath) && File.Exists(Path.Combine(DefaultInstallDir, "Tether.exe")))
        {
            installedPath = DefaultInstallDir;
        }

        bool isInstalled = !string.IsNullOrWhiteSpace(installedPath) && File.Exists(Path.Combine(installedPath, "Tether.exe"));
        if (isInstalled && string.IsNullOrWhiteSpace(installedVersion))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(Path.Combine(installedPath!, "Tether.exe"));
                installedVersion = vi.ProductVersion?.Split('+')[0];
            }
            catch { }
        }

        bool hasStartup = false;
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            hasStartup = run?.GetValue("Tether") is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch { }

        string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Tether.lnk");
        bool hasDesktop = File.Exists(desktopLnk);

        bool hasPayload = Directory.Exists(sourceDir) && File.Exists(Path.Combine(sourceDir, "Tether.exe"));
        long payloadBytes = 0;

        string? savedTabletHost = null;
        int savedTabletPort = 5555;
        try
        {
            var opts = new MediaStore().Load();
            if (!string.IsNullOrWhiteSpace(opts.DeviceHost))
            {
                savedTabletHost = opts.DeviceHost;
                savedTabletPort = opts.DevicePort;
            }
        }
        catch { }

        bool hasApk = File.Exists(Path.Combine(sourceDir, "tether-tablet.apk"));
        bool hasDriver = File.Exists(Path.Combine(sourceDir, "driver", "VBCABLE_Driver_Pack43.zip"));

        return new SetupDetection(
            isInstalled,
            installedPath,
            installedVersion,
            hasStartup,
            hasDesktop,
            hasPayload,
            payloadBytes,
            savedTabletHost,
            savedTabletPort,
            hasApk,
            hasDriver);
    }

    public static long MeasurePayloadBytes(string sourceDir)
    {
        if (!Directory.Exists(sourceDir)) return 0;
        try
        {
            return Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch
        {
            return 0;
        }
    }

    public static long GetFreeBytes(string targetDir)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(targetDir));
            if (string.IsNullOrWhiteSpace(root)) return -1;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return -1;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "Unknown";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.1", CultureInfo.InvariantCulture) + " GB";
    }

    public static async Task<SetupResult> InstallAsync(
        SetupOptions options,
        IProgress<SetupProgress>? progress,
        CancellationToken token)
    {
        var notes = new List<string>();
        string targetDir = Path.GetFullPath(options.InstallDir.Trim());
        string sourceDir = Path.GetFullPath(options.SourceDir.Trim());

        if (!Directory.Exists(sourceDir) || !File.Exists(Path.Combine(sourceDir, "Tether.exe")))
        {
            return new SetupResult(false, "Installer payload not found beside setup.", notes, null);
        }

        // 1. Stop any running Tether instances cleanly.
        progress?.Report(new SetupProgress(0, 5, "Stopping Tether", "Checking for a running Tether process..."));
        await StopRunningTetherAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // 2. Copy payload files (including TetherSetupUI so Windows Uninstall uses Tether's own UI!).
        progress?.Report(new SetupProgress(1, 10, "Copying files", "Preparing " + targetDir));
        Directory.CreateDirectory(targetDir);

        string[] files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
        bool sameDir = string.Equals(sourceDir.TrimEnd('\\'), targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        if (!sameDir)
        {
            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string src = files[i];
                string rel = Path.GetRelativePath(sourceDir, src);
                string dst = Path.Combine(targetDir, rel);

                string? dstParent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrWhiteSpace(dstParent)) Directory.CreateDirectory(dstParent);

                CopyWithRetry(src, dst);

                int pct = 10 + (int)((i + 1) * 65.0 / Math.Max(1, files.Length));
                if (i % 6 == 0 || i == files.Length - 1)
                {
                    progress?.Report(new SetupProgress(1, pct, "Copying files", rel));
                }
            }
        }

        string exePath = Path.Combine(targetDir, "Tether.exe");
        string iconPath = File.Exists(Path.Combine(targetDir, "AppIcon.ico"))
            ? Path.Combine(targetDir, "AppIcon.ico")
            : exePath;
        string uninstallerExe = Path.Combine(targetDir, "TetherSetupUI.exe");
        notes.Add("Installed Tether " + DisplayVersion + " into " + targetDir);

        // 3. Shortcuts, startup & Uninstall registry entry.
        progress?.Report(new SetupProgress(2, 78, "Creating shortcuts", "Registering Tether in Windows..."));
        string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Tether.lnk");
        string startLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Tether.lnk");

        if (options.CreateDesktopShortcut)
        {
            CreateShortcut(desktopLnk, exePath, targetDir, iconPath, "Tether — local screen and sound");
            notes.Add("Desktop shortcut created.");
        }

        if (options.CreateStartMenuShortcut)
        {
            CreateShortcut(startLnk, exePath, targetDir, iconPath, "Tether — local screen and sound");
            notes.Add("Start Menu shortcut created.");
        }

        SetStartupEntry(options.StartWithWindows, exePath);
        if (options.StartWithWindows) notes.Add("Configured Tether to start with Windows.");

        WriteUninstallRegistry(targetDir, exePath, uninstallerExe, files.Sum(f => new FileInfo(f).Length));

        // 4. Windows Firewall rules (optional, graceful if UAC declined).
        if (options.ConfigureFirewall)
        {
            progress?.Report(new SetupProgress(3, 86, "Windows Firewall", "Checking local-network firewall rules..."));
            bool current = await MediaFirewall.AreRulesCurrentAsync(
                MediaFirewall.DefaultScreenPort, MediaFirewall.DefaultDevicePort, token).ConfigureAwait(false);
            if (current)
            {
                notes.Add("Windows Firewall rules are already up to date.");
            }
            else
            {
                bool ok = await RunElevatedFirewallAsync(exePath, token).ConfigureAwait(false);
                notes.Add(ok
                    ? "Windows Firewall configured for port 8099, UDP 8097 and offline block."
                    : "Firewall prompt was skipped — Tether can prompt again on launch.");
            }
        }

        // 5. Optional extras: VB-Cable driver & Tablet APK push.
        progress?.Report(new SetupProgress(4, 94, "Finishing up", "Applying optional setup actions..."));

        if (options.OpenMicDriverSetup)
        {
            string zipPath = Path.Combine(targetDir, "driver", "VBCABLE_Driver_Pack43.zip");
            if (File.Exists(zipPath))
            {
                try
                {
                    string driverDir = Path.Combine(Path.GetTempPath(), "Tether-VBCable");
                    if (Directory.Exists(driverDir)) Directory.Delete(driverDir, recursive: true);
                    ZipFile.ExtractToDirectory(zipPath, driverDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", driverDir) { UseShellExecute = true });
                    notes.Add("Opened VB-Cable virtual microphone driver folder.");
                }
                catch (Exception ex)
                {
                    notes.Add("Could not unpack VB-Cable driver: " + ex.Message);
                }
            }
        }

        if (options.PushTabletApk)
        {
            string apkPath = Path.Combine(targetDir, "tether-tablet.apk");
            var saved = new MediaStore().Load();
            if (File.Exists(apkPath) && !string.IsNullOrWhiteSpace(saved.DeviceHost))
            {
                progress?.Report(new SetupProgress(4, 96, "Updating tablet", "Pushing v" + DisplayVersion + " to " + saved.DeviceHost + "..."));
                await using var adb = new AdbService(saved.DeviceHost, saved.DevicePort);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(25));
                bool pushed = await adb.InstallAsync(apkPath, cts.Token).ConfigureAwait(false);
                notes.Add(pushed
                    ? "Installed Tether v" + DisplayVersion + " on tablet (" + saved.DeviceHost + ")."
                    : "Tablet push skipped: " + (adb.LastError ?? "tablet not reachable over wireless debugging."));
            }
            else
            {
                notes.Add("Tablet push skipped: no saved tablet wireless address yet.");
            }
        }

        progress?.Report(new SetupProgress(4, 100, "Ready", "Tether " + DisplayVersion + " is installed."));
        return new SetupResult(true, "Tether " + DisplayVersion + " is ready to use.", notes, exePath);
    }

    public static async Task<SetupResult> UninstallAsync(
        string installDir,
        bool removeUserData,
        IProgress<SetupProgress>? progress,
        CancellationToken token)
    {
        var notes = new List<string>();
        string targetDir = Path.GetFullPath(installDir.Trim());

        progress?.Report(new SetupProgress(0, 15, "Stopping Tether", "Closing any running Tether instance..."));
        await StopRunningTetherAsync(token).ConfigureAwait(false);

        progress?.Report(new SetupProgress(1, 40, "Removing shortcuts", "Cleaning shortcuts and Windows startup..."));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Tether.lnk"));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Tether.lnk"));
        SetStartupEntry(false, "");
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false); } catch { }
        notes.Add("Removed shortcuts and Windows Installed Apps entry.");

        if (removeUserData)
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tether");
            try
            {
                if (Directory.Exists(appData)) Directory.Delete(appData, recursive: true);
                notes.Add("Removed saved Tether settings.");
            }
            catch (Exception ex)
            {
                notes.Add("Could not remove settings folder: " + ex.Message);
            }
        }
        else
        {
            notes.Add("Saved settings were kept in AppData\\Roaming\\Tether.");
        }

        progress?.Report(new SetupProgress(2, 75, "Removing files", "Deleting " + targetDir));
        bool runningFromTarget = false;
        string? selfPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(selfPath))
        {
            runningFromTarget = Path.GetFullPath(selfPath)
                .StartsWith(targetDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        if (Directory.Exists(targetDir))
        {
            foreach (string file in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
            {
                TryDeleteFile(file);
            }
            foreach (string sub in Directory.GetDirectories(targetDir, "*", SearchOption.AllDirectories).OrderByDescending(s => s.Length))
            {
                try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch { }
            }

            if (runningFromTarget)
            {
                ScheduleSelfCleanup(targetDir);
            }
            else
            {
                try { Directory.Delete(targetDir, recursive: true); } catch { }
            }
        }

        notes.Add("Removed Tether program files.");
        progress?.Report(new SetupProgress(3, 100, "Uninstalled", "Tether has been removed from this PC."));
        return new SetupResult(true, "Tether has been uninstalled.", notes, null);
    }

    private static async Task StopRunningTetherAsync(CancellationToken token)
    {
        var procs = Process.GetProcessesByName("Tether");
        foreach (var p in procs)
        {
            try { p.CloseMainWindow(); } catch { }
        }
        if (procs.Length > 0)
        {
            await Task.Delay(500, token).ConfigureAwait(false);
            foreach (var p in Process.GetProcessesByName("Tether"))
            {
                try
                {
                    if (!p.HasExited) p.Kill(entireProcessTree: true);
                }
                catch { }
                finally { p.Dispose(); }
            }
            await Task.Delay(400, token).ConfigureAwait(false);
        }
        foreach (var p in procs) p.Dispose();
    }

    private static void CopyWithRetry(string source, string destination)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetExe, string workingDir, string iconPath, string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;
        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null) return;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetExe;
        shortcut.WorkingDirectory = workingDir;
        shortcut.IconLocation = iconPath + ",0";
        shortcut.Description = description;
        shortcut.Save();
    }

    private static void SetStartupEntry(bool enabled, string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (enabled) key.SetValue("Tether", "\"" + exePath + "\"", RegistryValueKind.String);
            else key.DeleteValue("Tether", throwOnMissingValue: false);
        }
        catch { }
    }

    private static void WriteUninstallRegistry(string targetDir, string exePath, string uninstallerExe, long totalBytes)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", "Tether");
        key.SetValue("DisplayVersion", ProductVersion);
        key.SetValue("Publisher", "Tether");
        key.SetValue("InstallLocation", targetDir);
        key.SetValue("DisplayIcon", exePath);
        key.SetValue("UninstallString", "\"" + uninstallerExe + "\" --uninstall");
        key.SetValue("QuietUninstallString", "\"" + uninstallerExe + "\" --uninstall --silent");
        key.SetValue("ModifyPath", "\"" + uninstallerExe + "\"");
        key.SetValue("NoModify", 0, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Max(1, totalBytes / 1024), RegistryValueKind.DWord);
    }

    private static async Task<bool> RunElevatedFirewallAsync(string exePath, CancellationToken token)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--firewall " + MediaFirewall.DefaultDevicePort.ToString(CultureInfo.InvariantCulture),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (proc is null) return false;
            await proc.WaitForExitAsync(token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ScheduleSelfCleanup(string targetDir)
    {
        try
        {
            string cmd = $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{targetDir}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false,
            });
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
