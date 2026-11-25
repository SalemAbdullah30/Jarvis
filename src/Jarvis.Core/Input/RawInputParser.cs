using System.Buffers.Binary;

namespace Jarvis.Core.Input;

public readonly record struct RawKeyEvent(int VirtualKey, bool IsDown);

public enum ButtonChange { None, Down, Up, DownUp }

/// <summary>
/// Reads the bytes Windows hands over in WM_INPUT (a RAWINPUT block). Kept free of Win32 calls
/// so the parsing can be tested anywhere. JARVIS only reads input; it never sends any.
/// </summary>
public static class RawInputParser
{
    public const uint TypeMouse = 0;
    public const uint TypeKeyboard = 1;

    private const ushort KeyBreak = 0x01; // RI_KEY_BREAK: key released
    private const ushort KeyE0 = 0x02;    // RI_KEY_E0: extended (right-hand Ctrl/Alt)
    private const int FakeKey = 0xFF;     // part of an escape sequence, not a real key

    public static uint ReadType(ReadOnlySpan<byte> data) =>
        data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : uint.MaxValue;

    /// <summary>RAWKEYBOARD: MakeCode(0) Flags(2) Reserved(4) VKey(6) Message(8) ExtraInformation(12).</summary>
    public static bool TryParseKeyboard(ReadOnlySpan<byte> data, int headerSize, out RawKeyEvent key)
    {
        key = default;
        if (ReadType(data) != TypeKeyboard || data.Length < headerSize + 8) return false;
        var body = data[headerSize..];
        var makeCode = BinaryPrimitives.ReadUInt16LittleEndian(body);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
        var vkey = BinaryPrimitives.ReadUInt16LittleEndian(body[6..]);
        if (vkey is 0 or FakeKey) return false;
        key = new RawKeyEvent(NormalizeVirtualKey(vkey, makeCode, (flags & KeyE0) != 0), (flags & KeyBreak) == 0);
        return true;
    }

    /// <summary>RAWMOUSE: usFlags(0), then usButtonFlags at offset 4. Returns 0 when it is not mouse input.</summary>
    public static int ReadMouseButtonFlags(ReadOnlySpan<byte> data, int headerSize)
    {
        if (ReadType(data) != TypeMouse || data.Length < headerSize + 6) return 0;
        return BinaryPrimitives.ReadUInt16LittleEndian(data[(headerSize + 4)..]);
    }

    /// <summary>Raw input reports Shift, Ctrl and Alt without a side. Windows' left/right codes are used instead.</summary>
    public static int NormalizeVirtualKey(int vkey, int makeCode, bool extended) => vkey switch
    {
        0x10 => makeCode == 0x36 ? 0xA1 : 0xA0, // Shift: right shift has scan code 0x36
        0x11 => extended ? 0xA3 : 0xA2,         // Ctrl
        0x12 => extended ? 0xA5 : 0xA4,         // Alt
        _ => vkey,
    };

    public static ButtonChange GetChange(int buttonFlags, MouseButton button)
    {
        var (down, up) = button switch
        {
            MouseButton.Middle => (0x0010, 0x0020),
            MouseButton.XButton1 => (0x0040, 0x0080),
            MouseButton.XButton2 => (0x0100, 0x0200),
            _ => (0, 0),
        };
        var isDown = (buttonFlags & down) != 0;
        var isUp = (buttonFlags & up) != 0;
        return (isDown, isUp) switch
        {
            (true, true) => ButtonChange.DownUp,
            (true, false) => ButtonChange.Down,
            (false, true) => ButtonChange.Up,
            _ => ButtonChange.None,
        };
    }
}
