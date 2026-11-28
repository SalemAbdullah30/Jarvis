using System.Text.RegularExpressions;

namespace Jarvis.Core.Everyday;

/// <summary>One thing that was copied: text, or an image (kept as PNG).</summary>
public sealed record ClipItem(DateTime At, string? Text, byte[]? Png = null, int Width = 0, int Height = 0, string? App = null)
{
    public bool IsImage => Png is not null;

    /// <summary>"Meeting notes for Friday…" or "an image, 1280×720".</summary>
    public string Preview(int max = 70)
    {
        if (IsImage) return $"an image, {Width}×{Height}";
        var t = Regex.Replace(Text ?? "", @"\s+", " ").Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>
/// What the owner copied, newest first, in memory only: nothing is written to disk, and it's gone when
/// JARVIS closes. Content that apps mark private (password managers do) never arrives here, and text
/// that looks like a password, key or card number is dropped too.
/// </summary>
public sealed partial class ClipboardHistory
{
    public const int MaxItems = 30;
    public const int MaxImages = 8;
    public const int MaxTextLength = 100_000;
    private readonly List<ClipItem> _items = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<ClipItem> Items { get { lock (_lock) return _items.ToList(); } }

    /// <summary>Adds a copy. False when it was skipped (empty, a secret, or the same as the last one).</summary>
    public bool Add(ClipItem item)
    {
        if (item.IsImage ? item.Png!.Length == 0 : string.IsNullOrWhiteSpace(item.Text)) return false;
        if (!item.IsImage && (LooksSecret(item.Text!) || item.Text!.Length > MaxTextLength)) return false;
        lock (_lock)
        {
            if (_items.Count > 0 && Same(_items[0], item)) return false;
            _items.RemoveAll(i => Same(i, item)); // copied again: it moves to the top
            _items.Insert(0, item);
            var images = _items.Where(i => i.IsImage).Skip(MaxImages).ToList();
            foreach (var old in images) _items.Remove(old);
            while (_items.Count > MaxItems) _items.RemoveAt(_items.Count - 1);
            return true;
        }
    }

    /// <summary>
    /// Which item he means: "2" (the second newest), "the one before", "the last one", "the image",
    /// or words from it ("the address", "the link"). Null when nothing fits.
    /// </summary>
    public ClipItem? Pick(string spoken)
    {
        var s = spoken.Trim().ToLowerInvariant();
        lock (_lock)
        {
            if (_items.Count == 0) return null;
            if (int.TryParse(s, out var n)) return n >= 1 && n <= _items.Count ? _items[n - 1] : null;
            var ordinal = Ordinal(s);
            if (ordinal is { } o) return o >= 1 && o <= _items.Count ? _items[o - 1] : null;
            if (s is "" or "last" or "the last one" or "latest" or "newest" or "it" or "that") return _items[0];
            if (Regex.IsMatch(s, @"^(before|earlier)$|\b(before (that|this|it)|the one before|previous|earlier one)\b")) return _items.Count > 1 ? _items[1] : null;
            if (Regex.IsMatch(s, @"\b(image|picture|screenshot|photo)\b")) return _items.FirstOrDefault(i => i.IsImage);
            if (Regex.IsMatch(s, @"\b(link|url|website)\b")) return _items.FirstOrDefault(i => i.Text is { } t && Url().IsMatch(t));
            if (Regex.IsMatch(s, @"\b(e-?mail address|email)\b")) return _items.FirstOrDefault(i => i.Text is { } t && Email().IsMatch(t));
            var words = Words(s);
            if (words.Count == 0) return null;
            return _items.Where(i => !i.IsImage)
                .Select(i => (Item: i, Score: words.Count(w => i.Text!.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Score * 2 >= words.Count && x.Score > 0)
                .OrderByDescending(x => x.Score).Select(x => x.Item).FirstOrDefault();
        }
    }

    public int Clear()
    {
        lock (_lock)
        {
            var n = _items.Count;
            _items.Clear();
            return n;
        }
    }

    /// <summary>The numbered list for the model and the island.</summary>
    public string Describe(int max = 10)
    {
        var items = Items;
        if (items.Count == 0) return "Nothing copied since JARVIS started.";
        return string.Join("\n", items.Take(max).Select((i, k) => $"{k + 1}. {i.Preview(120)}{(i.App is { Length: > 0 } a ? $" (from {a})" : "")}"));
    }

    public static bool LooksSecret(string text) => Secret().IsMatch(text);

    private static bool Same(ClipItem a, ClipItem b) =>
        a.IsImage == b.IsImage && (a.IsImage ? a.Png!.AsSpan().SequenceEqual(b.Png!) : a.Text == b.Text);

    private static int? Ordinal(string s) => Regex.Match(s, @"\b(first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)\b") is { Success: true } m
        ? Array.IndexOf(new[] { "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth" }, m.Value) + 1
        : null;

    private static List<string> Words(string s) =>
        Regex.Matches(s, @"[a-z0-9@.\-]{3,}").Select(m => m.Value)
            .Where(w => w is not ("the" or "one" or "that" or "with" or "copied" or "copy" or "about" or "thing" or "text" or "from" or "said" or "says")).ToList();

    // A password manager marks its copies private; this is the backstop for everything else.
    [GeneratedRegex(@"\b(?:password|passcode|passwd|api[_ -]?key|secret[_ -]?key|private key|access[_ -]?token|auth[_ -]?token|bearer)\b\s*[:=]|-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:sk|pk|rk)[-_](?:live|test|proj)?[-_]?[A-Za-z0-9]{16,}|\bgh[pousr]_[A-Za-z0-9]{20,}|\bxox[abprs]-[A-Za-z0-9-]{10,}|\bAKIA[0-9A-Z]{16}\b|\b(?:\d[ -]?){13,19}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    [GeneratedRegex(@"https?://\S+|\bwww\.\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.]+")]
    private static partial Regex Email();
}
