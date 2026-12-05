namespace Jarvis.Core.Gaming;

/// <summary>
/// Games with a kernel anti-cheat (Call of Duty's Ricochet, Vanguard, Easy Anti-Cheat, BattlEye) can refuse to go
/// online while another program reaches into the PC: Call of Duty sat at "Connecting to online services" with
/// JARVIS running, and connected as soon as he was closed. For those games JARVIS lets go of everything until the
/// game closes: no mouse button or keyboard listening, no shortcuts, no clipboard, no microphone, no window reading.
/// </summary>
public static class HandsOff
{
    /// <summary>
    /// Said with "Launching Call of Duty through Steam": the button and the mic go quiet on purpose (4 Dec: Mouse 5 gave
    /// no sound in the game and it looked broken). <paramref name="key"/> is the push-to-talk key's name.
    /// </summary>
    public static string LaunchNote(string game, string key) =>
        $"{game} has an anti-cheat, so I'm hands off until you close it: {key} and my mic are off, so the game stays online.";

    /// <summary>The notification when hands off starts (shown before the game goes full screen).</summary>
    public static string Started(string game, string key) =>
        $"{game} has an anti-cheat, so {key}, my mic and the shortcuts are off until it closes. That keeps the game online.";

    /// <summary>The notification and spoken line when the game closes.</summary>
    public static string Over(string game, string key) =>
        $"{game} closed. I'm back: tap {key} when you need me.";

    /// <summary>Folder or exe names of games known to have a kernel anti-cheat. Matched as words in the game's path.</summary>
    public static readonly IReadOnlyList<string> DefaultGames =
    [
        "Call of Duty", "Modern Warfare", "Black Ops", "Warzone", "cod.exe", "Valorant", "Riot Vanguard", "Fortnite",
        "Apex Legends", "Rainbow Six", "Battlefield", "Escape from Tarkov", "PUBG", "Destiny 2", "Delta Force",
        "Marvel Rivals", "The Finals", "Rust", "Dead by Daylight", "Overwatch", "Counter-Strike 2", "FragPunk", "Arena Breakout",
    ];

    /// <summary>
    /// Does this game (its path, or the words that launched it: "Launching Call of Duty through Steam") need JARVIS
    /// hands off? "Rust" matches the folder "Rust", not "Trusty".
    /// </summary>
    public static bool Matches(string? pathOrName, IEnumerable<string>? games)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return false;
        var text = Words(pathOrName);
        foreach (var game in games ?? DefaultGames)
        {
            var g = Words(game);
            if (g.Length < 3) continue;
            var at = 0;
            while ((at = text.IndexOf(g, at, StringComparison.Ordinal)) >= 0)
            {
                var before = at == 0 || text[at - 1] == ' ';
                var after = at + g.Length == text.Length || text[at + g.Length] == ' ';
                if (before && after) return true;
                at++;
            }
        }
        return false;
    }

    /// <summary>A folder with an anti-cheat in it (Easy Anti-Cheat, BattlEye) means the game has one too.</summary>
    public static readonly IReadOnlyList<string> AntiCheatFolders = ["EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "BEService"];

    /// <summary>Lower case, letters and digits as words: "C:\...\Call of Duty\_retail_\cod.exe" → "c call of duty retail cod exe".</summary>
    private static string Words(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Windows' own file paths ("\Device\HarddiskVolume3\Games\cod.exe") turned into drive paths ("C:\Games\cod.exe").</summary>
public static class DevicePaths
{
    /// <summary>devices: "\Device\HarddiskVolume3" → "C:". Null when no drive matches (the path is kept as it is by the caller).</summary>
    public static string? ToDrivePath(string? ntPath, IReadOnlyDictionary<string, string> devices)
    {
        if (string.IsNullOrEmpty(ntPath)) return null;
        if (ntPath.Length >= 3 && ntPath[1] == ':' && ntPath[2] == '\\') return ntPath; // already a drive path
        foreach (var (device, drive) in devices)
        {
            if (device.Length == 0 || !ntPath.StartsWith(device, StringComparison.OrdinalIgnoreCase)) continue;
            if (ntPath.Length == device.Length) return drive + "\\";
            if (ntPath[device.Length] == '\\') return drive + ntPath[device.Length..];
        }
        if (ntPath.StartsWith(@"\Device\Mup\", StringComparison.OrdinalIgnoreCase)) return @"\\" + ntPath[@"\Device\Mup\".Length..];
        return null;
    }
}
