using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

/// <summary>A routine of his own: a name to say, and the requests carried out one after the other.</summary>
public sealed record MyRoutine(string Name, IReadOnlyList<string> Steps);

/// <summary>
/// "Create a routine called movie night: open Firefox, make it full screen and set the volume to 60", "when I say good night, pause the
/// music and tell me tomorrow's weather". Each step is something JARVIS carries out by rule; one he can't do is told when it's made, not at midnight.
/// </summary>
public sealed partial class RoutineBook
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string? _file;
    private readonly Func<string, bool> _runnable;
    private readonly Lock _lock = new();
    private List<MyRoutine> _all = [];

    public RoutineBook(string? file, Func<string, bool> runnable, IReadOnlyList<MyRoutine>? first = null)
    {
        (_file, _runnable) = (file, runnable);
        try
        {
            if (file is not null && File.Exists(file)) _all = JsonSerializer.Deserialize<List<MyRoutine>>(File.ReadAllText(file)) ?? [];
            else if (first is not null) { _all = [.. first]; Save(); }
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    public IReadOnlyList<MyRoutine> All { get { lock (_lock) return _all.ToList(); } }

    private static string Key(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}\s]", " "), @"\b(?:the|my|a|an|routine|jarvis|please|sir)\b|\s+", " ").Replace("  ", " ").Trim() is var k ? Regex.Replace(k, @"\s+", " ").Trim() : "";

    /// <summary>The routine he means by saying its name, alone or after "run", "start"…</summary>
    public MyRoutine? Called(string request)
    {
        var t = Regex.Replace(ListenGate.StripName(request), @"^(?:please\s+)?(?:run|start|do|begin|launch|play|activate|time for|it's time for|it's)\s+", "", RegexOptions.IgnoreCase);
        var (plain, stripped) = (Key(ListenGate.StripName(request)), Key(t));
        lock (_lock) return _all.Find(r => Key(r.Name) is { Length: > 0 } k && (k == plain || k == stripped));
    }

    /// <summary>Making, changing, listing and removing. Null when it isn't about routines.</summary>
    public AgendaReply? Handle(string request, bool his)
    {
        var said = Regex.Replace(ListenGate.StripName(request).Replace('’', '\''), @"\s+", " ").Trim().TrimEnd('.', '!', '?');
        if (Listing().IsMatch(said)) return new(All.Count == 0 ? "You have no routines yet. Say, for example: create a routine called movie night, open Firefox and set the volume to 60." : $"Your routines: {string.Join("; ", All.Select(r => $"{r.Name} ({string.Join(", then ", r.Steps)})"))}.");
        if (Delete().Match(said) is { Success: true } d)
        {
            if (!his) return new("Only the owner can change routines.", false);
            var name = Key(d.Groups["name"].Value);
            lock (_lock)
            {
                if (_all.RemoveAll(r => Key(r.Name) == name) == 0) return new($"There's no routine called {d.Groups["name"].Value.Trim()}.", false);
                Save();
            }
            return new($"The routine {d.Groups["name"].Value.Trim()} is gone.");
        }
        var m = Create().Match(said);
        if (!m.Success) m = WhenISay().Match(said);
        if (!m.Success) return null;
        if (!his) return new("Only the owner can make routines.", false);
        var called = m.Groups["name"].Value.Trim(' ', ',', ':', '"', '\'');
        var steps = Steps(m.Groups["steps"].Value, _runnable, listed: true);
        // "When I say brief, keep it short" is how he wants things, not a routine: that's for the memory.
        var bad = steps.Where(s => !_runnable(s)).ToList();
        if (bad.Count > 0) return m.Groups["when"].Success && bad.Count == steps.Count ? null : new($"I can't do \"{bad[0]}\" as a step, so I haven't saved it. Say that step the way you'd ask me for it.", false);
        if (Key(called).Length < 2 || _runnable(called)) return new($"\"{called}\" already means something to me. Give the routine another name.", false);
        lock (_lock)
        {
            _all.RemoveAll(r => Key(r.Name) == Key(called));
            _all.Add(new(called, steps));
            Save();
        }
        return new($"Saved. When you say \"{called}\", I'll {string.Join(", then ", steps.Select(s => char.ToLowerInvariant(s[0]) + s[1..]))}.");
    }

    /// <summary>
    /// Several requests in one sentence. A new one only starts where what follows is a request by itself, so "put Firefox and Files side by
    /// side" stays one, and what belongs to a reminder stays in it.
    /// </summary>
    /// <param name="listed">He is listing steps: a comma or "then" always starts the next one, so one he can't do is noticed.</param>
    public static IReadOnlyList<string> Steps(string text, Func<string, bool> runnable, bool listed = false)
    {
        var parts = Joints().Split(text.Trim().TrimEnd('.', '!')).ToList();
        var joints = Joints().Matches(text.Trim().TrimEnd('.', '!')).Select(m => m.Value).ToList();
        var steps = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i].Trim(' ', ',');
            if (part.Length == 0) continue;
            var reminder = steps.Count > 0 && Regex.IsMatch(steps[^1], @"\bremind me\b|\breminder\b", RegexOptions.IgnoreCase) && !joints[i - 1].Contains("then", StringComparison.OrdinalIgnoreCase);
            var next = listed && steps.Count > 0 && Regex.IsMatch(joints[i - 1], "[,;]|then", RegexOptions.IgnoreCase);
            if (steps.Count == 0 || next || !reminder && runnable(part) && runnable(steps[^1])) steps.Add(part);
            else steps[^1] += joints[i - 1] + part;
        }
        return steps;
    }

    /// <summary>Whether each part after the first opens like a request: "how are Server One and Server Two" is one question.</summary>
    public static bool Several(IReadOnlyList<string> steps) => steps.Count > 1 && steps.Skip(1).All(s => Starts().IsMatch(s));

    [GeneratedRegex(@"^(?:please |also )?(?:open|close|play|pause|set|turn|make|create|copy|rename|find|lock|put|move|tell|give|read|show|check|remind|wake|say|run|start|stop|what|how|when|who|is|are|will|convert|translate|look|minimi[sz]e|maximi[sz]e|mute|unmute|switch|cancel|search|go|type|press|take|good|brief)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Starts();

    private void Save()
    {
        if (_file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_all, Json));
        File.Move(_file + ".tmp", _file, overwrite: true);
    }

    [GeneratedRegex(@",?\s+(?:and then|then|after that|afterwards|and also|and)\s+|\s*[,;]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Joints();
    [GeneratedRegex(@"^(?:(?:what|which) (?:are my |of my )?routines(?: do (?:i|you) have| are there)?|(?:list|show me|tell me|what are) (?:my |the |your )?routines)$", RegexOptions.IgnoreCase)]
    private static partial Regex Listing();
    [GeneratedRegex(@"^(?:please )?(?:delete|remove|forget) (?:the |my )?(?:routine (?:called |named )?(?<name>.+)|(?<name>.+?) routine)$", RegexOptions.IgnoreCase)]
    private static partial Regex Delete();
    [GeneratedRegex(@"^(?:please |can you |could you )?(?:create|make|add|save|set up|new|build)\s+(?:a |an |me a |my )?(?:new )?routine\s+(?:called|named|for)?\s*(?<name>[^:,]{2,40}?)\s*(?::|,|\bthat\b|\bto\b|\bwhich\b|\bwith\b)\s*(?:it should |should |the steps? )?(?<steps>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Create();
    [GeneratedRegex(@"^(?:from now on,? )?(?<when>when(?:ever)? i say)\s+(?<name>[^:,]{2,40}?)\s*[,:]\s*(?:please |i want you to |you should |then )?(?<steps>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex WhenISay();
}
