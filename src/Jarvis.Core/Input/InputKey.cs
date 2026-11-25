using System.Globalization;

namespace Jarvis.Core.Input;

public enum InputDevice { Keyboard, Mouse }

public enum MouseButton { Middle, XButton1, XButton2 }

/// <summary>
/// The push-to-talk binding. Keyboard keys carry a Windows virtual-key code (left/right modifiers
/// are told apart); mouse buttons carry a <see cref="MouseButton"/>.
/// </summary>
public readonly record struct InputKey(InputDevice Device, int Code, string DisplayName)
{
    public MouseButton Button => (MouseButton)Code;

    public static readonly InputKey Default = new(InputDevice.Mouse, (int)MouseButton.XButton2, "Mouse 5 (forward side button)");

    private static readonly Dictionary<string, MouseButton> MouseNames = new()
    {
        ["xbutton2"] = MouseButton.XButton2, ["mouse5"] = MouseButton.XButton2, ["mb5"] = MouseButton.XButton2,
        ["forward"] = MouseButton.XButton2, ["mouseforward"] = MouseButton.XButton2, ["forwardbutton"] = MouseButton.XButton2,
        ["xbutton1"] = MouseButton.XButton1, ["mouse4"] = MouseButton.XButton1, ["mb4"] = MouseButton.XButton1,
        ["back"] = MouseButton.XButton1, ["mouseback"] = MouseButton.XButton1, ["backbutton"] = MouseButton.XButton1,
        ["middle"] = MouseButton.Middle, ["mouse3"] = MouseButton.Middle, ["mb3"] = MouseButton.Middle,
        ["middlebutton"] = MouseButton.Middle, ["mousemiddle"] = MouseButton.Middle, ["wheelclick"] = MouseButton.Middle,
    };

    private static readonly Dictionary<MouseButton, string> MouseDisplay = new()
    {
        [MouseButton.XButton2] = "Mouse 5 (forward side button)",
        [MouseButton.XButton1] = "Mouse 4 (back side button)",
        [MouseButton.Middle] = "Middle mouse button",
    };

    private static readonly HashSet<string> RefusedMouse =
        ["left", "right", "mouse1", "mouse2", "leftclick", "rightclick", "leftbutton", "rightbutton", "lmb", "rmb"];

    private static readonly Dictionary<string, (int Vk, string Name)> KeyNames = new()
    {
        ["space"] = (0x20, "Space"), ["tab"] = (0x09, "Tab"), ["capslock"] = (0x14, "Caps Lock"),
        ["pause"] = (0x13, "Pause"), ["break"] = (0x13, "Pause"), ["scrolllock"] = (0x91, "Scroll Lock"),
        ["insert"] = (0x2D, "Insert"), ["ins"] = (0x2D, "Insert"), ["home"] = (0x24, "Home"), ["end"] = (0x23, "End"),
        ["pageup"] = (0x21, "Page Up"), ["pagedown"] = (0x22, "Page Down"), ["delete"] = (0x2E, "Delete"),
        ["escape"] = (0x1B, "Escape"), ["esc"] = (0x1B, "Escape"), ["enter"] = (0x0D, "Enter"),
        ["backspace"] = (0x08, "Backspace"), ["printscreen"] = (0x2C, "Print Screen"),
        ["leftctrl"] = (0xA2, "Left Ctrl"), ["lctrl"] = (0xA2, "Left Ctrl"), ["leftcontrol"] = (0xA2, "Left Ctrl"),
        ["rightctrl"] = (0xA3, "Right Ctrl"), ["rctrl"] = (0xA3, "Right Ctrl"), ["rightcontrol"] = (0xA3, "Right Ctrl"),
        ["leftalt"] = (0xA4, "Left Alt"), ["lalt"] = (0xA4, "Left Alt"),
        ["rightalt"] = (0xA5, "Right Alt"), ["ralt"] = (0xA5, "Right Alt"), ["altgr"] = (0xA5, "Right Alt"),
        ["leftshift"] = (0xA0, "Left Shift"), ["lshift"] = (0xA0, "Left Shift"),
        ["rightshift"] = (0xA1, "Right Shift"), ["rshift"] = (0xA1, "Right Shift"),
        ["leftwin"] = (0x5B, "Left Windows"), ["rightwin"] = (0x5C, "Right Windows"),
        ["menu"] = (0x5D, "Menu"), ["apps"] = (0x5D, "Menu"),
        ["backquote"] = (0xC0, "` (backquote)"), ["grave"] = (0xC0, "` (backquote)"), ["tilde"] = (0xC0, "` (backquote)"),
        ["numlock"] = (0x90, "Num Lock"), ["numpadplus"] = (0x6B, "Numpad +"), ["numpadminus"] = (0x6D, "Numpad -"),
        ["numpadmultiply"] = (0x6A, "Numpad *"), ["numpaddivide"] = (0x6F, "Numpad /"), ["numpaddecimal"] = (0x6E, "Numpad ."),
        ["mediaplaypause"] = (0xB3, "Play/Pause"), ["mediastop"] = (0xB2, "Media Stop"),
        ["medianext"] = (0xB0, "Next Track"), ["mediaprevious"] = (0xB1, "Previous Track"),
    };

    /// <summary>Parses a friendly name. Case, spaces, dashes and underscores are ignored.</summary>
    public static bool TryParse(string? text, out InputKey key, out string? error)
    {
        key = Default;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "no key is set.";
            return false;
        }

        var n = Normalize(text);

        if (MouseNames.TryGetValue(n, out var button))
        {
            key = new InputKey(InputDevice.Mouse, (int)button, MouseDisplay[button]);
            return true;
        }
        if (RefusedMouse.Contains(n))
        {
            error = $"\"{text}\" can't be used: it would start listening on every normal click. Use Mouse 4, Mouse 5 or Middle.";
            return false;
        }
        if (KeyNames.TryGetValue(n, out var named))
        {
            key = new InputKey(InputDevice.Keyboard, named.Vk, named.Name);
            return true;
        }
        if (n.Length == 1 && n[0] is >= 'a' and <= 'z')
        {
            key = new InputKey(InputDevice.Keyboard, char.ToUpperInvariant(n[0]), n.ToUpperInvariant());
            return true;
        }
        if (n.Length == 1 && n[0] is >= '0' and <= '9')
        {
            key = new InputKey(InputDevice.Keyboard, n[0], n);
            return true;
        }
        if (n.Length is 2 or 3 && n[0] == 'f' && int.TryParse(n.AsSpan(1), out var f) && f is >= 1 and <= 24)
        {
            key = new InputKey(InputDevice.Keyboard, 0x70 + f - 1, $"F{f}");
            return true;
        }
        if (n.StartsWith("numpad", StringComparison.Ordinal) && n.Length == 7 && n[6] is >= '0' and <= '9')
        {
            key = new InputKey(InputDevice.Keyboard, 0x60 + (n[6] - '0'), $"Numpad {n[6]}");
            return true;
        }
        if (n.StartsWith("0x", StringComparison.Ordinal)
            && int.TryParse(n.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vk))
        {
            if (vk is < 0x07 or > 0xFE)
            {
                error = $"\"{text}\" is not a keyboard key code (mouse buttons are named, e.g. \"Mouse 5\").";
                return false;
            }
            key = new InputKey(InputDevice.Keyboard, vk, $"Key 0x{vk:X2}");
            return true;
        }

        error = $"\"{text}\" is not a key or button JARVIS knows. Examples: \"Mouse 5\", \"Mouse 4\", \"F13\", \"Right Ctrl\", \"Caps Lock\".";
        return false;
    }

    private static string Normalize(string text)
    {
        Span<char> buffer = stackalloc char[Math.Min(text.Length, 64)];
        var length = 0;
        foreach (var c in text.Trim())
        {
            if (c is ' ' or '-' or '_') continue;
            if (length == buffer.Length) break;
            buffer[length++] = char.ToLowerInvariant(c);
        }
        return new string(buffer[..length]);
    }
}
