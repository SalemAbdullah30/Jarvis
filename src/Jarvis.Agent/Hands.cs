using System.Runtime.InteropServices;
using System.Text;
using Jarvis.Core.Server;
using static Jarvis.Agent.Native;

namespace Jarvis.Agent;

/// <summary>Mouse and keyboard, only for an order of his. Never while a game has the screen (anti-cheat, and it's his turn), and never at the lock or administrator screen: Windows keeps those to itself.</summary>
internal static class Hands
{
    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["ctrl"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["super"] = 0x5B, ["win"] = 0x5B, ["windows"] = 0x5B, ["enter"] = 0x0D, ["return"] = 0x0D, ["escape"] = 0x1B, ["esc"] = 0x1B, ["tab"] = 0x09, ["backspace"] = 0x08, ["delete"] = 0x2E, ["insert"] = 0x2D,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27, ["home"] = 0x24, ["end"] = 0x23, ["page up"] = 0x21, ["page down"] = 0x22, ["space"] = 0x20,
        ["play"] = 0xB3, ["next"] = 0xB0, ["previous"] = 0xB1, ["plus"] = 0xBB, ["minus"] = 0xBD,
    };
    private static readonly HashSet<ushort> Extended = [0x5B, 0x2E, 0x2D, 0x26, 0x28, 0x25, 0x27, 0x24, 0x23, 0x21, 0x22, 0xB3, 0xB0, 0xB1];

    /// <summary>Why not now, or null.</summary>
    public static string? Refused() => Locked() ? "That PC is locked. Unlock it yourself first." : Gaming() ? "A game has that PC's screen, so I leave its mouse and keyboard alone." : null;

    public static bool Gaming() => SHQueryUserNotificationState(out var s) == 0 && s == 3; // full-screen Direct3D

    public static bool Locked()
    {
        var d = OpenInputDesktop(0, false, 0x0001);
        if (d == 0) return true;
        try { var name = new StringBuilder(64); return !GetUserObjectInformation(d, 2, name, 128, out _) || name.ToString() != "Default"; }
        finally { CloseDesktop(d); }
    }

    private static bool Send(params Input[] all) => SendInput((uint)all.Length, all, Marshal.SizeOf<Input>()) == all.Length;
    private static Input Mouse(uint flags, int data = 0) => new() { Type = 0, Part = new() { Mouse = new() { Flags = flags, Data = unchecked((uint)data) } } };
    private static Input Key(ushort key, bool up) => new() { Type = 1, Part = new() { Key = new() { Key = key, Flags = (up ? 2u : 0) | (Extended.Contains(key) ? 1u : 0) } } };

    public static void Nudge() => Send(Mouse(0x0001));

    public static bool Type(string text)
    {
        foreach (var part in text.ReplaceLineEndings("\n").Chunk(40))
        {
            var all = new List<Input>();
            foreach (var c in part)
                if (c == '\n') all.AddRange([Key(0x0D, false), Key(0x0D, true)]);
                else foreach (var up in new[] { 0x4u, 0x6u }) all.Add(new() { Type = 1, Part = new() { Key = new() { Scan = c, Flags = up } } });
            if (!Send([.. all])) return false;
            Thread.Sleep(8);
        }
        return true;
    }

    public static bool Press(IReadOnlyList<string> spoken)
    {
        var codes = new List<ushort>();
        foreach (var k in spoken)
        {
            if (Keys.TryGetValue(k, out var code)) codes.Add(code);
            else if (k.Length is 2 or 3 && k[0] == 'f' && int.TryParse(k.AsSpan(1), out var f) && f is >= 1 and <= 24) codes.Add((ushort)(0x6F + f));
            else if (k.Length == 1 && VkKeyScan(k[0]) is var scan && scan != -1) codes.Add((ushort)(scan & 0xFF));
            else return false;
        }
        return codes.Count > 0 && Send([.. codes.Select(c => Key(c, false)), .. codes.AsEnumerable().Reverse().Select(c => Key(c, true))]);
    }

    public static bool Move(int x, int y) => SetCursorPos(x, y);
    public static bool Button(bool down, bool right = false) => Send(Mouse(right ? down ? 0x0008u : 0x0010u : down ? 0x0002u : 0x0004u));

    public static bool Click(int? x, int? y, bool right, int count)
    {
        if (x is { } a && y is { } b) { if (!Move(a, b)) return false; Thread.Sleep(20); }
        for (var i = 0; i < count; i++) if (!Button(true, right) || !Button(false, right)) return false;
        return true;
    }

    public static bool Scroll(string direction, int steps) => Send(Mouse(direction is "left" or "right" ? 0x1000u : 0x0800u, (direction is "up" or "right" ? 120 : -120) * steps));

    public static async Task<bool> DragAsync((int X, int Y) from, (int X, int Y) to, CancellationToken ct)
    {
        Move(from.X, from.Y);
        if (!Button(true)) return false;
        try { for (var i = 1; i <= 12; i++) { await Task.Delay(25, ct); Move(from.X + (to.X - from.X) * i / 12, from.Y + (to.Y - from.Y) * i / 12); } await Task.Delay(150, ct); }
        finally { Button(false); }
        return true;
    }

    // ------------------------------------------------------------ the clipboard

    public static string? Clipboard()
    {
        if (!Opened()) return null;
        try
        {
            var m = GetClipboardData(13);
            if (m == 0) return "";
            var p = GlobalLock(m);
            try { return p == 0 ? "" : Marshal.PtrToStringUni(p) ?? ""; } finally { GlobalUnlock(m); }
        }
        finally { CloseClipboard(); }
    }

    public static bool SetClipboard(string text)
    {
        if (!Opened()) return false;
        try
        {
            EmptyClipboard();
            var bytes = Encoding.Unicode.GetBytes(text + '\0');
            var m = GlobalAlloc(2, (nuint)bytes.Length);
            Marshal.Copy(bytes, 0, GlobalLock(m), bytes.Length);
            GlobalUnlock(m);
            return SetClipboardData(13, m) != 0;
        }
        finally { CloseClipboard(); }
    }

    private static bool Opened() { for (var i = 0; i < 10; i++) { if (OpenClipboard(0)) return true; Thread.Sleep(30); } return false; }
}
