using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Hud;
using Jarvis.Core.Phone;
using Jarvis.Core.Push;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The page where a phone signs up for notifications (hud/alerts.html). It has a door of its own, on this machine only; "tailscale serve"
/// puts HTTPS in front, for the tailnet. It must stay apart from the main door: through the proxy everybody looks local, and there the
/// command line's requests are. Signing up needs a code from the server. Only a phone that did can see and change his automations, tasks and
/// preferences (/manage): each request carries the secret of its push subscription. Nothing here runs a command or touches a machine.
/// </summary>
internal sealed class AlertsDoor(int port, PhonePairing pairing, PushSender push, Watcher watcher, Management management) : IDisposable
{
    private LinkServer? _door;

    private static readonly Dictionary<string, (string Type, byte[] Body)> Files = new()
    {
        ["/"] = ("text/html; charset=utf-8", Resource("alerts.html")),
        ["/sw.js"] = ("text/javascript; charset=utf-8", Resource("alerts-sw.js")),
        ["/icon.png"] = ("image/png", Resource("alerts-icon.png")),
        ["/manifest.webmanifest"] = ("application/manifest+json", Encoding.UTF8.GetBytes(
            """{"name":"Jarvis Alerts","short_name":"Jarvis Alerts","id":"/","start_url":"/","scope":"/","display":"standalone","background_color":"#07090c","theme_color":"#07090c","icons":[{"src":"/icon.png","sizes":"180x180","type":"image/png"}]}""")),
    };

    private static byte[] Resource(string name)
    {
        using var from = typeof(AlertsDoor).Assembly.GetManifestResourceStream(name)!;
        using var copy = new MemoryStream();
        from.CopyTo(copy);
        return copy.ToArray();
    }

    public void Start()
    {
        _door = new LinkServer(port, false, HandleAsync, IPAddress.Loopback);
        if (_door.Start() is { } problem) Log.Write($"Notifications page: {problem} Alerts already set up still go out.");
    }

    private async Task<Reply> HandleAsync(HttpRequestHead request, byte[] body, IPAddress remote, CancellationToken ct)
    {
        if (request.Method == "GET")
            return Files.TryGetValue(request.Path, out var file) ? new Reply(200, file.Type, file.Body)
                : request.Path == "/key" ? Reply.Json(200, new JsonObject { ["key"] = push.PublicKey }) : Reply.Error(404, "not found");
        if (request.Method != "POST" || body.Length > 4096 || !request.Headers.GetValueOrDefault("Content-Type", "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return Reply.Error(400, "not a request this page makes");
        JsonObject? json;
        try { json = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
        catch (System.Text.Json.JsonException) { json = null; }
        string S(string name) => json?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        switch (request.Path)
        {
            case "/pair":
                var target = new PushTarget { Name = S("name") is { Length: > 0 and <= 40 } n && n.All(c => char.IsLetterOrDigit(c) || c == ' ') ? n : "phone", Endpoint = S("endpoint"), P256dh = S("p256dh"), Auth = S("auth") };
                if (target.Problem() is { } bad) return Reply.Error(400, $"Not signed up: {bad}.");
                switch (pairing.Try(S("code"), DateTime.UtcNow))
                {
                    case PairOutcome.Paired: break;
                    case PairOutcome.NoCode: return Reply.Error(403, "No code is open. On the server, run: jarvis alerts pair");
                    case PairOutcome.TooManyTries: return Reply.Error(403, "Too many wrong codes. Make a new one: jarvis alerts pair");
                    default: return Reply.Error(403, "That code isn’t right.");
                }
                if (push.Add(target) is { } problem) return Reply.Error(400, $"Not signed up: {problem}.");
                Log.Write($"Notifications: {target.Name} signed up.");
                await watcher.TestAsync(ct).ConfigureAwait(false);
                return Reply.Json(200, new JsonObject { ["ok"] = true });
            case "/manage":
                if (!management.Knows(S("auth"))) return Reply.Error(403, "This device isn’t signed up. Turn on notifications first.");
                return management.Do(S("do"), S("id"), S("value")) is { } state ? Reply.Json(200, state) : Reply.Error(400, "not something this page can do");
            case "/arrived":
                return Reply.Json(200, new JsonObject { ["ok"] = watcher.Arrived(S("id")) });
            default:
                return Reply.Error(404, "not found");
        }
    }

    public void Dispose() => _door?.Dispose();
}
