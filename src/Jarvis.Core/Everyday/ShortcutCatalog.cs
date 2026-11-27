namespace Jarvis.Core.Everyday;

/// <summary>
/// The everyday keyboard shortcuts: what each one does, its default letter, and the modifier keys that go in
/// front of all of them. Pure, so the HUD's settings and the hot key registration agree on the same rules.
/// </summary>
public static class ShortcutCatalog
{
    public sealed record ShortcutAction(string Id, string Label, string DefaultKey);

    public static readonly IReadOnlyList<ShortcutAction> Actions =
    [
        new("text", "Copy text off the screen", "T"),
        new("awake", "Keep the PC awake", "C"),
        new("memo", "Start or stop a voice memo", "R"),
        new("clips", "Show clipboard history", "H"),
        new("notes", "Open notes", "N"),
        new("color", "Pick a colour from the screen", "P"),
        new("markup", "Screenshot markup", "M"),
        new("draw", "Draw on the screen", "D"),
    ];

    /// <summary>The modifier choices the settings offer, with the words JARVIS shows for them.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Modifiers =
    [
        ("ctrl_alt", "Ctrl + Alt"),
        ("ctrl_shift", "Ctrl + Shift"),
        ("ctrl_alt_shift", "Ctrl + Alt + Shift"),
        ("win_shift", "Windows + Shift"),
    ];

    /// <summary>Every key the settings offer: A–Z, 0–9 and F1–F12.</summary>
    public static IReadOnlyList<string> Keys { get; } =
        Enumerable.Range('A', 26).Select(c => ((char)c).ToString())
            .Concat(Enumerable.Range(0, 10).Select(d => d.ToString()))
            .Concat(Enumerable.Range(1, 12).Select(f => $"F{f}"))
            .ToList();

    public static Dictionary<string, string> DefaultKeys() => Actions.ToDictionary(a => a.Id, a => a.DefaultKey);

    /// <summary>
    /// Windows' hot key codes: Alt 1, Ctrl 2, Shift 4, Windows 8, plus 0x4000 so a held key doesn't fire again
    /// and again. Null when the key or the modifiers aren't usable.
    /// </summary>
    public static (uint Modifiers, uint Key)? Parse(string key, string modifiers)
    {
        var k = key.Trim().ToUpperInvariant();
        uint vk;
        if (k.Length == 1 && char.IsAsciiLetterUpper(k[0])) vk = k[0];
        else if (k.Length == 1 && char.IsAsciiDigit(k[0])) vk = k[0];
        else if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k.AsSpan(1), out var f) && f is >= 1 and <= 12) vk = (uint)(0x70 + f - 1);
        else return null;

        uint mods = modifiers switch
        {
            "ctrl_alt" => 0x1 | 0x2,
            "ctrl_shift" => 0x2 | 0x4,
            "ctrl_alt_shift" => 0x1 | 0x2 | 0x4,
            "win_shift" => 0x8 | 0x4,
            _ => 0,
        };
        return mods == 0 ? null : (mods | 0x4000, vk);
    }

    /// <summary>"Ctrl+Alt+T", for the settings and the log.</summary>
    public static string Describe(string key, string modifiers)
    {
        var words = modifiers switch
        {
            "ctrl_alt" => "Ctrl+Alt",
            "ctrl_shift" => "Ctrl+Shift",
            "ctrl_alt_shift" => "Ctrl+Alt+Shift",
            "win_shift" => "Win+Shift",
            _ => modifiers,
        };
        return $"{words}+{key.Trim().ToUpperInvariant()}";
    }

    /// <summary>Plain problems with a set of shortcut keys: unknown modifiers or keys, and two actions on one combination.</summary>
    public static List<string> Validate(IReadOnlyDictionary<string, string> keys, string modifiers)
    {
        var problems = new List<string>();
        if (!Modifiers.Any(m => m.Id == modifiers))
        {
            problems.Add("Pick the modifier keys from the list.");
            return problems; // every key would fail the same way; one message is enough
        }
        var seen = new Dictionary<string, string>();
        foreach (var action in Actions)
        {
            var key = keys.TryGetValue(action.Id, out var given) ? given : action.DefaultKey;
            if (Parse(key, modifiers) is not { } hk)
            {
                problems.Add($"\"{key}\" can't be used for {action.Label.ToLowerInvariant()}. Pick a letter, a number or F1–F12.");
                continue;
            }
            var combo = $"{hk.Modifiers}/{hk.Key}";
            if (seen.TryGetValue(combo, out var other))
                problems.Add($"{Describe(key, modifiers)} is used for both {Label(other)} and {action.Label.ToLowerInvariant()}. Give one of them another key.");
            else seen[combo] = action.Id;
        }
        return problems;
    }

    private static string Label(string id) => Actions.FirstOrDefault(a => a.Id == id)?.Label.ToLowerInvariant() ?? id;
}
