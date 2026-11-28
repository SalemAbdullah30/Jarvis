using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Speech;

/// <summary>
/// Something JARVIS noticed in his own logs and could learn, once the owner says yes.
/// Kind "correction": Whisper keeps writing Heard when he means Meant (a name).
/// Kind "shortcut": the phrase Heard needed the slow model, which then did one tool call (Meant, as JSON);
/// next time the phrase runs that call straight away.
/// </summary>
public sealed record Suggestion(string Kind, string Heard, string Meant, string Why, int Seen)
{
    public string Key => $"{Kind}:{LogLearner.Phrase(Heard)}";

    public string Describe() => Kind == "correction"
        ? $"When I hear \"{Heard}\", you mean {Meant} ({Why})."
        : $"\"{Heard}\" means {ShortcutText()} straight away, without thinking ({Why}).";

    /// <summary>One line for the island's list: "chirgbt → ChatGPT".</summary>
    public string Short() => Kind == "correction" ? $"{Heard} → {Meant}" : $"\"{Heard}\" → {ShortcutText()}";

    private string ShortcutText()
    {
        try
        {
            var o = JsonNode.Parse(Meant)!.AsObject();
            var tool = o["tool"]!.GetValue<string>().Replace('_', ' ');
            var args = o["args"] as JsonObject;
            var values = args is null ? "" : string.Join(", ", args.Select(kv => kv.Value?.ToString() ?? "").Where(v => v.Length > 0));
            return values.Length > 0 ? $"{tool} {values}" : tool;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
        {
            return Meant;
        }
    }
}

/// <summary>Reads JARVIS's daily logs and finds what keeps going wrong in the same way.</summary>
public static partial class LogLearner
{
    /// <summary>Tools safe to run straight from a learned phrase: nothing that closes, deletes, kills or types.</summary>
    private static readonly HashSet<string> SafeShortcutTools =
    [
        "open_app", "focus_window", "move_window", "resize_window", "launch_game", "brave_new_tab", "brave_switch_tab",
        "open_website", "point_at", "click_control", "guide", "volume", "media", "youtube", "start_preset", "disk_space",
        "system_status", "top_processes", "briefing", "calendar", "unread_mail", "doctor",
    ];

    public static IReadOnlyList<Suggestion> Analyze(IEnumerable<string> lines, IReadOnlyCollection<string> knownNames,
        IReadOnlyDictionary<string, string> existingFixes, IReadOnlySet<string> rejected)
    {
        var corrections = new Dictionary<string, (string Meant, int Seen)>(StringComparer.OrdinalIgnoreCase);
        var shortcuts = new Dictionary<string, (string Heard, string Meant, int Seen)>(StringComparer.Ordinal);
        var names = knownNames.Where(n => AppNames.Normalize(n).Length >= 4).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        string? said = null;
        var quickFailed = false;
        (string Tool, string Args)? candidate = null;
        (string Phrase, string Heard, string Meant)? pending = null; // waits one turn: dropped if he complains

        foreach (var raw in lines)
        {
            var line = raw.Length > 14 && raw[2] == ':' ? raw[14..].TrimStart() : raw;
            if (You().Match(line) is { Success: true } you)
            {
                var text = you.Groups["t"].Value;
                if (pending is { } p && !Complaint().IsMatch(text.ToLowerInvariant()))
                {
                    var seen = shortcuts.TryGetValue(p.Phrase, out var s) ? s.Seen : 0;
                    shortcuts[p.Phrase] = (p.Heard, p.Meant, seen + 1);
                }
                pending = null;
                said = text;
                quickFailed = false;
                candidate = null;
                continue;
            }
            if (said is null) continue;
            if (line.StartsWith("Quick try ", StringComparison.Ordinal) && line.Contains("asking the model", StringComparison.Ordinal))
            {
                quickFailed = true;
                continue;
            }
            if (ToolOk().Match(line) is { Success: true } ok && quickFailed && candidate is null)
            {
                candidate = (ok.Groups["tool"].Value, ok.Groups["args"].Value);
                continue;
            }
            foreach (Match miss in Missed().Matches(line))
            {
                var heard = miss.Groups["x"].Value.Trim();
                if (Closest(heard, names) is { } meant && !existingFixes.ContainsKey(heard))
                {
                    var seen = corrections.TryGetValue(heard, out var c) ? c.Seen : 0;
                    corrections[heard] = (meant, seen + 1);
                }
            }
            if (JarvisLine().Match(line) is { Success: true } reply)
            {
                if (candidate is { } cand && reply.Groups["calls"].Value == "1" && SafeShortcutTools.Contains(cand.Tool) && !DependsOnContext(cand.Args)
                    && LogLearner.Phrase(said).Length is >= 4 and <= 60)
                {
                    try
                    {
                        var meant = new JsonObject { ["tool"] = cand.Tool, ["args"] = JsonNode.Parse(cand.Args) }.ToJsonString();
                        pending = (Phrase(said), said, meant);
                    }
                    catch (JsonException)
                    {
                    }
                }
                candidate = null;
                quickFailed = false;
            }
        }
        if (pending is { } last)
        {
            var seen = shortcuts.TryGetValue(last.Phrase, out var s) ? s.Seen : 0;
            shortcuts[last.Phrase] = (last.Heard, last.Meant, seen + 1);
        }

        var result = new List<Suggestion>();
        result.AddRange(corrections.Select(kv => new Suggestion("correction", kv.Key, kv.Value.Meant,
            kv.Value.Seen == 1 ? "heard once" : $"heard {kv.Value.Seen} times", kv.Value.Seen)));
        result.AddRange(shortcuts.Values.Select(v => new Suggestion("shortcut", v.Heard.TrimEnd('.', '?', '!'), v.Meant,
            v.Seen == 1 ? "needed the model once" : $"needed the model {v.Seen} times", v.Seen)));
        return result.Where(s => !rejected.Contains(s.Key)).OrderByDescending(s => s.Seen).ThenBy(s => s.Kind).Take(10).ToList();
    }

    /// <summary>
    /// A call that only made sense in that moment ("focus it", "the current tab", "the last one") is never
    /// learned as a fixed phrase: next time "it" is something else.
    /// </summary>
    public static bool DependsOnContext(string argsJson) =>
        Regex.IsMatch(argsJson, @":\s*""(?:it|this|that|here|there|current|last|them|same|that one|this one)""", RegexOptions.IgnoreCase);

    /// <summary>A name it was probably meant to be: close in spelling, same first letter, and clearly the best match.</summary>
    public static string? Closest(string heard, IReadOnlyCollection<string> names)
    {
        var h = AppNames.Normalize(heard);
        if (h.Length is < 4 or > 24 || heard.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 2) return null;
        if (names.Any(n => AppNames.Normalize(n) == h)) return null; // "Steam" is a real name, not a mishearing of SteamVR
        var scored = names
            .Select(n => (Name: n, Key: AppNames.Normalize(n)))
            .Where(n => n.Key.Length >= 4 && n.Key[0] == h[0] && n.Key != h)
            .Select(n => (n.Name, Distance: AppNames.Levenshtein(h, n.Key), n.Key.Length))
            .Where(n => n.Distance <= Math.Max(1, (int)Math.Floor(Math.Max(h.Length, n.Length) * 0.45)))
            .OrderBy(n => n.Distance).ToList();
        if (scored.Count == 0) return null;
        if (scored.Count > 1 && scored[1].Distance == scored[0].Distance && !scored[1].Name.Equals(scored[0].Name, StringComparison.OrdinalIgnoreCase)) return null;
        return scored[0].Name;
    }

    /// <summary>How a phrase is compared: lower case, letters, digits and single spaces, without "Jarvis" or "please".</summary>
    public static string Phrase(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}\p{Nd}\s]", " ");
        t = Regex.Replace(t, @"\b(jarvis|please|hey|okay|ok)\b", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"^You: ""(?<t>.*)"" \(")]
    private static partial Regex You();

    [GeneratedRegex(@"^Tool (?<tool>[a-z_]+) (?<args>\{.*\}) → OK")]
    private static partial Regex ToolOk();

    [GeneratedRegex(@"^JARVIS: "".*"" \(.*?(?<calls>\d+) tool call\(s\)")]
    private static partial Regex JarvisLine();

    [GeneratedRegex(@"(?:couldn't find an app called ""(?<x>[^""]{3,30})""|couldn't find ""(?<x>[^""]{3,30})"" open|I can't see (?<x>[\w .'-]{3,30}?) open\b|No open window matches ""(?<x>[^""]{3,30})"")", RegexOptions.IgnoreCase)]
    private static partial Regex Missed();

    [GeneratedRegex(@"^(?:no\b|nope|wrong|that's wrong|that is wrong|not that|i didn't say|i did not say|i said|undo|that's not)")]
    private static partial Regex Complaint();
}
