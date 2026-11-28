using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jarvis.Core.Learning;

/// <summary>
/// A correction the owner made, kept for good: what he said, what he meant, the one line to remember next time, and the
/// tool that did the right thing (taken from the real call, not guessed). Lessons never expire, because he may say
/// the same thing again long after.
/// </summary>
public sealed record Lesson(string Id, string Heard, string Meant, string Note, string? Tool, string? Args, DateTime Learned);

/// <summary>What JARVIS has been taught by correction, in data/lessons.json (local, never sent anywhere).</summary>
public sealed class Lessons(string file)
{
    private readonly Lock _lock = new();
    private List<Lesson> _items = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly HashSet<string> Filler =
        ["the", "and", "you", "that", "this", "for", "with", "just", "not", "what", "say", "said", "did", "was", "are", "but", "from", "when", "then", "its", "it's", "isn't", "don't", "didn't", "i", "me", "my", "to", "of", "in", "on", "is", "a", "an", "be", "so"];

    public int Count { get { lock (_lock) return _items.Count; } }

    public IReadOnlyList<Lesson> All { get { lock (_lock) return _items.ToList(); } }

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                _items = File.Exists(file) ? JsonSerializer.Deserialize<List<Lesson>>(File.ReadAllText(file), Json) ?? [] : [];
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // Never overwrite a file we could not read: keep a copy so the lessons can be recovered by hand.
                try { File.Copy(file, file + ".unreadable", true); } catch (IOException) { }
                _items = [];
            }
        }
    }

    /// <summary>Saves a correction. The same thing said again replaces the old lesson, keeping its id.</summary>
    public Lesson Add(string heard, string meant, string note, string? tool, string? args)
    {
        lock (_lock)
        {
            var key = Key(heard);
            var old = _items.FindIndex(l => Key(l.Heard) == key);
            var lesson = new Lesson(
                old >= 0 ? _items[old].Id : Guid.NewGuid().ToString("N")[..8],
                heard.Trim(), meant.Trim(), note.Trim(), tool, args, DateTime.Now);
            if (old >= 0) _items[old] = lesson; else _items.Add(lesson);
            Save();
            return lesson;
        }
    }

    /// <summary>Forgets the lessons whose heard words match what the owner names (only when he asks). Returns how many.</summary>
    public int Forget(string heard)
    {
        lock (_lock)
        {
            var key = Key(heard);
            if (key.Length == 0) return 0;
            var gone = _items.RemoveAll(l => Key(l.Heard) == key || l.Id == heard.Trim());
            if (gone > 0) Save();
            return gone;
        }
    }

    /// <summary>The lessons that share the most words with the request, best first. Only those with some overlap.</summary>
    public IReadOnlyList<Lesson> Recall(string request, int max)
    {
        var words = Words(request);
        if (words.Count == 0) return [];
        lock (_lock)
        {
            return _items
                .Select(l => (Lesson: l, Score: Words(l.Heard + " " + l.Meant + " " + l.Note).Count(words.Contains)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Lesson.Learned)
                .Take(max).Select(x => x.Lesson).ToList();
        }
    }

    /// <summary>
    /// The check that runs at startup: a lesson whose tool isn't even offered for its own words can't work, so it's
    /// reported. <paramref name="offeredFor"/> gives the tool names the router offers for a request.
    /// </summary>
    public IReadOnlyList<Lesson> Unreachable(Func<string, IReadOnlySet<string>> offeredFor)
    {
        lock (_lock)
            return _items.Where(l => l.Tool is not null && !offeredFor(l.Heard).Contains(l.Tool)).ToList();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
        File.Move(temp, file, true);
    }

    private static string Key(string text) => string.Join(' ', Words(text, keepFiller: true));

    private static HashSet<string> Words(string text, bool keepFiller = false)
    {
        var parts = new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Where(w => w.Length >= 3 && (keepFiller || !Filler.Contains(w))).ToHashSet();
    }
}

/// <summary>The lines JARVIS reads before he answers: what the owner taught him that fits this request.</summary>
public static class LessonPrompt
{
    /// <summary>Empty when no lesson fits. His words and the lesson beat his own guess.</summary>
    public static string For(IReadOnlyList<Lesson> recalled)
    {
        if (recalled.Count == 0) return "";
        var lines = recalled.Select(l => $"- Salem said \"{l.Heard}\" and meant \"{l.Meant}\". Next time: {l.Note}");
        return "What Salem taught you by correcting you (his words beat your guess; follow them):\n" + string.Join("\n", lines);
    }
}
