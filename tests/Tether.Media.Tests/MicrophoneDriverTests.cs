using System;
using System.Collections.Generic;
using System.IO;
using Tether.App.Setup;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the one-time microphone setup: Tether carries the original
/// VB-CABLE package and unpacks it unchanged, then points at the official
/// setup. The checks never start the installer and never touch the network.
/// </summary>
public static class MicrophoneDriverTests
{
    /// <summary>The checks of this class, in the order they run.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the microphone driver package ships with the app", PackageShips),
        ("the driver package unpacks beside the official setup", UnpacksTheSetup),
        ("the setup is not started by Tether itself", SetupIsLeftToThePerson),
    };

    private static void PackageShips()
    {
        string? package = MicrophoneDriver.PackagePath;

        Assert(package is not null, "the package should be found beside the app or in tools");
        Assert(File.Exists(package), "the package should exist: " + package);
        Assert(package!.EndsWith(MicrophoneDriver.PackageName, StringComparison.OrdinalIgnoreCase),
            "the package should be " + MicrophoneDriver.PackageName + ", was " + package);
    }

    private static void UnpacksTheSetup()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tether-driver-test-" + Guid.NewGuid().ToString("N"));

        try
        {
            (bool ok, string message, string? setup) = MicrophoneDriver.Prepare(folder);

            Assert(ok, "the package should unpack: " + message);
            Assert(setup is not null && File.Exists(setup), "the setup should be on disk: " + setup);
            Assert(File.Exists(Path.Combine(folder, "readme.txt")),
                "the whole unchanged package should be unpacked, not only the setup");
            Assert(File.Exists(Path.Combine(folder, "vbaudio_cable64_win7.sys")),
                "the signed driver files should be beside the setup");

            // A second call reuses the folder instead of failing on it.
            (bool again, string againMessage, string? againSetup) = MicrophoneDriver.Prepare(folder);
            Assert(again, "unpacking twice should succeed: " + againMessage);
            Assert(againSetup == setup, "the second call should find the same setup");
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A leftover test folder is harmless.
            }
        }
    }

    private static void SetupIsLeftToThePerson()
    {
        string source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "Tether.App", "Setup", "MicrophoneDriver.cs"));

        Assert(!source.Contains("Verb = \"runas\"", StringComparison.Ordinal),
            "Tether must not raise the administrator prompt for a third-party installer");
        Assert(source.Contains("VBCABLE_Setup_x64.exe", StringComparison.Ordinal),
            "the official 64-bit setup should be the one that is pointed at");
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Tether.slnx"))) return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException("repository root not found above " + AppContext.BaseDirectory);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
