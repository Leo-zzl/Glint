using System.Runtime.InteropServices;
using FlaUI.UIA3;
using Glint.Core;

namespace Glint.Platform;

/// <summary>
/// Foreground/caret/secure-field state. Windows counterpart of FocusMonitor and the
/// Secure Input check: password fields are skipped entirely.
/// </summary>
public static class InputContext
{
    public static uint ForegroundProcessId()
    {
        var hwnd = Native.GetForegroundWindow();
        return hwnd == IntPtr.Zero ? 0 : Native.ProcessId(hwnd);
    }

    /// <summary>Caret rectangle of the foreground thread in physical screen pixels, if the host exposes one.</summary>
    public static ScreenRect? CaretRect()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }
        var thread = Native.GetWindowThreadProcessId(hwnd, out _);
        var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
        if (!Native.GetGUIThreadInfo(thread, ref info) || info.hwndCaret == IntPtr.Zero)
        {
            return null;
        }
        var topLeft = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
        if (!Native.ClientToScreen(info.hwndCaret, ref topLeft))
        {
            return null;
        }
        var width = Math.Max(1, info.rcCaret.Width);
        var height = info.rcCaret.Height;
        return height <= 0 ? null : new ScreenRect(topLeft.X, topLeft.Y, width, height);
    }

    /// <summary>True when the focused element is a password field (UIA IsPassword).</summary>
    public static bool IsSecureFieldFocused(UIA3Automation automation)
    {
        try
        {
            var focused = automation.FocusedElement();
            return focused is not null && focused.Properties.IsPassword.ValueOrDefault;
        }
        catch (Exception)
        {
            // Focus queries fail transiently while windows change; the candidate
            // window itself is still the only thing Glint reads.
            return false;
        }
    }
}
