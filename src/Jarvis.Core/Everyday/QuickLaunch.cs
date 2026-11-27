using System.Text.Json;

namespace Jarvis.Core.Everyday;

/// <summary>
/// Apps pinned for one-word launching: "launch two", "open Spotify from my quick launch". It keeps names only;
/// the app itself is found the same way "open X" finds it. Saved as a small JSON list.
/// </summary>
public sealed class QuickLaunchList
{
    public const int Max = 12;

    public enum PinResult { Added, AlreadyPinned, Full, Empty }

    private readonly List<string> _names = [];

    public IReadOnlyList<string> Names => _names;

    public PinResult Pin(string name)
    {
        var clean = Clean(name);
        if (clean.Length < 2) return PinResult.Empty;
        if (_names.Any(n => n.Equals(clean, StringComparison.OrdinalIgnoreCase))) return PinResult.AlreadyPinned;
        if (_names.Count >= Max) return PinResult.Full;
        _names.Add(clean);
        return PinResult.Added;
    }

    public bool Unpin(string name)
    {
        var clean = Clean(name);
        var at = _names.FindIndex(n => n.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            // "take Spotify off" should still match "Spotify (desktop)"
            at = _names.FindIndex(n => n.Contains(clean, StringComparison.OrdinalIgnoreCase) || clean.Contains(n, StringComparison.OrdinalIgnoreCase));
        }
        if (at < 0) return false;
        _names.RemoveAt(at);
        return true;
    }

    /// <summary>The pinned name for a spoken item: a position ("two", "2", "second") or a name. Null when nothing matches.</summary>
    public string? Find(string spoken)
    {
        var s = Clean(spoken).ToLowerInvariant();
        if (s.Length == 0) return null;
        if (Position(s) is { } at) return at < _names.Count ? _names[at] : null;
        var exact = _names.FirstOrDefault(n => n.Equals(s, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        return _names.FirstOrDefault(n => n.Contains(s, StringComparison.OrdinalIgnoreCase) || s.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Numbered lines for speaking or the notch: "1. Spotify", "2. Brave".</summary>
    public IReadOnlyList<string> Lines() => _names.Select((n, i) => $"{i + 1}. {n}").ToList();

    public string Json() => JsonSerializer.Serialize(_names);

    /// <summary>Reads the saved list. A broken file gives an empty list rather than an error.</summary>
    public static QuickLaunchList FromJson(string? json)
    {
        var list = new QuickLaunchList();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            foreach (var n in JsonSerializer.Deserialize<List<string>>(json) ?? [])
                list.Pin(n);
        }
        catch (JsonException)
        {
            return new QuickLaunchList();
        }
        return list;
    }

    private static string Clean(string s) => s.Trim().Trim('"', '\'', ' ').Trim().TrimEnd('.', '!', '?').Trim();

    private static readonly string[] Words = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth"];
    private static readonly string[] Numbers = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    /// <summary>Zero-based position for "2", "two", "second" or "the second one". Null when the words aren't a position.</summary>
    private static int? Position(string s)
    {
        var w = s.Replace("the ", "").Replace(" one", "").Replace(" item", "").Replace(" number", "").Trim();
        if (int.TryParse(w, out var n) && n is >= 1 and <= Max) return n - 1;
        for (var i = 0; i < Words.Length; i++)
            if (w == Words[i] || w == Numbers[i]) return i;
        return null;
    }
}
