using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

/// <param name="Camera">"the Logitech camera".</param>
public sealed record Sighting(DateTime At, string Role, string Camera, string Said);

/// <summary>
/// What he saw, and when: words only, never a picture. Kept apart from the conversation, where a small model repeated an old sighting as if it were now. It's only
/// read when he asks about the past, and every answer from it says when it was.
/// </summary>
public sealed partial class VisualMemory
{
    public const int Most = 300;
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly List<Sighting> _all = [];

    public VisualMemory(string? file)
    {
        _file = file;
        if (file is null || !File.Exists(file)) return;
        try
        {
            foreach (var line in File.ReadLines(file))
                try { if (JsonSerializer.Deserialize<Sighting>(line, Json) is { Said: not null } s) _all.Add(s); } catch (JsonException) { }
        }
        catch (IOException) { }
    }

    public IReadOnlyList<Sighting> All { get { lock (_lock) return [.. _all]; } }

    public void Clear() { lock (_lock) { _all.Clear(); Save(null); } }

    public void Add(Sighting s)
    {
        lock (_lock)
        {
            _all.Add(s);
            var gone = _all.RemoveAll(x => s.At - x.At > Kept);
            if (_all.Count > Most) { gone += _all.Count - Most; _all.RemoveRange(0, _all.Count - Most); }
            Save(gone > 0 ? null : s);
        }
    }

    /// <summary>All of it, or one day's.</summary>
    public void Forget(DateTime? day = null)
    {
        lock (_lock)
        {
            if (day is { } d) _all.RemoveAll(s => s.At.Date == d.Date); else _all.Clear();
            Save(null);
        }
    }

    private void Save(Sighting? added)
    {
        if (_file is null) return;
        try
        {
            if (added is not null) File.AppendAllText(_file, JsonSerializer.Serialize(added, Json) + "\n");
            else File.WriteAllLines(_file, _all.Select(s => JsonSerializer.Serialize(s, Json)));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite); // his alone
        }
        catch (IOException) { }
    }

    /// <summary>"What was I holding before?", "what was on my desk this morning?", "when did you last see me?": what was really seen then, with the time.</summary>
    public string Tell(string question, string? role, DateTime now)
    {
        var q = question.ToLowerInvariant();
        var all = All.Where(s => role is null || s.Role == role).ToList();
        var day = Yesterday().IsMatch(q) ? now.Date.AddDays(-1) : Today().IsMatch(q) ? now.Date : (DateTime?)null;
        if (day is { } d) all = [.. all.Where(s => s.At.Date == d)];
        if (q.Contains("this morning")) all = [.. all.Where(s => s.At.Hour < 12)];
        var words = Word().Matches(q).Select(m => m.Value).Where(w => !Empty().IsMatch(w)).Select(Stem).Distinct().ToList();
        var about = words.Count == 0 ? [] : all.Where(s => words.Any(w => s.Said.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var place = role == CameraRole.Desk ? "your desk" : role == CameraRole.User ? "you" : "anything";
        if (all.Count == 0) return $"I haven't looked at {place}{(day is null ? " yet" : day == now.Date ? " today" : " yesterday")}, so I can't say.";
        // "Did you see my keys?": a thing that was never seen is said so, not answered with something else.
        if (words.Count > 0 && about.Count == 0) return $"Not that I noticed. {Line(all[^1], now)}";
        var found = about.Count > 0 ? about : all;
        if (When().IsMatch(q)) return Line(found[^1], now);
        // The same view several times counts once, by its latest look. "Before" is the view before the one he's on now; if he looked elsewhere since, it's the last one.
        var views = new List<Sighting>();
        foreach (var s in found)
            if (views.Count > 0 && Alike(views[^1], s)) views[^1] = s; else views.Add(s);
        var onIt = All is { Count: > 0 } every && every[^1].Role == views[^1].Role && now - views[^1].At < CameraBook.Remembered;
        if (!Earlier().IsMatch(q) || views.Count < 2 || !onIt) return string.Join(" ", views.TakeLast(2).Select(s => Line(s, now)));
        return Line(views[^2], now);
    }

    private static bool Alike(Sighting a, Sighting b)
    {
        static HashSet<string> Doing(string s) => [.. VisionChat.Doings(s).Where(d => !d.StartsWith("wearing", StringComparison.Ordinal))];
        static HashSet<string> Words(string s) => [.. Word().Matches(s.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 3)];
        var (x, y) = (Words(a.Said), Words(b.Said));
        return a.Role == b.Role && Doing(a.Said).SetEquals(Doing(b.Said)) && x.Count + y.Count > 0 && x.Intersect(y).Count() >= 0.5 * Math.Min(x.Count, y.Count);
    }

    private static string Line(Sighting s, DateTime now)
    {
        var said = Regex.Replace(s.Said.Trim(), "^Yes, I can see you[.] ", "");
        said = Regex.Replace(Regex.Replace(said, @"\b[Yy]ou(?:'re| are)\b", "you were"), "^I see ", "I saw ");
        return $"{VisionTalk.Capital(Clock(s.At, now))}, through {s.Camera}: {(said.StartsWith("I ", StringComparison.Ordinal) || said.Length < 2 ? said : char.ToLowerInvariant(said[0]) + said[1..])}";
    }

    public static string Clock(DateTime at, DateTime now)
    {
        var time = at.ToString("h:mm tt", CultureInfo.InvariantCulture);
        return (now.Date - at.Date).Days switch { 0 => $"at {time}", 1 => $"yesterday at {time}", _ => $"on {at.ToString("d MMMM", CultureInfo.InvariantCulture)} at {time}" };
    }

    private static string Stem(string w) => w.Length > 4 && w.EndsWith('s') ? w[..^1] : w;

    [GeneratedRegex(@"\b(?:yesterday|last night)\b")] private static partial Regex Yesterday();
    [GeneratedRegex(@"\b(?:today|this morning|this afternoon|this evening)\b")] private static partial Regex Today();
    [GeneratedRegex(@"\b(?:before|earlier|previous|previously)\b")] private static partial Regex Earlier();
    [GeneratedRegex(@"\b(?:when|last time)\b")] private static partial Regex When();
    [GeneratedRegex(@"[a-z]{3,}")] private static partial Regex Word();
    [GeneratedRegex(@"^(?:what|when|who|which|where|how|was|were|did|does|have|has|had|been|you|your|the|this|that|there|seen|see|saw|look|looked|looking|last|time|times|before|earlier|previously|ago|just|now|and|desk|table|room|camera|cameras|hand|hands|holding|wearing|doing|showing|anything|something|anyone|someone|anybody|thing|things|remember|tell|again|still|yesterday|today|morning|afternoon|evening|night|jarvis|minute|minutes|moment|while|first|notice|noticed|spot|from|with|for|about|colou?r|any|ever|really|exactly|previous|front|mine|kept|got|sir|please|can|could|other|side|picture|pictures)$")]
    private static partial Regex Empty();
}
