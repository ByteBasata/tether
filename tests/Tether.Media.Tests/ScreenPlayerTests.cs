using System;
using System.Collections.Generic;
using Tether.App.Media.Screen;

namespace Tether.Media.Tests;

/// <summary>
/// Checks for the page the tablet opens. The page has to be self contained:
/// it may only talk to the local stream endpoint, it may not need a script
/// tag and it may not pull anything from the internet.
/// </summary>
public static class ScreenPlayerTests
{
    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the page is not empty", () =>
        {
            Check(!string.IsNullOrWhiteSpace(ScreenPlayer.Html), "the page must not be empty");
            Check(ScreenPlayer.Html.Length > 100, "the page should carry a whole document, not a stub");
        }),

        ("the page pulls the picture from the stream endpoint", () =>
        {
            Check(ScreenPlayer.Html.Contains("/stream", StringComparison.Ordinal),
                "the page must reference the /stream endpoint");
        }),

        ("the page shows the picture in an image element", () =>
        {
            Check(ScreenPlayer.Html.Contains("<img", StringComparison.Ordinal),
                "the page must contain an img element");
            Check(ScreenPlayer.Html.Contains("src=\"/stream\"", StringComparison.Ordinal),
                "the image must point at the stream endpoint");
        }),

        ("the page loads nothing from the internet", () =>
        {
            Check(!ScreenPlayer.Html.Contains("http://", StringComparison.OrdinalIgnoreCase),
                "the page must not contain an absolute http url");
            Check(!ScreenPlayer.Html.Contains("https://", StringComparison.OrdinalIgnoreCase),
                "the page must not contain an absolute https url");
            Check(!ScreenPlayer.Html.Contains("//fonts.", StringComparison.OrdinalIgnoreCase),
                "the page must not use an external font");
        }),

        ("the page carries the sound in the same document", () =>
        {
            Check(ScreenPlayer.Html.Contains("<script>", StringComparison.OrdinalIgnoreCase),
                "the one player page carries the inline sound script");
            Check(!ScreenPlayer.Html.Contains("<script src", StringComparison.OrdinalIgnoreCase),
                "the sound script must be inline, never a file from another origin");
            Check(ScreenPlayer.Html.Contains("/audio/stream", StringComparison.Ordinal),
                "the page must pull the PC sound on the same server");
        }),

        ("the page embeds the image markup of the helper", () =>
        {
            Check(!string.IsNullOrWhiteSpace(ScreenPlayer.ImageMarkup),
                "the image markup of the helper must not be empty");
            Check(ScreenPlayer.ImageMarkup.Contains("/stream", StringComparison.Ordinal),
                "the image markup of the helper must point at the stream endpoint");
            Check(ScreenPlayer.Html.Contains(ScreenPlayer.ImageMarkup, StringComparison.Ordinal),
                "the page must contain the image markup of the helper");
            Check(ScreenPlayer.Html.IndexOf(ScreenPlayer.ImageMarkup, StringComparison.Ordinal)
                    == ScreenPlayer.Html.LastIndexOf(ScreenPlayer.ImageMarkup, StringComparison.Ordinal),
                "the image markup of the helper should appear exactly once in the page");
        }),

        ("the page declares the charset and the viewport", () =>
        {
            Check(ScreenPlayer.Html.Contains("charset", StringComparison.OrdinalIgnoreCase),
                "the page must declare a charset");
            Check(ScreenPlayer.Html.Contains("name=\"viewport\"", StringComparison.OrdinalIgnoreCase),
                "the page must declare a viewport meta tag");
        }),

        ("the picture is scaled into the viewport", () =>
        {
            Check(ScreenPlayer.Html.Contains("object-fit", StringComparison.OrdinalIgnoreCase),
                "the page must scale the picture with object-fit");
            Check(ScreenPlayer.Html.Contains("contain", StringComparison.OrdinalIgnoreCase),
                "the picture must keep its aspect ratio");
        }),

        ("the overlay does not block the picture", () =>
        {
            Check(ScreenPlayer.Html.Contains("pointer-events", StringComparison.OrdinalIgnoreCase),
                "the page must switch the pointer events of the overlay off");
            Check(ScreenPlayer.Html.Contains("onload", StringComparison.OrdinalIgnoreCase),
                "the page must hide the hint when the picture arrives");
            Check(ScreenPlayer.Html.Contains("waiting for the PC", StringComparison.OrdinalIgnoreCase),
                "the page must show a hint while the PC is not ready");
        }),

        ("the page unifies light and dark themes and does not tear down healthy mjpeg streams", () =>
        {
            Check(ScreenPlayer.Html.Contains("prefers-color-scheme: light", StringComparison.OrdinalIgnoreCase),
                "the page must support light mode");
            Check(ScreenPlayer.Html.Contains("prefers-reduced-motion", StringComparison.OrdinalIgnoreCase),
                "the page must honour prefers-reduced-motion");
            Check(!ScreenPlayer.Html.Contains("refreshScreen(false)", StringComparison.Ordinal),
                "the page must not run the broken periodic MJPEG teardown timer");
            Check(ScreenPlayer.Html.Contains("blockWakeClick", StringComparison.Ordinal),
                "the page must swallow accidental clicks on the tap that wakes dimmed controls");
            Check(ScreenPlayer.Html.Contains("__tetherSetTheme", StringComparison.Ordinal),
                "the page must support runtime theme sync from the tablet companion");
            Check(ScreenPlayer.Html.Contains("showDashboard", StringComparison.Ordinal),
                "the page must expose a dashboard return action inside the companion app");
            Check(ScreenPlayer.Html.Contains("transparent 60%), var(--bg)", StringComparison.Ordinal),
                "the sound-only backdrop must sit on opaque var(--bg) so the paused image never bleeds through");
            Check(ScreenPlayer.Html.Contains("html.sound-only #screen { visibility: hidden; }", StringComparison.Ordinal),
                "the sound-only state must hide #screen behind the equalizer");
            Check(ScreenPlayer.Html.Contains("html.idle:not(.sound-only)", StringComparison.Ordinal),
                "sound-only mode must keep HUD controls readable instead of dimming them to 0.16");
            Check(ScreenPlayer.Html.Contains("__tetherThemeLocked", StringComparison.Ordinal),
                "the page must apply ?theme= before paint and follow server theme when unlocked");
        }),
        ("the page includes wake, stall, restart, and zero-client auto-recovery watchdogs", () =>
        {
            Check(ScreenPlayer.Html.Contains("__tetherWake", StringComparison.Ordinal),
                "the page must expose __tetherWake for Android screen-on recovery");
            Check(ScreenPlayer.Html.Contains("AbortController", StringComparison.Ordinal),
                "the page must abort stalled fetches instead of leaking WebView's 6-socket pool");
            Check(ScreenPlayer.Html.Contains("zeroClientTicks", StringComparison.Ordinal),
                "the page must detect silently dropped MJPEG streams when clients drops to zero");
            Check(ScreenPlayer.Html.Contains("bootId", StringComparison.Ordinal),
                "the page must detect PC server restarts via bootId");
            Check(ScreenPlayer.Html.Contains("statusInFlight", StringComparison.Ordinal),
                "the page must prevent /status polls from stacking during Wi-Fi drops");
            Check(ScreenPlayer.Html.Contains("resetDeadContext", StringComparison.Ordinal),
                "the page must recreate a closed AudioContext after deep tablet sleep");
            Check(ScreenPlayer.Html.Contains("addEventListener('online'", StringComparison.Ordinal),
                "the page must recover automatically when the network returns online");
            Check(ScreenPlayer.Html.Contains("addEventListener('pageshow'", StringComparison.Ordinal),
                "the page must recover on pageshow");
            Check(ScreenPlayer.Html.Contains("syncPlayPrompt", StringComparison.Ordinal),
                "the page must surface the start button whenever AudioContext is suspended");
            Check(ScreenPlayer.Html.Contains("ctx.onstatechange", StringComparison.Ordinal),
                "the page must react when AudioContext transitions between suspended and running");
            Check(!ScreenPlayer.Html.Contains("if (!started) {\n              start();", StringComparison.Ordinal),
                "non-gesture wake hooks must call tryAutoStart instead of creating a suspended AudioContext");
            Check(ScreenPlayer.Html.Contains("__tetherNativeAudio", StringComparison.Ordinal),
                "the page must accept native AudioTrack level and playing updates");
            Check(ScreenPlayer.Html.Contains("__tetherSyncVolume", StringComparison.Ordinal),
                "the page must sync its volume slider with the native Android player");
            Check(ScreenPlayer.Html.Contains("setAudioVolume", StringComparison.Ordinal),
                "the page must route volume and mute changes to the native Android player");
            Check(ScreenPlayer.Html.Contains("onPcSoundState", StringComparison.Ordinal),
                "the page must notify Android when PC sound toggles while fullscreen");
        }),
    };

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
