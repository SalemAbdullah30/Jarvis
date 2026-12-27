using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Mail;
using Jarvis.Core.Schedule;

namespace Jarvis.Server;

/// <summary>An account he signed in to with the company's own page. The refresh token is all that's kept; no password ever gets here.</summary>
internal sealed class LinkedAccount
{
    public string Id { get; set; } = "";
    /// <summary>google, microsoft or feed (a calendar's https address, which is kept in <see cref="Refresh"/>).</summary>
    public string Provider { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Client { get; set; } = "";
    public string Secret { get; set; } = "";
    public string Refresh { get; set; } = "";
    /// <summary>He allowed drafts, sending and new events. Off: only reading is possible with this sign-in.</summary>
    public bool Write { get; set; }
    public bool Notify { get; set; } = true;
}

/// <summary>
/// His email and calendar accounts, and his Canvas feed. Files of the service's account alone (data/accounts.json, data/canvas.json); neither a token nor a feed's
/// address is ever logged, shown, or given to the model or to n8n. Reading is all that happens by itself: a draft, a message or an event only after his own tap or yes.
/// </summary>
internal sealed class Accounts : IAccounts, IMailboxes, ICalendars, IDisposable
{
    public static readonly string[] CanvasHosts = ["canvas.oregonstate.edu", "oregonstate.instructure.com"];
    public const string MicrosoftRedirect = "msauth.com.salemabdullah.jarvis://auth";
    private const int MostBytes = 8_000_000;
    private sealed record GoogleFile(string Id, string Secret, string Refresh);
    private sealed class CanvasFile { public string Link { get; set; } = ""; public bool Worked { get; set; } public DateTime? Synced { get; set; } public Dictionary<string, DateTime> Due { get; set; } = []; }
    private sealed class Clients { public string Google { get; set; } = ""; public string Microsoft { get; set; } = ""; }
    private sealed record SignIn(string Provider, string Client, string Verifier, string Redirect, bool Write, DateTime Until);
    private sealed class Session { public string? Token; public DateTime Until; public string? Problem; public List<CalSource>? Calendars; public DateTime CalendarsAt; public readonly SemaphoreSlim One = new(1, 1); }

    private readonly string _file, _googleFile, _canvasFile, _clientsFile;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8), AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MostBytes };
    // For feeds: the address it really connects to is checked, so a name can't lead into his home network.
    private readonly HttpClient _feeds = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.All, ConnectCallback = PublicOnlyAsync }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MostBytes };
    private readonly Lock _lock = new();
    private List<LinkedAccount> _all;
    private Clients _clients;
    private CanvasFile? _canvas;
    private readonly ConcurrentDictionary<string, Session> _sessions = [];
    private readonly ConcurrentDictionary<string, SignIn> _signIns = [];
    private readonly ConcurrentDictionary<string, (DateTime At, string Text)> _feedTexts = [];
    private readonly SemaphoreSlim _course = new(1, 1);
    private (DateTime At, string Text, IReadOnlyList<CourseItem> Items)? _courseNow;
    private DateTime _courseTried;

    public CanvasReport CanvasNow { get; private set; } = CanvasReport.Off;
    public DateTime? CanvasSynced => _canvas?.Synced;
    /// <summary>A deadline that moved: the assignment and when it was due before.</summary>
    public event Action<CourseItem, DateTime>? Moved;

    public Accounts(string data)
    {
        (_file, _googleFile, _canvasFile, _clientsFile) = (Path.Combine(data, "accounts.json"), Path.Combine(data, "google.json"), Path.Combine(data, "canvas.json"), Path.Combine(data, "oauth-clients.json"));
        _all = Stored.Read<List<LinkedAccount>>(_file) ?? [];
        _clients = Stored.Read<Clients>(_clientsFile) ?? new();
        // Connected on the server before there could be several. Its file stays as it was, for going back to the version before this one.
        if (_all.All(a => a.Id != "google") && Stored.Read<GoogleFile>(_googleFile) is { Refresh.Length: > 0 } old) _all.Insert(0, new() { Id = "google", Provider = "google", Name = "Google", Client = old.Id, Secret = old.Secret, Refresh = old.Refresh });
        _canvas = Stored.Read<CanvasFile>(_canvasFile) is { } c && Linked(c.Link) ? c : null;
        if (_canvas is not null) CanvasNow = new(CanvasState.Nothing, "Canvas is connected; it hasn't been read yet since the server started.", "");
    }

    private void Save() { lock (_lock) Stored.Write(_file, _all); }
    private static bool Linked(string link) => CanvasHosts.Any(h => Ics.CanvasLink(link, h));
    public IReadOnlyList<LinkedAccount> All { get { lock (_lock) return [.. _all]; } }
    private Session Of(LinkedAccount a) => _sessions.GetOrAdd(a.Id, _ => new());
    public string? ProblemOf(LinkedAccount a) => Of(a).Problem;
    /// <summary>Whether there's a calendar or a mailbox to read, whoever it's from.</summary>
    public bool Google => All.Count > 0;
    public bool Canvas => _canvas is not null;
    public (bool Google, bool Microsoft) Ready => (_clients.Google.Length > 0, _clients.Microsoft.Length > 0);

    // ------------------------------------------------------------ signing in

    /// <summary>The app's own registration with Google or Microsoft. It isn't a secret, but it's his, so it's kept here and not in the source.</summary>
    public string? SetClient(string provider, string id)
    {
        id = id.Trim();
        if (provider == "google" ? !System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d+-[a-z0-9]+\.apps\.googleusercontent\.com$") : !Guid.TryParse(id, out _))
            return provider == "google" ? "That isn't a Google client ID. It ends with .apps.googleusercontent.com." : "That isn't a Microsoft application ID. It looks like 1a2b3c4d-….";
        if (provider == "google") _clients.Google = id; else _clients.Microsoft = id;
        Stored.Write(_clientsFile, _clients);
        return null;
    }

    /// <summary>The company's own sign-in page, opened by iOS and not by this app: what he types there is never seen here.</summary>
    public (string? Url, string? Scheme, string? Problem) Begin(string provider, bool write)
    {
        var client = provider == "google" ? _clients.Google : provider == "microsoft" ? _clients.Microsoft : "";
        if (client.Length == 0) return (null, null, "This needs its registration first.");
        var scheme = provider == "google" ? $"com.googleusercontent.apps.{client[..client.IndexOf('.')]}" : "msauth.com.salemabdullah.jarvis";
        var redirect = provider == "google" ? scheme + ":/oauth2redirect" : MicrosoftRedirect;
        var (verifier, challenge) = GoogleApi.Pkce();
        var state = GoogleApi.State();
        foreach (var (key, old) in _signIns) if (old.Until < DateTime.UtcNow) _signIns.TryRemove(key, out _);
        _signIns[state] = new(provider, client, verifier, redirect, write, DateTime.UtcNow.AddMinutes(10));
        return (provider == "google" ? GoogleApi.AuthUrl(client, redirect, challenge, state, write) : GraphApi.AuthUrl(client, redirect, challenge, state, write), scheme, null);
    }

    public async Task<string?> FinishAsync(string state, string code, string error, CancellationToken ct)
    {
        if (!_signIns.TryRemove(state, out var s) || s.Until < DateTime.UtcNow) return "That sign-in has expired. Start it again.";
        if (code.Length == 0) return error is "access_denied" ? "You didn't allow it, so nothing was connected." : error.Length > 0 ? $"It wasn't allowed: {Short(error)}. A university or work account may need its administrator's approval." : "No sign-in came back.";
        var google = s.Provider == "google";
        var form = new Dictionary<string, string> { ["code"] = code, ["client_id"] = s.Client, ["redirect_uri"] = s.Redirect, ["grant_type"] = "authorization_code", ["code_verifier"] = s.Verifier };
        GoogleApi.Token token;
        try
        {
            using var r = await _http.PostAsync(google ? GoogleApi.TokenUrl : GraphApi.TokenUrl, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            token = GoogleApi.ParseToken(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return "The sign-in service didn't answer. Try again."; }
        if (token.Refresh is null || token.Access is null) return $"No sign-in was given: {Short(token.Error ?? "no reason given")}.";
        var a = new LinkedAccount { Id = $"{s.Provider}-{Guid.NewGuid().ToString("N")[..6]}", Provider = s.Provider, Client = s.Client, Refresh = token.Refresh, Write = s.Write };
        (Of(a).Token, Of(a).Until) = (token.Access, DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60)));
        var who = await SendAsync(a, HttpMethod.Get, google ? "https://gmail.googleapis.com/gmail/v1/users/me/profile" : $"{GraphApi.Root}?$select=mail,userPrincipalName", null, ct).ConfigureAwait(false);
        if (who.Json is null) return google ? "Signed in, but Gmail can't be read. Are the Gmail API and the Google Calendar API turned on in the project, and were all boxes ticked?" : "Signed in, but the mailbox can't be read. A university or work account may need its administrator's approval.";
        a.Address = google ? S(who.Json, "emailAddress") : S(who.Json, "mail") is { Length: > 0 } mail ? mail : S(who.Json, "userPrincipalName");
        a.Name = a.Address.Length == 0 ? s.Provider : a.Address.EndsWith(".edu", StringComparison.OrdinalIgnoreCase) ? "University" : a.Address.Split('@')[^1].Split('.')[0] is var host ? char.ToUpperInvariant(host[0]) + host[1..] : "";
        lock (_lock)
        {
            // Signed in again, or with other permissions: it takes the old one's place, name and id.
            if (_all.Find(x => x.Provider == a.Provider && x.Address.Equals(a.Address, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                _sessions[same.Id] = Of(a);
                (same.Client, same.Secret, same.Refresh, same.Write) = (a.Client, "", a.Refresh, a.Write);
            }
            else
            {
                if (_all.Exists(x => x.Name == a.Name)) a.Name = a.Address;
                _all.Add(a);
            }
        }
        Save();
        Log.Write($"Accounts: a {s.Provider} account is connected ({(s.Write ? "drafts, sending and events after his yes" : "read only")}).");
        return null;
    }

    private static string Short(string s) => s.ReplaceLineEndings(" ") is { Length: > 160 } l ? l[..160] + "…" : s.ReplaceLineEndings(" ");

    /// <summary>Another calendar by its iCal address. Null, or why not.</summary>
    public async Task<string?> AddFeedAsync(string link, string name, CancellationToken ct)
    {
        if (!IcsCalendar.Address(link, out var tidy)) return "That isn't a calendar address. It begins with https:// or webcal://.";
        if (Linked(tidy)) return await ConnectCanvasAsync(tidy, ct).ConfigureAwait(false);
        var a = new LinkedAccount { Id = $"feed-{Guid.NewGuid().ToString("N")[..6]}", Provider = "feed", Name = name.Trim() is { Length: > 0 and <= 40 } n ? n : "Calendar feed", Refresh = tidy, Notify = false };
        if (await FeedAsync(a, ct).ConfigureAwait(false) is null) return $"{Of(a).Problem ?? "There's no calendar at that address."}";
        lock (_lock) _all.Add(a);
        Save();
        Log.Write("Accounts: a calendar feed is connected.");
        return null;
    }

    public string? Change(string id, string? name, bool? notify)
    {
        lock (_lock)
        {
            if (_all.Find(a => a.Id == id) is not { } a) return "That account isn't connected any more.";
            if (name?.Trim() is { Length: > 0 and <= 40 } n) a.Name = n;
            if (notify is { } on) a.Notify = on;
        }
        Save();
        return null;
    }

    /// <summary>"jarvis connect google": from the server's own command line, as before. Kept only when it works. Null, or why it doesn't.</summary>
    public async Task<string?> ConnectGoogleAsync(string id, string secret, string refresh, CancellationToken ct)
    {
        var a = new LinkedAccount { Id = "google", Provider = "google", Name = "Google", Client = id, Secret = secret, Refresh = refresh };
        _sessions.TryRemove("google", out _);
        if (await GoogleEventsAsync(a, DateTime.Today, DateTime.Today.AddDays(1), ct).ConfigureAwait(false) is null)
        {
            _sessions.TryRemove("google", out _);
            return "Google didn't let me read the calendar. Is the Google Calendar API enabled in your project (step 2 of docs/GOOGLE_SETUP.md), and were both boxes ticked?";
        }
        lock (_lock) { _all.RemoveAll(x => x.Id == "google"); _all.Insert(0, a); }
        Save();
        Log.Write("Accounts: Google is connected (read only).");
        return null;
    }

    public async Task DisconnectAsync(string which)
    {
        if (which == "canvas") { (_canvas, _courseNow, CanvasNow) = (null, null, CanvasReport.Off); File.Delete(_canvasFile); Log.Write("Accounts: canvas is disconnected."); return; }
        foreach (var a in All.Where(a => a.Id == which || which == "google" && a.Provider == "google" && a.Id == "google"))
        {
            if (a.Provider == "google")
                try { using var gone = await _http.PostAsync("https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent([new("token", a.Refresh)])).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Log.Write("Accounts: Google couldn't be told; the sign-in is erased here."); }
            lock (_lock) _all.RemoveAll(x => x.Id == a.Id);
            _sessions.TryRemove(a.Id, out _);
            _feedTexts.TryRemove(a.Id, out _);
            if (a.Id == "google") File.Delete(_googleFile);
            Log.Write($"Accounts: a {a.Provider} account is disconnected.");
        }
        Save();
    }

    // ------------------------------------------------------------ asking Google and Microsoft

    private static string S(JsonNode? n, string name) => n?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private async Task<string?> TokenAsync(LinkedAccount a, CancellationToken ct)
    {
        var session = Of(a);
        await session.One.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.Token is not null && DateTime.UtcNow < session.Until) return session.Token;
            var google = a.Provider == "google";
            var form = new Dictionary<string, string> { ["client_id"] = a.Client, ["refresh_token"] = a.Refresh, ["grant_type"] = "refresh_token" };
            if (a.Secret.Length > 0) form["client_secret"] = a.Secret;
            using var r = await _http.PostAsync(google ? GoogleApi.TokenUrl : GraphApi.TokenUrl, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            var token = GoogleApi.ParseToken(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (token.Access is null)
            {
                var over = r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized;
                session.Problem = over ? "The sign-in has expired. Sign in again." : "The sign-in service had a problem.";
                Log.Write($"Accounts: a {a.Provider} sign-in {(over ? "no longer works" : "couldn't be renewed")} ({(int)r.StatusCode}).");
                return null;
            }
            // Microsoft gives a new one each time, and the old one runs out.
            if (token.Refresh is { Length: > 0 } next && next != a.Refresh) { a.Refresh = next; if (All.Contains(a)) Save(); }
            (session.Token, session.Until, session.Problem) = (token.Access, DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60)), null);
            return session.Token;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { session.Problem = "It can't be reached right now."; return null; }
        finally { session.One.Release(); }
    }

    private async Task<(JsonNode? Json, string Text)> SendAsync(LinkedAccount a, HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        for (var again = false; ; again = true)
        {
            if (await TokenAsync(a, ct).ConfigureAwait(false) is not { } token) return (null, "");
            var session = Of(a);
            try
            {
                using var request = new HttpRequestMessage(method, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (a.Provider == "microsoft") request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
                if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var r = await _http.SendAsync(request, ct).ConfigureAwait(false);
                if (r.StatusCode == HttpStatusCode.Unauthorized && !again) { session.Token = null; continue; }
                var text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) { session.Problem = null; return (text.Length == 0 ? new JsonObject() : JsonNode.Parse(text), text); }
                session.Problem = r.StatusCode switch { HttpStatusCode.Forbidden => "It isn't allowed. The permission is missing, or an administrator has to approve it.", HttpStatusCode.TooManyRequests => "Too many requests just now; it's tried again.", _ => $"It answered {(int)r.StatusCode}." };
                Log.Write($"Accounts: {a.Provider} answered {(int)r.StatusCode}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested) { session.Problem = "It can't be reached right now."; Log.Write($"Accounts: {a.Provider} didn't answer."); }
            return (null, "");
        }
    }

    private async Task<string?> GetAsync(LinkedAccount a, string url, CancellationToken ct) => await SendAsync(a, HttpMethod.Get, url, null, ct).ConfigureAwait(false) is { Json: not null } r ? r.Text : null;

    // ------------------------------------------------------------ email

    public IReadOnlyList<MailAccount> Mailboxes => [.. All.Where(a => a.Provider != "feed").Select(a => new MailAccount(a.Id, a.Name, a.Address, a.Provider, a.Write, Of(a).Problem))];

    public async Task<(IReadOnlyList<MailHead> Items, string? Problem)> ListAsync(MailWanted w, CancellationToken ct)
    {
        var some = All.Where(a => a.Provider != "feed" && (w.Account is null || a.Id == w.Account)).ToList();
        var lists = await Task.WhenAll(some.Select(a => OneAsync(a, w, ct))).ConfigureAwait(false);
        var bad = some.Where((_, i) => lists[i] is null).Select(a => a.Name).ToList();
        return ([.. lists.OfType<IReadOnlyList<MailHead>>().SelectMany(l => l).OrderByDescending(m => m.At).Take(w.Most)], bad.Count == 0 ? null : $"{string.Join(" and ", bad)} couldn't be read just now.");
    }

    private async Task<IReadOnlyList<MailHead>?> OneAsync(LinkedAccount a, MailWanted w, CancellationToken ct)
    {
        if (a.Provider == "microsoft")
            return await GetAsync(a, MailParts.GraphUrl(w), ct).ConfigureAwait(false) is { } json ? [.. MailParts.GraphList(json, a.Id).Where(m => (!w.Unread || m.Unread) && (!w.Important || m.Important))] : null;
        if (await GetAsync(a, GoogleApi.MessagesUrl(Math.Min(w.Most, 25), MailParts.GmailQuery(w)), ct).ConfigureAwait(false) is not { } list) return null;
        using var few = new SemaphoreSlim(6);
        var (ids, _) = GoogleApi.ParseMessageList(list);
        var found = await Task.WhenAll(ids.Select(async id =>
        {
            await few.WaitAsync(ct).ConfigureAwait(false);
            try { return await GetAsync(a, GoogleApi.MessageUrl(id), ct).ConfigureAwait(false); } finally { few.Release(); }
        })).ConfigureAwait(false);
        return [.. found.Select(j => j is null ? null : MailParts.Gmail(j, a.Id)?.Head).OfType<MailHead>()];
    }

    public async Task<MailText?> ReadAsync(string account, string id, CancellationToken ct)
    {
        if (All.FirstOrDefault(a => a.Id == account && a.Provider != "feed") is not { } a || id.Length is 0 or > 400) return null;
        return a.Provider == "google"
            ? await GetAsync(a, $"https://gmail.googleapis.com/gmail/v1/users/me/messages/{Uri.EscapeDataString(id)}?format=full", ct).ConfigureAwait(false) is { } g ? MailParts.Gmail(g, a.Id) : null
            : await GetAsync(a, $"{GraphApi.Root}/messages/{Uri.EscapeDataString(id)}?$select=id,subject,from,toRecipients,receivedDateTime,isRead,importance,inferenceClassification,bodyPreview,hasAttachments,body,conversationId,internetMessageId&$expand=attachments($select=name,contentType,size,isInline)", ct).ConfigureAwait(false) is { } m ? MailParts.Graph(m, a.Id) : null;
    }

    /// <summary>How many unread in each inbox; null where it couldn't be asked.</summary>
    public async Task<IReadOnlyDictionary<string, int?>> UnreadAsync(CancellationToken ct)
    {
        var some = All.Where(a => a.Provider != "feed").ToList();
        var counts = await Task.WhenAll(some.Select(async a =>
        {
            var google = a.Provider == "google";
            var (json, _) = await SendAsync(a, HttpMethod.Get, google ? "https://gmail.googleapis.com/gmail/v1/users/me/labels/INBOX" : $"{GraphApi.Root}/mailFolders/inbox?$select=unreadItemCount", null, ct).ConfigureAwait(false);
            return json?[google ? "messagesUnread" : "unreadItemCount"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : (int?)null;
        })).ConfigureAwait(false);
        return some.Zip(counts).ToDictionary(x => x.First.Id, x => x.Second);
    }

    /// <summary>A draft in his mailbox, or a message sent: only from the app, after he has seen exactly this text and tapped. Null, or why not.</summary>
    public async Task<string?> WriteAsync(string account, MailText? answers, string to, string subject, string text, bool send, CancellationToken ct)
    {
        if (All.FirstOrDefault(a => a.Id == account && a.Provider != "feed") is not { } a) return "That account isn't connected any more.";
        if (!a.Write) return "This account is read only. Sign in to it again and allow drafts and sending.";
        if (!MailParts.AddressFits(to)) return "That isn't an email address.";
        if (text.Trim().Length == 0) return "There's nothing written yet.";
        var reply = answers is not null && to.Equals(answers.Head.Address, StringComparison.OrdinalIgnoreCase);
        (JsonNode? Json, string) done;
        if (a.Provider == "google")
        {
            var message = new JsonObject { ["raw"] = MailParts.ToUrl(Encoding.UTF8.GetBytes(MailParts.Mime(a.Address.Length > 0 ? a.Address : "me", to, subject, text, answers?.Reference ?? ""))) };
            if (answers is { Thread.Length: > 0 }) message["threadId"] = answers.Thread;
            done = await SendAsync(a, HttpMethod.Post, "https://gmail.googleapis.com/gmail/v1/users/me/" + (send ? "messages/send" : "drafts"), send ? message : new JsonObject { ["message"] = message }, ct).ConfigureAwait(false);
        }
        else if (reply) done = await SendAsync(a, HttpMethod.Post, $"{GraphApi.Root}/messages/{Uri.EscapeDataString(answers!.Head.Id)}/{(send ? "reply" : "createReply")}", new JsonObject { ["comment"] = text }, ct).ConfigureAwait(false);
        else
        {
            var message = new JsonObject { ["subject"] = subject, ["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = text }, ["toRecipients"] = new JsonArray(new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = to } }) };
            done = await SendAsync(a, HttpMethod.Post, GraphApi.Root + (send ? "/sendMail" : "/messages"), send ? new JsonObject { ["message"] = message } : message, ct).ConfigureAwait(false);
        }
        if (done.Json is null) return Of(a).Problem ?? "It wasn't taken.";
        Log.Write($"Accounts: {(send ? "an email was sent" : "a draft was saved")} with his yes ({a.Provider}).");
        return null;
    }

    public async Task<(IReadOnlyList<MailItem> Items, int Count)?> MailAsync(bool important, CancellationToken ct)
    {
        var (items, problem) = await ListAsync(new(Unread: true, Important: important, Most: 20), ct).ConfigureAwait(false);
        if (items.Count == 0 && problem is not null) return null;
        var fresh = items.Where(i => DateTime.Now - i.At < TimeSpan.FromDays(4)).ToList();
        return (fresh.Take(5).Select(i => new MailItem(i.From, i.Subject, i.Snippet)).ToList(), fresh.Count);
    }

    // ------------------------------------------------------------ calendars

    /// <summary>What was found of each account last time; asked again every quarter of an hour.</summary>
    public IReadOnlyList<CalSource> Known => [.. All.SelectMany(a => a.Provider == "feed" ? [new CalSource(a.Id + "/feed", a.Name, a.Name, false)] : Of(a).Calendars ?? []), .. Canvas ? [new CalSource("canvas/feed", "OSU Canvas", "Canvas", false)] : Array.Empty<CalSource>()];

    private async Task<IReadOnlyList<CalSource>?> CalendarsOfAsync(LinkedAccount a, CancellationToken ct)
    {
        var session = Of(a);
        if (session.Calendars is { } kept && DateTime.UtcNow - session.CalendarsAt < TimeSpan.FromMinutes(15)) return kept;
        var google = a.Provider == "google";
        var (json, _) = await SendAsync(a, HttpMethod.Get, google ? "https://www.googleapis.com/calendar/v3/users/me/calendarList?maxResults=50" : $"{GraphApi.Root}/calendars?$top=50&$select=id,name,canEdit", null, ct).ConfigureAwait(false);
        // The first sign-in on the server may only read the main calendar.
        if (json is null) return google && session.Token is not null ? session.Calendars ?? [new(a.Id + "/primary", a.Name, a.Name, false)] : session.Calendars;
        session.Calendars = [.. (json[google ? "items" : "value"] as JsonArray ?? []).OfType<JsonObject>().Where(c => !google || c["selected"]?.GetValue<bool>() == true || c["primary"]?.GetValue<bool>() == true).Select(c => new CalSource($"{a.Id}/{S(c, "id")}",
            S(c, google ? "summaryOverride" : "name") is { Length: > 0 } n ? n : c["primary"]?.GetValue<bool>() == true ? a.Name : S(c, "summary"), a.Name, a.Write && (google ? S(c, "accessRole") is "owner" or "writer" : c["canEdit"]?.GetValue<bool>() == true)))];
        session.CalendarsAt = DateTime.UtcNow;
        return session.Calendars;
    }

    private async Task<IReadOnlyList<CalItem>?> GoogleEventsAsync(LinkedAccount a, DateTime from, DateTime to, CancellationToken ct)
    {
        if (await CalendarsOfAsync(a, ct).ConfigureAwait(false) is not { } calendars) return null;
        var all = await Task.WhenAll(calendars.Select(async c => await GetAsync(a, GoogleApi.EventsUrl(c.Id[(c.Id.IndexOf('/') + 1)..], from, to), ct).ConfigureAwait(false) is { } json ? GoogleApi.Items(json, c.Id, c.Name) : null)).ConfigureAwait(false);
        return all.All(x => x is null) && all.Length > 0 ? null : [.. all.OfType<IReadOnlyList<CalItem>>().SelectMany(x => x)];
    }

    private async Task<IReadOnlyList<CalItem>?> OfAsync(LinkedAccount a, DateTime from, DateTime to, CancellationToken ct)
    {
        if (a.Provider == "feed") return await FeedAsync(a, ct).ConfigureAwait(false) is { } text ? IcsCalendar.Between(text, a.Id + "/feed", a.Name, from, to) : null;
        if (a.Provider == "google") return await GoogleEventsAsync(a, from, to, ct).ConfigureAwait(false);
        if (await CalendarsOfAsync(a, ct).ConfigureAwait(false) is not { } calendars) return null;
        var all = await Task.WhenAll(calendars.Select(async c => await GetAsync(a, GraphApi.ViewUrl(c.Id[(c.Id.IndexOf('/') + 1)..], from, to), ct).ConfigureAwait(false) is { } json ? GraphApi.Events(json, c.Id, c.Name) : null)).ConfigureAwait(false);
        return all.All(x => x is null) && all.Length > 0 ? null : [.. all.OfType<IReadOnlyList<CalItem>>().SelectMany(x => x)];
    }

    /// <summary>Everything together, and which accounts couldn't be read.</summary>
    public async Task<(IReadOnlyList<CalItem> Items, IReadOnlyList<string> Unread)> AgendaAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var some = All;
        var course = CourseworkAsync(ct);
        var parts = await Task.WhenAll(some.Select(a => OfAsync(a, from, to, ct))).ConfigureAwait(false);
        var items = parts.OfType<IReadOnlyList<CalItem>>().SelectMany(x => x).ToList();
        if (await course.ConfigureAwait(false) is { } work)
            items.AddRange(work.Select(w => new CalItem(w.Id, "canvas/feed", w.Course.Replace('_', ' ') is { Length: > 0 } c ? c : "OSU Canvas", w.Title, w.At, w.AllDay ? w.At.AddDays(1) : w.At, w.AllDay, "", w.Assignment)).Where(i => i.Touches(from, to)));
        // The same meeting in two of his calendars is one meeting.
        return ([.. items.OrderBy(i => i.Start).ThenByDescending(i => i.AllDay).DistinctBy(i => (i.Title.ToLowerInvariant(), i.Start, i.End))], [.. some.Where((_, i) => parts[i] is null).Select(a => a.Name)]);
    }

    public async Task<IReadOnlyList<CalItem>?> ItemsAsync(DateTime from, DateTime to, CancellationToken ct) => await AgendaAsync(from, to, ct).ConfigureAwait(false) is var (items, bad) && (items.Count > 0 || bad.Count == 0) ? items : null;

    public async Task<IReadOnlyList<CalendarEvent>?> EventsAsync(DateTime from, int days, CancellationToken ct) => await ItemsAsync(from.Date, from.Date.AddDays(days), ct).ConfigureAwait(false) is { } items
        ? [.. items.Where(i => !i.Assignment).Select(i => new CalendarEvent(i.Title, i.AllDay ? null : new DateTimeOffset(i.Start, TimeZoneInfo.Local.GetUtcOffset(i.Start)), i.AllDay, i.AllDay ? DateOnly.FromDateTime(i.Start) : null))] : null;

    public async Task<string?> AddAsync(string calendar, string title, DateTime start, DateTime end, bool allDay, string place, CancellationToken ct)
    {
        var cut = calendar.IndexOf('/');
        if (cut < 1 || All.FirstOrDefault(a => a.Id == calendar[..cut]) is not { } a || Known.FirstOrDefault(c => c.Id == calendar) is not { Write: true }) return "that calendar doesn't let me add events.";
        if (title.Trim().Length is 0 or > 200 || end <= start) return "it needs a name, and it has to end after it begins.";
        var id = calendar[(cut + 1)..];
        JsonObject When(DateTime t) => allDay ? new() { [a.Provider == "google" ? "date" : "dateTime"] = t.ToString(a.Provider == "google" ? "yyyy-MM-dd" : "yyyy-MM-dd'T'00:00:00") } : new() { ["dateTime"] = GraphApi.Utc(t), ["timeZone"] = "UTC" };
        JsonObject body;
        if (a.Provider == "google") body = new() { ["summary"] = title.Trim(), ["location"] = place, ["start"] = When(start), ["end"] = When(end) };
        else
        {
            var (s, e) = (When(start), When(end));
            if (allDay) (s["timeZone"], e["timeZone"]) = ("UTC", "UTC"); else (s["dateTime"], e["dateTime"]) = (GraphApi.Utc(start).TrimEnd('Z'), GraphApi.Utc(end).TrimEnd('Z'));
            body = new() { ["subject"] = title.Trim(), ["location"] = new JsonObject { ["displayName"] = place }, ["start"] = s, ["end"] = e, ["isAllDay"] = allDay };
        }
        var (json, _) = await SendAsync(a, HttpMethod.Post, a.Provider == "google" ? $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(id)}/events" : $"{GraphApi.Root}/calendars/{Uri.EscapeDataString(id)}/events", body, ct).ConfigureAwait(false);
        if (json is null) return Of(a).Problem ?? "it wasn't taken.";
        Log.Write($"Accounts: an event was added with his yes ({a.Provider}).");
        return null;
    }

    private async Task<string?> FeedAsync(LinkedAccount a, CancellationToken ct)
    {
        if (_feedTexts.TryGetValue(a.Id, out var kept) && DateTime.UtcNow - kept.At < TimeSpan.FromMinutes(30)) return kept.Text;
        var session = Of(a);
        try
        {
            var link = a.Refresh;
            for (var hops = 0; hops < 4; hops++)
            {
                using var r = await _feeds.GetAsync(link, ct).ConfigureAwait(false);
                if ((int)r.StatusCode is >= 300 and < 400 && r.Headers.Location is { } next && IcsCalendar.Address(new Uri(new Uri(link), next).ToString(), out var there)) { link = there; continue; }
                var text = r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : "";
                if (text.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal)) { session.Problem = null; _feedTexts[a.Id] = (DateTime.UtcNow, text); return text; }
                session.Problem = r.IsSuccessStatusCode ? "There's no calendar at that address." : (int)r.StatusCode is 401 or 403 or 404 or 410 ? "The address isn't valid any more." : $"It answered {(int)r.StatusCode}.";
                break;
            }
        }
        // Not the message: it could hold the address.
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { session.Problem = "It can't be reached right now."; }
        return kept.Text;
    }

    private static async ValueTask<Stream> PublicOnlyAsync(SocketsHttpConnectionContext c, CancellationToken ct)
    {
        foreach (var ip in await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host, ct).ConfigureAwait(false))
        {
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv4MappedToIPv6 || Jarvis.Core.Server.HomeNetwork.IsHome(ip, true) || ip.Equals(IPAddress.Any)) continue;
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(ip, c.DnsEndPoint.Port), ct).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("no public address answers");
    }

    // ------------------------------------------------------------ Canvas

    /// <summary>Kept unless Canvas says there's no such feed: not reaching it now, or an empty calendar, isn't a wrong link. Null, or why not.</summary>
    public async Task<string?> ConnectCanvasAsync(string link, CancellationToken ct)
    {
        link = link.Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https://" + link[9..];
        if (!Linked(link)) return $"{CanvasReport.NotALink.Say} {CanvasReport.NotALink.Detail}";
        var before = (_canvas, _courseNow, CanvasNow);
        (_canvas, _courseNow) = (new() { Link = link }, null);
        await SyncCanvasAsync(true, ct).ConfigureAwait(false);
        if (CanvasNow.State == CanvasState.Invalid)
        {
            var why = $"{CanvasNow.Say} {CanvasNow.Detail}";
            (_canvas, _courseNow, CanvasNow) = before;
            return why;
        }
        Stored.Write(_canvasFile, _canvas);
        Log.Write($"Accounts: the Canvas calendar is connected ({CanvasNow.State}).");
        return null;
    }

    public async Task<IReadOnlyList<CourseItem>?> CourseworkAsync(CancellationToken ct) { await SyncCanvasAsync(false, ct).ConfigureAwait(false); return _courseNow?.Items; }

    public async Task<CanvasReport> SyncCanvasAsync(bool now, CancellationToken ct)
    {
        await _course.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_canvas is not { } c) return CanvasNow = CanvasReport.Off;
            // After a failure sooner again, but not at every question.
            if (!now && DateTime.UtcNow - _courseTried < (CanvasNow.Connected && _courseNow is not null ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(3)))
                return _courseNow is { } same && CanvasNow.Connected ? CanvasNow = CanvasReport.Read(same.Items, DateTime.Now) : CanvasNow;
            _courseTried = DateTime.UtcNow;
            try
            {
                using var r = await _http.GetAsync(c.Link, ct).ConfigureAwait(false);
                var text = r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : "";
                if (!text.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal))
                {
                    CanvasNow = CanvasReport.Refused((int)r.StatusCode, c.Worked);
                    Log.Write($"Accounts: Canvas answered {(int)r.StatusCode}, without a calendar ({CanvasNow.State}).");
                    return CanvasNow;
                }
                var items = Ics.Parse(text).DistinctBy(i => i.Id.Length > 0 ? i.Id : $"{i.Title}|{i.Course}|{i.At}").ToList();
                foreach (var i in items.Where(i => i.Assignment && i.At > DateTime.Now)) if (c.Due.TryGetValue(i.Id, out var was) && was != i.At) Moved?.Invoke(i, was);
                (c.Worked, c.Synced, c.Due) = (true, DateTime.Now, items.Where(i => i.Assignment && i.Id.Length > 0).ToDictionary(i => i.Id, i => i.At));
                _courseNow = (DateTime.UtcNow, "", items);
                Stored.Write(_canvasFile, c);
                return CanvasNow = CanvasReport.Read(items, DateTime.Now);
            }
            // Not the message: it could hold the link.
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { Log.Write("Accounts: Canvas didn't answer."); return CanvasNow = CanvasReport.Offline; }
        }
        finally { _course.Release(); }
    }

    public void Dispose() { _http.Dispose(); _feeds.Dispose(); }
}
