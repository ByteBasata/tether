using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Tether.App.Media.Control;

/// <summary>
/// Pure Win32 remote input engine inspired by RustDesk, Moonlight and KDE Connect.
/// Translates normalized touch coordinates on the tablet stream into exact Windows
/// mouse clicks/drags/scrolls, sends full Unicode text (Arabic &amp; English) via
/// <c>SendInput</c>, and executes media/system shortcuts with zero external binaries.
/// </summary>
public sealed class RemoteControlEngine
{
    private readonly Func<Rectangle> _captureRectProvider;
    private readonly Func<Rectangle> _letterboxRectProvider;
    private readonly Func<(int Width, int Height)> _frameSizeProvider;

    private volatile bool _inputEnabled = true;

    public RemoteControlEngine(
        Func<Rectangle> captureRectProvider,
        Func<Rectangle> letterboxRectProvider,
        Func<(int Width, int Height)> frameSizeProvider)
    {
        _captureRectProvider = captureRectProvider ?? throw new ArgumentNullException(nameof(captureRectProvider));
        _letterboxRectProvider = letterboxRectProvider ?? throw new ArgumentNullException(nameof(letterboxRectProvider));
        _frameSizeProvider = frameSizeProvider ?? throw new ArgumentNullException(nameof(frameSizeProvider));
    }

    /// <summary>Master safety gate controlled from the Desktop UI. False enforces View-Only mode.</summary>
    public bool InputEnabled
    {
        get => _inputEnabled;
        set => _inputEnabled = value;
    }

    /// <summary>
    /// Maps normalized frame coordinates (0..1) onto the real desktop pixel inside the
    /// active monitor or application window, compensating for any letterbox bars.
    /// </summary>
    public bool TryMapFramePoint(double normX, double normY, out int screenX, out int screenY)
    {
        screenX = 0;
        screenY = 0;
        if (!double.IsFinite(normX) || !double.IsFinite(normY)) return false;

        Rectangle captureRect = _captureRectProvider();
        if (captureRect.Width <= 0 || captureRect.Height <= 0) return false;

        (int frameW, int frameH) = _frameSizeProvider();
        Rectangle fit = _letterboxRectProvider();
        double localX;
        double localY;
        if (frameW > 0 && frameH > 0 && fit.Width > 0 && fit.Height > 0)
        {
            double px = Math.Clamp(normX, 0.0, 1.0) * frameW;
            double py = Math.Clamp(normY, 0.0, 1.0) * frameH;
            localX = Math.Clamp((px - fit.X) / fit.Width, 0.0, 1.0);
            localY = Math.Clamp((py - fit.Y) / fit.Height, 0.0, 1.0);
        }
        else
        {
            localX = Math.Clamp(normX, 0.0, 1.0);
            localY = Math.Clamp(normY, 0.0, 1.0);
        }

        screenX = captureRect.X + (int)Math.Round(localX * Math.Max(1, captureRect.Width - 1));
        screenY = captureRect.Y + (int)Math.Round(localY * Math.Max(1, captureRect.Height - 1));
        return true;
    }

    public bool MoveAbsolute(double normX, double normY)
    {
        if (!_inputEnabled) return false;
        if (!TryMapFramePoint(normX, normY, out int x, out int y)) return false;
        SendAbsoluteMouse(x, y, MouseEventfMove);
        return true;
    }

    public bool MoveRelative(int dx, int dy)
    {
        if (!_inputEnabled) return false;
        dx = Math.Clamp(dx, -600, 600);
        dy = Math.Clamp(dy, -600, 600);
        if (dx == 0 && dy == 0) return true;
        var input = CreateMouseInput(dx, dy, 0, MouseEventfMove);
        SendInputs(input);
        return true;
    }

    public bool MouseButton(string action, string button, double? normX, double? normY)
    {
        if (!_inputEnabled) return false;
        uint downFlag;
        uint upFlag;
        switch ((button ?? "left").Trim().ToLowerInvariant())
        {
            case "right":
                downFlag = MouseEventfRightDown;
                upFlag = MouseEventfRightUp;
                break;
            case "middle":
                downFlag = MouseEventfMiddleDown;
                upFlag = MouseEventfMiddleUp;
                break;
            default:
                downFlag = MouseEventfLeftDown;
                upFlag = MouseEventfLeftUp;
                break;
        }

        if (normX.HasValue && normY.HasValue && TryMapFramePoint(normX.Value, normY.Value, out int x, out int y))
        {
            SendAbsoluteMouse(x, y, MouseEventfMove);
        }

        switch ((action ?? "click").Trim().ToLowerInvariant())
        {
            case "down":
                SendInputs(CreateMouseInput(0, 0, 0, downFlag));
                return true;
            case "up":
                SendInputs(CreateMouseInput(0, 0, 0, upFlag));
                return true;
            case "dblclick":
                SendInputs(
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag),
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag));
                return true;
            default:
                SendInputs(
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag));
                return true;
        }
    }

    public bool Scroll(int deltaY, int deltaX = 0)
    {
        if (!_inputEnabled) return false;
        deltaY = Math.Clamp(deltaY, -1200, 1200);
        deltaX = Math.Clamp(deltaX, -1200, 1200);
        if (deltaY != 0)
        {
            SendInputs(CreateMouseInput(0, 0, unchecked((uint)deltaY), MouseEventfWheel));
        }
        if (deltaX != 0)
        {
            SendInputs(CreateMouseInput(0, 0, unchecked((uint)deltaX), MouseEventfHWheel));
        }
        return true;
    }

    /// <summary>Types arbitrary Unicode text (Arabic, English, punctuation, emoji) via KEYEVENTF_UNICODE.</summary>
    public bool SendUnicodeText(string text)
    {
        if (!_inputEnabled || string.IsNullOrEmpty(text)) return false;
        if (text.Length > 512) text = text[..512];

        var inputs = new INPUT[text.Length * 2];
        int at = 0;
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                inputs[at++] = CreateKeyInput(VkReturn, 0, 0);
                inputs[at++] = CreateKeyInput(VkReturn, 0, KeyEventfKeyUp);
                continue;
            }
            inputs[at++] = CreateKeyInput(0, ch, KeyEventfUnicode);
            inputs[at++] = CreateKeyInput(0, ch, KeyEventfUnicode | KeyEventfKeyUp);
        }

        if (at == 0) return true;
        if (at < inputs.Length) Array.Resize(ref inputs, at);
        SendInputs(inputs);
        return true;
    }

    public bool SendSpecialKey(string keyName, bool ctrl = false, bool alt = false, bool shift = false, bool win = false)
    {
        if (!_inputEnabled) return false;
        ushort vk = ResolveVirtualKey(keyName);
        if (vk == 0) return false;

        var list = new System.Collections.Generic.List<INPUT>(10);
        if (ctrl) list.Add(CreateKeyInput(VkControl, 0, 0));
        if (alt) list.Add(CreateKeyInput(VkMenu, 0, 0));
        if (shift) list.Add(CreateKeyInput(VkShift, 0, 0));
        if (win) list.Add(CreateKeyInput(VkLWin, 0, 0));

        uint ext = IsExtendedKey(vk) ? KeyEventfExtendedKey : 0;
        list.Add(CreateKeyInput(vk, 0, ext));
        list.Add(CreateKeyInput(vk, 0, ext | KeyEventfKeyUp));

        if (win) list.Add(CreateKeyInput(VkLWin, 0, KeyEventfKeyUp));
        if (shift) list.Add(CreateKeyInput(VkShift, 0, KeyEventfKeyUp));
        if (alt) list.Add(CreateKeyInput(VkMenu, 0, KeyEventfKeyUp));
        if (ctrl) list.Add(CreateKeyInput(VkControl, 0, KeyEventfKeyUp));

        SendInputs(list.ToArray());
        return true;
    }

    /// <summary>Executes a high-level media remote or PC quick shortcut.</summary>
    public bool ExecuteShortcut(string name)
    {
        string key = (name ?? string.Empty).Trim().ToLowerInvariant();
        // Media keys work even in View-Only mode so the tablet still acts as a media remote.
        switch (key)
        {
            case "media_play":
                TapVk(VkMediaPlayPause);
                return true;
            case "media_next":
                TapVk(VkMediaNextTrack);
                return true;
            case "media_prev":
                TapVk(VkMediaPrevTrack);
                return true;
            case "vol_up":
                TapVk(VkVolumeUp);
                return true;
            case "vol_down":
                TapVk(VkVolumeDown);
                return true;
            case "vol_mute":
                TapVk(VkVolumeMute);
                return true;
        }

        if (!_inputEnabled) return false;

        switch (key)
        {
            case "alt_tab":
                return SendSpecialKey("tab", alt: true);
            case "win_d":
                return SendSpecialKey("d", win: true);
            case "ctrl_c":
                return SendSpecialKey("c", ctrl: true);
            case "ctrl_v":
                return SendSpecialKey("v", ctrl: true);
            case "ctrl_x":
                return SendSpecialKey("x", ctrl: true);
            case "ctrl_z":
                return SendSpecialKey("z", ctrl: true);
            case "ctrl_y":
                return SendSpecialKey("y", ctrl: true);
            case "ctrl_a":
                return SendSpecialKey("a", ctrl: true);
            case "ctrl_s":
                return SendSpecialKey("s", ctrl: true);
            case "ctrl_f":
                return SendSpecialKey("f", ctrl: true);
            case "new_tab":
                return SendSpecialKey("t", ctrl: true);
            case "close_tab":
                return SendSpecialKey("w", ctrl: true);
            case "browser_back":
                return SendSpecialKey("left", alt: true);
            case "browser_fwd":
                return SendSpecialKey("right", alt: true);
            case "browser_refresh":
                return SendSpecialKey("f5");
            case "f11":
                return SendSpecialKey("f11");
            case "zoom_in":
                return SendSpecialKey("plus", ctrl: true);
            case "zoom_out":
                return SendSpecialKey("minus", ctrl: true);
            case "task_mgr":
                return SendSpecialKey("esc", ctrl: true, shift: true);
            case "desk_left":
                return SendSpecialKey("left", ctrl: true, win: true);
            case "desk_right":
                return SendSpecialKey("right", ctrl: true, win: true);
            case "snip_tool":
                return SendSpecialKey("s", shift: true, win: true);
            case "emoji_picker":
                return SendSpecialKey("period", win: true);
            case "start_menu":
                return SendSpecialKey("win");
            case "lock_pc":
                return LockWorkStation();
            case "monitor_off":
                PostMessage(HwndBroadcast, WmSysCommand, ScMonitorPower, 2);
                return true;
            case "sleep_pc":
                return SetSuspendState(false, false, false);
            default:
                return false;
        }
    }

    /// <summary>Focuses, minimizes, maximizes, snaps, or cleanly closes a desktop application window.</summary>
    public bool ControlWindow(nint hwnd, string action)
    {
        if (!_inputEnabled || hwnd == 0 || !IsWindow(hwnd)) return false;

        switch ((action ?? "focus").Trim().ToLowerInvariant())
        {
            case "focus":
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                return SetForegroundWindow(hwnd);
            case "minimize":
                return ShowWindow(hwnd, SwMinimize);
            case "maximize":
                return ShowWindow(hwnd, IsZoomed(hwnd) ? SwRestore : SwMaximize);
            case "restore":
                return ShowWindow(hwnd, SwRestore);
            case "snap_left":
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                SetForegroundWindow(hwnd);
                return SendSpecialKey("left", win: true);
            case "snap_right":
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                SetForegroundWindow(hwnd);
                return SendSpecialKey("right", win: true);
            case "close":
                return PostMessage(hwnd, WmClose, 0, 0);
            default:
                return false;
        }
    }

    /// <summary>Opens a strictly validated http/https URL in the PC's default web browser via Win32 ShellExecuteW.</summary>
    public bool OpenUrlOnPc(string? url)
    {
        if (!_inputEnabled || string.IsNullOrWhiteSpace(url)) return false;
        string trimmed = url.Trim();
        if (trimmed.Length > 2048) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;

        nint result = ShellExecuteW(0, "open", parsed.AbsoluteUri, null, null, 5);
        return result > 32;
    }

    /// <summary>Resolves a human-friendly key name into its Win32 virtual key code.</summary>
    public static ushort ResolveVirtualKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        string k = name.Trim().ToLowerInvariant();
        if (k.Length == 1)
        {
            char c = char.ToUpperInvariant(k[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }

        return k switch
        {
            "enter" or "return" => VkReturn,
            "backspace" or "back" => 0x08,
            "tab" => 0x09,
            "esc" or "escape" => 0x1B,
            "space" => 0x20,
            "pageup" or "pgup" => 0x21,
            "pagedown" or "pgdn" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "left" => 0x25,
            "up" => 0x26,
            "right" => 0x27,
            "down" => 0x28,
            "delete" or "del" => 0x2E,
            "win" or "meta" => VkLWin,
            "plus" or "=" => 0xBB,
            "minus" or "-" => 0xBD,
            "period" or "." => 0xBE,
            "f1" => 0x70,
            "f2" => 0x71,
            "f3" => 0x72,
            "f4" => 0x73,
            "f5" => 0x74,
            "f6" => 0x75,
            "f7" => 0x76,
            "f8" => 0x77,
            "f9" => 0x78,
            "f10" => 0x79,
            "f11" => 0x7A,
            "f12" => 0x7B,
            _ => 0,
        };
    }

    private static void TapVk(ushort vk)
    {
        SendInputs(
            CreateKeyInput(vk, 0, KeyEventfExtendedKey),
            CreateKeyInput(vk, 0, KeyEventfExtendedKey | KeyEventfKeyUp));
    }

    private static void SendAbsoluteMouse(int screenX, int screenY, uint extraFlags)
    {
        int vx = GetSystemMetrics(SmXVirtualScreen);
        int vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        int vh = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

        int absX = (int)Math.Clamp(Math.Round((screenX - vx) * 65535.0 / Math.Max(1, vw - 1)), 0, 65535);
        int absY = (int)Math.Clamp(Math.Round((screenY - vy) * 65535.0 / Math.Max(1, vh - 1)), 0, 65535);

        SendInputs(CreateMouseInput(absX, absY, 0, extraFlags | MouseEventfAbsolute | MouseEventfVirtualDesk));
    }

    private static INPUT CreateMouseInput(int dx, int dy, uint mouseData, uint flags) => new()
    {
        Type = InputMouse,
        Union = new InputUnion
        {
            Mouse = new MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                mouseData = mouseData,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = IntPtr.Zero,
            },
        },
    };

    private static INPUT CreateKeyInput(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion
        {
            Keyboard = new KEYBDINPUT
            {
                wVk = vk,
                wScan = scan,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = IntPtr.Zero,
            },
        },
    };

    private static void SendInputs(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static bool IsExtendedKey(ushort vk) =>
        vk is >= 0x21 and <= 0x28 or 0x2E or VkLWin;

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventfMove = 0x0001;
    private const uint MouseEventfLeftDown = 0x0002;
    private const uint MouseEventfLeftUp = 0x0004;
    private const uint MouseEventfRightDown = 0x0008;
    private const uint MouseEventfRightUp = 0x0010;
    private const uint MouseEventfMiddleDown = 0x0020;
    private const uint MouseEventfMiddleUp = 0x0040;
    private const uint MouseEventfWheel = 0x0800;
    private const uint MouseEventfHWheel = 0x01000;
    private const uint MouseEventfVirtualDesk = 0x4000;
    private const uint MouseEventfAbsolute = 0x8000;

    private const uint KeyEventfExtendedKey = 0x0001;
    private const uint KeyEventfKeyUp = 0x0002;
    private const uint KeyEventfUnicode = 0x0004;

    private const ushort VkReturn = 0x0D;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkLWin = 0x5B;
    private const ushort VkVolumeMute = 0xAD;
    private const ushort VkVolumeDown = 0xAE;
    private const ushort VkVolumeUp = 0xAF;
    private const ushort VkMediaNextTrack = 0xB0;
    private const ushort VkMediaPrevTrack = 0xB1;
    private const ushort VkMediaPlayPause = 0xB3;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private static readonly nint HwndBroadcast = (nint)0xFFFF;
    private const uint WmClose = 0x0010;
    private const uint WmSysCommand = 0x0112;
    private const nint ScMonitorPower = (nint)0xF170;
    private const int SwMaximize = 3;
    private const int SwMinimize = 6;
    private const int SwRestore = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ShellExecuteW(nint hwnd, string lpOperation, string lpFile, string? lpParameters, string? lpDirectory, int nShowCmd);
}
