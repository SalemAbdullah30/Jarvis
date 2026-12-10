using Jarvis.Core.Gaming;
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

    /// <summary>Where a game goes when he names no launcher (gaming.default_launcher).</summary>
    public string DefaultGameStore { get => _games.DefaultStore; set => _games.DefaultStore = value; }
    public IReadOnlyList<string> AppNamesList() => _apps.Names();
    public DesktopControl Desktop => _desktop;
    public SystemTools System => _system;
    public SoundControl Sound => _sound;

    /// <summary>What the owner actually said this turn (so "close everything" never takes Ollama unless he named it).</summary>
    public Func<string?>? CurrentRequest { get; set; }

    /// <summary>The installed app with exactly this name ("Claude"), or null: "open Claude" prefers the app over the website.</summary>
    public string? InstalledApp(string name)
    {
        var key = AppNames.Normalize(name);
        return key.Length < 3 ? null : _apps.Names().FirstOrDefault(n => AppNames.Normalize(n) == key);
    }
    public BrowserBridge? Browser => _browser;
    public TimerBook Timers => _timers;
    public FileTools Files => _files;
    /// <summary>Starts a game: from Steam unless a launcher is named ("any" for a game picked from the HUD's list, wherever it is).</summary>
    public (bool Ok, string Message, string? Say) LaunchGame(string name, string? store = null) => _games.Launch(name, store);

    /// <summary>Opens an app; if no app has that name, an installed game with it.</summary>
    public (bool Ok, string Message, string? Say) OpenAppOrGame(string name)
    {
        // An installed game goes through its launcher first (7 Dec: "launch Call of Duty" opened a Start entry and no
        // game came up; "play Call of Duty on Steam" then worked), unless an app has exactly that name and the game
        // only contains the word (9 Dec: "Open Brave." launched an Epic game "through Epic").
        var (best, score) = _games.Best(name);
        if (best is not null && GameLibrary.GameBeforeApp(score, InstalledApp(name) is not null)
            && _games.Launch(name, null) is { Ok: true } launched) return launched;
        var (ok, message, opened) = _apps.Open(name);
        if (ok)
        {
            LastApp = opened;
            return (true, message, $"Opening {AppNames.Display(opened ?? name)}.");
        }
        var game = _games.Launch(name, null);
        return game.Ok ? game : (false, message, null);
    }

    /// <summary>The app JARVIS last acted on, for "it" and "that".</summary>
    public string? LastApp { get; private set; }

    /// <summary>Scrolls the desktop app in front (Steam, Discord) when it isn't Brave; null = Brave should scroll.</summary>
    public Func<string, double, string?, string?, CancellationToken, Task<ToolResult?>>? DesktopScroll { get; set; }

    /// <summary>
    /// "Close this tab" / "next tab" in the app he's in (VS Code, Terminal, Explorer), not Brave. Null result:
    /// it's Brave's tab after all (Brave in front, or he named Brave or a site).
    /// </summary>
    public Func<string, string, CancellationToken, Task<ToolResult?>>? AppTab { get; set; }

    /// <summary>"Search for X" / "new tab" in the app in front (Steam, VS Code, Terminal, any app with a search box). Null: Brave does it.</summary>
    public Func<string?, string?, CancellationToken, Task<ToolResult?>>? AppSearchOrNewTab { get; set; }

    /// <summary>
    /// Before a site opens in the browser: a name he said while a desktop app is in front, with no word about the web
    /// ("open Dr. Lee profile" with Steam's profiles up), is something in that app. Non-null: don't open the browser.
    /// </summary>
    public Func<string, CancellationToken, Task<ToolResult?>>? SiteGuard { get; set; }

    /// <summary>
    /// A window tool aimed at JARVIS's own small bubble ("move all the way to the right side" came back as resize_window
    /// with app "island", 9 Dec): the tool's name and its size, monitor or action go to the island instead.
    /// </summary>
    public Func<string, string?, CancellationToken, Task<ToolResult>>? IslandWindow { get; set; }

    private static bool IsIsland(string? app) => Jarvis.Core.Hud.IslandPlace.NamesIsland(app);

    /// <summary>"Pause" / "play" with no YouTube tab in Brave (or Brave closed): whatever else is playing. Null: nothing handled it.</summary>
    public Func<string, CancellationToken, Task<ToolResult?>>? NoYouTube { get; set; }

    /// <summary>A file named in words rather than a path ("jarvis say my name .mb4"): the video or song it means, or null.</summary>
    public Func<string, ToolResult?>? FileByName { get; set; }

    /// <summary>A video or music player window that's open ("Windows Media Player: ..."), for "what's playing".</summary>
    public Func<string?>? PlayerWindow { get; set; }

    /// <summary>A game was just started through its launcher (the words: its name and how it was launched).</summary>
    public Action<string>? GameLaunched { get; set; }

    /// <summary>A sentence added to "Launching X" when JARVIS goes hands off for it (its anti-cheat), or null.</summary>
    public Func<string, string?>? LaunchNote { get; set; }

    /// <summary>"It" now means this app.</summary>
    public void NoteApp(string app) => LastApp = app;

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
                    ? ToolResult.Done($"{w.App} is in front.", $"Focused {w.App}.")
                    : ToolResult.Fail(DesktopControl.AdminReason(w, "bring forward") ?? $"Windows didn't let me bring {w.App} to the front."))), QuickAction: true));

        r.Add(new ToolSpec("move_window", "Move an open app's window to another monitor (a different screen). Keeps it maximized if it was. " +
            "For the left or right side of the SAME screen, use resize_window with left_half or right_half instead.",
            [app, new ToolParam("monitor", "string", "Target monitor: \"1\", \"2\", \"main\" or \"other\". Use \"left\" or \"right\" only for a different monitor on that side.")], Risk.Change,
            (a, ct) => IsIsland(a.Text("app")) && IslandWindow is { } island ? island("move_window", a.Text("monitor"), ct) : Task.FromResult(WithWindow(a.Text("app")!, w =>
            {
                var monitors = _desktop.Monitors();
                var wanted = (a.Text("monitor") ?? "").Trim().ToLowerInvariant();
                var target = Monitors.Resolve(a.Text("monitor")!, monitors, w.Monitor);
                if (wanted is "left" or "right" && (monitors.Count == 1 || target?.Number == w.Monitor))
                {
                    // "Put Claude on the right": there's no other screen on that side, so he means the half of this one.
                    var here = monitors.FirstOrDefault(m => m.Number == w.Monitor) ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
                    if (here is null) return ToolResult.Fail("Windows didn't report any monitors.");
                    var fillsHalf = w.State != WindowState.Normal;
                    var half = Layout.Resized(wanted + "_half", fillsHalf ? here.Work : DesktopControl.RectOf(w.Handle), here.Work, fillsHalf);
                    if (half is null || !_desktop.PlaceIn(w, half)) return ToolResult.Fail($"Windows didn't let me put {w.App} on the {wanted} half.");
                    return ToolResult.Done($"{w.App} is on the {wanted} half.", $"{w.App} is on the {wanted} half.");
                }
                if (target is null) return ToolResult.Fail($"There's no monitor \"{a.Text("monitor")}\"; Salem has {monitors.Count}.");
                var (ok, message) = _desktop.MoveToMonitor(w, target);
                return ok ? ToolResult.Done(message, message) : ToolResult.Fail(message);
            })), QuickAction: true));

        r.Add(new ToolSpec("window_action", "Minimize, maximize, restore or close an open app's front window.",
            [app, new ToolParam("action", "string", "What to do.", Choices: ["minimize", "maximize", "restore", "close"])], Risk.Change,
            (a, ct) => IsIsland(a.Text("app")) && IslandWindow is { } island ? island("window_action", a.Text("action"), ct) : Task.FromResult(WithWindow(a.Text("app")!, w =>
            {
                // Ollama is JARVIS's brain: "close everything" leaves it alone unless he names it.
                if (a.Text("action") == "close" && AppNames.Normalize(w.App).Contains("ollama", StringComparison.Ordinal)
                    && !(CurrentRequest?.Invoke() ?? "").Contains("ollama", StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Done("Left Ollama running: it's how JARVIS thinks.", "I left Ollama open. I need it to think.");
                var (ok, message) = _desktop.SetState(w, a.Text("action")!.ToLowerInvariant());
                return ok ? ToolResult.Done(message, message) : ToolResult.Fail(message);
            })), QuickAction: true));

        r.Add(new ToolSpec("resize_window",
            "Make an open app's window smaller or bigger, a normal size in the middle of its monitor, the left or right half of it, " +
            "or keep its size and move it to the middle of its screen (center: \"center it\", \"put it in the middle\"). " +
            "This is NOT minimize (which hides it) or maximize.",
            [app, new ToolParam("size", "string", "How big.", Choices: ["smaller", "bigger", "normal", "center", "left_half", "right_half"])], Risk.Change,
            (a, ct) => IsIsland(a.Text("app")) && IslandWindow is { } island ? island("resize_window", a.Text("size"), ct) : Task.FromResult(WithWindow(a.Text("app")!, w =>
            {
                var size = (a.Text("size") ?? "normal").ToLowerInvariant().Replace(' ', '_');
                var monitors = _desktop.Monitors();
                var monitor = monitors.FirstOrDefault(m => m.Number == w.Monitor) ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
                if (monitor is null) return ToolResult.Fail("Windows didn't report any monitors.");
                var fills = w.State != WindowState.Normal;
                var target = Layout.Resized(size, fills ? monitor.Work : DesktopControl.RectOf(w.Handle), monitor.Work, fills);
                if (target is null) return ToolResult.Fail($"I don't know the size \"{size}\". Use smaller, bigger, normal, center, left_half or right_half.");
                if (!_desktop.PlaceIn(w, target)) return ToolResult.Fail($"Windows didn't let me resize {w.App}. If it runs as administrator, Windows blocks that.");
                var said = size switch
                {
                    "smaller" => $"Made {w.App} smaller.",
                    "bigger" => $"Made {w.App} bigger.",
                    "left_half" => $"{w.App} is on the left half.",
                    "right_half" => $"{w.App} is on the right half.",
                    "center" => $"{w.App} is in the middle of the screen.",
                    _ => $"{w.App} is back to a normal size.",
                };
                return ToolResult.Done($"{said} It's now {target.Width}x{target.Height} on monitor {monitor.Number}.", said);
            })), QuickAction: true));

        r.Add(new ToolSpec("open_app", "Start an installed app by name (anything in Start, plus Settings, Task Manager, Terminal...). Not for games: use launch_game.",
            [new ToolParam("name", "string", "The app's name as Salem said it.")], Risk.Change,
            async (a, ct) =>
            {
                var name = a.Text("name")!;
                // "Open library", "open the store" are places in Steam, not apps (4 Dec: "I couldn't find an app called library")
                if (global::System.Text.RegularExpressions.Regex.Match(name.Trim(), @"^(?:the\s+|my\s+|steam'?s?\s+)?(?<place>library|downloads|friends|store)$",
                        global::System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } place && Registry.Get("steam") is not null)
                    return await Registry.InvokeAsync("steam", new JsonObject { ["place"] = place.Groups["place"].Value.ToLowerInvariant() }, ct).ConfigureAwait(false);
                var (ok, message, say) = OpenAppOrGame(name);
                if (ok) await BringOpenedToFrontAsync(name, ct).ConfigureAwait(false);
                return ok ? ToolResult.Done(message, say) : ToolResult.Fail(message);
            }, QuickAction: true));

        r.Add(new ToolSpec("launch_game",
            "Start an installed game through its launcher: Steam unless Salem names another (\"from Epic\"). Use for \"play X\", \"launch X\", \"open X\" when X is a game. Give the GAME's name, never \"Steam\".",
            [
                new ToolParam("game", "string", "The game's name as Salem said it, e.g. \"Call of Duty\", \"Forza Horizon\"."),
                new ToolParam("store", "string", "Only if Salem named a launcher (\"from Epic\"; \"another launcher\" = any). Left out, it's Steam.", Required: false, Choices: ["steam", "epic", "any"]),
            ], Risk.Change,
            (a, _) =>
            {
                var (ok, message, say) = _games.Launch(a.Text("game")!, a.Text("store"));
                if (ok) GameLaunched?.Invoke($"{a.Text("game")} {message}");
                if (ok && LaunchNote?.Invoke($"{a.Text("game")} {message}") is { Length: > 0 } note) (message, say) = ($"{message} {note}", $"{say} {note}");
                // A miss has its own words to say ("That's not in your Epic library. It's on Steam…"), not the written note.
                return Task.FromResult(ok ? ToolResult.Done(message, say) : say is { Length: > 0 } ? ToolResult.Fail(message, say) : ToolResult.Fail(message));
            }, QuickAction: true));

        r.Add(new ToolSpec("open_website", "Open a website or a search in the default browser. When Brave tab control is connected, prefer brave_new_tab.",
            [
                new ToolParam("site", "string", "A site name (\"YouTube\", \"Gmail\") or address. For a plain web search, \"google\".", Required: false),
                new ToolParam("search", "string", "What to search for, if this is a search.", Required: false),
            ], Risk.Change,
            async (a, ct) =>
            {
                if (a.Text("search") is null && a.Text("site") is { } named && SiteGuard is { } guard
                    && await guard(named, ct).ConfigureAwait(false) is { } instead)
                    return instead;
                var address = Websites.Address(a.Text("site"), a.Text("search"));
                if (address is null) return ToolResult.Fail("Give a site or something to search for.");
                var code = (long)Native.ShellExecuteW(IntPtr.Zero, "open", address, null, null, Native.SW_SHOWNORMAL);
                var say = a.Text("search") is { } q ? $"Searching for {q}." : $"Opening {a.Text("site")}.";
                return code > 32 ? ToolResult.Done($"Opened {address} in the default browser.", say)
                    : ToolResult.Fail($"Windows wouldn't open {address} (error {code}).");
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
            (a, _) =>
            {
                var spoken = a.Text("path_or_number")!;
                var opened = Wrap(_files.Open(spoken), null);
                // "Open jarvis-staymyname.mb4": not a real path, but a video he named. Find it like "play the video" does.
                if (!opened.Ok && FileByName is { } byName && byName(spoken) is { Ok: true } found) return Task.FromResult(found);
                return Task.FromResult(opened);
            }, QuickAction: true));

        r.Add(new ToolSpec("system_status", "RAM, CPU, the apps using the most memory, and the GPU (load, video memory, temperature).", [], Risk.Read,
            (_, _) =>
            {
                var (text, say) = _system.StatusAndSay(); // the numbers in writing, the gist out loud
                return Task.FromResult(ToolResult.Done(text, say));
            }));

        r.Add(new ToolSpec("top_processes", "Which programs are using the most memory or CPU right now.",
            [new ToolParam("by", "string", "Sort by memory or CPU.", Choices: ["memory", "cpu"])], Risk.Read,
            (a, _) =>
            {
                var (text, say) = _system.TopProcessesAndSay(a.Text("by") ?? "memory");
                return Task.FromResult(ToolResult.Done(text, say));
            }));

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
                        gone.Count == 1 ? (global::System.Text.RegularExpressions.Regex.IsMatch(gone[0].Label, @"^\d+\s+(?:seconds?|minutes?|hours?)$") ? "Cancelled the timer." : $"Cancelled the {gone[0].Label} timer.")
                            : $"Cancelled {gone.Count} timers."));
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
            async (_, ct) =>
            {
                var windows = await Tabs(ct).ConfigureAwait(false);
                return ToolResult.Done(BrowserProtocol.Describe(windows), BrowserProtocol.Say(windows));
            }));

        r.Add(new ToolSpec("brave_switch_tab",
            "Switch to a tab: in the app in front (VS Code, Terminal, File Explorer) if it has tabs, otherwise in Brave. A site name always means Brave.", [tab], Risk.Change,
            async (a, ct) => AppTab is { } appTab && await appTab("switch", a.Text("tab") ?? "current", ct).ConfigureAwait(false) is { } inApp ? inApp : await TabOrKeys(a.Text("tab")!, ct, async t =>
            {
                var result = await _browser!.SendAsync("activate", new JsonObject { ["tabId"] = t.Id }, ct);
                var active = result?["active"]?.GetValue<bool>() == true;
                LastApp = "Brave";
                return active ? ToolResult.Done($"Switched to tab {t.Index + 1}: {t.Title}.", $"Tab {t.Index + 1}, {SpokenTitle(t)}.")
                    : ToolResult.Fail($"Brave didn't switch to {Label(t)}.");
            }), QuickAction: true));

        r.Add(new ToolSpec("brave_close_tab",
            "Close a tab: in the app in front (VS Code, Terminal, File Explorer) if it has tabs, otherwise in Brave. A site name always means Brave.", [tab], Risk.Change,
            async (a, ct) => AppTab is { } appTab && await appTab("close", a.Text("tab") ?? "current", ct).ConfigureAwait(false) is { } inApp ? inApp : await WithTab(a.Text("tab")!, ct, async t =>
            {
                var result = await _browser!.SendAsync("close", new JsonObject { ["tabId"] = t.Id }, ct);
                return result?["closed"]?.GetValue<bool>() == true
                    ? ToolResult.Done($"Closed tab {t.Index + 1}: {t.Title}.", $"Closed {Label(t)}.")
                    : ToolResult.Fail($"Brave didn't close {Label(t)}.");
            }), QuickAction: true));

        r.Add(new ToolSpec("brave_new_tab",
            "Open a site, or search. A site, or \"Google\" or \"the web\", always opens in Brave. A plain search or \"new tab\" goes to the app in front " +
            "when it can (Steam, VS Code, Windows Terminal, any app with a search box), otherwise Brave. A site that's already open in a tab " +
            "(\"open YouTube tab\") goes to that tab; only \"a new YouTube tab\" opens another.", [site, search], Risk.Change,
            async (a, ct) =>
            {
                // "Open YouTube tab" with YouTube already open: that tab, not a second one (9 Dec: "YouTube tab is right there").
                // "Focus Brave, open a new YouTube tab" says new, so it opens another.
                if (a.Text("search") is null && a.Text("site") is { } wanted && _browser is { Connected: true }
                    && !TabFinder.WantsNew(CurrentRequest?.Invoke() ?? "")
                    && TabFinder.SiteOpen(await Tabs(ct).ConfigureAwait(false), wanted) is { } open)
                {
                    var switched = await _browser.SendAsync("activate", new JsonObject { ["tabId"] = open.Id }, ct);
                    LastApp = "Brave";
                    if (switched?["active"]?.GetValue<bool>() == true)
                        return ToolResult.Done($"{Label(open)} was already open (tab {open.Index + 1}: {open.Title}); switched to it instead of opening another. " +
                                               "Only \"a new tab\" opens a second one.", $"Tab {open.Index + 1}, {SpokenTitle(open)}.");
                }
                if (a.Text("site") is null && AppSearchOrNewTab is { } inApp
                    && await inApp(a.Text("search"), a.Text("site"), ct).ConfigureAwait(false) is { } done)
                    return done;
                if (a.Text("search") is null && a.Text("site") is { } named && SiteGuard is { } guard
                    && await guard(named, ct).ConfigureAwait(false) is { } instead)
                    return instead;
                var address = Websites.Address(a.Text("site"), a.Text("search"));
                if (_browser is not { Connected: true })
                {
                    // Brave closed (or its extension off): the default browser opens it instead of a "brave_new_tab failed".
                    if (address is null) return ToolResult.Fail("Brave isn't open, so there's no tab to make. Say a site or a search.");
                    var opened = (long)Native.ShellExecuteW(IntPtr.Zero, "open", address, null, null, Native.SW_SHOWNORMAL) > 32;
                    var spoken = a.Text("search") is { } sq ? $"Searching for {sq}." : $"Opening {a.Text("site")}.";
                    return opened ? ToolResult.Done($"Opened {address} in the default browser (Brave's tab control isn't connected).", spoken)
                        : ToolResult.Fail($"Windows wouldn't open {address}.");
                }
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

        var kind = new ToolParam("kind", "string", "What to count: videos, results (search results), links, buttons, or any.",
            Choices: ["videos", "results", "links", "buttons", "any"]);
        r.Add(new ToolSpec("page_click",
            "Click something on the web page showing in Brave right now. Numbers count only what is visible on screen at this moment, " +
            "top to bottom then left to right (\"the second video\" = number 2, \"the last one\" = -1). Or give words from its title. " +
            "Never scroll first unless Salem asked to scroll.",
            [kind, new ToolParam("number", "number", "1 = first visible, 2 = second, -1 = last.", Required: false),
             new ToolParam("text", "string", "Words from the title or button label, if he named it instead of a number.", Required: false)],
            Risk.Change,
            async (a, ct) =>
            {
                var number = a.Number("number") is { } n ? (int)Math.Round(n) : (int?)null;
                var args = new JsonObject { ["op"] = "click", ["kind"] = a.Text("kind") ?? "links" };
                if (number is not null) args["number"] = number;
                if (a.Text("text") is { } words) args["text"] = words;
                var (result, problem) = await PageAsync(args, ct);
                if (problem is not null) return problem;
                var title = result!["clicked"]?["title"]?.GetValue<string>() ?? "it";
                var readable = title.Count(char.IsAsciiLetter) >= title.Count(char.IsLetter) / 2 && title.Any(char.IsAsciiLetter);
                return ToolResult.Done($"Clicked \"{title}\" ({result["clicked"]?["href"]}).", readable ? $"Opening {Shorten(title)}." : "Opening it.");
            }, QuickAction: true));

        r.Add(new ToolSpec("page_items",
            "List what is visible on the Brave page right now (videos, search results, links or buttons), numbered the way page_click counts them.",
            [kind], Risk.Read,
            async (a, ct) =>
            {
                var (result, problem) = await PageAsync(new JsonObject { ["op"] = "items", ["kind"] = a.Text("kind") ?? "links" }, ct);
                if (problem is not null) return problem;
                var items = result!["items"]?.AsArray() ?? [];
                if (items.Count == 0) return ToolResult.Done($"No {a.Text("kind")} are visible on screen right now.");
                return ToolResult.Done(string.Join("\n", items.Select(i => $"{i?["n"]}. {i?["title"]}")));
            }));

        r.Add(new ToolSpec("page_scroll", "Scroll the Brave page: down or up (by screens), or to the top or bottom.",
            [new ToolParam("direction", "string", "Which way.", Choices: ["down", "up", "top", "bottom"]),
             new ToolParam("screens", "number", "How far, in screens (default 1; \"a bit\" = 0.5).", Required: false),
             new ToolParam("area", "string", "Which part of the page scrolls: \"left\" (a sidebar such as ChatGPT's chats), \"right\", or leave out for the main part.", Required: false, Choices: ["left", "right", "main"]),
             new ToolParam("app", "string", "The app he named (\"in Steam, scroll up\", \"Brave\"): that app scrolls, even when another is in front. Leave out for the window in front. Scrolling never moves a window.", Required: false)],
            Risk.Change,
            async (a, ct) =>
            {
                var direction = a.Text("direction") ?? "down";
                var toBrave = a.Text("app") is { } named && named.Contains("brave", StringComparison.OrdinalIgnoreCase);
                if (!toBrave && DesktopScroll is { } desktopScroll
                    && await desktopScroll(direction, Math.Clamp(a.Number("screens") ?? 1, 0.25, 10), a.Text("area"), a.Text("app"), ct).ConfigureAwait(false) is { } scrolled)
                    return scrolled;
                var (result, problem) = await PageAsync(new JsonObject
                {
                    ["op"] = "scroll", ["direction"] = direction, ["amount"] = Math.Clamp(a.Number("screens") ?? 1, 0.25, 10),
                    ["text"] = a.Text("area") is "left" or "right" ? a.Text("area") : null, // the page script reads the area from "text"
                }, ct);
                if (problem is not null) return problem;
                var moved = result!["moved"]?.GetValue<int>() ?? 0;
                if (moved == 0 && direction is "down" or "bottom" && result["atBottom"]?.GetValue<bool>() == true) return ToolResult.Done("Already at the bottom of the page.", "That's the bottom of the page.");
                if (moved == 0 && direction is "up" or "top") return ToolResult.Done("Already at the top of the page.", "That's the top.");
                return ToolResult.Done($"Scrolled {direction} {Math.Abs(moved)} pixels.", direction switch { "top" => "Back to the top.", "bottom" => "At the bottom.", "up" => "Scrolled up.", _ => "Scrolled down." });
            }, QuickAction: true));

        r.Add(new ToolSpec("youtube", "Control the YouTube video in Brave: play, pause, skip forward/back, its own volume, mute, or status. " +
            "Play and pause also reach a video player that's open (Windows Media Player, VLC) when there's no YouTube tab.",
            [
                new ToolParam("action", "string", "What to do.", Choices: ["play", "pause", "seek_forward", "seek_backward", "set_volume", "mute", "unmute", "status"]),
                new ToolParam("seconds", "number", "For seeking: how many seconds (default 10).", Required: false),
                new ToolParam("percent", "number", "For set_volume: 0-100.", Required: false),
            ], Risk.Change,
            async (a, ct) =>
            {
                var action = a.Text("action")!.ToLowerInvariant();
                // "Pause" means whatever is playing. With Brave closed, or no YouTube tab, it's the player that's open.
                if (_browser is not { Connected: true })
                    return NoYouTube is { } offBrave && await offBrave(action, ct).ConfigureAwait(false) is { } elsewhere ? elsewhere
                        : ToolResult.Fail("Nothing's playing that I can reach: Brave isn't connected and no video player is open.");
                IReadOnlyList<BrowserWindow> windows;
                try
                {
                    windows = await Tabs(ct);
                }
                catch (InvalidOperationException) when (_browser is not { Connected: true })
                {
                    // the extension went away between the check and the ask
                    return NoYouTube is { } gone && await gone(action, ct).ConfigureAwait(false) is { } instead ? instead
                        : ToolResult.Fail("Nothing's playing that I can reach: Brave isn't connected and no video player is open.");
                }
                var all = windows.SelectMany(w => w.Tabs).ToList();
                var video = all.FirstOrDefault(t => t.Active && t.Site == "youtube" && windows[0].Tabs.Contains(t))
                            ?? all.FirstOrDefault(t => t.Site == "youtube");
                if (video is null)
                    return NoYouTube is { } noTab && await noTab(action, ct).ConfigureAwait(false) is { } other ? other
                        : ToolResult.Fail("There's no YouTube tab open in Brave.");
                // Always send seconds and percent: extension 1.6.0 and older pass them straight to
                // executeScript, which rejects missing (undefined) values. They're ignored unless needed.
                var args = new JsonObject
                {
                    ["tabId"] = video.Id, ["windowId"] = video.WindowId, ["action"] = action,
                    ["seconds"] = (int)Math.Clamp(Math.Round(a.Number("seconds") ?? 10), 1, 600),
                    ["percent"] = (int)Math.Clamp(Math.Round(a.Number("percent") ?? 50), 0, 100),
                };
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

    /// <summary>Runs a page operation in the tab the owner is looking at (the active tab of Brave's front window).</summary>
    private async Task<(JsonNode? Result, ToolResult? Problem)> PageAsync(JsonObject args, CancellationToken ct)
    {
        if (_browser is null) return (null, ToolResult.Fail("Brave control is turned off in jarvis.json."));
        var windows = await Tabs(ct).ConfigureAwait(false);
        var tab = windows.FirstOrDefault()?.Tabs.FirstOrDefault(t => t.Active);
        if (tab is null) return (null, ToolResult.Fail("Brave isn't open, or the extension isn't connected."));
        if (_browser.ExtensionProtocol < 10)
            return (null, ToolResult.Fail("The Brave extension needs its update for page clicking: run scripts\\setup-browser.ps1, then press reload on JARVIS Tab Control in brave://extensions."));
        args["tabId"] = tab.Id;
        var result = await _browser.SendAsync("page", args, ct, 8000).ConfigureAwait(false);
        if (result?["ok"]?.GetValue<bool>() == true)
        {
            LastApp = "Brave";
            return (result, null);
        }
        var code = result?["error_code"]?.GetValue<string>();
        var error = result?["error"]?.GetValue<string>() ?? "The page didn't respond.";
        if (code == "PAGE_PERMISSION_REQUIRED")
            return (null, ToolResult.Fail($"{error} Salem needs to click the JARVIS extension icon in Brave once and choose Allow (this site or every site)."));
        if (code == "PAGE_NO_SUCH_ITEM" && result?["items"] is JsonArray items && items.Count > 0)
            error += " Visible now: " + string.Join("; ", items.Take(8).Select(i => $"{i?["n"]}. {i?["title"]}"));
        return (null, ToolResult.Fail(error));
    }

    /// <summary>"(31) YouTube" → "YouTube"; "Dashboard | Oregon State" → "Dashboard".</summary>
    private static string SpokenTitle(BrowserTab t)
    {
        var title = global::System.Text.RegularExpressions.Regex.Replace(t.Title, @"^\(\d+\)\s*", "");
        foreach (var sep in new[] { " | ", " - ", " — ", " · " })
        {
            var at = title.IndexOf(sep, StringComparison.Ordinal);
            if (at > 3) title = title[..at];
        }
        return title.Length == 0 ? Label(t) : Shorten(title);
    }

    public string? ForegroundApp() => _desktop.Foreground()?.App;

    private static string Shorten(string title)
    {
        if (title.Length <= 60) return title;
        var cut = title.LastIndexOf(' ', 57);
        return title[..(cut > 20 ? cut : 57)] + "…";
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

    /// <summary>
    /// Switches tab through the extension; when it isn't connected (Brave asleep, or just restarted), a tab said by place
    /// ("the second tab", "the last tab", "next tab") is switched with Brave's own keys instead of failing.
    /// </summary>
    private async Task<ToolResult> TabOrKeys(string spoken, CancellationToken ct, Func<BrowserTab, Task<ToolResult>> action)
    {
        try
        {
            return await WithTab(spoken, ct, action).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (_browser is not { Connected: true })
        {
            if (TabFinder.KeysFor(spoken) is not { } keys || WindowFinder.Find(_desktop.Windows(), "Brave") is not { } brave) throw;
            _desktop.Focus(brave);
            await Task.Delay(150, ct).ConfigureAwait(false);
            if (!KeyboardInput.Press(keys.Keys)) throw;
            LastApp = "Brave";
            return ToolResult.Done($"Pressed {keys.Keys} in Brave (its tab control isn't connected, so I used Brave's own keys).", keys.Say);
        }
    }

    private static string Label(BrowserTab t) =>
        t.Site.Length > 0 ? Websites.Spoken(t.Site) : $"tab {t.Index + 1}";

    /// <summary>A new app's window often opens behind the one he was using, so typing went into the wrong window. Wait for it, then bring it up.</summary>
    private async Task BringOpenedToFrontAsync(string name, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var window = WindowFinder.Find(_desktop.Windows(), name);
            if (window is null) continue;
            _desktop.Focus(window);
            NoteApp(window.App);
            return;
        }
    }

    private ToolResult WithWindow(string spoken, Func<WindowInfo, ToolResult> action)
    {
        var windows = _desktop.Windows();
        var window = WindowFinder.Find(windows, spoken, LastApp);
        // "Close it" / "close the video" right after a video started: the player window it's playing in.
        if (window is null && global::System.Text.RegularExpressions.Regex.IsMatch(spoken.Trim(), @"^(?:the\s+|this\s+|that\s+)?(?:video|movie|clip|song|music|player|video player|media player|it|that|this)$", global::System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            window = windows.FirstOrDefault(w => global::System.Text.RegularExpressions.Regex.IsMatch(w.Process,
                @"^(wmplayer|microsoft\.media\.player|vlc|mpc-hc(64)?|mpc-be(64)?|potplayer(mini)?(64)?|mpv|video\.ui)\.exe$", global::System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        if (window is null && LastApp is null && spoken.Trim().ToLowerInvariant() is "it" or "that" or "this")
            return ToolResult.Fail("Which window do you mean? Tell me the app.");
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
