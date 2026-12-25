namespace Tether.Core.Media.Audio;

using Tether.Core.Media;

/// <summary>
/// The page the tablet opens to hear the PC. It is the one player page of
/// Tether: the PC sound from <c>/audio/stream</c> plays while the live picture
/// from <c>/stream</c> fills the same tab.
/// </summary>
/// <remarks>
/// The page is defined once, in <see cref="PlayerPage"/>, so the screen route
/// and the sound route can never serve two different pages. Only features an
/// old Android WebView already has are used, and nothing is loaded from the
/// internet, so the tablet needs no internet access at all.
/// </remarks>
public static class BrowserAudioPage
{
    /// <summary>The complete page the tablet opens.</summary>
    public const string Html = PlayerPage.Html;
}
