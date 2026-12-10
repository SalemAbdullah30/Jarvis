using System.Text;

namespace Jarvis.Core.Desktop;

/// <summary>Websites by name, and searches, turned into the address to open.</summary>
public static class Websites
{
    private static readonly Dictionary<string, string> Known = new()
    {
        ["youtube"] = "https://www.youtube.com", ["google"] = "https://www.google.com", ["gmail"] = "https://mail.google.com",
        ["github"] = "https://github.com", ["chatgpt"] = "https://chatgpt.com", ["claude"] = "https://claude.ai",
        ["netflix"] = "https://www.netflix.com", ["reddit"] = "https://www.reddit.com", ["x"] = "https://x.com",
        ["twitter"] = "https://x.com", ["amazon"] = "https://www.amazon.com", ["whatsapp"] = "https://web.whatsapp.com",
        ["outlook"] = "https://outlook.live.com", ["maps"] = "https://maps.google.com",
        ["googlemaps"] = "https://maps.google.com", ["twitch"] = "https://www.twitch.tv", ["instagram"] = "https://www.instagram.com",
        ["facebook"] = "https://www.facebook.com", ["canvas"] = "https://canvas.oregonstate.edu", ["drive"] = "https://drive.google.com",
    };

    /// <summary>
    /// A known site whose name is one or two letters off what was heard ("gmai", "you tube"):
    /// speech-to-text often drops a final s or splits a name in two.
    /// </summary>
    private static string? CloseKnown(string host)
    {
        var name = host.ToLowerInvariant();
        if (name.StartsWith("www.", StringComparison.Ordinal)) name = name[4..];
        var dot = name.IndexOf('.');
        if (dot > 0) name = name[..dot];
        name = AppNames.Normalize(name);
        if (name.Length < 6) return null;
        foreach (var (key, url) in Known)
            if (key.Length >= 6 && key != name && AppNames.Levenshtein(key, name) <= (name.Length >= 9 ? 2 : 1)) return url;
        return null;
    }

    /// <summary>The address of a site JARVIS knows by name ("ChatGPT", "Gmail"), or null.</summary>
    public static string? KnownAddress(string? site) =>
        site is null ? null : Known.TryGetValue(AppNames.Normalize(site), out var url) ? url : CloseKnown(site.Replace(" ", ""));

    /// <summary>
    /// A web address as said or typed: "example.com", "news.bbc.co.uk", "example dot com", a full http(s) link.
    /// Not a name with a full stop in it ("Dr. Lee", "St. Louis") and not a file name ("notes.txt").
    /// </summary>
    public static bool LooksLikeAddress(string? site)
    {
        var s = (site ?? "").Trim();
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"\.\s")) return false; // "Dr. Lee": a full stop then a space
        var host = s.Replace(" dot ", ".", StringComparison.OrdinalIgnoreCase).Replace(" ", ""); // "example store dot com"
        return System.Text.RegularExpressions.Regex.IsMatch(host,
            @"^(?:www\.)?[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*\.(?:com|net|org|io|ai|co|gov|edu|tv|me|app|dev|uk|kw|us|gg|info|biz|xyz|so|ly|to|fm|de|fr|ca|au|in|jp|it|es|nl|ru|br|ch|se|no|eu|be|at|pl|tech|site|store|online|blog|news|live|game|games)(?:/\S*)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>A site's name the way it's written and said ("youtube" → "YouTube", "chatgpt" → "ChatGPT"), for what he says.</summary>
    public static string Spoken(string site)
    {
        if (string.IsNullOrWhiteSpace(site)) return site;
        var key = site.Trim().ToLowerInvariant();
        return key switch
        {
            "youtube" => "YouTube", "chatgpt" => "ChatGPT", "github" => "GitHub", "linkedin" => "LinkedIn", "whatsapp" => "WhatsApp",
            "kuwaitgates" => "KuwaitGates", "oregonstate" => "Oregon State", "tiktok" => "TikTok", "paypal" => "PayPal", "soundcloud" => "SoundCloud",
            "stackoverflow" => "Stack Overflow", "openai" => "OpenAI", "netflix" => "Netflix",
            _ => char.ToUpperInvariant(site.Trim()[0]) + site.Trim()[1..],
        };
    }

    /// <summary>Returns the address, or null if it can't make one.</summary>
    public static string? Address(string? site, string? search)
    {
        var siteKey = AppNames.Normalize(site);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = Uri.EscapeDataString(search.Trim());
            return siteKey switch
            {
                "youtube" => $"https://www.youtube.com/results?search_query={q}",
                "amazon" => $"https://www.amazon.com/s?k={q}",
                "github" => $"https://github.com/search?q={q}",
                "reddit" => $"https://www.reddit.com/search/?q={q}",
                "maps" or "googlemaps" => $"https://www.google.com/maps/search/{q}",
                _ => $"https://www.google.com/search?q={q}",
            };
        }
        if (string.IsNullOrWhiteSpace(site)) return null;
        var s = site.Trim();
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(s, UriKind.Absolute, out _) ? s : null;
        if (Known.TryGetValue(siteKey, out var known)) return known;
        var host = s.Replace(" dot ", ".", StringComparison.OrdinalIgnoreCase).Replace(" ", "");
        if (CloseKnown(host) is { } near) return near; // "gmail.co" (a dropped letter) → gmail.com
        // "Dr. Lee" (a name with a full stop) is not the address dr.man: only a real-looking host is opened as one.
        if (LooksLikeAddress(s) && Uri.TryCreate("https://" + host, UriKind.Absolute, out var uri)) return uri.ToString();
        return $"https://www.google.com/search?q={Uri.EscapeDataString(s)}";
    }
}

/// <summary>File-name search through voidtools Everything's command-line client (es.exe).</summary>
public static class FileSearch
{
    public static readonly IReadOnlySet<string> RefusedToOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".reg", ".scr", ".hta", ".com", ".pif",
    };

    public static IReadOnlyList<string> Arguments(string query, int max, string? kind)
    {
        var args = new List<string> { "-n", Math.Clamp(max, 1, 25).ToString(), "-sort", "date-modified", "-sort-descending" };
        switch (AppNames.Normalize(kind))
        {
            case "folder" or "folders":
                args.Add("folder:");
                break;
            case "file" or "files":
                args.Add("file:");
                break;
        }
        foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries)) args.Add(word);
        return args;
    }

    /// <summary>Everything's exit codes (voidtools ES documentation).</summary>
    public static string? ExitProblem(int code) => code switch
    {
        0 => null,
        8 => "Everything isn't running, so file search can't work. Start Everything and try again.",
        _ => $"Everything's search failed (es.exe exit code {code}).",
    };

    public static string Numbered(IReadOnlyList<string> paths)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < paths.Count; i++) sb.Append(i + 1).Append(". ").AppendLine(paths[i]);
        return sb.ToString().TrimEnd();
    }
}

/// <summary>Spoken folder names to real places ("downloads", "C drive", "recycle bin").</summary>
public static class KnownFolders
{
    /// <summary>A key for a known place, a drive root, or null.</summary>
    public static string? Key(string spoken)
    {
        var n = AppNames.Normalize(spoken).Replace("folder", "");
        if (n.Length == 0) return null;
        if (n.Length == 1 && char.IsLetter(n[0])) return $"{char.ToUpperInvariant(n[0])}:\\";
        if (n.EndsWith("drive", StringComparison.Ordinal) && n.Length == 6) return $"{char.ToUpperInvariant(n[0])}:\\";
        return n switch
        {
            "desktop" => "desktop",
            "downloads" or "download" => "downloads",
            "documents" or "document" or "mydocuments" or "docs" => "documents",
            "pictures" or "photos" or "picture" => "pictures",
            "music" => "music",
            "videos" or "video" => "videos",
            "home" or "user" or "userfolder" or "profile" => "home",
            "onedrive" => "onedrive",
            "recyclebin" or "trash" or "bin" => "shell:RecycleBinFolder",
            "thispc" or "mycomputer" or "computer" or "drives" => "shell:MyComputerFolder",
            "jarvis" or "jarvisfolder" => "jarvis",
            "startup" => "shell:startup",
            "appdata" => "appdata",
            "temp" => "temp",
            _ => null,
        };
    }
}
