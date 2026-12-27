using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

public sealed record MemoryFact(string Id, string Text, DateTime Created, string? Category = null);

/// <summary>
/// Things the owner asks JARVIS to remember ("my Steam games are on D:", "my main game is Call of Duty").
/// Kept in data/memory.json on this PC only. The facts that matter for a request are given to the
/// model with it, so they shape what he does. Passwords, keys and card numbers are refused.
/// </summary>
public sealed partial class LongTermMemory
{
    public const int MaxFacts = 300;
    private readonly string _file;
    private readonly object _lock = new();
    private List<MemoryFact> _facts = [];

    public LongTermMemory(string file)
    {
        _file = file;
        try
        {
            if (File.Exists(file)) _facts = JsonSerializer.Deserialize<List<MemoryFact>>(File.ReadAllText(file)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _facts = [];
        }
    }

    public IReadOnlyList<MemoryFact> All()
    {
        lock (_lock) return _facts.ToList();
    }

    /// <summary>Whether the words hold a password, key, code or card number: never kept, and never written to a log.</summary>
    public static bool HasSecret(string text) => Secret().IsMatch(text);

    public (bool Ok, string Message) Add(string text, DateTime now)
    {
        var (ok, message, _, _) = Put(text, now);
        return (ok, message);
    }

    /// <summary>Like <see cref="Add"/>, and says which fact it is and which one it replaced, so it can be taken back.</summary>
    public (bool Ok, string Message, MemoryFact? Fact, MemoryFact? Replaced) Put(string text, DateTime now)
    {
        var fact = Tidy(text);
        if (fact.Length < 3) return (false, "There's nothing to remember there.", null, null);
        if (fact.Length > 300) return (false, "That's too long to remember as one fact; say it shorter.", null, null);
        if (Secret().IsMatch(fact)) return (false, "I won't keep passwords, keys, codes or card numbers. Use a password manager for those.", null, null);
        lock (_lock)
        {
            var same = _facts.FirstOrDefault(f => string.Equals(f.Text, fact, StringComparison.OrdinalIgnoreCase));
            if (same is not null) return (true, $"I already know that: {same.Text}", same, null);
            // The same thing in other words is no second fact; one that says more takes the place of the one that says less.
            // Every word and number counts, in its order: "at 9" and "at 10", "I like" and "I don't like" are different things.
            var words = Bare(fact);
            if (_facts.FirstOrDefault(f => Bare(f.Text) is var w && (w.SequenceEqual(words) || words.Count >= 3 && w.Take(words.Count).SequenceEqual(words))) is { } again) return (true, $"I already know that: {again.Text}", again, null);
            // A newer fact about the same thing replaces the older one ("my main game is X" → "… is Y").
            var replaced = _facts.FirstOrDefault(f => SameSubject(f.Text, fact)) ?? _facts.FirstOrDefault(f => Bare(f.Text) is { Count: >= 3 } w && w.Count < words.Count && w.SequenceEqual(words.Take(w.Count)));
            if (replaced is not null) _facts.Remove(replaced);
            if (_facts.Count >= MaxFacts) _facts.RemoveAt(0);
            var added = new MemoryFact(Guid.NewGuid().ToString("N")[..10], fact, now);
            _facts.Add(added);
            Save();
            return (true, replaced is null ? $"Remembered: {fact}" : $"Updated: {fact} (was: {replaced.Text})", added, replaced);
        }
    }

    /// <summary>What a fact is about, as its first words: "My favourite colour is teal" → "My favourite colour is". Null: no single value.</summary>
    public static string? SubjectOf(string fact) => Subject().Match(fact) is { Success: true } m ? m.Value.Trim() : null;

    public bool Remove(string id) { lock (_lock) { var gone = _facts.RemoveAll(f => f.Id == id) > 0; if (gone) Save(); return gone; } }

    /// <summary>The one he means by its place in the list he was read ("number 3"), or null.</summary>
    public MemoryFact? Numbered(int n) { lock (_lock) return n >= 1 && n <= _facts.Count ? _facts[n - 1] : null; }

    public bool Sort(string id, string? category)
    {
        lock (_lock)
        {
            if (_facts.FindIndex(f => f.Id == id) is not (>= 0 and var i)) return false;
            _facts[i] = _facts[i] with { Category = category };
            Save();
            return true;
        }
    }

    /// <summary>Other words for the same fact, at its place in the list.</summary>
    public (bool Ok, string Message) Correct(string id, string text)
    {
        var fact = Tidy(text);
        if (fact.Length is < 3 or > 300) return (false, "Say it in a short sentence.");
        if (Secret().IsMatch(fact)) return (false, "I won't keep passwords, keys, codes or card numbers. Use a password manager for those.");
        lock (_lock)
        {
            if (_facts.FindIndex(f => f.Id == id) is not (>= 0 and var i)) return (false, "That one is gone.");
            var before = _facts[i].Text;
            _facts[i] = _facts[i] with { Text = fact };
            Save();
            return (true, $"Corrected: {fact}. Before: {before}.");
        }
    }

    /// <summary>Removes the facts that match. Returns what was removed.</summary>
    public IReadOnlyList<MemoryFact> Forget(string what)
    {
        lock (_lock)
        {
            var gone = what.Trim().Equals("everything", StringComparison.OrdinalIgnoreCase)
                ? _facts.ToList()
                : _facts.Where(f => f.Id == what.Trim() || Score(f.Text, Words(what)) >= Math.Max(1, Words(what).Count * 0.6)).ToList();
            foreach (var f in gone) _facts.Remove(f);
            if (gone.Count > 0) Save();
            return gone;
        }
    }

    /// <summary>The facts about a topic, and only those (unlike <see cref="Relevant"/>, which gives them all while there are few).</summary>
    public IReadOnlyList<MemoryFact> Matching(string topic)
    {
        lock (_lock)
        {
            var words = Words(topic);
            return _facts.Where(f => Score(f.Text, words) >= Math.Max(1, words.Count * 0.6)).ToList();
        }
    }

    /// <summary>
    /// The facts worth giving the model for this request (all of them while there are only a few).
    /// With a query embedding, meaning counts too: "where are my games" finds "Steam library is on D:".
    /// </summary>
    public IReadOnlyList<MemoryFact> Relevant(string request, int max = 8, float[]? query = null)
    {
        lock (_lock)
        {
            if (_facts.Count <= max) return _facts.ToList();
            var words = Words(request);
            return _facts.Select(f => (Fact: f, Score: Score(f.Text, words) + Meaning(f, query) + (Instruction().IsMatch(f.Text) ? 0.5 : 0)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Fact.Created)
                .Take(max).Select(x => x.Fact).ToList();
        }
    }

    // ------------------------------------------------------------ embeddings (optional)

    private readonly Dictionary<string, float[]> _vectors = [];
    private string? _vectorModel;

    /// <summary>Scores 0 to about 3: only a close meaning counts, so unrelated facts stay out.</summary>
    private double Meaning(MemoryFact f, float[]? query)
    {
        if (query is null || !_vectors.TryGetValue(f.Id, out var v)) return 0;
        var c = Vectors.Cosine(query, v);
        return c < 0.5 ? 0 : (c - 0.5) * 6;
    }

    /// <summary>Facts without an embedding from this model yet.</summary>
    public IReadOnlyList<MemoryFact> NeedVectors(string model)
    {
        lock (_lock)
        {
            if (_vectorModel != model) { _vectors.Clear(); _vectorModel = model; LoadVectors(model); }
            return _facts.Where(f => !_vectors.ContainsKey(f.Id)).ToList();
        }
    }

    public void SetVectors(string model, IReadOnlyList<(string Id, float[] Vector)> vectors)
    {
        lock (_lock)
        {
            if (_vectorModel != model) { _vectors.Clear(); _vectorModel = model; }
            foreach (var (id, v) in vectors) _vectors[id] = v;
            foreach (var gone in _vectors.Keys.Where(k => _facts.All(f => f.Id != k)).ToList()) _vectors.Remove(gone);
            try
            {
                File.WriteAllText(VectorFile, JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["vectors"] = _vectors.ToDictionary(p => p.Key, p => Vectors.Pack(p.Value)),
                }));
            }
            catch (IOException)
            {
            }
        }
    }

    private string VectorFile => Path.Combine(Path.GetDirectoryName(_file) ?? ".", "memory-vectors.json");

    private void LoadVectors(string model)
    {
        try
        {
            if (!File.Exists(VectorFile)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(VectorFile));
            if (doc.RootElement.GetProperty("model").GetString() != model) return;
            foreach (var p in doc.RootElement.GetProperty("vectors").EnumerateObject())
                if (Vectors.Unpack(p.Value.GetString()) is { Length: > 0 } v) _vectors[p.Name] = v;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }
    }

    /// <summary>The model's note: what the owner asked JARVIS to remember that bears on this request.</summary>
    public string? Note(string request, float[]? query = null)
    {
        var facts = Relevant(request, query: query);
        return facts.Count == 0 ? null
            : "Things Salem told you to remember (use them when they apply):\n" + string.Join("\n", facts.Select(f => "- " + f.Text));
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            // Written beside it and moved into place: a power cut halfway can't leave an empty memory.
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_facts, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _file, overwrite: true);
        }
        catch (IOException)
        {
        }
    }

    // How he wants things done bears on every request, whatever it's about.
    [GeneratedRegex(@"^(?:from now on|in (?:the )?future|always|never|whenever|every time|call me|address me|i prefer)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Instruction();

    private static string Tidy(string text)
    {
        var t = Leading().Replace(text.Trim(), "");
        t = t.Trim().TrimEnd('.');
        return t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;
    }

    /// <summary>"My main game is Call of Duty" and "My main game is Halo" are about the same thing.</summary>
    private static bool SameSubject(string a, string b)
    {
        var ma = Subject().Match(a);
        var mb = Subject().Match(b);
        return ma.Success && mb.Success && string.Equals(ma.Groups[1].Value, mb.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
    }

    private static double Score(string fact, IReadOnlyCollection<string> words)
    {
        var factWords = Words(fact);
        return words.Count(w => factWords.Contains(w) || factWords.Any(f => f.Length > 4 && w.Length > 4 && (f.StartsWith(w[..4]) || w.StartsWith(f[..4]))));
    }

    private static List<string> Bare(string text) => Regex.Matches(text.ToLowerInvariant().Replace('’', '\''), @"[\p{L}\p{N}']+").Select(m => m.Value).Where(w => w is not ("a" or "an" or "the" or "that")).ToList();

    private static HashSet<string> Words(string text) =>
        WordPattern().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 2 && !Stop.Contains(w)).ToHashSet();

    private static readonly HashSet<string> Stop =
    [
        "the", "and", "for", "you", "your", "are", "was", "that", "this", "with", "what", "when", "where", "which", "who", "how",
        "can", "could", "would", "should", "please", "jarvis", "remember", "about", "have", "has", "from", "into", "out", "its",
        "his", "her", "him", "they", "them", "there", "here", "just", "like", "want", "need", "tell", "know", "open", "my",
    ];

    [GeneratedRegex(@"^(?:(?:please|jarvis|okay|ok|hey)[\s,]+)*(?:remember|note|keep in mind|don't forget)(?:\s+that)?[\s,:]+", RegexOptions.IgnoreCase)]
    private static partial Regex Leading();

    [GeneratedRegex(@"\b(?:passwords?|passcodes?|passphrase|passwd|pin code|pin number|pin is|credentials?|iban|cvc|(?:security|verification|login|access|door|gate|alarm|garage|safe|locker|wi-?fi|wifi|router) (?:code|key|pin)|one[- ]time code|api key|secret key|private key|access token|auth token|recovery code|seed phrase|social security|ssn|credit card|card number|cvv|bank account|routing number)\b|\b\d{12,19}\b|\b(?:sk|pk|ghp|xox[bp])[-_][A-Za-z0-9]{10,}", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    [GeneratedRegex(@"^(my\s+[\w\s']{2,40}?|i\s+(?:live\s+in|work\s+(?:at|for|as)|study\s+at)|call\s+me)(?:\s+(?:is|are|=))?(?<=\b(?:is|are|=|in|at|for|as|me))\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Subject();

    [GeneratedRegex(@"[a-z0-9']+")]
    private static partial Regex WordPattern();
}
