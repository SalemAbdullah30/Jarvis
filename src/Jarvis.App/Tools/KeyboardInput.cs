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
}
