using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jarvis.Core.Assistant;
using Jarvis.Core.Schedule;

namespace Jarvis.Server;

/// <summary>
/// His Google account and his Canvas calendar, read only. Google: a refresh token with the two read-only scopes, so sending or changing isn't
/// possible with it. Canvas: the private link of its calendar feed, which can only be read. Both are files of the service's account alone
/// (data/google.json, data/canvas.json), put there by "jarvis connect"; neither is ever logged, shown, or given to the model or to n8n.
/// </summary>
internal sealed class Accounts : IAccounts, IDisposable
{
    public static readonly string[] CanvasHosts = ["canvas.oregonstate.edu", "oregonstate.instructure.com"];
    private const int MostBytes = 5_000_000;
    private sealed record GoogleFile(string Id, string Secret, string Refresh);
    private sealed record CanvasFile(string Link);

    private readonly string _googleFile, _canvasFile;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MostBytes };
    private readonly SemaphoreSlim _one = new(1, 1);
    private GoogleFile? _google;
    private CanvasFile? _canvas;
    private string? _access;
    private DateTime _accessUntil;
    private (DateTime At, IReadOnlyList<CourseItem> Items)? _course;

    public Accounts(string data)
    {
        (_googleFile, _canvasFile) = (Path.Combine(data, "google.json"), Path.Combine(data, "canvas.json"));
        (_google, _canvas) = (Read<GoogleFile>(_googleFile), Read<CanvasFile>(_canvasFile));
        if (_canvas is { } c && !Linked(c.Link)) _canvas = null;
    }

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Write($"Accounts: {Path.GetFileName(file)} couldn't be read; connect it again."); return null; }
    }

    private static bool Linked(string link) => CanvasHosts.Any(h => Ics.CanvasLink(link, h));
    public bool Google => _google is not null;
    public bool Canvas => _canvas is not null;

    /// <summary>Kept only when it works. Null, or why it doesn't.</summary>
    public async Task<string?> ConnectGoogleAsync(string id, string secret, string refresh, CancellationToken ct)
    {
        var before = _google;
        (_google, _access) = (new(id, secret, refresh), null);
        if (await EventsAsync(DateTime.Today, 1, ct).ConfigureAwait(false) is null)
        {
            (_google, _access) = (before, null);
            return "Google didn't let me read the calendar. Is the Google Calendar API enabled in your project (step 2 of docs/GOOGLE_SETUP.md), and were both boxes ticked?";
        }
        ServerPaths.WritePrivate(_googleFile, JsonSerializer.Serialize(_google));
        Log.Write("Accounts: Google is connected (read only).");
        return null;
    }

    public async Task<string?> ConnectCanvasAsync(string link, CancellationToken ct)
    {
        link = link.Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https://" + link[9..];
        if (!Linked(link)) return $"That isn't a Canvas calendar feed. It begins with https://{CanvasHosts[0]}/feeds/calendars/ and ends with .ics.";
        var before = _canvas;
        (_canvas, _course) = (new(link), null);
        if (await CourseworkAsync(ct).ConfigureAwait(false) is null) { _canvas = before; return "Canvas didn't answer with a calendar at that link."; }
        ServerPaths.WritePrivate(_canvasFile, JsonSerializer.Serialize(_canvas));
        Log.Write("Accounts: the Canvas calendar is connected (read only).");
        return null;
    }

    public async Task DisconnectAsync(string which)
    {
        if (which == "canvas") { (_canvas, _course) = (null, null); File.Delete(_canvasFile); }
        else
        {
            if (_google is { } g)
                try { using var gone = await _http.PostAsync("https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent([new("token", g.Refresh)])).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Log.Write("Accounts: Google couldn't be told; the sign-in is erased here."); }
            (_google, _access) = (null, null);
            File.Delete(_googleFile);
        }
        Log.Write($"Accounts: {which} is disconnected.");
    }

    // ------------------------------------------------------------ reading

    private async Task<string?> GoogleGetAsync(string url, CancellationToken ct)
    {
        if (await AccessAsync(ct).ConfigureAwait(false) is not { } access) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var r = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.Unauthorized) _access = null;
            if (r.IsSuccessStatusCode) return await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Log.Write($"Accounts: Google answered {(int)r.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { Log.Write("Accounts: Google didn't answer."); }
        return null;
    }

    private async Task<string?> AccessAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_google is not { } g) return null;
            if (_access is not null && DateTime.UtcNow < _accessUntil) return _access;
            using var r = await _http.PostAsync(GoogleApi.TokenUrl, new FormUrlEncodedContent(GoogleApi.RefreshForm(new(g.Id, g.Secret), g.Refresh)), ct).ConfigureAwait(false);
            var token = GoogleApi.ParseToken(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (token.Access is null) { Log.Write($"Accounts: the Google sign-in no longer works ({(int)r.StatusCode}). Connect it again: jarvis connect google"); return null; }
            (_access, _accessUntil) = (token.Access, DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60)));
            return _access;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { Log.Write("Accounts: Google didn't answer."); return null; }
        finally { _one.Release(); }
    }

    public async Task<IReadOnlyList<CalendarEvent>?> EventsAsync(DateTime from, int days, CancellationToken ct) =>
        await GoogleGetAsync(GoogleApi.EventsUrl(from, TimeZoneInfo.Local, days), ct).ConfigureAwait(false) is { } json ? GoogleApi.ParseEvents(json) : null;

    public async Task<(IReadOnlyList<MailItem> Items, int Count)?> MailAsync(bool important, CancellationToken ct)
    {
        if (await GoogleGetAsync(GoogleApi.MessagesUrl(5, important ? GoogleApi.ImportantQuery : GoogleApi.UnreadQuery), ct).ConfigureAwait(false) is not { } list) return null;
        var (ids, count) = GoogleApi.ParseMessageList(list);
        var items = await Task.WhenAll(ids.Select(id => GoogleGetAsync(GoogleApi.MessageUrl(id), ct))).ConfigureAwait(false);
        return (items.Select(i => i is null ? null : GoogleApi.ParseMessage(i)).OfType<MailItem>().ToList(), count);
    }

    public async Task<IReadOnlyList<CourseItem>?> CourseworkAsync(CancellationToken ct)
    {
        if (_canvas is not { } c) return null;
        if (_course is { } kept && DateTime.UtcNow - kept.At < TimeSpan.FromMinutes(30)) return kept.Items;
        try
        {
            using var r = await _http.GetAsync(c.Link, ct).ConfigureAwait(false);
            var text = r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : "";
            if (text.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal)) { var items = Ics.Parse(text); _course = (DateTime.UtcNow, items); return items; }
            Log.Write($"Accounts: Canvas answered {(int)r.StatusCode}, without a calendar.");
        }
        // Not the message: it could hold the link.
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { Log.Write("Accounts: Canvas didn't answer."); }
        return _course?.Items;
    }

    public void Dispose() => _http.Dispose();
}
