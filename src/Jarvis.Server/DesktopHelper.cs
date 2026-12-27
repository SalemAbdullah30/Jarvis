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
        string S(string name) => json[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        using var stoppable = CancellationTokenSource.CreateLinkedTokenSource(ct, _running.Token);
        if (request.Path != "/desktop/halt") ct = stoppable.Token;
        try
        {
            return await AnswerAsync(request, S, json, ct);
        }
        catch (OperationCanceledException)
        {
            return Reply.Json(200, new JsonObject { ["ok"] = false, ["say"] = "Stopped.", ["error"] = "stopped" });
        }
    }

    private CancellationTokenSource _running = new();

    private async Task<Reply> AnswerAsync(HttpRequestHead request, Func<string, string> S, JsonObject json, CancellationToken ct)
    {
        if (config.Desktop.Limited && !AgentLimits.Path(request.Path)) return Reply.Error(403, AgentLimits.No);
        switch (request.Method, request.Path)
        {
            case ("GET", "/desktop/status"):
                return Reply.Json(200, await DesktopSession.InfoAsync(ct));
            case ("POST", "/desktop/read"):
                return Reply.Json(200, await UiReader.ReadAsync(S("window"), ct));
            case ("POST", "/desktop/files"):
                if (!Enum.TryParse<Jarvis.Core.Files.FileVerb>(S("verb"), true, out var verb)) return Reply.Error(400, "unknown verb");
                var filed = await AgentFiles.DoAsync(new(verb, S("name"), S("place"), S("to"), S("pick")), json["back"]?.GetValue<bool>() == true, ct);
                return Reply.Json(200, new JsonObject { ["ok"] = filed.Ok, ["say"] = filed.Say, ["from"] = filed.From, ["to"] = filed.To, ["many"] = filed.Many is { } many ? new JsonArray([.. many.Select(x => (JsonNode)x)]) : null });
            case ("POST", "/desktop/halt"):
                // His stop: whatever is under way here ends now, a held mouse button and a running command included.
                Interlocked.Exchange(ref _running, new CancellationTokenSource()).Cancel();
                await UiReader.InputAsync(new JsonObject { ["type"] = "button", ["down"] = false }, CancellationToken.None);
                await PictureWindow.CloseAsync(CancellationToken.None);
                Log.Write("Stopped by him.");
                return Reply.Json(200, new JsonObject { ["ok"] = true });
            case ("GET", "/desktop/windows"):
                return Reply.Json(200, await GnomeShell.CallAsync("Windows", ct) ?? new JsonObject { ["ok"] = false, ["error"] = Desktop.NoExtension });
            case ("GET", "/desktop/state"):
                return Reply.Json(200, await Desktop.StateAsync(ct) ?? new JsonObject { ["ok"] = false, ["error"] = Desktop.NoExtension });
            case ("POST", "/desktop/do"):
                if (!Enum.TryParse<DesktopKind>(S("kind"), true, out var kind)) return Reply.Error(400, "unknown kind");
                if (config.Desktop.Limited)
                {
                    var open = ((await GnomeShell.CallAsync("Windows", ct))?["windows"] as JsonArray ?? []).Select(w => new WindowInfo(w?["id"]?.ToString() ?? "", w?["app"]?.ToString() ?? "", w?["app_id"]?.ToString() ?? "", "", false, false, false, false)).ToList();
                    if (AgentLimits.Refuse(new(kind, S("target"), S("value"), S("window"), S("app")), open) is { } no) return Reply.Json(200, new JsonObject { ["ok"] = false, ["say"] = no });
                }
                var sound = kind is DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute
                    ? DesktopSpeech.Volume((await Tool.RunAsync("wpctl", ["get-volume", "@DEFAULT_AUDIO_SINK@"], TimeSpan.FromSeconds(5), ct)).Output) : null;
                var (ok, say) = await new Desktop().DoAsync(new DesktopCommand(kind, S("target"), S("value"), S("window"), S("app")), ct);
                return Reply.Json(200, new JsonObject { ["ok"] = ok, ["say"] = say, ["volume_before"] = sound?.Percent, ["muted_before"] = sound?.Muted });
            case ("POST", BrainRoutes.PicturesPath):
                var pictures = (json["pictures"] as JsonArray ?? []).Select(p => (p?["caption"]?.ToString() ?? "", Convert.FromBase64String(p?["jpeg"]?.ToString() ?? ""))).ToList();
                return Reply.Json(200, await PictureWindow.ShowAsync(pictures, json["live"]?.GetValue<bool>() == true, json["more"]?.GetValue<bool>() == true, ct));
            case ("POST", "/desktop/pictures/close"):
                return Reply.Json(200, new JsonObject { ["ok"] = true, ["closed"] = await PictureWindow.CloseAsync(ct) });
            case ("POST", "/desktop/capture"):
                return Reply.Json(200, await PictureWindow.CaptureAsync(ct));
            case ("POST", "/desktop/input"):
                // From his app, on the picture of the screen he's looking at. Checked here piece by piece; nothing else of it goes to the extension.
                if (await DesktopSession.LockedAsync(ct)) return Reply.Json(200, new JsonObject { ["ok"] = false, ["say"] = "The desktop is locked." });
                return Reply.Json(200, await RemoteInput.DoAsync(json, ct));
            case ("POST", "/desktop/folder"):
                return Reply.Json(200, await HomeFolder.LookAsync(S("path"), json["open"]?.GetValue<bool>() == true, ct));
            case ("POST", "/desktop/run"):
                var command = S("command");
                if (command.Trim().Length == 0) return Reply.Error(400, "no command");
                Log.Write($"Running for {config.OwnerName}: {command}");
                var result = await Tool.RunAsync("bash", ["-lc", command], TimeSpan.FromSeconds(config.Desktop.CommandSeconds), ct);
                return Reply.Json(200, new JsonObject { ["exit"] = result.Exit, ["output"] = result.Output, ["timed_out"] = result.TimedOut });
            case ("POST", "/desktop/notify"):
                return Reply.Json(200, await GnomeShell.CallAsync("Notify", ct, "ss", S("title"), S("body")) ?? new JsonObject { ["ok"] = false });
            default:
                return Reply.Error(404, "not found");
        }
    }
}

/// <summary>Carries out a desktop command on this session's desktop and says what happened.</summary>
internal sealed class Desktop
{
    public const string NoExtension = "I can't reach the desktop: it's locked, or the JARVIS extension isn't running (log out of Ubuntu and back in once)";
    private const string OldExtension = "I need the new desktop extension for that: log out of Ubuntu and back in once.";

    /// <summary>The abilities that came with version 2 of the extension, and those that need no window.</summary>
    private static async Task<(bool Ok, string Say)?> WiderAsync(DesktopCommand c, CancellationToken ct)
    {
        static (bool, string) Told(JsonNode? r, string done) => r is null ? (false, OldExtension) : Said(r, done);
        switch (c.Kind)
        {
            case DesktopKind.Workspace:
                return Told(await GnomeShell.CallAsync("Workspace", ct, "i", c.Value), "Done.");
            case DesktopKind.ReadClipboard:
                var read = await GnomeShell.CallAsync("Clipboard", ct, "ss", "get", "");
                return read?["ok"]?.GetValue<bool>() == true ? (true, read["text"]?.ToString() ?? "") : Told(read, "");
            case DesktopKind.SetClipboard:
                return Told(await GnomeShell.CallAsync("Clipboard", ct, "ss", "set", c.Value), "Copied.");
            case DesktopKind.ScrollLeft or DesktopKind.ScrollRight:
                return await UiReader.InputAsync(new JsonObject { ["type"] = "scroll", ["direction"] = c.Kind == DesktopKind.ScrollLeft ? "left" : "right", ["steps"] = 5 }, ct) ? (true, "Scrolled.") : (false, Cap(NoExtension) + ".");
            case DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick when c.AppId.Length == 0:
                return await UiReader.InputAsync(new JsonObject { ["type"] = "click", ["button"] = c.Kind == DesktopKind.RightClick ? 3 : 1, ["count"] = c.Kind == DesktopKind.DoubleClick ? 2 : 1 }, ct) ? (true, "Clicked.") : (false, Cap(NoExtension) + ".");
            case DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick or DesktopKind.Drag:
                return await UiReader.PressAsync(c, ct);
            case DesktopKind.Lock:
                await Tool.RunAsync("busctl", ["--user", "call", "org.gnome.ScreenSaver", "/org/gnome/ScreenSaver", "org.gnome.ScreenSaver", "Lock"], TimeSpan.FromSeconds(5), ct);
                for (var i = 0; i < 15; i++) { if (await DesktopSession.LockedAsync(ct)) return (true, "Locked. You'll need your password to get back in."); await Task.Delay(200, ct); }
                return (false, "I asked for the lock, but the screen isn't locked.");
            case DesktopKind.ListSound or DesktopKind.SetSound:
                if (c.Kind == DesktopKind.SetSound) return await Speakers.SetAsync(c.Value, ct);
                var outputs = await Speakers.AllAsync(ct);
                return (outputs.Count > 0, SoundOutputs.List(outputs));
            case DesktopKind.Settings:
                return await Launch.RunAsync(["gnome-control-center", c.Value], ct) ? (true, "Opening the settings.") : (false, "The settings didn't open.");
            case DesktopKind.OpenUrl:
                if (ComputerOrders.Address(c.Value) is not { } url) return (false, "That isn't a web address I can open.");
                return await Launch.OpenAsync(url, ct) ? (true, "Opening it.") : (false, "No browser took that address.");
            default: return null;
        }
    }

    /// <summary>What's really there now: the windows with how each one stands, the installed apps and the number of screens.</summary>
    public static async Task<JsonNode?> StateAsync(CancellationToken ct)
    {
        var windows = GnomeShell.CallAsync("Windows", ct);
        var apps = _apps is { } kept && DateTime.UtcNow - _appsAt < TimeSpan.FromMinutes(1) ? null : GnomeShell.CallAsync("Apps", ct);
        if (await windows is not JsonObject state || state["windows"] is not JsonArray) return null;
        if (apps is not null && (await apps)?["apps"] is JsonArray list) (_apps, _appsAt) = (list, DateTime.UtcNow);
        state["apps"] = _apps?.DeepClone();
        return state;
    }

    // Installed apps hardly change, and the state is read several times for every order.
    private static JsonArray? _apps;
    private static DateTime _appsAt;

    /// <summary>One exact window or app, already worked out by the service. Whether it took is checked there, on the real state.</summary>
    private static async Task<(bool Ok, string Say)> ExactAsync(DesktopCommand c, CancellationToken ct)
    {
        await GnomeShell.CloseOverviewAsync(ct);
        if (c.Kind == DesktopKind.Place)
        {
            if (Box.Parse(c.Value) is not { } b) return (false, "That isn't a place on the screen.");
            string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // "--": a place left of or above the first screen starts with a minus, which isn't an option of busctl's.
            var placed = await GnomeShell.CallAsync("Place", ct, "siiii", c.WindowId, N(b.X), N(b.Y), N(b.Width), N(b.Height));
            return placed is null ? (false, OldExtension) : Said(placed, "Done.");
        }
        if (c.Kind == DesktopKind.Open) return Said(await GnomeShell.CallAsync("App", ct, "ss", c.AppId, "activate"), $"Opening {c.Target}.");
        var action = c.Kind switch
        {
            DesktopKind.SwitchTo => "focus", DesktopKind.Close => "close", DesktopKind.Minimize => "minimize", DesktopKind.Maximize => "maximize",
            DesktopKind.Restore => "restore", DesktopKind.Fullscreen => "fullscreen", DesktopKind.ExitFullscreen => "unfullscreen", DesktopKind.ToWorkspace => $"workspace:{c.Value}", _ => $"monitor:{c.Value}",
        };
        return Said(await GnomeShell.CallAsync("Window", ct, "ss", c.WindowId, action), "Done.");
    }

    public async Task<(bool Ok, string Say)> DoAsync(DesktopCommand c, CancellationToken ct)
    {
        if (ContextOrders.TakesWindow(c.Kind) && (c.WindowId.Length > 0 || c.Kind == DesktopKind.Open && c.AppId.Length > 0)) return await ExactAsync(c, ct);
        if (await WiderAsync(c, ct) is { } wider) return wider;
        switch (c.Kind)
        {
            case DesktopKind.Open:
            {
                var apps = await AppsAsync(ct);
                if (apps is null) return (false, Cap(NoExtension));
                var app = AppMatcher.Best(c.Target, apps);
                if (app is null) return (false, $"I can't find an app called {c.Target} on this machine.");
                await GnomeShell.CloseOverviewAsync(ct);
                var r = await GnomeShell.CallAsync("App", ct, "ss", app.Id, "activate");
                if (r?["ok"]?.GetValue<bool>() != true) return Said(r, "");
                // A new window doesn't always get the keyboard; wait for it and bring it in front, so "type …" lands there.
                for (var i = 0; i < 20; i++)
                {
                    var w = (await WindowsAsync(ct))?.Where(x => x.AppId == app.Id).Select(x => (OpenWindow?)x).FirstOrDefault();
                    if (w is { } found)
                    {
                        if (!found.Focused) await GnomeShell.CallAsync("Window", ct, "ss", found.Id, "focus");
                        return (true, $"{app.Name} is open.");
                    }
                    await Task.Delay(300, ct);
                }
                return (true, $"Opening {app.Name}.");
            }
            case DesktopKind.SwitchTo:
            {
                var windows = await WindowsAsync(ct);
                if (windows is null) return (false, Cap(NoExtension));
                var w = Pick(windows, c.Target);
                if (w is not null)
                {
                    await GnomeShell.CloseOverviewAsync(ct);
                    return Said(await GnomeShell.CallAsync("Window", ct, "ss", w.Value.Id, "focus"), $"{w.Value.App}.");
                }
                return await DoAsync(c with { Kind = DesktopKind.Open }, ct); // not open yet: open it
            }
            case DesktopKind.Close:
            {
                if (c.OnThis) return Said(await GnomeShell.CallAsync("Window", ct, "ss", "active", "close"), "Closed.");
                var windows = await WindowsAsync(ct);
                if (windows is null) return (false, Cap(NoExtension));
                var w = Pick(windows, c.Target);
                if (w is null) return (false, $"{Cap(c.Target)} isn't open.");
                var r = w.Value.AppId.Length > 0
                    ? await GnomeShell.CallAsync("App", ct, "ss", w.Value.AppId, "quit")
                    : await GnomeShell.CallAsync("Window", ct, "ss", w.Value.Id, "close");
                return Said(r, $"Closed {w.Value.App}.");
            }
            case DesktopKind.Fullscreen or DesktopKind.ExitFullscreen or DesktopKind.Minimize or DesktopKind.Maximize or DesktopKind.Restore:
            {
                var action = c.Kind switch
                {
                    DesktopKind.Fullscreen => "fullscreen", DesktopKind.ExitFullscreen => "unfullscreen", DesktopKind.Minimize => "minimize",
                    DesktopKind.Maximize => "maximize", _ => "restore",
                };
                var id = "active";
                var name = "";
                if (!c.OnThis)
                {
                    var windows = await WindowsAsync(ct);
                    if (windows is null) return (false, Cap(NoExtension));
                    var w = Pick(windows, c.Target);
                    if (w is null) return (false, $"{Cap(c.Target)} isn't open.");
                    (id, name) = (w.Value.Id, w.Value.App);
                }
                var done = c.Kind switch
                {
                    DesktopKind.Fullscreen => "Full screen.", DesktopKind.ExitFullscreen => "Out of full screen.", DesktopKind.Minimize => "Minimized.",
                    DesktopKind.Maximize => "Maximized.", _ => "Restored.",
                };
                return Said(await GnomeShell.CallAsync("Window", ct, "ss", id, action), name.Length > 0 ? $"{name}: {done.ToLowerInvariant()}" : done);
            }
            case DesktopKind.PlayPause or DesktopKind.Play or DesktopKind.Pause or DesktopKind.Next or DesktopKind.Previous:
            {
                if (!Tool.Exists("playerctl")) return (false, "I need playerctl for that: run the JARVIS installer again.");
                var verb = c.Kind switch
                {
                    DesktopKind.Play => "play", DesktopKind.Pause => "pause", DesktopKind.Next => "next", DesktopKind.Previous => "previous", _ => "play-pause",
                };
                var r = await Tool.RunAsync("playerctl", [verb], TimeSpan.FromSeconds(5), ct);
                if (r.Exit != 0) return (false, "Nothing's playing that I can control.");
                return (true, c.Kind switch { DesktopKind.Play => "Playing.", DesktopKind.Pause => "Paused.", DesktopKind.Next => "Next.", DesktopKind.Previous => "Previous.", _ => "Done." });
            }
            case DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute:
            {
                if (!Tool.Exists("wpctl")) return (false, "I can't reach the sound settings (wpctl is missing).");
                const string sink = "@DEFAULT_AUDIO_SINK@";
                var args = c.Kind switch
                {
                    DesktopKind.VolumeUp => new[] { "set-volume", "-l", "1.0", sink, "10%+" },
                    DesktopKind.VolumeDown => ["set-volume", sink, "10%-"],
                    DesktopKind.Mute => ["set-mute", sink, "1"],
                    DesktopKind.Unmute => ["set-mute", sink, "0"],
                    _ => DesktopCommands.Percent(c.Value) is { } n ? ["set-volume", "-l", "1.0", sink, $"{n}%"] : [],
                };
                if (args.Length == 0) return (false, $"\"{c.Value}\" isn't a volume I can set. Say a number up to a hundred.");
                var r = await Tool.RunAsync("wpctl", args, TimeSpan.FromSeconds(5), ct);
                if (r.Exit != 0) return (false, "The sound settings didn't take that.");
                var now = DesktopSpeech.Volume((await Tool.RunAsync("wpctl", ["get-volume", sink], TimeSpan.FromSeconds(5), ct)).Output);
                return (true, c.Kind is DesktopKind.Mute ? "Muted." : now is { } v ? (v.Muted ? $"Volume {v.Percent}, muted." : $"Volume {v.Percent}.") : "Done.");
            }
            case DesktopKind.Type:
                return Said(await GnomeShell.CallAsync("Input", ct, "s", new JsonObject { ["type"] = "text", ["text"] = c.Value }.ToJsonString()), "Typed.");
            case DesktopKind.Press:
            {
                var keys = DesktopSpeech.Keys(c.Value);
                var r = await GnomeShell.CallAsync("Input", ct, "s", new JsonObject { ["type"] = "keys", ["keys"] = new JsonArray(keys.Select(k => (JsonNode)k).ToArray()) }.ToJsonString());
                return Said(r, $"Pressed {string.Join(" plus ", keys)}.");
            }
            case DesktopKind.ScrollUp or DesktopKind.ScrollDown:
                return Said(await GnomeShell.CallAsync("Input", ct, "s",
                    new JsonObject { ["type"] = "scroll", ["direction"] = c.Kind == DesktopKind.ScrollUp ? "up" : "down", ["steps"] = 5 }.ToJsonString()), "Scrolled.");
            case DesktopKind.ListWindows:
            {
                var windows = await WindowsAsync(ct);
                return windows is null ? (false, Cap(NoExtension)) : (true, DesktopSpeech.OpenWindows(windows.Select(w => (w.App, w.Focused)).ToList()));
            }
            case DesktopKind.Screenshot:
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "Screenshots");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"JARVIS {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
                return Said(await GnomeShell.CallAsync("Screenshot", ct, "s", file), "Screenshot saved in Pictures, Screenshots.");
            }
            default:
                return (false, "I can't do that on the desktop yet.");
        }
    }

    private static (bool, string) Said(JsonNode? result, string onSuccess) =>
        result is null ? (false, Cap(NoExtension))
        : result["ok"]?.GetValue<bool>() == true ? (true, onSuccess)
        : (false, Cap(result["error"]?.ToString() ?? "that didn't work") + ".");

    private static string Cap(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static async Task<List<DesktopApp>?> AppsAsync(CancellationToken ct) =>
        (await GnomeShell.CallAsync("Apps", ct))?["apps"] is JsonArray apps
            ? apps.Select(a => new DesktopApp(a?["id"]?.ToString() ?? "", a?["name"]?.ToString() ?? "")).ToList()
            : null;

    internal readonly record struct OpenWindow(string Id, string Title, string App, string AppId, bool Focused);

    private static async Task<List<OpenWindow>?> WindowsAsync(CancellationToken ct) =>
        (await GnomeShell.CallAsync("Windows", ct))?["windows"] is JsonArray list
            ? list.Select(w => new OpenWindow(w?["id"]?.ToString() ?? "", w?["title"]?.ToString() ?? "", w?["app"]?.ToString() ?? "",
                w?["app_id"]?.ToString() ?? "", w?["focused"]?.GetValue<bool>() == true)).ToList()
            : null;

    /// <summary>The window he means: by app name first ("firefox"), then by its title ("the movie").</summary>
    private static OpenWindow? Pick(List<OpenWindow> windows, string spoken)
    {
        var byApp = AppMatcher.Best(spoken, windows.Select(w => new DesktopApp(w.Id, w.App)).ToList());
        if (byApp is not null) return windows.First(w => w.Id == byApp.Id);
        var byTitle = AppMatcher.Best(spoken, windows.Select(w => new DesktopApp(w.Id, w.Title)).ToList());
        return byTitle is null ? null : windows.First(w => w.Id == byTitle.Id);
    }
}

/// <summary>The JARVIS GNOME extension, called with busctl (systemd's D-Bus tool, which answers in JSON).</summary>
internal static class GnomeShell
{
    /// <summary>GNOME shows its overview after every login, and no window gets the keyboard while it's up.</summary>
    public static Task CloseOverviewAsync(CancellationToken ct) =>
        Tool.RunAsync("busctl", ["--user", "set-property", "org.gnome.Shell", "/org/gnome/Shell", "org.gnome.Shell", "OverviewActive", "b", "false"], TimeSpan.FromSeconds(5), ct);

    /// <summary>The extension's JSON answer, or null when it isn't there (not installed, or not loaded until the next login).</summary>
    public static async Task<JsonNode?> CallAsync(string method, CancellationToken ct, string? signature = null, params string[] args)
    {
        var argv = new List<string> { "--user", "--json=short", "--", "call", "org.gnome.Shell", "/org/jarvis/Desktop", "org.jarvis.Desktop", method };
        if (signature is not null) { argv.Add(signature); argv.AddRange(args); }
        var r = await Tool.RunAsync("busctl", argv, TimeSpan.FromSeconds(20), ct, 1024 * 1024);
        if (r.Exit != 0) return null;
        try
        {
            var text = JsonNode.Parse(r.Output)?["data"]?[0]?.GetValue<string>();
            return text is null ? null : JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>Runs a program without a shell (except bash -lc for his own commands), with a time limit and the output kept short.</summary>
internal static class Tool
{
    public sealed record Result(int Exit, string Output, bool TimedOut);
    private const int MaxOutput = 16 * 1024;

    public static bool Exists(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':').Any(d => File.Exists(Path.Combine(d, tool)));

    public static async Task<Result> RunAsync(string program, IEnumerable<string> args, TimeSpan limit, CancellationToken ct, int most = MaxOutput, bool errors = true)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        Process? process;
        try { process = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception ex) { return new Result(127, $"{program} isn't installed ({ex.Message}).", false); }
        if (process is null) return new Result(127, $"{program} didn't start.", false);
        using var _ = process;
        process.StandardInput.Close();
        var output = new StringBuilder();
        void Add(string? line)
        {
            if (line is null) return;
            lock (output) if (output.Length < most) output.AppendLine(line);
        }
        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => { if (errors) Add(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new Result(-1, output.ToString().TrimEnd(), true);
        }
        process.WaitForExit(); // let the last output lines arrive
        lock (output) return new Result(process.ExitCode, output.ToString().TrimEnd(), false);
    }
}
