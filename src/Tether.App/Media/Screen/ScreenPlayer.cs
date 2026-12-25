namespace Tether.App.Media.Screen;

using Tether.Core.Media;

/// <summary>
/// The page a tablet opens to watch the PC screen. It is the one player page
/// of Tether: the live picture from <c>/stream</c> fills the screen and the PC
/// sound from <c>/audio/stream</c> plays in the same tab.
/// </summary>
/// <remarks>
/// The page is defined once, in <see cref="PlayerPage"/>, so the screen route
/// and the sound route can never serve two different pages. The picture itself
/// is a plain <c>img</c> element that the browser fills with the multipart
/// JPEG stream; no plugin and no installed app is needed.
/// </remarks>
public static class ScreenPlayer
{
    /// <summary>The complete page the tablet opens.</summary>
    public const string Html = PlayerPage.Html;

    /// <summary>
    /// The <c>&lt;img&gt;</c> element that shows the live picture, on its own.
    /// The page embeds exactly this markup, so the helper and the page can
    /// never drift apart.
    /// </summary>
    public static string ImageMarkup => PlayerPage.ImageMarkup;
}
