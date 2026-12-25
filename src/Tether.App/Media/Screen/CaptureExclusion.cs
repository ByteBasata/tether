using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tether.App.Media.Screen;

/// <summary>
/// Keeps a Tether window out of the desktop picture Tether captures.
/// </summary>
/// <remarks>
/// Without this, the live preview and the tablet show the Tether window,
/// which shows the preview, and so on. The window stays fully visible on the
/// monitor; only screen capture APIs skip it.
/// </remarks>
internal static class CaptureExclusion
{
    // WDA_EXCLUDEFROMCAPTURE: the window is drawn on the monitor but left out
    // of BitBlt, PrintWindow and every other screen capture path.
    private const uint ExcludeFromCapture = 0x00000011;

    /// <summary>Hides the window from every screen capture, if Windows allows it.</summary>
    public static void Apply(Window window)
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            SetWindowDisplayAffinity(handle, ExcludeFromCapture);
        }
        catch (Exception)
        {
            // An older Windows without the flag still streams; the preview
            // may mirror Tether, which is worse than nothing but not fatal.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
