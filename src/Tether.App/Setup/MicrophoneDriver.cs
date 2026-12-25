using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace Tether.App.Setup;

/// <summary>
/// The one-time setup of a virtual audio cable, so the tablet microphone can
/// appear to every program as a normal recording device.
/// </summary>
/// <remarks>
/// <para>Windows has no built-in way for a program to invent a microphone; a
/// signed kernel driver is the only route. Tether carries the original
/// VB-CABLE package, whose licence allows it to be copied and given away as
/// is, but not to be installed silently by another program. So the card
/// unpacks the unchanged package and opens it in Explorer: the person runs the
/// official setup as administrator, restarts Windows once, and Tether then
/// finds the cable by itself.</para>
/// <para>Nothing here touches the network: the package is beside the app and
/// is only unpacked into the local profile.</para>
/// </remarks>
public static class MicrophoneDriver
{
    /// <summary>The name of the package that ships beside the app.</summary>
    public const string PackageName = "VBCABLE_Driver_Pack43.zip";

    /// <summary>The setup the 64-bit Windows runs; the package also carries a 32-bit one.</summary>
    public const string SetupName = "VBCABLE_Setup_x64.exe";

    /// <summary>The original package, beside the app or in the repository tools folder.</summary>
    public static string? PackagePath
    {
        get
        {
            string beside = Path.Combine(AppContext.BaseDirectory, "driver", PackageName);
            if (File.Exists(beside)) return beside;

            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null)
            {
                string inTools = Path.Combine(folder.FullName, "tools", "driver", PackageName);
                if (File.Exists(inTools)) return inTools;
                folder = folder.Parent;
            }

            return null;
        }
    }

    /// <summary>The folder the package is unpacked into.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tether",
        "driver",
        "VBCABLE");

    /// <summary>
    /// Unpacks the unchanged package into <paramref name="folder"/> and says
    /// where the setup is. Doing it twice reuses the files.
    /// </summary>
    /// <param name="folder">Where to unpack; the local profile by default.</param>
    /// <returns>True and the setup path, or false and the reason.</returns>
    public static (bool Ok, string Message, string? SetupPath) Prepare(string? folder = null)
    {
        string package = PackagePath ?? "";
        if (package.Length == 0 || !File.Exists(package))
        {
            return (false, "The microphone driver package is missing beside Tether.", null);
        }

        string target = folder ?? DefaultFolder;
        string setup = Path.Combine(target, SetupName);

        try
        {
            if (!File.Exists(setup))
            {
                Directory.CreateDirectory(target);
                ZipFile.ExtractToDirectory(package, target, overwriteFiles: true);
            }

            return File.Exists(setup)
                ? (true, "The microphone driver is ready to install.", setup)
                : (false, "The driver package does not contain " + SetupName + ".", null);
        }
        catch (Exception ex)
        {
            return (false, "The driver package could not be unpacked: " + ex.Message, null);
        }
    }

    /// <summary>
    /// Unpacks the package and shows the official setup in Explorer, selected,
    /// so the person starts it with the administrator token it needs.
    /// </summary>
    /// <returns>True and what to do next, or false and the reason.</returns>
    public static (bool Ok, string Message) Open()
    {
        (bool ok, string message, string? setup) = Prepare();
        if (!ok || setup is null) return (false, message);

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + setup + "\"",
                UseShellExecute = true,
            });

            return (true,
                "Run VBCABLE_Setup_x64.exe as administrator, then restart Windows. "
                + "Tether finds CABLE Input after the restart.");
        }
        catch (Exception ex)
        {
            return (false, "The driver folder could not be opened: " + ex.Message);
        }
    }
}
