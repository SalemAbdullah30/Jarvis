namespace Jarvis.Core.Speech;

/// <summary>
/// Works out how to say a word's -s form from the base word's sounds: "apps" = "app" + s, "mentions" =
/// "mention" + z, "boxes" = "box" + ɪz, "cities" = "city" + z, "the owner's" = "the owner" + z. English rule: after
/// p, t, k, f, θ it's s; after s, z, sh, zh, ch, j it's ɪz; otherwise z.
/// </summary>
public static class KokoroForms
{
    private static readonly HashSet<string> Voiceless = ["p", "t", "k", "f", "θ"];
    private static readonly HashSet<string> Sibilant = ["s", "z", "ʃ", "ʒ", "ʧ", "ʤ"];

    /// <param name="lookup">A word's sounds from the lexicon (space-separated), or null if it isn't there.</param>
    public static string? Derive(string word, Func<string, string?> lookup)
    {
        var w = word.ToLowerInvariant().Replace('’', '\'');
        if (w.Length < 3 || !w.All(c => char.IsAsciiLetterLower(c) || c == '\'')) return null;
        foreach (var (stem, ending) in Bases(w))
        {
            if (stem.Length < 2 || lookup(stem) is not { Length: > 0 } sounds) continue;
            var last = sounds.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];
            var suffix = ending == "es" && !Sibilant.Contains(last) ? null
                : Sibilant.Contains(last) ? "ɪ z" : Voiceless.Contains(last) ? "s" : "z";
            if (suffix is null) continue;
            return $"{sounds} {suffix}";
        }
        return null;
    }

    private static IEnumerable<(string Stem, string Ending)> Bases(string w)
    {
        if (w.EndsWith("'s", StringComparison.Ordinal)) yield return (w[..^2], "s");
        if (w.EndsWith("ies", StringComparison.Ordinal)) yield return (w[..^3] + "y", "s");
        if (w.EndsWith("es", StringComparison.Ordinal)) yield return (w[..^2], "es");
        if (w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal)) yield return (w[..^1], "s");
    }
}
