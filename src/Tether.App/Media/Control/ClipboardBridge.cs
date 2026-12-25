using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Tether.App.Media.Control;

/// <summary>
/// Thread-safe pure Win32 Unicode clipboard bridge so HTTP requests on background
/// threads can read and write the PC clipboard without blocking the WPF UI thread.
/// </summary>
public static class ClipboardBridge
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int MaxChars = 64 * 1024;

    /// <summary>Reads current plain text from the Windows clipboard, or empty string.</summary>
    public static string ReadText()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!OpenClipboard(0))
            {
                Thread.Sleep(25);
                continue;
            }
            try
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText)) return string.Empty;
                nint handle = GetClipboardData(CfUnicodeText);
                if (handle == 0) return string.Empty;
                nint ptr = GlobalLock(handle);
                if (ptr == 0) return string.Empty;
                try
                {
                    string text = Marshal.PtrToStringUni(ptr) ?? string.Empty;
                    return text.Length > MaxChars ? text[..MaxChars] : text;
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }
            finally
            {
                CloseClipboard();
            }
        }
        return string.Empty;
    }

    /// <summary>Writes plain UTF-16 text into the Windows clipboard.</summary>
    public static bool WriteText(string text)
    {
        string safe = text ?? string.Empty;
        if (safe.Length > MaxChars) safe = safe[..MaxChars];

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!OpenClipboard(0))
            {
                Thread.Sleep(25);
                continue;
            }
            try
            {
                EmptyClipboard();
                int bytes = (safe.Length + 1) * 2;
                nint hGlobal = GlobalAlloc(GmemMoveable, (nuint)bytes);
                if (hGlobal == 0) return false;
                nint target = GlobalLock(hGlobal);
                if (target == 0)
                {
                    GlobalFree(hGlobal);
                    return false;
                }
                try
                {
                    Marshal.Copy(safe.ToCharArray(), 0, target, safe.Length);
                    Marshal.WriteInt16(target, safe.Length * 2, 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == 0)
                {
                    GlobalFree(hGlobal);
                    return false;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                CloseClipboard();
            }
        }
        return false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint hMem);
}
