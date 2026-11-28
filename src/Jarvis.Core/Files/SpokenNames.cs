using System.Text.RegularExpressions;

namespace Jarvis.Core.Files;

/// <summary>
/// The name inside what the owner says. He calls folders "files", puts "the", "a", "new" and "this" around names,
/// and answers a question with just the name ("Random files."). None of those words belong in a name.
/// </summary>
public static partial class SpokenNames
{
    /// <summary>"the new file called "games"." → games. "this folder" and "it" have no name, so they come back as "".</summary>
    public static string Clean(string? spoken)
    {
        var t = Trimmed(spoken);
        t = Regex.Replace(t, @"^(?:please\s+)?(?:(?:the|a|an|my|new|this|that)\s+)+", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(?:file|folder|icon|shortcut)s?\s+(?:(?:called|named|name)\s+)?", "", RegexOptions.IgnoreCase);
        if (Regex.IsMatch(t, @"^(?:file|folder|icon|shortcut|one|it)s?$", RegexOptions.IgnoreCase)) return "";
        t = Regex.Replace(t, @"\s+(?:folder|file|icon|shortcut)$", "", RegexOptions.IgnoreCase);
        return Trimmed(t);
    }

    /// <summary>
    /// What a point-at asks for. With a folder or file word in it, the words around the name go: "file called games" → games,
    /// "the Minecraft folder" → Minecraft. Without such a word it is left as said, so "The Sims" stays "The Sims".
    /// </summary>
    public static string PointName(string? spoken)
    {
        var t = Trimmed(spoken);
        if (!Regex.IsMatch(t, @"\b(?:file|folder|icon|shortcut)s?\b", RegexOptions.IgnoreCase)) return t;
        return Clean(t);
    }

    /// <summary>"this folder", "that file", "it", or nothing at all: the folder in view, not a named one.</summary>
    public static bool IsThisOne(string? spoken) => Clean(spoken).Length == 0;

    /// <summary>"the desktop", "my desktop", "desk": the Desktop itself.</summary>
    public static bool IsDesktop(string? spoken) => DesktopWords().IsMatch(Clean(spoken));

    [GeneratedRegex(@"^(?:(?:desktop|desk)(?:\s+(?:on\s+)?(?:monitor|screen|display)?\s*(?:\d|one|two|three))?|(?:monitor|screen|display)\s*(?:\d|one|two|three)\s+desktop)$", RegexOptions.IgnoreCase)]
    private static partial Regex DesktopWords();

    /// <summary>
    /// Two names are the same when they differ only in case, spaces, hyphens or punctuation ("Super Chest Mod" and
    /// "super-chest-mod"), or by one letter in a name of six or more ("SuperChess mod" as heard by speech-to-text).
    /// </summary>
    public static bool SameName(string? a, string? b)
    {
        var x = Key(a);
        var y = Key(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        return Math.Min(x.Length, y.Length) >= 6 && Distance(x, y) <= 1;
    }

    private static string Key(string? s) => new(((s ?? "").ToLowerInvariant()).Where(char.IsLetterOrDigit).ToArray());

    private static int Distance(string a, string b)
    {
        var prev = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var cur = new int[b.Length + 1];
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            prev = cur;
        }
        return prev[b.Length];
    }

    private static string Trimmed(string? text) =>
        (text ?? "").Trim().TrimEnd('.', '!', '?').Trim().Trim('"', '\'').Trim();
}
