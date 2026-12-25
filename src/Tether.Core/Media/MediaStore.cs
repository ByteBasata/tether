using System.Text.Json;

namespace Tether.Core.Media;

/// <summary>Media settings have their own file and folder; router and Windows-tools state stay untouched.</summary>
public sealed class MediaStore
{
    private readonly object _gate = new();

    /// <summary>The folder the media settings file lives in.</summary>
    public string Folder { get; }

    public MediaStore(string? folder = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tether", "Media");
        Directory.CreateDirectory(Folder);
    }

    /// <summary>Reads the media settings and repairs whatever a hand-edited or damaged file may have put there.</summary>
    public MediaOptions Load() => MediaOptions.Normalize(Read<MediaOptions>("media.json"));

    public void Save(MediaOptions options) => Write("media.json", options);

    /// <summary>Repairs a settings object: every port is clamped into the legal range and the host is trimmed.</summary>
    public static MediaOptions Normalize(MediaOptions options) => MediaOptions.Normalize(options);

    public T Read<T>(string name) where T : new()
    {
        lock (_gate)
        {
            var path = Path.Combine(Folder, name);
            if (!File.Exists(path)) return new();
            // Keep an unreadable file for diagnosis instead of silently replacing it.
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new(); }
            catch (JsonException)
            {
                try { File.Copy(path, path + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"), overwrite: true); }
                catch (Exception) { /* best effort backup */ }
                return new();
            }
            catch (IOException)
            {
                return new();
            }
        }
    }

    public void Write<T>(string name, T value)
    {
        lock (_gate)
        {
            var path = Path.Combine(Folder, name);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
    }
}

/// <summary>
/// The media settings as they are stored in <c>media.json</c>. Only the tablet
/// link is configurable: the one HTTP server always runs on
/// <see cref="MediaFirewall.DefaultScreenPort"/> and the sound shares it.
/// </summary>
public sealed class MediaOptions
{
    /// <summary>The tablet's Wi-Fi address used when the cable is not present.</summary>
    public string WifiTabletAddress { get; set; } = "";

    /// <summary>The tablet address the built-in ADB client connects to.</summary>
    public string DeviceHost { get; set; } = "";

    /// <summary>The tablet's <c>adb tcpip</c> port.</summary>
    public int DevicePort { get; set; } = 5555;

    /// <summary>Saved tablet microphone route: <c>off</c>, <c>cable</c> or <c>speakers</c>.</summary>
    public string MicRoute { get; set; } = "off";

    /// <summary>Saved stream quality preset: <c>sharp</c>, <c>balanced</c>, <c>smooth</c>, or <c>low</c>.</summary>
    public string QualityPreset { get; set; } = "balanced";

    /// <summary>Whether touch, keyboard and remote shortcuts from the tablet are allowed.</summary>
    public bool RemoteControlEnabled { get; set; } = true;

    /// <summary>Whether Tether automatically trims JPEG quality during Wi-Fi spikes to keep FPS smooth.</summary>
    public bool AdaptiveQuality { get; set; } = true;

    /// <summary>Whether a 4-6 digit pairing PIN is required on shared/public Wi-Fi networks.</summary>
    public bool RequirePin { get; set; }

    /// <summary>Optional saved 4-6 digit pairing PIN (auto-generated 6-digit PIN when RequirePin is turned on).</summary>
    public string SecurityPin { get; set; } = "";

    /// <summary>Whether signature studio UI micro-sounds play on switches, tabs and actions.</summary>
    public bool UiSoundsEnabled { get; set; } = true;

    /// <summary>Repairs a settings object in place.</summary>
    /// <param name="options">The settings to repair; <c>null</c> gives a fresh set of defaults.</param>
    /// <returns>The same instance, repaired.</returns>
    public static MediaOptions Normalize(MediaOptions? options)
    {
        var result = options ?? new MediaOptions();
        result.DevicePort = result.DevicePort is >= 1 and <= 65535 ? result.DevicePort : 5555;
        result.WifiTabletAddress = (result.WifiTabletAddress ?? "").Trim();
        result.DeviceHost = (result.DeviceHost ?? "").Trim();
        if (result.DeviceHost.Length == 0) result.DeviceHost = result.WifiTabletAddress;
        result.MicRoute = (result.MicRoute ?? "off").Trim().ToLowerInvariant() switch
        {
            "cable" => "cable",
            "speakers" => "speakers",
            _ => "off",
        };
        result.QualityPreset = (result.QualityPreset ?? "balanced").Trim().ToLowerInvariant() switch
        {
            "sharp" => "sharp",
            "smooth" => "smooth",
            "low" => "low",
            _ => "balanced",
        };
        string rawPin = (result.SecurityPin ?? "").Trim();
        var cleanPin = new char[6];
        int digits = 0;
        foreach (char c in rawPin)
        {
            if (c is >= '0' and <= '9' && digits < 6) cleanPin[digits++] = c;
        }
        result.SecurityPin = digits is >= 4 and <= 6 ? new string(cleanPin, 0, digits) : "";
        return result;
    }
}
