using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// Meaning, not just matching words: a small local embedding model in Ollama turns text into numbers
/// so "where do my games live" finds "my Steam games are on the D drive". Optional: when the model
/// isn't installed every caller falls back to plain word matching.
/// </summary>
public sealed class OllamaEmbedder(HttpClient http, string model)
{
    public string Model => model;
    /// <summary>False once Ollama said the model isn't there (asked again after JARVIS restarts).</summary>
    public bool Available { get; private set; } = true;

    public async Task<float[][]?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (!Available || texts.Count == 0) return null;
        try
        {
            var body = new JsonObject { ["model"] = model, ["input"] = new JsonArray(texts.Select(t => (JsonNode)t).ToArray()), ["keep_alive"] = "30m" };
            using var response = await http.PostAsJsonAsync("api/embed", body, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if (text.Contains("not found", StringComparison.OrdinalIgnoreCase)) Available = false;
                return null;
            }
            return Parse(text, texts.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public static float[][]? Parse(string json, int expected)
    {
        try
        {
            var root = JsonNode.Parse(json) as JsonObject;
            if (root?["embeddings"] is not JsonArray rows || rows.Count != expected) return null;
            return rows.Select(r => (r as JsonArray ?? []).Select(v => v!.GetValue<float>()).ToArray()).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

public static class Vectors
{
    public static double Cosine(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    public static string Pack(float[] v)
    {
        var bytes = new byte[v.Length * 4];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    public static float[] Unpack(string? s)
    {
        if (string.IsNullOrEmpty(s)) return [];
        try
        {
            var bytes = Convert.FromBase64String(s);
            var v = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, v, 0, v.Length * 4);
            return v;
        }
        catch (FormatException)
        {
            return [];
        }
    }
}

/// <param name="Talk">Said in conversation with the model, not a report, news or an order.</param>
public sealed record PastTurn(DateTime At, string Said, string Reply, string? Vector = null, bool Talk = false);

/// <summary>
/// What the owner and JARVIS said to each other, kept on this PC (data\history.jsonl) so he can ask
/// "what did you tell me about that game yesterday?". Turns with passwords, keys or card numbers are
/// never kept. Old turns fall off after 90 days or 3,000 turns. "Forget our conversations" wipes it.
/// </summary>
public sealed partial class ConversationHistory
{
    public const int MaxTurns = 3000;
    private readonly string _file;
    private readonly Lock _lock = new();
    private List<PastTurn>? _turns;

    public ConversationHistory(string file) => _file = file;

    /// <summary>He wants it forgotten: all of it, or that day. What else remembers goes along.</summary>
    public event Action<DateTime?>? Forgotten;
    /// <summary>Everything that's kept, oldest first.</summary>
    public IReadOnlyList<PastTurn> All() { lock (_lock) return Load().ToList(); }

    public int Count { get { lock (_lock) return Load().Count; } }

    /// <summary>Adds a turn. Returns false when it wasn't kept (empty, or it held a secret).</summary>
    public bool Add(PastTurn turn, DateTime nowLocal)
    {
        if (turn.Said.Trim().Length < 2 || Secret().IsMatch(turn.Said) || Secret().IsMatch(turn.Reply)) return false;
        lock (_lock)
        {
            var turns = Load();
            turns.Add(turn with { Said = Cut(turn.Said, 600), Reply = Cut(turn.Reply, 1200) });
            var trimmed = turns.RemoveAll(t => nowLocal - t.At > TimeSpan.FromDays(90)) > 0;
            if (turns.Count > MaxTurns) { turns.RemoveRange(0, turns.Count - MaxTurns); trimmed = true; }
            if (trimmed) SaveAll(turns);
            else Append(turns[^1]);
        }
        return true;
    }

    /// <summary>Gives the newest turn its embedding once it's ready (saved with the next rewrite).</summary>
    public void SetVector(DateTime at, string said, float[] vector)
    {
        lock (_lock)
        {
            var turns = Load();
            var i = turns.FindLastIndex(t => t.At == at && t.Said == Cut(said, 600));
            if (i < 0) return;
            turns[i] = turns[i] with { Vector = Vectors.Pack(vector) };
            SaveAll(turns);
        }
    }

    /// <summary>
    /// The past turns that best answer "what did we say about …": meaning first when there's a
    /// query vector, words otherwise; a "yesterday"/"last week" window narrows it.
    /// </summary>
    public IReadOnlyList<PastTurn> Search(string query, float[]? queryVector, DateTime nowLocal, int max = 6)
    {
        var (from, to) = When(query, nowLocal);
        var words = Words(query);
        lock (_lock)
        {
            var pool = Load().Where(t => t.At >= from && t.At < to).ToList();
            if (words.Count == 0 && queryVector is null) return pool.TakeLast(max).ToList();
            return pool.Select(t =>
                {
                    var v = Vectors.Unpack(t.Vector);
                    var meaning = queryVector is not null && v.Length == queryVector.Length ? Vectors.Cosine(queryVector, v) : 0;
                    var overlap = words.Count == 0 ? 0 : Words(t.Said + " " + t.Reply).Count(words.Contains) / (double)words.Count;
                    return (Turn: t, Score: meaning * 2 + overlap);
                })
                .Where(x => x.Score >= (queryVector is null ? 0.34 : 1.0) || (words.Count == 0 && queryVector is null))
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Turn.At)
                .Take(max).Select(x => x.Turn).OrderBy(t => t.At).ToList();
        }
    }

    /// <summary>Removes everything (or just one day's turns).</summary>
    public int Forget(DateTime? day = null)
    {
        Forgotten?.Invoke(day);
        lock (_lock)
        {
            var turns = Load();
            var n = day is null ? turns.Count : turns.RemoveAll(t => t.At.Date == day.Value.Date);
            if (day is null) turns.Clear();
            SaveAll(turns);
            return n;
        }
    }

    /// <summary>One conversation, by the moments of its turns. What he asked to be remembered isn't in here and stays.</summary>
    public int Remove(IReadOnlySet<DateTime> at)
    {
        lock (_lock)
        {
            var turns = Load();
            var n = turns.RemoveAll(t => at.Contains(t.At));
            if (n > 0) SaveAll(turns);
            return n;
        }
    }

    /// <summary>"yesterday", "this morning", "last week", "today" → a time window (else the last 90 days).</summary>
    public static (DateTime From, DateTime To) When(string query, DateTime now)
    {
        var q = query.ToLowerInvariant();
        var today = now.Date;
        if (q.Contains("yesterday")) return (today.AddDays(-1), today);
        if (q.Contains("this morning")) return (today, today.AddHours(12));
        if (q.Contains("today") || q.Contains("earlier")) return (today, now.AddMinutes(1));
        if (q.Contains("last night")) return (today.AddDays(-1).AddHours(17), today.AddHours(5));
        if (q.Contains("last week")) return (today.AddDays(-14), today.AddDays(-6));
        if (q.Contains("this week")) return (today.AddDays(-(int)today.DayOfWeek), now.AddMinutes(1));
        return (now.AddDays(-90), now.AddMinutes(1));
    }

    private List<PastTurn> Load()
    {
        if (_turns is not null) return _turns;
        _turns = [];
        try
        {
            if (File.Exists(_file))
                foreach (var line in File.ReadLines(_file))
                {
                    if (line.Length == 0) continue;
                    try
                    {
                        if (JsonSerializer.Deserialize<PastTurn>(line) is { } t) _turns.Add(t);
                    }
                    catch (JsonException)
                    {
                    }
                }
        }
        catch (IOException)
        {
        }
        return _turns;
    }

    private void Append(PastTurn turn)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.AppendAllText(_file, JsonSerializer.Serialize(turn) + "\n");
        }
        catch (IOException)
        {
        }
    }

    private void SaveAll(List<PastTurn> turns)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllLines(temp, turns.Select(t => JsonSerializer.Serialize(t)));
            File.Move(temp, _file, overwrite: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static HashSet<string> Words(string text) =>
        WordPattern().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 2 && !Stop.Contains(w)).ToHashSet();

    private static readonly HashSet<string> Stop =
    [
        "the", "and", "for", "you", "your", "are", "was", "that", "this", "with", "what", "when", "where", "which", "who", "how", "did",
        "can", "could", "would", "should", "please", "jarvis", "about", "have", "has", "from", "into", "out", "its", "said", "say", "tell",
        "told", "talk", "talked", "talking", "asked", "ask", "yesterday", "today", "week", "last", "earlier", "morning", "night", "again",
        "remind", "remember", "what's", "thing", "things", "were", "we", "our", "me", "my", "there", "they", "just",
    ];

    [GeneratedRegex(@"\b(?:password|passcode|passwd|pin code|api key|secret key|private key|access token|auth token|recovery code|seed phrase|social security|ssn|credit card|card number|cvv|bank account|routing number)\b|\b\d{12,19}\b|\b(?:sk|pk|ghp|xox[bp])[-_][A-Za-z0-9]{10,}", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    [GeneratedRegex(@"[a-z0-9']+")]
    private static partial Regex WordPattern();
}
