using System.Text.RegularExpressions;
using Jarvis.Core.Screen;

namespace Jarvis.Core.Files;

/// <summary>
/// "Play the video JARVIS say" → "JARVIS-say-my-name.mp4" on the Desktop. Videos and songs on the PC are found by
/// the words he says from their name (dashes, dots and capitals don't matter; the start of a name is enough),
/// and opened in their own player. Never the web: a name he says isn't a website.
/// </summary>
public static partial class MediaFiles
{
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".flv", ".3gp", ".ts" };

    public static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".m4a", ".flac", ".aac", ".ogg", ".wma", ".opus" };

    public static bool IsMedia(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path)) || AudioExtensions.Contains(Path.GetExtension(path));

    /// <summary>"the video called JARVIS say on my desktop" → "JARVIS say".</summary>
    public static string CleanSpoken(string spoken)
    {
        var t = spoken.Trim().TrimEnd('.', '!', '?');
        t = Regex.Replace(t, @"\s+(?:on|from|in)\s+(?:the\s+|my\s+)?(?:desktop|downloads|videos|music|pc|computer)$", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(?:the|my|that|this)\s+", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(?:video|movie|clip|song|audio|recording|file|mp4|mp3)\s+(?:file\s+)?(?:called|named)?\s*", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(?:called|named)\s+", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+(?:video|movie|clip|song|file|mp4|mp3)$", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\.(?:mp4|mkv|mov|avi|mp3|wav|m4a|webm)$", "", RegexOptions.IgnoreCase);
        return t.Trim();
    }

    private static string[] Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^a-z0-9]+").Where(w => w.Length > 0).ToArray();

    /// <summary>How well a spoken name fits a file name (0 = not at all).</summary>
    public static int Score(string spoken, string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var said = UiElements.NameKey(spoken);
        var key = UiElements.NameKey(name);
        if (said.Length == 0 || key.Length == 0) return 0;
        if (key == said) return 100;
        if (said.Length >= 3 && key.StartsWith(said, StringComparison.Ordinal)) return 90;   // "jarvis say" → "JARVIS-say-my-name"
        var saidWords = Words(spoken);
        var nameWords = Words(name);
        if (saidWords.Length > 0 && saidWords.All(w => nameWords.Contains(w))) return 85;  // every word he said is in the name
        if (said.Length >= 4 && key.Contains(said, StringComparison.Ordinal)) return 75;
        var shared = saidWords.Count(w => w.Length >= 3 && nameWords.Contains(w));
        if (saidWords.Length >= 2 && shared * 3 >= saidWords.Length * 2) return 70;     // most of the words
        if (said.Length >= 5 && Positions.Likeness(spoken, name) >= 0.75) return 70;       // speech got a letter or two wrong
        return 0;
    }

    /// <summary>The best file for what he said, earlier folders first on a tie (the Desktop is listed first). Null when none fits.</summary>
    public static string? Best(IEnumerable<string> paths, string spoken)
    {
        var said = CleanSpoken(spoken);
        if (said.Length < 2) return null;
        return paths.Where(IsMedia)
            .Select((p, i) => (p, i, Score: Score(said, p)))
            .Where(x => x.Score >= 70)
            .OrderByDescending(x => x.Score).ThenBy(x => x.i)
            .Select(x => x.p).FirstOrDefault();
    }
}
