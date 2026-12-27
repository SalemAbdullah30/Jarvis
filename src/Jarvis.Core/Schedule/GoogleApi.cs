using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core.Schedule;

/// <summary>
/// Read-only Gmail and Google Calendar: the sign-in link (PKCE, loopback), and reading the answers.
/// Only the read-only scopes are asked for, so JARVIS can't send, delete or change anything in Google.
/// </summary>
public static class GoogleApi
{
    public const string Scopes = "https://www.googleapis.com/auth/calendar.readonly https://www.googleapis.com/auth/gmail.readonly";
    /// <summary>Asked for when he allows drafts, sending and new events for an account.</summary>
    public const string WriteScopes = Scopes + " https://www.googleapis.com/auth/calendar.events https://www.googleapis.com/auth/gmail.compose";
    public const string TokenUrl = "https://oauth2.googleapis.com/token";

    public sealed record Client(string Id, string Secret);

    /// <summary>
    /// The OAuth client file Google gives you to download ({"installed": {"client_id": ..., "client_secret": ...}}).
    /// Null if it isn't that shape.
    /// </summary>
    public static Client? ParseClient(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var o = root.TryGetProperty("installed", out var i) ? i : root.TryGetProperty("web", out var w) ? w : root;
            var id = o.TryGetProperty("client_id", out var cid) ? cid.GetString() : null;
            var secret = o.TryGetProperty("client_secret", out var cs) ? cs.GetString() : null;
            return string.IsNullOrWhiteSpace(id) ? null : new Client(id, secret ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    public static string State() => Base64Url(RandomNumberGenerator.GetBytes(18));

    public static string AuthUrl(string clientId, string redirect, string challenge, string state, bool write = false) =>
        "https://accounts.google.com/o/oauth2/v2/auth?response_type=code" +
        $"&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirect)}" +
        $"&scope={Uri.EscapeDataString(write ? WriteScopes : Scopes)}&code_challenge={challenge}&code_challenge_method=S256" +
        $"&state={state}&access_type=offline&prompt=consent";

    /// <summary>From the browser's request line ("GET /?state=..&code=.. HTTP/1.1"): the code, or the error Google sent.</summary>
    public static (string? Code, string? State, string? Error) ParseRedirect(string requestLine)
    {
        var parts = requestLine.Split(' ');
        if (parts.Length < 2) return (null, null, "no request");
        var q = parts[1].IndexOf('?') is var at and >= 0 ? parts[1][(at + 1)..] : "";
        var values = q.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
        return (values.GetValueOrDefault("code"), values.GetValueOrDefault("state"), values.GetValueOrDefault("error"));
    }

    public static Dictionary<string, string> CodeForm(Client c, string code, string redirect, string verifier) => new()
    {
        ["code"] = code, ["client_id"] = c.Id, ["client_secret"] = c.Secret, ["redirect_uri"] = redirect,
        ["grant_type"] = "authorization_code", ["code_verifier"] = verifier,
    };

    public static Dictionary<string, string> RefreshForm(Client c, string refreshToken) => new()
    {
        ["client_id"] = c.Id, ["client_secret"] = c.Secret, ["refresh_token"] = refreshToken, ["grant_type"] = "refresh_token",
    };

    public sealed record Token(string? Access, string? Refresh, int ExpiresIn, string? Error);

    public static Token ParseToken(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var expires = r.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
            var error = S("error_description") ?? S("error");
            return new Token(S("access_token"), S("refresh_token"), expires, error);
        }
        catch (JsonException)
        {
            return new Token(null, null, 0, "Google sent something I couldn't read.");
        }
    }

    public static string EventsUrl(DateTime dayLocal, TimeZoneInfo zone, int days = 1)
    {
        var start = new DateTimeOffset(dayLocal.Date, zone.GetUtcOffset(dayLocal.Date));
        var end = new DateTimeOffset(dayLocal.Date.AddDays(days), zone.GetUtcOffset(dayLocal.Date.AddDays(days)));
        return "https://www.googleapis.com/calendar/v3/calendars/primary/events?singleEvents=true&orderBy=startTime&maxResults=20" +
               $"&timeMin={Uri.EscapeDataString(start.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture))}" +
               $"&timeMax={Uri.EscapeDataString(end.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture))}";
    }

    public static IReadOnlyList<CalendarEvent> ParseEvents(string json)
    {
        var list = new List<CalendarEvent>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items)) return list;
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("status", out var st) && st.GetString() == "cancelled") continue;
                var title = item.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
                if (title.Length == 0) title = "An event with no title";
                if (!item.TryGetProperty("start", out var start)) continue;
                if (start.TryGetProperty("dateTime", out var dt) && DateTimeOffset.TryParse(dt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                    list.Add(new CalendarEvent(title, at, false));
                else if (start.TryGetProperty("date", out var on))
                    list.Add(new CalendarEvent(title, null, true, DateOnly.TryParse(on.GetString(), CultureInfo.InvariantCulture, out var d) ? d : null));
            }
        }
        catch (JsonException)
        {
        }
        return list;
    }

    public static string EventsUrl(string calendar, DateTime from, DateTime to) =>
        $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calendar)}/events?singleEvents=true&orderBy=startTime&maxResults=250&timeMin={GraphApi.Utc(from)}&timeMax={GraphApi.Utc(to)}";

    /// <summary>Events with their calendar, place and end, on this clock.</summary>
    public static IReadOnlyList<CalItem> Items(string json, string calendar, string name)
    {
        var list = new List<CalItem>();
        static (DateTime At, bool AllDay)? When(JsonElement e, string which) => !e.TryGetProperty(which, out var t) ? null
            : GraphApi.Text(t, "dateTime") is { Length: > 0 } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact) ? (DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(exact, TimeZoneInfo.Local).DateTime, DateTimeKind.Unspecified), false)
            : DateTime.TryParseExact(GraphApi.Text(t, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? (day, true) : null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items)) return list;
            foreach (var e in items.EnumerateArray())
            {
                if (GraphApi.Text(e, "status") == "cancelled" || When(e, "start") is not { } start) continue;
                var title = GraphApi.Text(e, "summary");
                list.Add(new(GraphApi.Text(e, "id"), calendar, name, title.Length > 0 ? title : "An event with no title", start.At, When(e, "end")?.At ?? start.At, start.AllDay, GraphApi.Text(e, "location")));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return list;
    }

    public const string UnreadQuery = "is:unread in:inbox category:primary newer_than:2d";

    /// <summary>What Gmail itself marked as important.</summary>
    public const string ImportantQuery = "is:unread in:inbox is:important newer_than:4d";

    public static string MessagesUrl(int max, string query = UnreadQuery) =>
        $"https://gmail.googleapis.com/gmail/v1/users/me/messages?maxResults={max}&q={Uri.EscapeDataString(query)}";

    public static string MessageUrl(string id) =>
        $"https://gmail.googleapis.com/gmail/v1/users/me/messages/{Uri.EscapeDataString(id)}?format=metadata&metadataHeaders=From&metadataHeaders=Subject&metadataHeaders=To";

    public static (IReadOnlyList<string> Ids, int Estimate) ParseMessageList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var ids = r.TryGetProperty("messages", out var m) ? m.EnumerateArray().Select(x => x.GetProperty("id").GetString() ?? "").Where(x => x.Length > 0).ToList() : [];
            var estimate = r.TryGetProperty("resultSizeEstimate", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : ids.Count;
            return (ids, Math.Max(estimate, ids.Count));
        }
        catch (JsonException)
        {
            return ([], 0);
        }
    }

    public static MailItem? ParseMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("payload", out var payload) || !payload.TryGetProperty("headers", out var headers)) return null;
            string from = "", subject = "";
            foreach (var h in headers.EnumerateArray())
            {
                var name = h.GetProperty("name").GetString();
                var value = h.GetProperty("value").GetString() ?? "";
                if (string.Equals(name, "From", StringComparison.OrdinalIgnoreCase)) from = Sender(value);
                else if (string.Equals(name, "Subject", StringComparison.OrdinalIgnoreCase)) subject = value.Trim();
            }
            var snippet = doc.RootElement.TryGetProperty("snippet", out var sn) ? System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(sn.GetString() ?? ""), @"[\p{C}\s]+", " ").Trim() : "";
            return new MailItem(from, subject.Length > 120 ? subject[..120] + "…" : subject, snippet.Length > 140 ? snippet[..140].TrimEnd() + "…" : snippet);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>"Amazon.com &lt;shipment@amazon.com&gt;" → "Amazon.com"; "\"Ahmed\" &lt;a@x.com&gt;" → "Ahmed"; "a@x.com" → "a".</summary>
    public static string Sender(string from)
    {
        var f = from.Trim();
        var lt = f.IndexOf('<');
        var name = lt > 0 ? f[..lt].Trim().Trim('"', '\'') : "";
        if (name.Length > 0) return name;
        var address = (lt >= 0 ? f[(lt + 1)..].TrimEnd('>') : f).Trim();
        var at = address.IndexOf('@');
        return at > 0 ? address[..at] : address;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
