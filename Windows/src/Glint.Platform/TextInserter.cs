using System.Runtime.InteropServices;

namespace Glint.Platform;

/// <summary>
/// Replaces the IME's in-progress composition (the typed pinyin) with a translation, the
/// Windows counterpart of the macOS TranslationChoiceInsertion writer: press Esc so the IME
/// drops the composition, wait briefly, check the target is unchanged, then type the text as
/// Unicode key events. Never touches the clipboard.
/// </summary>
public static class TextInserter
{
    public enum Outcome
    {
        Inserted,
        Empty,
        TargetChanged,
        ModifierHeld,
        Blocked,
    }

    /// <summary>Time for the IME to process Esc before the text arrives (macOS uses 25 ms).</summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(30);

    /// <param name="target">The foreground window when the user clicked.</param>
    /// <param name="mayInsert">Re-checked after Esc: still no password field, same candidate session.</param>
    public static async Task<Outcome> ReplaceCompositionAsync(string text, IntPtr target, Func<bool> mayInsert)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Outcome.Empty;
        }
        if (target == IntPtr.Zero || GetForegroundWindow() != target || !mayInsert())
        {
            return Outcome.TargetChanged;
        }
        // A held Ctrl/Alt/Shift/Win would turn Esc into a shortcut (Ctrl+Esc opens Start).
        if (ModifierHeld())
        {
            return Outcome.ModifierHeld;
        }
        if (!Send(KeyInputs(VK_ESCAPE)))
        {
            return Outcome.Blocked;
        }
        await Task.Delay(SettleDelay);
        if (GetForegroundWindow() != target || !mayInsert())
        {
            return Outcome.TargetChanged;
        }
        if (ModifierHeld())
        {
            return Outcome.ModifierHeld;
        }
        return Send(UnicodeInputs(text)) ? Outcome.Inserted : Outcome.Blocked;
    }

    /// <summary>One key-down and key-up per UTF-16 unit, as KEYEVENTF_UNICODE (VK_PACKET) input.</summary>
    public static INPUT[] UnicodeInputs(string text)
    {
        var inputs = new INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            inputs[2 * i] = Key(0, text[i], KEYEVENTF_UNICODE);
            inputs[2 * i + 1] = Key(0, text[i], KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
        }
        return inputs;
    }

    private static readonly int[] Modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C]; // Shift, Ctrl, Alt, LWin, RWin

    private static bool ModifierHeld() => Modifiers.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);

    private static INPUT[] KeyInputs(ushort virtualKey) =>
        [Key(virtualKey, 0, 0), Key(virtualKey, 0, KEYEVENTF_KEYUP)];

    private static INPUT Key(ushort virtualKey, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = virtualKey, wScan = scan, dwFlags = flags } },
    };

    /// <summary>A count short of the request (e.g. UIPI blocking an elevated target) is a failure.</summary>
    private static bool Send(INPUT[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const ushort VK_ESCAPE = 0x1B;

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    /// <summary>Includes MOUSEINPUT so the union, and INPUT, have the size SendInput expects.</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
