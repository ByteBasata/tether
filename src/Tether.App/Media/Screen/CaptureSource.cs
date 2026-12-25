using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Tether.App.Media.Screen;

/// <summary>Whether Tether captures a full display monitor or one application window.</summary>
public enum CaptureSourceKind
{
    /// <summary>An entire Windows display monitor.</summary>
    Monitor,

    /// <summary>One specific top-level application window.</summary>
    Window,
}

/// <summary>
/// One selectable capture target shown in both the Desktop picker and the
/// tablet companion's remote source picker.
/// </summary>
public sealed record CaptureSourceItem(
    string Id,
    CaptureSourceKind Kind,
    string Label,
    string Detail,
    int MonitorIndex = 0,
    nint WindowHandle = 0)
{
    /// <summary>The default primary display source.</summary>
    public static CaptureSourceItem PrimaryMonitor { get; } =
        new("monitor:0", CaptureSourceKind.Monitor, "Display 1 (Primary)", "Primary screen", 0, 0);

    /// <summary>Display text used directly by WPF ComboBox items.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// Enumerates connected Windows monitors and visible top-level application
/// windows so the user can share either a specific display or one program
/// without leaking the rest of their desktop.
/// </summary>
public static class CaptureSourceCatalog
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const int DwmwaCloaked = 14;
    private const int DwmwaExtendedFrameBounds = 9;

    /// <summary>Returns all monitors (primary first) followed by visible application windows.</summary>
    public static IReadOnlyList<CaptureSourceItem> ListSources()
    {
        var items = new List<CaptureSourceItem>();
        AddMonitors(items);
        AddWindows(items);
        return items;
    }

    /// <summary>Finds a source matching <paramref name="id"/>, or null if it no longer exists.</summary>
    public static CaptureSourceItem? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string target = id.Trim();
        foreach (CaptureSourceItem item in ListSources())
        {
            if (string.Equals(item.Id, target, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }
        return null;
    }

    /// <summary>Returns the ordered array of screens with the primary screen always at index 0.</summary>
    internal static System.Windows.Forms.Screen[] OrderedScreens()
    {
        try
        {
            var all = System.Windows.Forms.Screen.AllScreens;
            if (all is null || all.Length == 0) return Array.Empty<System.Windows.Forms.Screen>();

            var ordered = new List<System.Windows.Forms.Screen>(all.Length);
            foreach (var s in all)
            {
                if (s.Primary) ordered.Add(s);
            }
            foreach (var s in all)
            {
                if (!s.Primary) ordered.Add(s);
            }
            return ordered.ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<System.Windows.Forms.Screen>();
        }
    }

    /// <summary>Reads both the full Win32 window rect (for PrintWindow) and the visible DWM frame bounds.</summary>
    internal static bool TryGetWindowRects(nint hwnd, out Rectangle fullRect, out Rectangle visibleRect)
    {
        fullRect = Rectangle.Empty;
        visibleRect = Rectangle.Empty;
        if (hwnd == 0 || !IsWindow(hwnd)) return false;

        if (!GetWindowRect(hwnd, out RECT raw)) return false;
        int rw = raw.Right - raw.Left;
        int rh = raw.Bottom - raw.Top;
        if (rw <= 0 || rh <= 0) return false;
        fullRect = new Rectangle(raw.Left, raw.Top, rw, rh);

        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0)
        {
            int dw = dwmRect.Right - dwmRect.Left;
            int dh = dwmRect.Bottom - dwmRect.Top;
            if (dw > 0 && dh > 0)
            {
                var candidate = Rectangle.Intersect(fullRect, new Rectangle(dwmRect.Left, dwmRect.Top, dw, dh));
                if (candidate.Width > 0 && candidate.Height > 0)
                {
                    visibleRect = candidate;
                    return true;
                }
            }
        }

        visibleRect = fullRect;
        return true;
    }

    /// <summary>Reads the visible bounds of a top-level window (preferring DWM frame bounds).</summary>
    internal static bool TryGetWindowBounds(nint hwnd, out Rectangle bounds)
    {
        if (TryGetWindowRects(hwnd, out _, out Rectangle visible))
        {
            bounds = visible;
            return true;
        }
        bounds = Rectangle.Empty;
        return false;
    }

    internal static bool IsWindowAlive(nint hwnd) => hwnd != 0 && IsWindow(hwnd);
    internal static bool IsWindowMinimized(nint hwnd) => hwnd != 0 && IsIconic(hwnd);

    private static void AddMonitors(List<CaptureSourceItem> items)
    {
        var screens = OrderedScreens();
        if (screens.Length == 0)
        {
            items.Add(CaptureSourceItem.PrimaryMonitor);
            return;
        }

        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string label = i == 0
                ? (screens.Length > 1 ? "Display 1 (Primary)" : "Primary screen")
                : "Display " + (i + 1).ToString(CultureInfo.InvariantCulture);
            string detail = s.Bounds.Width.ToString(CultureInfo.InvariantCulture) + "x"
                + s.Bounds.Height.ToString(CultureInfo.InvariantCulture);
            items.Add(new CaptureSourceItem(
                "monitor:" + i.ToString(CultureInfo.InvariantCulture),
                CaptureSourceKind.Monitor,
                label,
                detail,
                MonitorIndex: i));
        }
    }

    private static void AddWindows(List<CaptureSourceItem> items)
    {
        var windows = new List<CaptureSourceItem>();
        int selfPid = Environment.ProcessId;
        var titleBuf = new StringBuilder(256);

        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;

                long exStyle = GetWindowLongPtrCompat(hwnd, GwlExStyle);
                if ((exStyle & WsExToolWindow) != 0 || (exStyle & WsExNoActivate) != 0) return true;

                // Skip invisible UWP/suspended windows cloaked by DWM.
                if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }

                int titleLen = GetWindowTextLength(hwnd);
                if (titleLen <= 0) return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0 || (int)pid == selfPid) return true;

                titleBuf.Clear();
                if (titleBuf.Capacity < titleLen + 1) titleBuf.EnsureCapacity(titleLen + 1);
                if (GetWindowText(hwnd, titleBuf, titleBuf.Capacity) <= 0) return true;

                string title = titleBuf.ToString().Trim();
                if (title.Length == 0
                    || string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(title, "Windows Input Experience", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!IsIconic(hwnd))
                {
                    if (!TryGetWindowBounds(hwnd, out Rectangle rect) || rect.Width < 80 || rect.Height < 60)
                    {
                        return true;
                    }
                }

                string processName = TryGetProcessName((int)pid);
                string label = FormatWindowLabel(processName, title);
                string detail = string.IsNullOrEmpty(processName) ? "App window" : processName;
                string id = "window:0x" + ((long)hwnd).ToString("X", CultureInfo.InvariantCulture);
                windows.Add(new CaptureSourceItem(id, CaptureSourceKind.Window, label, detail, WindowHandle: hwnd));
                return true;
            }, 0);
        }
        catch (Exception)
        {
            // Enumeration is best-effort; monitors remain available.
        }

        windows.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
        items.AddRange(windows);
    }

    private static string TryGetProcessName(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            string name = proc.ProcessName ?? string.Empty;
            if (name.Length > 0) return char.ToUpperInvariant(name[0]) + name[1..];
        }
        catch (Exception)
        {
        }
        return string.Empty;
    }

    private static string FormatWindowLabel(string app, string title)
    {
        string cleanTitle = title.Length > 34 ? title[..33] + "\u2026" : title;
        if (string.IsNullOrEmpty(app) || cleanTitle.Contains(app, StringComparison.OrdinalIgnoreCase))
        {
            return cleanTitle;
        }
        string combined = app + " \u2014 " + cleanTitle;
        return combined.Length > 46 ? combined[..45] + "\u2026" : combined;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(nint hwnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(nint hwnd, int nIndex);

    private static long GetWindowLongPtrCompat(nint hwnd, int nIndex) =>
        IntPtr.Size == 8 ? (long)GetWindowLongPtr64(hwnd, nIndex) : GetWindowLong32(hwnd, nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
}
