using System.Text.RegularExpressions;

namespace Jarvis.Core.Files;

/// <summary>
/// Files described rather than named: "the PDF I downloaded yesterday", "the newest photo in my pictures". Written as "newest|pdf|yesterday" to go along with an order.
/// </summary>
public static partial class FilePick
{
    private static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["pdf"] = [".pdf"], ["picture"] = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".svg"], ["video"] = [".mp4", ".mkv", ".webm", ".mov", ".avi"], ["song"] = [".mp3", ".flac", ".m4a", ".ogg", ".wav", ".opus"],
        ["document"] = [".pdf", ".doc", ".docx", ".odt", ".txt", ".md", ".rtf"], ["spreadsheet"] = [".xls", ".xlsx", ".ods", ".csv"], ["presentation"] = [".ppt", ".pptx", ".odp"], ["archive"] = [".zip", ".7z", ".rar", ".gz", ".xz"],
    };

    /// <summary>Null: a description of no file.</summary>
    public static FileOrder? Parse(string t)
    {
        if (Described().Match(t.ToLowerInvariant()) is not { Success: true } m) return null;
        var (got, day) = (m.Groups["got"].Success, m.Groups["day"].Value);
        if (!m.Groups["new"].Success && !got && day.Length == 0) return null;
        var kind = m.Groups["kind"].Value.TrimEnd('s') switch { "photo" or "image" or "screenshot" => "picture", "movie" => "video", "music" or "audio file" => "song", "zip" or "zip file" => "archive", "file" or "thing" or "download" => "", "pdf file" => "pdf", var k => k };
        var place = m.Groups["place"].Success ? m.Groups["place"].Value : m.Groups["down"].Success || m.Groups["kind"].Value.StartsWith("download", StringComparison.Ordinal) ? "downloads" : "";
        return new(m.Groups["verb"].Value is "open" or "play" ? FileVerb.OpenFile : FileVerb.Find, "", place, Pick: $"newest|{kind}|{day}");
    }

    public static bool Fits(string pick, FileInfo f, DateTime now)
    {
        var p = pick.Split('|');
        if (p.Length != 3 || p[1].Length > 0 && !(Kinds.GetValueOrDefault(p[1])?.Contains(f.Extension.ToLowerInvariant()) ?? false)) return false;
        var day = (now.Date - f.LastWriteTime.Date).Days;
        return p[2] switch { "today" or "this morning" or "just now" => day == 0, "yesterday" => day == 1, "this week" => day is >= 0 and < 7, "last week" => day is >= 1 and < 14, _ => true };
    }

    /// <summary>"PDF from yesterday": what was looked for, for when there's none.</summary>
    public static string Say(string pick)
    {
        var p = pick.Split('|');
        return $"{(p[1] is "" ? "file" : p[1] == "pdf" ? "PDF" : p[1])}{(p[2].Length > 0 ? $" from {p[2]}" : "")}";
    }

    [GeneratedRegex(@"^(?:(?<verb>open|play|find|show me|show|get me|get|bring up|where is|where's|what is|what's|look for|search for)\s+)(?:me\s+)?(?:(?:the|my|a|that|any)\s+)*(?<new>(?:newest|latest|last|most recent|recent|new)\s+)?(?<kind>pdf files?|audio files?|zip files?|pdfs?|photos?|pictures?|images?|screenshots?|videos?|movies?|songs?|music|documents?|spreadsheets?|presentations?|zips?|files?|downloads?|things?)(?<got>\s+(?:that\s+|which\s+)?i(?:'ve)?\s+(?:just\s+|last\s+)?(?:(?<down>downloaded)|saved|got|made|created|edited|changed|worked on))?(?:\s+(?:from\s+)?(?<day>yesterday|today|this morning|this week|last week|just now))?(?:\s+(?:from|in|on)\s+(?:my\s+|the\s+)?(?<place>desktop|documents|downloads|music|pictures|videos)(?:\s+folder)?)?$")]
    private static partial Regex Described();
}
