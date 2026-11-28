using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Speech;

/// <summary>
/// What JARVIS has learned with the owner's yes, in data/learned.json: extra speech corrections, phrases that
/// run one tool straight away, suggestions waiting for an answer, and the ones he turned down (never asked again).
/// </summary>
public sealed class Learned(string file)
{
    private readonly Lock _lock = new();
    private State _state = new();

    private sealed class State
    {
        public Dictionary<string, string> Corrections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Shortcuts { get; set; } = [];

        /// <summary>Phrases the owner taught that run several commands ("let's begin" → "open brave", "open claude").</summary>
        public Dictionary<string, List<string>> Macros { get; set; } = [];
        public List<Suggestion> Pending { get; set; } = [];
        public List<string> Rejected { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                _state = File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file), Json) ?? new State() : new State();
                _state.Corrections = new Dictionary<string, string>(_state.Corrections, StringComparer.OrdinalIgnoreCase);
                // Phrases learned before the context check ("focus my second monitor" → focus "it") are dropped.
                var stale = _state.Shortcuts.Where(kv => LogLearner.DependsOnContext(kv.Value)).Select(kv => kv.Key).ToList();
                foreach (var key in stale) _state.Shortcuts.Remove(key);
                if (stale.Count > 0) Save();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _state = new State();
            }
        }
    }

    public IReadOnlyDictionary<string, string> Corrections { get { lock (_lock) return new Dictionary<string, string>(_state.Corrections, StringComparer.OrdinalIgnoreCase); } }
    public IReadOnlyList<Suggestion> Pending { get { lock (_lock) return _state.Pending.ToList(); } }
    public IReadOnlySet<string> Rejected { get { lock (_lock) return _state.Rejected.ToHashSet(StringComparer.Ordinal); } }
    public int ShortcutCount { get { lock (_lock) return _state.Shortcuts.Count; } }

    /// <summary>The config's corrections plus the learned ones (the config wins on a clash).</summary>
    public IReadOnlyDictionary<string, string> MergedWith(IReadOnlyDictionary<string, string> config)
    {
        var all = new Dictionary<string, string>(Corrections, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in config) all[kv.Key] = kv.Value;
        return all;
    }

    /// <summary>The commands a taught phrase runs ("let's begin" → "open brave", "open claude"), or null.</summary>
    public IReadOnlyList<string>? Macro(string text)
    {
        var key = LogLearner.Phrase(text);
        lock (_lock) return key.Length > 0 && _state.Macros.TryGetValue(key, out var commands) ? commands.ToList() : null;
    }

    public int MacroCount { get { lock (_lock) return _state.Macros.Count; } }

    /// <summary>Saves (or replaces) a phrase that runs several commands.</summary>
    public void TeachMacro(string phrase, IEnumerable<string> commands)
    {
        var key = LogLearner.Phrase(phrase);
        var list = commands.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        if (key.Length == 0 || list.Count == 0) return;
        lock (_lock)
        {
            _state.Macros[key] = list;
            Save();
        }
    }

    /// <summary>A learned phrase's tool call, or null.</summary>
    public (string Tool, JsonObject Args)? Shortcut(string text)
    {
        var key = LogLearner.Phrase(text);
        string? json;
        lock (_lock) if (!_state.Shortcuts.TryGetValue(key, out json)) return null;
        try
        {
            var o = JsonNode.Parse(json)!.AsObject();
            return (o["tool"]!.GetValue<string>(), (o["args"] as JsonObject)?.DeepClone().AsObject() ?? []);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }

    /// <summary>New findings replace the waiting list (minus what's learned or turned down already).</summary>
    public void SetPending(IEnumerable<Suggestion> found)
    {
        lock (_lock)
        {
            _state.Pending = found.Where(s => !_state.Rejected.Contains(s.Key)
                    && !(s.Kind == "correction" && _state.Corrections.ContainsKey(s.Heard))
                    && !(s.Kind == "shortcut" && _state.Shortcuts.ContainsKey(LogLearner.Phrase(s.Heard))))
                .ToList();
            Save();
        }
    }

    /// <summary>"all", or numbers as said ("1", "2 and 3"). Returns what was learned.</summary>
    public IReadOnlyList<Suggestion> Accept(string which) => Decide(which, accept: true);

    public IReadOnlyList<Suggestion> Reject(string which) => Decide(which, accept: false);

    /// <summary>A speech fix the owner taught by voice ("whenever I say JarvisGBT, that's ChatGPT"): used straight away.</summary>
    public void Teach(string heard, string meant)
    {
        lock (_lock)
        {
            _state.Corrections[heard.Trim()] = meant.Trim();
            _state.Pending.RemoveAll(s => s.Kind == "correction" && s.Heard.Equals(heard.Trim(), StringComparison.OrdinalIgnoreCase));
            Save();
        }
    }

    /// <summary>Forgets a learned correction or phrase ("forget chirgbt").</summary>
    public bool Forget(string heard)
    {
        lock (_lock)
        {
            var gone = _state.Corrections.Remove(heard) | _state.Shortcuts.Remove(LogLearner.Phrase(heard)) | _state.Macros.Remove(LogLearner.Phrase(heard));
            if (gone) Save();
            return gone;
        }
    }

    private List<Suggestion> Decide(string which, bool accept)
    {
        lock (_lock)
        {
            var picked = Pick(which, _state.Pending.Count).Select(i => _state.Pending[i]).ToList();
            foreach (var s in picked)
            {
                _state.Pending.Remove(s);
                if (!accept)
                {
                    if (!_state.Rejected.Contains(s.Key)) _state.Rejected.Add(s.Key);
                    continue;
                }
                if (s.Kind == "correction") _state.Corrections[s.Heard] = s.Meant;
                else _state.Shortcuts[LogLearner.Phrase(s.Heard)] = s.Meant;
            }
            if (picked.Count > 0) Save();
            return picked;
        }
    }

    private static IEnumerable<int> Pick(string which, int count)
    {
        var w = which.Trim().ToLowerInvariant();
        if (w is "" or "all" or "everything" or "all of them" or "them" or "both") return Enumerable.Range(0, count);
        var words = new Dictionary<string, int> { ["one"] = 1, ["first"] = 1, ["two"] = 2, ["second"] = 2, ["three"] = 3, ["third"] = 3, ["four"] = 4, ["fourth"] = 4, ["five"] = 5, ["fifth"] = 5 };
        return w.Split([' ', ',', '&'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => int.TryParse(t, out var n) ? n : words.GetValueOrDefault(t))
            .Where(n => n >= 1 && n <= count).Select(n => n - 1).Distinct().OrderBy(n => n);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(_state, Json));
        }
        catch (IOException)
        {
        }
    }
}
