using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Hud;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The desktop helper ("jarvis-server desktop"): runs as the person signed in to the Ubuntu desktop, in their session
/// (a systemd user service), because only that session may control its windows, sound and media. It listens on
/// 127.0.0.1 only and answers only the JARVIS service, which proves itself with the key in /opt/jarvis/desktop.key.
/// Windows, screenshots, clicks and keys go through the JARVIS GNOME extension; volume through wpctl; media
/// through playerctl; commands through bash, as this user, after Salem said yes to that exact command.
/// </summary>
internal sealed class DesktopHelper(ServerConfig config, string key)
{
    public const string KeyHeader = "X-Jarvis-Desktop";

    public async Task<int> RunAsync()
    {
        using var link = new LinkServer(config.Desktop.Port, false, HandleAsync, IPAddress.Loopback);
        if (link.Start() is { } problem)
        {
            Log.Write($"Desktop helper: {problem}");
            return 1;
        }
        using var sound = new SoundDoor(config.Desktop.SoundPort, key, config.Desktop.Limited);
        if (sound.Start() is { } silent) Log.Write($"Room sound: {silent}");
        var shell = await GnomeShell.CallAsync("Version", CancellationToken.None);
        Log.Write(shell?["ok"]?.GetValue<bool>() == true
            ? $"Desktop helper on 127.0.0.1:{config.Desktop.Port} for {Environment.UserName}; GNOME Shell {shell["shell"]}, JARVIS extension {shell["version"]}."
            : $"Desktop helper on 127.0.0.1:{config.Desktop.Port}, but the JARVIS GNOME extension isn't answering yet: log out and back in once.");
        var stopped = new TaskCompletionSource();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stopped.TrySetResult(); });
        await stopped.Task;
        return 0;
    }

    private async Task<Reply> HandleAsync(HttpRequestHead request, byte[] body, IPAddress remote, CancellationToken ct)
    {
        var given = request.Headers.GetValueOrDefault(KeyHeader, "");
        if (!IPAddress.IsLoopback(remote) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(key)))
            return Reply.Error(403, "only JARVIS on this machine can use the desktop helper");
        JsonObject json;
        try { json = body.Length == 0 ? [] : JsonNode.Parse(body) as JsonObject ?? []; }
        catch (System.Text.Json.JsonException) { return Reply.Error(400, "body must be a JSON object"); }
        // The live screen goes on until the other side has enough.
        if (request.Path == "/desktop/stream")
            return config.Desktop.Limited ? Reply.Error(403, AgentLimits.No) : new Reply(200, "application/octet-stream", []) { Goes = (to, stop) => _orders.StreamAsync(json, to, stop) };
        var (status, answer) = await _orders.AnswerAsync(request.Method, request.Path, json, ct);
        return Reply.Json(status, answer);
    }

    private readonly DesktopOrders _orders = new(config.Desktop, config.OwnerName);
}
