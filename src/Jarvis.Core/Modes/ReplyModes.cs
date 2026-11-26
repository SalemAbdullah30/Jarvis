using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Modes;

/// <summary>
/// How JARVIS answers, changed by voice ("detailed mode", "quiet mode", "mute yourself") or the HUD,
/// and kept across restarts (data/modes.json).
/// Detailed: longer answers. Quiet: done-actions get a chime instead of words, and he doesn't speak up
/// by himself; questions are still answered aloud. Muted: no voice at all, answers show in the island.
/// In a call or while recording, he goes quiet by himself and stops listening for "Jarvis".
/// </summary>
public sealed partial class ReplyModes
{
    public bool Detailed { get; set; }
    public bool Quiet { get; set; }
    public bool Muted { get; set; }

    /// <summary>Personality: 0 plain, 1 a little wit, 2 sassy (the default).</summary>
    public int Sass { get; set; } = 2;

    /// <summary>Set from outside: another app (a call, a recording) is using the mic right now.</summary
    [System.Text.Json.Serialization.JsonIgnore]
    public string? CallApp { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectivelyQuiet => Quiet || CallApp is not null;

    /// <summary>Applies a voice command. Returns what JARVIS says back.</summary>
    public string Apply(string mode) => mode switch
    {
        "detailed" => Set(() => Detailed = true, "Detailed answers from now on."),
        "brief" => Set(() => Detailed = false, "Short answers again."),
        "quiet" => Set(() => { Quiet = true; Muted = false; }, "Quiet mode. I'll chime when something's done."),
        "mute" => Set(() => { Muted = true; }, "Muted. My answers will show on screen."),
        "sassy" => Set(() => Sass = 2, Sass == 2 ? "I was already being charming, sir. But fine, more of it." : "Oh, you'll regret this. Sass is on."),
        "light" => Set(() => Sass = 1, "A little wit, then. Sparingly."),
        "serious" => Set(() => Sass = 0, "Understood. Strictly business."),
        _ => Set(() => { Muted = false; Quiet = false; }, "I'm back."),
    };

    private static string Set(Action change, string say)
    {
        change();
        return say;
    }

    /// <summary>"Explain …", "in detail", "tell me more": a longer answer for this one request.</summary>
    public static bool WantsDetail(string text) => DetailWords().IsMatch(text);

    public string Summary()
    {
        var parts = new List<string> { Detailed ? "detailed answers" : "short answers" };
        if (Muted) parts.Add("muted");
        else if (Quiet) parts.Add("quiet");
        if (CallApp is not null) parts.Add($"quiet while {CallApp} uses the mic");
        parts.Add(Sass switch { 0 => "no jokes", 1 => "a little wit", _ => "sassy" });
        return string.Join(", ", parts);
    }

    public static ReplyModes Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<ReplyModes>(File.ReadAllText(file)) ?? new ReplyModes() : new ReplyModes();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new ReplyModes();
        }
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this));
        }
        catch (IOException)
        {
        }
    }

    [GeneratedRegex(@"\b(?:in detail|explain|tell me more|step by step|walk me through|elaborate|why does|how does|what's the difference)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DetailWords();
}

/// <summary>
/// Which call or recording app is using the microphone now, from Windows' own privacy records
/// (the same data behind the mic icon in the taskbar). Read-only. Only apps on the list count, so
/// tools that always hold the mic (Sonar, Voicemod) don't make JARVIS think you're in a call.
/// </summary>
public static class CallDetector
{
    public static readonly IReadOnlyList<string> DefaultCallApps =
    [
        "discord", "teams", "msteams", "zoom", "slack", "skype", "whatsapp", "telegram", "signal", "webex",
        "obs64", "obs", "streamlabs", "brave", "chrome", "msedge", "firefox", "facetime", "messenger",
    ];

    /// <summary>
    /// entries: (registry key name, LastUsedTimeStart, LastUsedTimeStop). In use now = started and not stopped.
    /// Returns a friendly app name, or null.
    /// </summary>
    public static string? InCall(IEnumerable<(string Key, long Start, long Stop)> entries, IReadOnlyList<string> callApps)
    {
        foreach (var (key, start, stop) in entries)
        {
            if (start == 0 || stop != 0) continue;
            var name = AppName(key);
            if (name.Contains("jarvis", StringComparison.OrdinalIgnoreCase)) continue;
            var match = callApps.FirstOrDefault(a => name.Equals(a, StringComparison.OrdinalIgnoreCase)
                || a.Length >= 5 && name.StartsWith(a, StringComparison.OrdinalIgnoreCase)); // "whatsappdesktop", not "obsidian"
            if (match is not null) return Friendly(match);
        }
        return null;
    }

    /// <summary>"C:#Users#me#AppData#Local#Discord#app-1.0#Discord.exe" → "discord"; "MSTeams_8wekyb3d8bbwe" → "msteams".</summary>
    public static string AppName(string key)
    {
        var last = key[(key.LastIndexOf('#') + 1)..];
        if (last.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) last = last[..^4];
        var underscore = last.IndexOf('_');
        if (underscore > 0 && !key.Contains('#')) last = last[..underscore];
        var dot = last.LastIndexOf('.');
        if (dot > 0 && !key.Contains('#')) last = last[(dot + 1)..]; // "5319275A.WhatsAppDesktop" → "WhatsAppDesktop"
        return last.ToLowerInvariant();
    }

    private static string Friendly(string app) => app switch
    {
        "msteams" or "teams" => "Teams",
        "obs64" or "obs" => "OBS",
        "msedge" => "Edge",
        "whatsapp" => "WhatsApp",
        _ => char.ToUpperInvariant(app[0]) + app[1..],
    };
}
