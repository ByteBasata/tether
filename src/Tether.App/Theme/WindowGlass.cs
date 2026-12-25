using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tether.App.Theme;

/// <summary>
/// Puts the real Windows acrylic material behind the Tether window, so the
/// shell reads as one sheet of smoked glass instead of a flat dark rectangle.
/// </summary>
/// <remarks>
/// <para>Windows 11 22H2 and newer expose the system backdrop through
/// <c>DwmSetWindowAttribute</c>. Older Windows 11 builds and Windows 10 use
/// the accent blur behind the same extended frame. Both paths are optional:
/// when neither is available the window keeps its own translucent dark fill
/// and simply looks solid.</para>
/// <para>The window itself must stay transparent; every surface on top of it
/// is a translucent brush, so the blur shows through the shell and the cards
/// without a layered window or a software compositor.</para>
/// </remarks>
internal static class WindowGlass
{
    /// <summary>Applies the best material the running Windows offers.</summary>
    /// <param name="window">The shell window.</param>
    /// <param name="dark">True for the night palette, false for the day one.</param>
    public static void Apply(Window window, bool dark)
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            // The frame reaches the whole client area, which is what lets the
            // system material show behind the WPF drawing.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(handle, ref margins);

            // A title bar that matches the palette, and the rounded corner the
            // shell draws.
            int darkTitle = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref darkTitle, sizeof(int));
            int round = 2;
            DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));

            // The system draws a light 1px frame around the rounded window.
            // DWMWA_COLOR_NONE removes it, so the glass edge meets the desktop
            // without a bright line the shell never asked for.
            int noBorder = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(handle, 34, ref noBorder, sizeof(int));

            // 3 is the transient-window material (acrylic), the right one for
            // a small utility window; 2 would be the calmer Mica.
            int backdrop = 3;
            int result = DwmSetWindowAttribute(handle, 38, ref backdrop, sizeof(int));
            if (result != 0)
            {
                // Before the system backdrop existed, the accent blur did the
                // same job; it is also the fallback on Windows 10.
                TryAccentBlur(handle, dark);
            }
        }
        catch (Exception)
        {
            // Glass is a finish, never a requirement: the window still opens.
        }
    }

    private static void TryAccentBlur(IntPtr handle, bool dark)
    {
        var accent = new AccentPolicy
        {
            AccentState = 4, // ACCENT_ENABLE_ACRYLICBLURBEHIND
            GradientColor = unchecked((int)(dark ? 0xCC1C1C1E : 0xCCF4F1F6)),
        };

        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr policy = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, policy, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = 19, // WCA_ACCENT_POLICY
                Data = policy,
                SizeOfData = size,
            };
            SetWindowCompositionAttribute(handle, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(policy);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);
}
