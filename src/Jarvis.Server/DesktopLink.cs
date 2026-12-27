using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The JARVIS service's way to the desktop helper on this machine (127.0.0.1, with the key in /opt/jarvis/desktop.key).
/// The service runs as the jarvis account and can't touch the desktop itself; the helper runs as the person signed in.
/// </summary>
internal sealed class DesktopLink(ServerDesktopSettings settings, string keyFile) : IDesktop, IFiles
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = TimeSpan.FromSeconds(settings.CommandSeconds + 15) };

    public const string NotRunning = DesktopDialog.Unreachable;

    public bool Enabled => settings.Enabled;

    /// <summary>Why nothing may be done here now, or null: he's working on another computer, and wouldn't see what happens on this one.</summary>
    public Func<string?>? Blocked { get; set; }

    private string? Key()
    {
        try { return File.ReadAllText(keyFile).Trim() is { Length: >= 32 } k ? k : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        if (!settings.Enabled || Key() is not { } key) return null;
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(DesktopHelper.KeyHeader, key);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<bool> ReadyAsync(CancellationToken ct) =>
        (await SendAsync(HttpMethod.Get, "desktop/status", null, ct).ConfigureAwait(false))?["extension"]?.GetValue<bool>() == true;

    public Task<DesktopOutcome> DoAsync(DesktopCommand c, CancellationToken ct) => Blocked?.Invoke() is { } blocked ? Task.FromResult(new DesktopOutcome(false, blocked)) : DoHereAsync(c, ct);

    /// <summary>For a button in his app that names this computer.</summary>
    public async Task<DesktopOutcome> DoHereAsync(DesktopCommand c, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "desktop/do", new JsonObject
        {
            ["kind"] = c.Kind.ToString(), ["target"] = c.Target, ["value"] = c.Value, ["window"] = c.WindowId, ["app"] = c.AppId,
        }, ct).ConfigureAwait(false);
        return r is null ? new(false, NotRunning)
            : new(r["ok"]?.GetValue<bool>() == true, r["say"]?.ToString() ?? r["error"]?.ToString() ?? "Done.", r["volume_before"]?.GetValue<int>(), r["muted_before"]?.GetValue<bool>());
    }

    public async Task<DesktopState?> StateAsync(CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, "desktop/state", null, ct).ConfigureAwait(false);
        if (r?["windows"] is not JsonArray windows) return null;
        static string S(JsonNode? n, string name) => n?[name]?.ToString() ?? "";
        static bool B(JsonNode? n, string name) => n?[name]?.GetValue<bool>() == true;
        return new DesktopState(
            windows.Select(w => new WindowInfo(S(w, "id"), S(w, "app"), S(w, "app_id"), S(w, "title"), B(w, "focused"), B(w, "minimized"), B(w, "maximized"), B(w, "fullscreen"),
                w?["monitor"]?.GetValue<int>() ?? 0, BoxOf(w?["frame"]), w?["workspace"]?.GetValue<int>() ?? 0, w?["resizable"]?.GetValue<bool>() ?? true)).ToList(),
            (r["apps"] as JsonArray ?? []).Select(a => new DesktopApp(S(a, "id"), S(a, "name"))).ToList(),
            r["screen"]?["monitors"]?.GetValue<int>() ?? 1,
            Screens: (r["screen"]?["list"] as JsonArray)?.Select(s => new ScreenInfo(s?["index"]?.GetValue<int>() ?? 0, B(s, "primary"), BoxOf(s) ?? new(0, 0, 0, 0), BoxOf(s?["work"]) ?? new(0, 0, 0, 0), s?["scale"]?.GetValue<double>() ?? 1)).ToList(),
            Workspaces: r["workspaces"]?["count"]?.GetValue<int>() ?? 1, Workspace: r["workspaces"]?["active"]?.GetValue<int>() ?? 0);
    }

    private static Box? BoxOf(JsonNode? n) => n?["width"] is null ? null : new(n["x"]?.GetValue<int>() ?? 0, n["y"]?.GetValue<int>() ?? 0, n["width"]!.GetValue<int>(), n["height"]?.GetValue<int>() ?? 0);

    public async Task<ScreenReading?> ReadAsync(string windowId, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "desktop/read", new JsonObject { ["window"] = windowId }, ct).ConfigureAwait(false);
        return r?["things"] is not JsonArray things ? null : new(r["app"]?.ToString() ?? "", r["title"]?.ToString() ?? "",
            things.Select(t => new UiThing(t?["path"]?.ToString() ?? "", t?["role"]?.ToString() ?? "", t?["name"]?.ToString() ?? "", BoxOf(t), t?["pressable"]?.GetValue<bool>() == true)).ToList(), r["source"]?.ToString() ?? "accessibility");
    }

    public async Task<AgentInfo?> InfoAsync(CancellationToken ct) =>
        await SendAsync(HttpMethod.Get, "desktop/status", null, ct).ConfigureAwait(false) is not { } r || r["platform"] is null ? null
            : new(r["platform"]!.ToString(), r["desktop"]?.ToString() ?? "", r["session"]?.ToString() ?? "", (r["abilities"] as JsonArray ?? []).Select(a => a!.ToString()).ToHashSet(), r["locked"]?.GetValue<bool>() == true);

    public async Task<Jarvis.Core.Files.FileOutcome> FileAsync(Jarvis.Core.Files.FileOrder o, bool back, CancellationToken ct)
    {
        if (Blocked?.Invoke() is { } blocked) return new(false, blocked);
        var r = await SendAsync(HttpMethod.Post, "desktop/files", new JsonObject { ["verb"] = o.Verb.ToString(), ["name"] = o.Name, ["place"] = o.Place, ["to"] = o.To, ["pick"] = o.Pick, ["back"] = back }, ct).ConfigureAwait(false);
        return r is null ? new(false, NotRunning) : new(r["ok"]?.GetValue<bool>() == true, r["say"]?.ToString() ?? "That didn't work.", r["from"]?.ToString() ?? "", r["to"]?.ToString() ?? "", Many: (r["many"] as JsonArray)?.Select(x => x!.ToString()).ToList());
    }

    /// <summary>Null when they're on the screen, in front; else why not ("closed": he closed the window).</summary>
    public async Task<string?> ShowPicturesAsync(IReadOnlyList<(string Caption, byte[] Jpeg)> pictures, bool live, bool more, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, BrainRoutes.PicturesPath[1..], new JsonObject
        {
            ["live"] = live, ["more"] = more, ["pictures"] = new JsonArray([.. pictures.Select(p => (JsonNode)new JsonObject { ["caption"] = p.Caption, ["jpeg"] = Convert.ToBase64String(p.Jpeg) })]),
        }, ct).ConfigureAwait(false);
        return r?["ok"]?.GetValue<bool>() == true ? null : r?["closed"]?.GetValue<bool>() == true ? "closed" : r?["error"]?.ToString() ?? "the desktop helper isn't answering";
    }

    /// <summary>Whether something was open; null when the helper can't be reached.</summary>
    public async Task<bool?> ClosePicturesAsync(CancellationToken ct) => (await SendAsync(HttpMethod.Post, "desktop/pictures/close", [], ct).ConfigureAwait(false))?["closed"]?.GetValue<bool>();

    /// <summary>What's on the screen now, as a picture.</summary>
    public async Task<(byte[]? Jpeg, string? Problem)> CaptureAsync(CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "desktop/capture", [], ct).ConfigureAwait(false);
        return r?["ok"]?.GetValue<bool>() == true && r["jpeg"]?.ToString() is { Length: > 0 } jpeg ? (Convert.FromBase64String(jpeg), null) : (null, r?["error"]?.ToString() ?? "the desktop helper isn't answering");
    }

    /// <summary>A touch on the picture of the screen, or keys, from his app: he sees this computer there, whatever the TV shows.</summary>
    public async Task<(bool Ok, string Say)> InputAsync(JsonObject input, CancellationToken ct) => await SendAsync(HttpMethod.Post, "desktop/input", input, ct).ConfigureAwait(false) is { } r ? (r["ok"]?.GetValue<bool>() == true, r["say"]?.ToString() ?? r["error"]?.ToString() ?? "") : (false, NotRunning);

    public async Task<JsonObject> FolderAsync(string path, bool open, CancellationToken ct) => await SendAsync(HttpMethod.Post, "desktop/folder", new JsonObject { ["path"] = path, ["open"] = open }, ct).ConfigureAwait(false) as JsonObject ?? new() { ["ok"] = false, ["say"] = NotRunning };

    /// <summary>The emergency stop on the agent's side: ends what's under way there.</summary>
    public Task HaltAsync() => SendAsync(HttpMethod.Post, "desktop/halt", [], CancellationToken.None);

    /// <summary>What's open, for the model: app, title, which is in front.</summary>
    public async Task<string> WindowsTextAsync(CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, "desktop/windows", null, ct).ConfigureAwait(false);
        if (r?["windows"] is not JsonArray list) return NotRunning;
        if (list.Count == 0) return "No windows are open.";
        return string.Join("\n", list.Select(w =>
            $"- {w?["app"]}: \"{w?["title"]}\"{(w?["focused"]?.GetValue<bool>() == true ? " (in front)" : "")}{(w?["minimized"]?.GetValue<bool>() == true ? " (minimized)" : "")}{(w?["fullscreen"]?.GetValue<bool>() == true ? " (full screen)" : "")}"));
    }

    /// <summary>Runs a command as the desktop's user. Only after Salem said yes to this exact command.</summary>
    public async Task<(int Exit, string Output, bool TimedOut)?> RunAsync(string command, CancellationToken ct)
    {
        if (Blocked?.Invoke() is { } blocked) return (-1, blocked, false);
        var r = await SendAsync(HttpMethod.Post, "desktop/run", new JsonObject { ["command"] = command }, ct).ConfigureAwait(false);
        if (r is null) return null;
        return (r["exit"]?.GetValue<int>() ?? -1, r["output"]?.ToString() ?? "", r["timed_out"]?.GetValue<bool>() == true);
    }

    /// <summary>A notice on the TV (the command waiting for his yes).</summary>
    public Task NotifyAsync(string title, string body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "desktop/notify", new JsonObject { ["title"] = title, ["body"] = body }, ct);
}
