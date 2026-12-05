using System.Runtime.InteropServices;

namespace Jarvis.App.Tools;

/// <summary>
/// Real keystrokes into the window in front (SendInput). Text goes where the cursor is, so it works in Notepad,
/// PowerShell, code editors and anything else with focus. The caller makes sure the right window is in front first.
/// </summary>
internal static class KeyboardInput
{
    private const uint InputMouse = 0, InputKeyboard = 1;
    private const uint MouseEventLeftDown = 0x0002, MouseEventLeftUp = 0x0004;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;
    private const ushort VkReturn = 0x0D, VkTab = 0x09, VkBack = 0x08;

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = VkReturn, ["return"] = VkReturn, ["tab"] = VkTab, ["escape"] = 0x1B, ["esc"] = 0x1B,
        ["backspace"] = VkBack, ["delete"] = 0x2E, ["del"] = 0x2E, ["space"] = 0x20, ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pagedown"] = 0x22, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["control"] = 0x11, ["ctrl"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["windows"] = 0x5B, ["win"] = 0x5B,
    };

    /// <summary>Types the text as keystrokes. Newlines press Enter, tabs press Tab. Returns false if Windows refused.</summary>
    public static bool TypeText(string text)
    {
        var inputs = new List<Input>(text.Length * 2);
        foreach (var ch in text.Replace("\r", ""))
        {
            if (ch == '\n') { inputs.Add(Key(VkReturn, 0)); inputs.Add(Key(VkReturn, KeyEventKeyUp)); continue; }
            if (ch == '\t') { inputs.Add(Key(VkTab, 0)); inputs.Add(Key(VkTab, KeyEventKeyUp)); continue; }
            inputs.Add(new Input { Type = InputKeyboard, U = new InputUnion { Ki = new KeyboardInputData { Scan = ch, Flags = KeyEventUnicode } } });
            inputs.Add(new Input { Type = InputKeyboard, U = new InputUnion { Ki = new KeyboardInputData { Scan = ch, Flags = KeyEventUnicode | KeyEventKeyUp } } });
        }
        return SendChunked(inputs);
    }

    /// <summary>Presses one key or a combination such as "enter", "ctrl+s" or "ctrl+shift+t". False if the name isn't known.</summary>
    public static bool Press(string keys)
    {
        var parts = keys.Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        var codes = new List<ushort>();
        foreach (var part in parts)
        {
            if (Named.TryGetValue(part, out var code)) codes.Add(code);
            else if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) codes.Add((ushort)char.ToUpperInvariant(part[0]));
            else if (part.Length is 2 or 3 && part[0] is 'f' or 'F' && int.TryParse(part[1..], out var f) && f is >= 1 and <= 12) codes.Add((ushort)(0x70 + f - 1));
            else return false;
        }
        var inputs = new List<Input>();
        foreach (var code in codes) inputs.Add(Key(code, 0));
        for (var i = codes.Count - 1; i >= 0; i--) inputs.Add(Key(codes[i], KeyEventKeyUp));
        return SendChunked(inputs);
    }

    /// <summary>
    /// Drags from one screen point to another the way a hand does: press, move there in small steps, let go. Web pages'
    /// drag-and-drop (labels onto targets) only notices real, gradual movement. The pointer goes back where it was.
    /// </summary>
    public static bool Drag(int fromX, int fromY, int toX, int toY, int steps = 24, int stepMs = 18)
    {
        var had = GetCursorPos(out var was);
        if (!MoveTo(fromX, fromY)) return false;
        Thread.Sleep(80);
        if (!SendChunked([Mouse(MouseEventLeftDown)])) return false;
        Thread.Sleep(150);
        // a small first nudge: pages start a drag only once the pointer has moved a few pixels while held
        MoveTo(fromX + Math.Sign(toX - fromX) * 6, fromY + Math.Sign(toY - fromY) * 6);
        Thread.Sleep(60);
        for (var i = 1; i <= steps; i++)
        {
            MoveTo(fromX + (toX - fromX) * i / steps, fromY + (toY - fromY) * i / steps);
            Thread.Sleep(stepMs);
        }
        Thread.Sleep(150);
        var ok = SendChunked([Mouse(MouseEventLeftUp)]);
        Thread.Sleep(120);
        if (had) SetCursorPos(was.X, was.Y);
        return ok;
    }

    /// <summary>Moves the pointer with a real mouse-move input (absolute, across all monitors), not just by placing it.</summary>
    private static bool MoveTo(int x, int y)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = Math.Max(2, GetSystemMetrics(78)), vh = Math.Max(2, GetSystemMetrics(79));
        var input = new Input
        {
            Type = InputMouse,
            U = new InputUnion { Mi = new MouseInputData { Dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1)), Dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1)), Flags = 0x0001 | 0x8000 | 0x4000 } },
        };
        return SendChunked([input]);
    }

    /// <summary>
    /// Turns the mouse wheel over a screen point (notches: positive scrolls up, negative down), the way a hand would, for
    /// apps that scroll only with the wheel (Steam, games' launchers). The pointer goes back where it was.
    /// </summary>
    public static bool Wheel(int x, int y, int notches)
    {
        var had = GetCursorPos(out var was);
        if (!MoveTo(x, y)) return false;
        Thread.Sleep(40);
        var ok = true;
        for (var i = 0; i < Math.Abs(notches) && ok; i++)
        {
            ok = SendChunked([new Input { Type = InputMouse, U = new InputUnion { Mi = new MouseInputData { MouseData = unchecked((uint)(Math.Sign(notches) * 120)), Flags = 0x0800 } } }]);
            Thread.Sleep(12);
        }
        Thread.Sleep(60);
        if (had) SetCursorPos(was.X, was.Y);
        return ok;
    }

    /// <summary>Clicks once at a screen point (into a box on a page), then puts the pointer back where it was.</summary>
    public static bool Click(int x, int y)
    {
        var had = GetCursorPos(out var was);
        if (!SetCursorPos(x, y)) return false;
        var ok = SendChunked([Mouse(MouseEventLeftDown), Mouse(MouseEventLeftUp)]);
        Thread.Sleep(80);
        if (had) SetCursorPos(was.X, was.Y);
        return ok;
    }

    /// <summary>Moves the pointer to a screen point and double-clicks it, which is how Windows opens a desktop icon or a file.</summary>
    public static bool DoubleClick(int x, int y)
    {
        if (!SetCursorPos(x, y)) return false;
        var inputs = new List<Input>();
        for (var i = 0; i < 2; i++)
        {
            inputs.Add(Mouse(MouseEventLeftDown));
            inputs.Add(Mouse(MouseEventLeftUp));
        }
        return SendChunked(inputs);
    }

    private static Input Key(ushort vk, uint flags) =>
        new() { Type = InputKeyboard, U = new InputUnion { Ki = new KeyboardInputData { Vk = vk, Flags = flags } } };

    private static Input Mouse(uint flags) =>
        new() { Type = InputMouse, U = new InputUnion { Mi = new MouseInputData { Flags = flags } } };

    private static bool SendChunked(List<Input> inputs)
    {
        // Small batches with a short pause, so long text isn't dropped by slow apps (PowerShell, Electron).
        var size = Marshal.SizeOf<Input>();
        for (var i = 0; i < inputs.Count; i += 32)
        {
            var batch = inputs.GetRange(i, Math.Min(32, inputs.Count - i)).ToArray();
            if (SendInput((uint)batch.Length, batch, size) != batch.Length) return false;
            Thread.Sleep(4);
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInputData Mi;
        [FieldOffset(0)] public KeyboardInputData Ki;
        [FieldOffset(0)] public HardwareInputData Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInputData
    {
        public uint Msg;
        public ushort ParamL, ParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
