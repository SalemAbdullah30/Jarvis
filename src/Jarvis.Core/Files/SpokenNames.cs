using System.Text.RegularExpressions;

namespace Jarvis.Core.Files;

/// <summary>
/// The name inside what Salem says. He calls folders "files", puts "the", "a", "new" and "this" around names,
/// and answers a question with just the name ("Random files."). None of those words belong in a name.
/// </summary>
public static class SpokenNames
{
    /// <summary>"the new file called "games"." → games. "this folder" and "it" have no name, so they come back as "".</summary>
    public static string Clean(string? spoken)
    {
        var t = Trimmed(spoken);
        t = Regex.Replace(t, @"^(?:please\s+)?(?:(?:the|a|an|my|new|this|that)\s+)+", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(?:file|folder|icon|shortcut)s?\s+(?:called|named)\s+", "", RegexOptions.IgnoreCase);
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
    public static bool IsDesktop(string? spoken) => Clean(spoken) is "desktop" or "desk";

    private static string Trimmed(string? text) =>
        (text ?? "").Trim().TrimEnd('.', '!', '?').Trim().Trim('"', '\'').Trim();
}
