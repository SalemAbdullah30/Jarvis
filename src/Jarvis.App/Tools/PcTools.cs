using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Browser;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;

namespace Jarvis.App.Tools;

/// <summary>Every PC tool the model can use, with plain descriptions. Results are always what really happened.</summary>
internal sealed class PcTools
{
    private readonly DesktopControl _desktop;
    private readonly BrowserBridge? _browser;
    private readonly AppLauncher _apps;
    private readonly GameLauncher _games;
    private readonly SystemTools _system;
    private readonly SoundControl _sound;
    private readonly FileTools _files;
    private readonly TimerBook _timers;

    public PcTools(IntPtr window, Jarvis.Core.Infrastructure.AppPaths paths, ProtectedProcesses protectedProcesses, TimerBook timers,
        string monitorOrder, BrowserBridge? browser, Action<string> log)
    {
        _desktop = new DesktopControl(monitorOrder);
        _browser = browser;
        _apps = new AppLauncher(log);
        _games = new GameLauncher(log);
        _system = new SystemTools(protectedProcesses);
        _sound = new SoundControl(window);
        _files = new FileTools(paths);
        _timers = timers;
        Registry = Build();
    }

    public ToolRegistry Registry { get; }

    /// <summary>Reads the installed-app list ahead of time (it takes a few seconds the first time).</summary>
    public void WarmUp()
    {
        _apps.Names();
        _games.Games();
    }

    public IReadOnlyList<Jarvis.Core.Gaming.InstalledGame> Games() => _games.Games();
    public IReadOnlyList<string> AppNamesList() => _apps.Names();
    public DesktopControl Desktop => _desktop;
    public SystemTools System => _system;
    public SoundControl Sound => _sound;
    public BrowserBridge? Browser => _browser;
    public TimerBook Timers => _timers;
    public FileTools Files => _files;
    public (bool Ok, string Message, string? Say) LaunchGame(string name) => _games.Launch(name, null);

    /// <summary>Opens an app; if no app has that name, an installed game with it.</summary>
    public (bool Ok, string Message, string? Say) OpenAppOrGame(string name)
    {
        var (ok, message, opened) = _apps.Open(name);
        if (ok)
        {
            LastApp = opened;
            return (true, message, $"Opening {opened}.");
        }
        var game = _games.Launch(name, null);
        return game.Ok ? game : (false, message, null);
    }

    /// <summary>The app JARVIS last acted on, for "it" and "that".</summary>
    public string? LastApp { get; private set; }

    public IReadOnlyList<MonitorInfo> ListMonitors() => _desktop.Monitors();

    /// <summary>What's on screen right now, for the model's instructions (read-only).</summary>
    public async Task<string> ContextAsync(CancellationToken ct)
    {
        var text = Context();
        if (_browser is not { Connected: true }) return text;
        try
        {
            var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct, 2000).ConfigureAwait(false));
            var current = windows.FirstOrDefault(w => w.Tabs.Count > 0);
            if (current is null) return text;
            var tabs = string.Join(", ", current.Tabs.Take(12).Select(t => $"{t.Index + 1}. {(t.Site.Length > 0 ? t.Site : "new tab")}{(t.Active ? " [current]" : "")}"));
            return $"{text}\nBrave tabs in the window in use: {tabs}{(current.Tabs.Count > 12 ? ", ..." : "")}.";
        }
        catch (InvalidOperationException)
        {
            return text;
        }
    }

    private string Context()
    {
        var monitors = _desktop.Monitors();
        var windows = _desktop.Windows();
        var foreground = _desktop.Foreground();
        var sb = new StringBuilder();
        sb.AppendLine("Monitors: " + string.Join("; ", monitors.Select(m => m.Describe(monitors))) + ".");
        sb.AppendLine(_browser is { Connected: true } ? "Brave tab control: connected." : "Brave tab control: not connected (Brave closed, or its JARVIS extension is off).");
        if (foreground is not null) sb.AppendLine($"In front now: {foreground.App} (\"{Short(foreground.Title)}\", monitor {foreground.Monitor}).");
        if (LastApp is not null) sb.AppendLine($"Last app you acted on (\"it\", \"that\"): {LastApp}.");
        var open = windows.GroupBy(w => w.App).Select(g => $"{g.Key} (monitor {string.Join("/", g.Select(w => w.Monitor).Distinct())})").Take(20);
        sb.AppendLine("Open apps: " + string.Join(", ", open) + ".");
        return sb.ToString().TrimEnd();
    }

    private ToolRegistry Build()
    {
        var r = new ToolRegistry();
        var app = new ToolParam("app", "string", "The app as Salem said it, e.g. \"Brave\", \"ChatGPT\", \"File Explorer\", \"Steam\", or \"it\" for the last app.");

        r.Add(new ToolSpec("list_windows", "List the open app windows with their titles, monitor and state.", [], Risk.Read,
            (_, _) => Task.FromResult(ToolResult.Done(ListWindows()))));

        r.Add(new ToolSpec("focus_window", "Bring an open app's window to the front so Salem can use it.", [app], Risk.Change,
            (a, _) => Task.FromResult(WithWindow(a.Text("app")!, w =>
                _desktop.Focus(w)
                    ? ToolResult.Done($"{w.App} is in front.", $"{w.App}.")
                    : ToolResult.Fail($"Windows didn't let me bring {w.App} to the front."))), QuickAction: true));

        r.Add(new ToolSpec("move_window", "Move an open app's window to another monitor. Keeps it maximized if it was.",
            [app, new ToolParam("monitor", "string", "Target: \"1\", \"2\", \"left\", \"right\", \"main\" or \"other\".")], Risk.Change,
            (a, _) => Task.FromResult(WithWindow(a.Text("app")!, w =>
            {
                var monitors = _desktop.Monitors();
                var target = Monitors.Resolve(a.Text("monitor")!, monitors, w.Monitor);
                if (target is null) return ToolResult.Fail($"There's no monitor \"{a.Text("monitor")}\"; Salem has {monitors.Count}.");
                var (ok, message) = _desktop.MoveToMonitor(w, target);
                return ok ? ToolResult.Done(message, message) : ToolResult.Fail(message);
            })), QuickAction: true));

        r.Add(new ToolSpec("window_action", "Minimize, maximize, restore or close an open app's front window.",
            [app, new ToolParam("action", "string", "What to do.", Choices: ["minimize", "maximize", "restore", "close"])], Risk.Change,
            (a, _) => Task.FromResult(WithWindow(a.Text("app")!, w =>
            {
                var (ok, message) = _desktop.SetState(w, a.Text("action")!.ToLowerInvariant());
                return ok ? ToolResult.Done(message, message) : ToolResult.Fail(message);
            })), QuickAction: true));

        r.Add(new ToolSpec("open_app", "Start an installed app by name (anything in Start, plus Settings, Task Manager, Terminal...). Not for games: use launch_game.",
            [new ToolParam("name", "string", "The app's name as Salem said it.")], Risk.Change,
            (a, _) =>
            {
                var (ok, message, say) = OpenAppOrGame(a.Text("name")!);
                return Task.FromResult(ok ? ToolResult.Done(message, say) : ToolResult.Fail(message));
            }, QuickAction: true));

        r.Add(new ToolSpec("launch_game",
            "Start an installed game through its launcher (Steam or Epic). Use for \"play X\", \"launch X\", \"start X from Steam\". Give the GAME's name, never \"Steam\".",
            [
                new ToolParam("game", "string", "The game's name as Salem said it, e.g. \"Call of Duty\", \"Forza Horizon\"."),
                new ToolParam("store", "string", "Only if Salem named one.", Required: false, Choices: ["steam", "epic"]),
            ], Risk.Change,
            (a, _) =>
            {
                var (ok, message, say) = _games.Launch(a.Text("game")!, a.Text("store"));
                return Task.FromResult(ok ? ToolResult.Done(message, say) : ToolResult.Fail(message));
            }, QuickAction: true));

        r.Add(new ToolSpec("open_website", "Open a website or a search in the default browser. When Brave tab control is connected, prefer brave_new_tab.",
            [
                new ToolParam("site", "string", "A site name (\"YouTube\", \"Gmail\") or address. For a plain web search, \"google\".", Required: false),
                new ToolParam("search", "string", "What to search for, if this is a search.", Required: false),
            ], Risk.Change,
            (a, _) =>
            {
                var address = Websites.Address(a.Text("site"), a.Text("search"));
                if (address is null) return Task.FromResult(ToolResult.Fail("Give a site or something to search for."));
                var code = (long)Native.ShellExecuteW(IntPtr.Zero, "open", address, null, null, Native.SW_SHOWNORMAL);
                var say = a.Text("search") is { } q ? $"Searching for {q}." : $"Opening {a.Text("site")}.";
                return Task.FromResult(code > 32 ? ToolResult.Done($"Opened {address} in the default browser.", say)
                    : ToolResult.Fail($"Windows wouldn't open {address} (error {code})."));
            }, QuickAction: true));

        r.Add(new ToolSpec("open_folder", "Open a folder in File Explorer: Desktop, Downloads, Documents, Pictures, Music, Videos, a drive (\"C drive\"), Recycle Bin, This PC, or a path.",
            [new ToolParam("folder", "string", "The folder as Salem said it, or a full path.")], Risk.Change,
            (a, _) => Task.FromResult(Wrap(_files.OpenFolder(a.Text("folder")!), "File Explorer")), QuickAction: true));

        r.Add(new ToolSpec("search_files", "Find files or folders on the PC by name (Everything). Results are numbered, newest first.",
            [
                new ToolParam("query", "string", "Words from the name, e.g. \"resume pdf\" or \"*.mp4 vacation\"."),
                new ToolParam("kind", "string", "Only files or only folders.", Required: false, Choices: ["any", "file", "folder"]),
            ], Risk.Read,
            (a, _) =>
            {
                var (ok, message) = _files.Search(a.Text("query")!, 10, a.Text("kind"));
                return Task.FromResult(ok ? ToolResult.Done(message) : ToolResult.Fail(message));
            }));

        r.Add(new ToolSpec("open_file", "Open a file with its usual app: a full path, or a number from the last search_files result.",
            [new ToolParam("path_or_number", "string", "A full path, or \"1\" for the first search result.")], Risk.Change,
            (a, _) => Task.FromResult(Wrap(_files.Open(a.Text("path_or_number")!), null)), QuickAction: true));

        r.Add(new ToolSpec("system_status", "RAM, CPU, the apps using the most memory, and the GPU (load, video memory, temperature).", [], Risk.Read,
            (_, _) => Task.FromResult(ToolResult.Done(_system.Status()))));

        r.Add(new ToolSpec("top_processes", "Which programs are using the most memory or CPU right now.",
            [new ToolParam("by", "string", "Sort by memory or CPU.", Choices: ["memory", "cpu"])], Risk.Read,
            (a, _) => Task.FromResult(ToolResult.Done(_system.TopProcesses(a.Text("by") ?? "memory")))));

        r.Add(new ToolSpec("kill_process", "Force-close a running program by name (e.g. \"chrome\", \"Discord\"). Windows' own processes are protected.",
            [new ToolParam("name", "string", "The program's name.")], Risk.Change,
            (a, _) => Task.FromResult(Wrap(_system.Kill(a.Text("name")!), null)), QuickAction: true));

        r.Add(new ToolSpec("volume", "Read or change the speaker/headset volume.",
            [
                new ToolParam("action", "string", "What to do.", Choices: ["get", "set", "up", "down", "mute", "unmute"]),
                new ToolParam("percent", "number", "For set: the level 0-100. For up/down: how much (default 10).", Required: false),
            ], Risk.Change,
            (a, _) => Task.FromResult(Wrap(_sound.Volume(a.Text("action")!.ToLowerInvariant(), a.Number("percent")), null)), QuickAction: true));

        r.Add(new ToolSpec("media", "Control whatever is playing in apps like Spotify: play/pause, next, previous, stop. For a YouTube video in Brave, use the youtube tool instead.",
            [new ToolParam("action", "string", "What to do.", Choices: ["play_pause", "next", "previous", "stop"])], Risk.Change,
            (a, _) => Task.FromResult(Wrap(_sound.Media(a.Text("action")!.ToLowerInvariant()), null)), QuickAction: true));

        r.Add(new ToolSpec("set_timer", "Set a timer or reminder. JARVIS speaks when it's done.",
            [
                new ToolParam("seconds", "number", "How long, in seconds (25 minutes = 1500)."),
                new ToolParam("label", "string", "What it's for, e.g. \"pizza\" or \"call mom\".", Required: false),
            ], Risk.Change,
            (a, _) =>
            {
                var seconds = (int)Math.Round(a.Number("seconds") ?? 0);
                if (seconds is < 1 or > 7 * 24 * 3600) return Task.FromResult(ToolResult.Fail("A timer must be between 1 second and 7 days."));
                var timer = _timers.Add(seconds, a.Text("label"), DateTime.UtcNow);
                var span = Durations.Speak(TimeSpan.FromSeconds(seconds));
                var say = a.Text("label") is { } label ? $"I'll remind you about {label} in {span}." : $"Timer set for {span}.";
                return Task.FromResult(ToolResult.Done($"Timer \"{timer.Label}\" set for {span}.", say));
            }, QuickAction: true));

        r.Add(new ToolSpec("list_timers", "Say which timers and reminders are running and how long is left.", [], Risk.Read,
            (_, _) =>
            {
                var timers = _timers.List();
                var text = timers.Count == 0 ? "No timers are running."
                    : string.Join(". ", timers.Select(t => TimerBook.Describe(t, DateTime.UtcNow))) + ".";
                return Task.FromResult(ToolResult.Done(text, text));
            }, QuickAction: true));

        r.Add(new ToolSpec("cancel_timer", "Cancel a timer or reminder by its label, or \"all\".",
            [new ToolParam("which", "string", "Words from its label, or \"all\".")], Risk.Change,
            (a, _) =>
            {
                var gone = _timers.Cancel(a.Text("which")!);
                return Task.FromResult(gone.Count == 0
                    ? ToolResult.Fail($"No timer matches \"{a.Text("which")}\".")
                    : ToolResult.Done($"Cancelled: {string.Join(", ", gone.Select(t => t.Label))}.",
                        gone.Count == 1 ? $"Cancelled the {gone[0].Label} timer." : $"Cancelled {gone.Count} timers."));
            }, QuickAction: true));

        AddBrowserTools(r);

        r.Add(new ToolSpec("open_admin_terminal", "Open an administrator PowerShell window. Windows shows its own approval prompt; it runs no command.", [], Risk.Admin,
            (_, _) => Task.FromResult(Wrap(_files.AdminTerminal(), null)), QuickAction: true));

        return r;
    }

    private void AddBrowserTools(ToolRegistry r)
    {
        var tab = new ToolParam("tab", "string",
            "Which tab: \"current\", \"next\", \"previous\", \"last\", a position like \"2\", or a site/title word like \"YouTube\".");
        var site = new ToolParam("site", "string", "A site name (\"YouTube\") or address.", Required: false);
        var search = new ToolParam("search", "string", "What to search for, if it's a search.", Required: false);

        r.Add(new ToolSpec("brave_tabs", "List the open tabs in Brave, numbered by position.", [], Risk.Read,
            async (_, ct) => ToolResult.Done(BrowserProtocol.Describe(await Tabs(ct)))));

        r.Add(new ToolSpec("brave_switch_tab", "Switch Brave to a tab (and bring Brave forward).", [tab], Risk.Change,
            async (a, ct) => await WithTab(a.Text("tab")!, ct, async t =>
            {
                var result = await _browser!.SendAsync("activate", new JsonObject { ["tabId"] = t.Id }, ct);
                var active = result?["active"]?.GetValue<bool>() == true;
                LastApp = "Brave";
                return active ? ToolResult.Done($"Switched to tab {t.Index + 1}: {t.Title}.", $"{Label(t)}.")
                    : ToolResult.Fail($"Brave didn't switch to {Label(t)}.");
            }), QuickAction: true));

        r.Add(new ToolSpec("brave_close_tab", "Close a tab in Brave.", [tab], Risk.Change,
            async (a, ct) => await WithTab(a.Text("tab")!, ct, async t =>
            {
                var result = await _browser!.SendAsync("close", new JsonObject { ["tabId"] = t.Id }, ct);
                return result?["closed"]?.GetValue<bool>() == true
                    ? ToolResult.Done($"Closed tab {t.Index + 1}: {t.Title}.", $"Closed {Label(t)}.")
                    : ToolResult.Fail($"Brave didn't close {Label(t)}.");
            }), QuickAction: true));

        r.Add(new ToolSpec("brave_new_tab", "Open a new Brave tab, optionally on a site or a search.", [site, search], Risk.Change,
            async (a, ct) =>
            {
                if (_browser is null) return ToolResult.Fail("Brave tab control is turned off.");
                var address = Websites.Address(a.Text("site"), a.Text("search"));
                var args = new JsonObject();
                if (address is not null) args["url"] = address;
                var result = await _browser.SendAsync("create", args, ct);
                LastApp = "Brave";
                var say = a.Text("search") is { } q ? $"Searching for {q}." : a.Text("site") is { } s ? $"Opening {s}." : "New tab.";
                return ToolResult.Done($"Opened a new tab{(address is null ? "" : " on " + address)} (tab id {result?["id"]}).", say);
            }, QuickAction: true));

        r.Add(new ToolSpec("brave_go", "Load a site or a search in an existing Brave tab (the current one unless another is named).",
            [site, search, new ToolParam("tab", "string", "Which tab; default the current one.", Required: false)], Risk.Change,
            async (a, ct) => await WithTab(a.Text("tab") ?? "current", ct, async t =>
            {
                var address = Websites.Address(a.Text("site"), a.Text("search"));
                if (address is null) return ToolResult.Fail("Give a site or something to search for.");
                await _browser!.SendAsync("navigate", new JsonObject { ["tabId"] = t.Id, ["url"] = address }, ct);
                return ToolResult.Done($"Tab {t.Index + 1} is loading {address}.", a.Text("search") is { } q ? $"Searching for {q}." : $"Going to {a.Text("site")}.");
            }), QuickAction: true));

        r.Add(new ToolSpec("brave_tab_to_new_window", "Move a Brave tab out into its own new window.", [tab], Risk.Change,
            async (a, ct) => await WithTab(a.Text("tab")!, ct, async t =>
            {
                await _browser!.SendAsync("move", new JsonObject { ["tabId"] = t.Id }, ct);
                LastApp = "Brave";
                return ToolResult.Done($"Moved {Label(t)} into a new window.", $"{Label(t)} is in its own window now.");
            }), QuickAction: true));

        r.Add(new ToolSpec("youtube", "Control the YouTube video in Brave: play, pause, skip forward/back, its own volume, mute, or status.",
            [
                new ToolParam("action", "string", "What to do.", Choices: ["play", "pause", "seek_forward", "seek_backward", "set_volume", "mute", "unmute", "status"]),
                new ToolParam("seconds", "number", "For seeking: how many seconds (default 10).", Required: false),
                new ToolParam("percent", "number", "For set_volume: 0-100.", Required: false),
            ], Risk.Change,
            async (a, ct) =>
            {
                var windows = await Tabs(ct);
                var all = windows.SelectMany(w => w.Tabs).ToList();
                var video = all.FirstOrDefault(t => t.Active && t.Site == "youtube" && windows[0].Tabs.Contains(t))
                            ?? all.FirstOrDefault(t => t.Site == "youtube");
                if (video is null) return ToolResult.Fail("There's no YouTube tab open in Brave.");
                var action = a.Text("action")!.ToLowerInvariant();
                var args = new JsonObject { ["tabId"] = video.Id, ["windowId"] = video.WindowId, ["action"] = action };
                if (action.StartsWith("seek", StringComparison.Ordinal)) args["seconds"] = (int)Math.Clamp(Math.Round(a.Number("seconds") ?? 10), 1, 600);
                if (action == "set_volume") args["percent"] = (int)Math.Clamp(Math.Round(a.Number("percent") ?? 50), 0, 100);
                var result = await _browser!.SendAsync("youtube_media", args, ct, 8000);
                if (result?["ok"]?.GetValue<bool>() != true)
                {
                    var code = result?["error_code"]?.GetValue<string>();
                    return ToolResult.Fail(code == "YOUTUBE_PERMISSION_REQUIRED"
                        ? "YouTube control needs a one-time permission: click the JARVIS extension icon in Brave on the YouTube tab and allow it."
                        : result?["error"]?.GetValue<string>() ?? "YouTube didn't do that.");
                }
                var state = result["state"];
                var title = state?["title"]?.GetValue<string>() ?? video.Title;
                var paused = state?["paused"]?.GetValue<bool>() == true;
                var at = state?["currentTime"] is JsonValue t && t.TryGetValue<double>(out var secs) ? Durations.Speak(TimeSpan.FromSeconds(secs)) : null;
                var message = $"YouTube \"{title}\": {(paused ? "paused" : "playing")}{(at is null ? "" : $" at {at}")}.";
                var say = action switch
                {
                    "play" => "Playing.",
                    "pause" => "Paused.",
                    "seek_forward" => $"Skipped ahead {args["seconds"]} seconds.",
                    "seek_backward" => $"Back {args["seconds"]} seconds.",
                    "set_volume" => $"YouTube volume {args["percent"]}%.",
                    "mute" => "YouTube muted.",
                    "unmute" => "YouTube unmuted.",
                    _ => null,
                };
                return ToolResult.Done(message, say);
            }, QuickAction: true));
    }

    private async Task<IReadOnlyList<BrowserWindow>> Tabs(CancellationToken ct)
    {
        if (_browser is null) throw new InvalidOperationException("Brave tab control is turned off in jarvis.json.");
        return BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
    }

    private async Task<ToolResult> WithTab(string spoken, CancellationToken ct, Func<BrowserTab, Task<ToolResult>> action)
    {
        var (found, problem) = TabFinder.Find(await Tabs(ct).ConfigureAwait(false), spoken);
        return found is null ? ToolResult.Fail(problem!) : await action(found).ConfigureAwait(false);
    }

    private static string Label(BrowserTab t) =>
        t.Site.Length > 0 ? char.ToUpperInvariant(t.Site[0]) + t.Site[1..] : $"tab {t.Index + 1}";

    private ToolResult WithWindow(string spoken, Func<WindowInfo, ToolResult> action)
    {
        var windows = _desktop.Windows();
        var window = WindowFinder.Find(windows, spoken, LastApp);
        if (window is null)
        {
            var open = string.Join(", ", windows.Select(w => w.App).Distinct().Take(15));
            return ToolResult.Fail($"No open window matches \"{spoken}\". Open apps: {open}. If it isn't open, use open_app.");
        }
        var result = action(window);
        if (result.Ok) LastApp = window.App;
        return result;
    }

    private ToolResult Wrap((bool Ok, string Message) outcome, string? lastApp)
    {
        if (outcome.Ok && lastApp is not null) LastApp = lastApp;
        return outcome.Ok ? ToolResult.Done(outcome.Message, outcome.Message) : ToolResult.Fail(outcome.Message);
    }

    private string ListWindows()
    {
        var windows = _desktop.Windows();
        if (windows.Count == 0) return "No app windows are open.";
        return string.Join("\n", windows.Select((w, i) =>
            $"{i + 1}. {w.App}: \"{Short(w.Title)}\" (monitor {w.Monitor}{(w.State == WindowState.Normal ? "" : ", " + w.State.ToString().ToLowerInvariant())})"));
    }

    private static string Short(string title) => title.Length > 80 ? title[..80] + "…" : title;
}
