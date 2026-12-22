using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The JARVIS service's way to the desktop helper on this machine (127.0.0.1, with the key in /opt/jarvis/desktop.key).
/// The service runs as the jarvis account and can't touch the desktop itself; the helper runs as the person signed in.
/// </summary>
internal sealed class DesktopLink(ServerDesktopSettings settings, string keyFile)
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = TimeSpan.FromSeconds(settings.CommandSeconds + 15) };

    public const string NotRunning = "I can't reach the desktop yet. Log out of Ubuntu and back in once, so it can start.";

    public bool Enabled => settings.Enabled;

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

    public async Task<(bool Ok, string Say)> DoAsync(DesktopCommand c, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "desktop/do", new JsonObject { ["kind"] = c.Kind.ToString(), ["target"] = c.Target, ["value"] = c.Value }, ct).ConfigureAwait(false);
        return r is null ? (false, NotRunning) : (r["ok"]?.GetValue<bool>() == true, r["say"]?.ToString() ?? "Done.");
    }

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
        var r = await SendAsync(HttpMethod.Post, "desktop/run", new JsonObject { ["command"] = command }, ct).ConfigureAwait(false);
        if (r is null) return null;
        return (r["exit"]?.GetValue<int>() ?? -1, r["output"]?.ToString() ?? "", r["timed_out"]?.GetValue<bool>() == true);
    }

    /// <summary>A notice on the TV (the command waiting for his yes).</summary>
    public Task NotifyAsync(string title, string body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "desktop/notify", new JsonObject { ["title"] = title, ["body"] = body }, ct);
}
