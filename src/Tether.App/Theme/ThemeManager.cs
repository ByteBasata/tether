using System;
using System.Windows;
using Microsoft.Win32;
using Tether.Core.Media;
using Application = System.Windows.Application;

namespace Tether.App.Theme;

/// <summary>What the person picked: follow Windows, or hold one mode.</summary>
public enum ThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>The appearance file next to the media settings.</summary>
public sealed class ThemeSettings
{
    /// <summary><c>system</c>, <c>light</c> or <c>dark</c>.</summary>
    public string Mode { get; set; } = "system";
}

/// <summary>
/// Swaps the colour palette under the running app. Every style in
/// <c>TetherTokens.xaml</c> reads its colour through <c>DynamicResource</c>, so
/// replacing the first merged dictionary restyles the window, the cards and the
/// controls without rebuilding a single one of them.
/// </summary>
public static class ThemeManager
{
    private static readonly Uri LightPalette = new("Theme/Palette.Light.xaml", UriKind.Relative);
    private static readonly Uri DarkPalette = new("Theme/Palette.Dark.xaml", UriKind.Relative);

    private static MediaStore? _store;
    private static bool _watching;

    /// <summary>The mode the person picked.</summary>
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;

    /// <summary>True when the palette on screen is the dark one.</summary>
    public static bool IsDark => Resolve(Mode) == ThemeMode.Dark;

    /// <summary>Raised after the palette changed, so windows can repaint their frame.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Reads the saved mode, paints it and starts following Windows when the
    /// mode is <see cref="ThemeMode.System"/>. Called once, before the window
    /// is built, so the first frame is already the right colour.
    /// </summary>
    public static void Initialize(MediaStore store)
    {
        _store = store;
        Mode = Parse(store.Read<ThemeSettings>("appearance.json").Mode);
        ApplyPalette();

        if (_watching) return;
        _watching = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Stops listening to Windows theme changes when the process exits.</summary>
    public static void Shutdown()
    {
        if (!_watching) return;
        _watching = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    /// <summary>Picks a mode, saves it and paints it at once.</summary>
    public static void SetMode(ThemeMode mode)
    {
        if (Mode == mode && _store is not null) return;

        Mode = mode;
        try { _store?.Write("appearance.json", new ThemeSettings { Mode = Name(mode) }); }
        catch (Exception)
        {
            // A read-only profile still gets the colour for this session.
        }

        ApplyPalette();
    }

    private static void ApplyPalette()
    {
        Application? app = Application.Current;
        if (app is null) return;

        var palette = new ResourceDictionary { Source = IsDark ? DarkPalette : LightPalette };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = palette;
        else merged.Add(palette);

        try { Changed?.Invoke(); }
        catch (Exception)
        {
            // A listener that throws must not leave the app unpainted.
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color) return;
        if (Mode != ThemeMode.System) return;

        Application? app = Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke((Action)ApplyPalette);
    }

    private static ThemeMode Resolve(ThemeMode mode) =>
        mode == ThemeMode.System ? (SystemIsDark() ? ThemeMode.Dark : ThemeMode.Light) : mode;

    private static bool SystemIsDark()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception)
        {
            // A locked-down registry keeps the product's own night mode.
            return true;
        }
    }

    private static ThemeMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeMode.Light,
        "dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    private static string Name(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "light",
        ThemeMode.Dark => "dark",
        _ => "system",
    };
}
