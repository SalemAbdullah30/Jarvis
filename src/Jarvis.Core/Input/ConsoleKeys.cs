namespace Jarvis.Core.Input;

/// <summary>One key for a console's input queue: the key code, the character it types (0 for none), and Ctrl.</summary>
public readonly record struct ConsoleKeyPress(ushort Vk, char Char, bool Ctrl = false);

/// <summary>
/// Keys and text for a PowerShell, Command Prompt or terminal window, put straight into its input queue so they
/// arrive without bringing it to the front: what he's doing keeps the focus, the keyboard and the mouse.
/// </summary>
public static class ConsoleKeys
{
    private const ushort Return = 0x0D, Tab = 0x09, Escape = 0x1B, Back = 0x08, Space = 0x20;

    private static readonly Dictionary<string, ConsoleKeyPress> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = new(Return, '\r'), ["return"] = new(Return, '\r'), ["tab"] = new(Tab, '\t'),
        ["escape"] = new(Escape, '\u001b'), ["esc"] = new(Escape, '\u001b'), ["backspace"] = new(Back, '\b'),
        ["space"] = new(Space, ' '), ["up"] = new(0x26, '\0'), ["down"] = new(0x28, '\0'), ["left"] = new(0x25, '\0'),
        ["right"] = new(0x27, '\0'), ["home"] = new(0x24, '\0'), ["end"] = new(0x23, '\0'), ["delete"] = new(0x2E, '\0'),
        ["pageup"] = new(0x21, '\0'), ["pagedown"] = new(0x22, '\0'),
        ["ctrl+c"] = new(0x43, '\u0003', true), ["ctrl+l"] = new(0x4C, '\u000c', true),
    };

    /// <summary>
    /// What he said to press, as console keys: "enter", "ctrl+c", "up up enter". Null when it isn't one a console
    /// takes this way (ctrl+v is pasting the copied text, handled by the caller).
    /// </summary>
    public static IReadOnlyList<ConsoleKeyPress>? ForKeys(string keys)
    {
        var said = keys.Trim().ToLowerInvariant().Replace("control", "ctrl").Replace(" + ", "+").Replace(" plus ", "+");
        if (Named.TryGetValue(said, out var one)) return [one];
        var parts = said.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts.All(Named.ContainsKey)) return parts.Select(p => Named[p]).ToList();
        return null;
    }

    /// <summary>Text as typed characters; a line break is Enter. Nothing else is pressed.</summary>
    public static IReadOnlyList<ConsoleKeyPress> ForText(string text)
    {
        var keys = new List<ConsoleKeyPress>(text.Length);
        foreach (var ch in text.Replace("\r\n", "\n").Replace('\r', '\n'))
            keys.Add(ch switch
            {
                '\n' => new ConsoleKeyPress(Return, '\r'),
                '\t' => new ConsoleKeyPress(Tab, '\t'),
                _ => new ConsoleKeyPress(0, ch),
            });
        return keys;
    }

    /// <summary>A window whose keys can go straight into its console: Windows Terminal, or a classic console window.</summary>
    public static bool IsConsoleWindow(string process, string className)
    {
        var p = Path.GetFileNameWithoutExtension(process).ToLowerInvariant();
        return className is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS"
            || p is "windowsterminal" or "openconsole" or "conhost" or "powershell" or "pwsh" or "cmd";
    }

    /// <summary>The terminal programs themselves, as opposed to the shells running in them.</summary>
    public static bool IsHost(string process) =>
        Path.GetFileNameWithoutExtension(process).ToLowerInvariant() is "windowsterminal" or "openconsole" or "conhost";

    /// <summary>The terminal shows the active tab's title; that tab's console has the same title.</summary>
    public static bool SameTitle(string windowTitle, string consoleTitle)
    {
        var w = windowTitle.Trim();
        var c = consoleTitle.Trim();
        return w.Length > 0 && c.Length > 0 && (w.Equals(c, StringComparison.OrdinalIgnoreCase)
            || w.EndsWith(c, StringComparison.OrdinalIgnoreCase) || c.EndsWith(w, StringComparison.OrdinalIgnoreCase));
    }
}
