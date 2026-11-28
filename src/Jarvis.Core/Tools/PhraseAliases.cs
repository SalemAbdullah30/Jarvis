using Jarvis.Core.Config;

namespace Jarvis.Core.Tools;

/// <summary>
/// Phrases the owner taught JARVIS, e.g. "coffee" means "keep my PC awake". A taught phrase is rewritten into the
/// command it points to, once, before the normal command words are read, so the command itself does the work.
/// </summary>
public static class PhraseAliases
{
    public const int MaxPhrases = 50;

    public static IReadOnlyList<PhraseAlias> Current { get; set; } = [];

    /// <summary>The command text for a taught phrase, or the text unchanged when nothing matches.</summary>
    public static string Resolve(string text)
    {
        if (Current.Count == 0) return text;
        var key = Key(text);
        if (key.Length == 0) return text;
        foreach (var phrase in Current)
            if (Key(phrase.Say) == key) return phrase.Does.Trim();
        return text;
    }

    /// <summary>Lower case, single spaces, no end punctuation: how two phrases are compared.</summary>
    public static string Key(string s) =>
        string.Join(' ', s.Trim().TrimEnd('.', '!', '?').ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Plain problems with a list of phrases; empty means it's fine to save.</summary>
    public static List<string> Validate(IEnumerable<PhraseAlias> phrases)
    {
        var problems = new List<string>();
        var list = phrases.ToList();
        if (list.Count > MaxPhrases) problems.Add($"Up to {MaxPhrases} phrases.");
        var seen = new HashSet<string>();
        foreach (var phrase in list)
        {
            var say = Key(phrase.Say ?? "");
            if (say.Length < 2 || say.Length > 60) problems.Add("Each phrase you say needs 2 to 60 letters.");
            else if (!seen.Add(say)) problems.Add($"\"{say}\" is in the list twice.");
            if (string.IsNullOrWhiteSpace(phrase.Does) || phrase.Does.Length > 200)
                problems.Add($"Tell JARVIS what \"{say}\" should do (up to 200 letters).");
        }
        return problems;
    }
}
