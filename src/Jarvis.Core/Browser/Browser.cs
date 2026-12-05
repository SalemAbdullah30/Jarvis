using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Browser;

public sealed record BrowserTab(int Id, int WindowId, int Index, string Title, string Url, bool Active, bool Pinned)
{
    /// <summary>"youtube" for https://www.youtube.com/watch?..., used to match spoken site names.</summary>
    public string Site => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? SiteName(u.Host) : "";

    public static string SiteName(string host)
    {
        var parts = host.ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0] is "www" or "m") parts.RemoveAt(0);
        if (parts.Count >= 3 && parts[^2] is "co" or "com" or "org" or "net") parts.RemoveRange(parts.Count - 2, 2);
        else if (parts.Count >= 2) parts.RemoveAt(parts.Count - 1);
        return parts.Count switch
        {
            0 => "",
            1 => parts[0],
            _ => parts[^1] == "google" && parts[0] == "mail" ? "gmail" : parts[^1],
        };
    }
}

public sealed record BrowserWindow(int Id, bool Focused, bool LastFocused, string State, int Left, int Top, int Width, int Height, IReadOnlyList<BrowserTab> Tabs);

public static class BrowserProtocol
{
    public const string ExtensionId = "jocfhmbjaapchhbhagnhaobghipldbjl"; // fixed by the key in browser-extension/manifest.json
    public const string Origin = "chrome-extension://" + ExtensionId;
    public const int BravePort = 47801;

    public static string Request(int id, string action, JsonObject? args) =>
        new JsonObject { ["id"] = id, ["action"] = action, ["args"] = args?.DeepClone() ?? new JsonObject() }.ToJsonString(); // a copy: a retry can send the same args again

    /// <summary>Reads the extension's reply to "list". Windows come back last-focused first.</summary>
    public static IReadOnlyList<BrowserWindow> ParseWindows(JsonNode? result)
    {
        var windows = new List<BrowserWindow>();
        foreach (var w in result as JsonArray ?? [])
        {
            if (w is null) continue;
            var tabs = (w["tabs"] as JsonArray ?? []).Where(t => t is not null).Select(t => new BrowserTab(
                Int(t!["id"]), Int(t["windowId"]), Int(t["index"]), Str(t["title"]), Str(t["url"]),
                Bool(t["active"]), Bool(t["pinned"]))).OrderBy(t => t.Index).ToList();
            windows.Add(new BrowserWindow(Int(w["id"]), Bool(w["focused"]), Bool(w["lastFocused"]), Str(w["state"]),
                Int(w["left"]), Int(w["top"]), Int(w["width"]), Int(w["height"]), tabs));
        }
        return windows.OrderByDescending(w => w.Focused).ThenByDescending(w => w.LastFocused).ToList();
    }

    public static string Describe(IReadOnlyList<BrowserWindow> windows)
    {
        if (windows.Count == 0 || windows.All(w => w.Tabs.Count == 0)) return "Brave has no open tabs.";
        var sb = new StringBuilder();
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            sb.AppendLine(windows.Count == 1 ? "Brave tabs:" : $"Brave window {i + 1}{(i == 0 ? " (the one in use)" : "")}:");
            foreach (var t in w.Tabs)
                sb.AppendLine($"  {t.Index + 1}. {Short(t.Title)} ({(t.Site.Length > 0 ? t.Site : "new tab")}){(t.Active ? " [current]" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    private static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : n is JsonValue d && d.TryGetValue<double>(out var x) ? (int)x : 0;
    private static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static string Short(string title) => title.Length > 70 ? title[..70] + "…" : title;
}

/// <summary>
/// Which tab the owner means: "this"/"current", "next", "previous", "first", "last", a position
/// ("2", "second", "tab three") in the window he's using, or words from the site or title.
/// </summary>
public static class TabFinder
{
    private static readonly Dictionary<string, int> Ordinals = new()
    {
        ["first"] = 1, ["one"] = 1, ["second"] = 2, ["two"] = 2, ["third"] = 3, ["three"] = 3, ["fourth"] = 4, ["four"] = 4,
        ["fifth"] = 5, ["five"] = 5, ["sixth"] = 6, ["six"] = 6, ["seventh"] = 7, ["seven"] = 7, ["eighth"] = 8, ["eight"] = 8,
        ["ninth"] = 9, ["nine"] = 9, ["tenth"] = 10, ["ten"] = 10,
    };

    /// <summary>
    /// Brave's own keys for a tab said by place ("the second tab" → Ctrl+2, "the last tab" → Ctrl+9, "next" → Ctrl+Tab),
    /// for when its extension isn't connected. Null for a tab said by name: only the extension can find that.
    /// </summary>
    public static (string Keys, string Say)? KeysFor(string spoken)
    {
        var key = AppNames.Normalize(spoken).Replace("tab", "").Replace("the", "");
        switch (key)
        {
            case "next" or "right": return ("ctrl+tab", "Next tab.");
            case "previous" or "prev" or "left" or "before": return ("ctrl+shift+tab", "Previous tab.");
            case "last" or "final": return ("ctrl+9", "Last tab.");
        }
        var number = int.TryParse(key, out var n) ? n : Ordinals.GetValueOrDefault(key, 0);
        return number is >= 1 and <= 8 ? ($"ctrl+{number}", $"Tab {number}.") : null;
    }

    public static (BrowserTab? Tab, string? Problem) Find(IReadOnlyList<BrowserWindow> windows, string spoken)
    {
        var current = windows.FirstOrDefault(w => w.Tabs.Count > 0);
        if (current is null) return (null, "Brave has no open tabs.");
        var tabs = current.Tabs;
        var active = tabs.FirstOrDefault(t => t.Active) ?? tabs[0];
        // The model copies a tab as JARVIS listed it, "Homework (pearson)": the title is the part before the site.
        if (System.Text.RegularExpressions.Regex.Match(spoken.Trim(), @"^(?<title>.+?)\s*\((?<site>[\w.-]+)\)$") is { Success: true } listed)
            spoken = listed.Groups["title"].Value;
        var key = AppNames.Normalize(spoken).Replace("tab", "");

        switch (key)
        {
            case "" or "this" or "current" or "it" or "that" or "active" or "thisone" or "thecurrent":
                return (active, null);
            case "next" or "right":
                return (tabs[(active.Index + 1) % tabs.Count], null);
            case "previous" or "prev" or "left" or "before":
                return (tabs[(active.Index - 1 + tabs.Count) % tabs.Count], null);
            case "last" or "final":
                return (tabs[^1], null);
        }

        var number = int.TryParse(key, out var n) ? n : Ordinals.GetValueOrDefault(key, 0);
        if (number > 0)
            return number <= tabs.Count ? (tabs[number - 1], null) : (null, $"That Brave window only has {tabs.Count} tabs.");

        // Site or title words: the window in use first, then other windows.
        BrowserTab? best = null;
        var bestScore = 0;
        foreach (var t in windows.SelectMany(w => w.Tabs))
        {
            var score = Math.Max(AppNames.Score(key, t.Site), TitleScore(key, t.Title));
            if (t.WindowId == current.Id) score += 1;
            if (score > bestScore)
            {
                best = t;
                bestScore = score;
            }
        }
        return bestScore >= 60 ? (best, null) : (null, $"No Brave tab matches \"{spoken}\".");
    }

    private static int TitleScore(string key, string title)
    {
        if (key.Length < 3) return 0;
        var words = title.Split([' ', '-', '|', '—', '–', ':', '·', '(', ')'], StringSplitOptions.RemoveEmptyEntries).Select(AppNames.Normalize);
        if (words.Contains(key)) return 75;
        return key.Length >= 4 && AppNames.Normalize(title).Contains(key, StringComparison.Ordinal) ? 65 : 0;
    }
}

/// <summary>
/// The WebSocket opening handshake (RFC 6455), with JARVIS's two checks: the request must come from
/// the extension's own origin (a web page can't claim it) and carry the secret token.
/// </summary>
public static class WsHandshake
{
    private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    public static (string? Response, string? Problem) Evaluate(string requestHead, string expectedOrigin, string token)
    {
        var lines = requestHead.Replace("\r\n", "\n").Split('\n');
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        var path = first.Length > 1 ? first[1] : "";
        var query = path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "";
        var given = query.Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0] == "token")
            .Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault() ?? "";
        var key = headers.GetValueOrDefault("Sec-WebSocket-Key", "");

        var requestOk = first.Length >= 2 && first[0] == "GET" && path.Split('?')[0] == "/jarvis"
                        && headers.GetValueOrDefault("Upgrade", "").Equals("websocket", StringComparison.OrdinalIgnoreCase)
                        && key.Length > 0;
        if (!requestOk) return (null, "not a valid WebSocket request");
        if (!string.Equals(headers.GetValueOrDefault("Origin", ""), expectedOrigin, StringComparison.Ordinal))
            return (null, "the connection didn't come from the JARVIS extension");
        if (token.Length < 32 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token)))
            return (null, "the extension's token didn't match");

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + Guid)));
        return ($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n", null);
    }
}
