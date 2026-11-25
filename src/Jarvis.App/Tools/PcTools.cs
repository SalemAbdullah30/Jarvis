using System.Text;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;

namespace Jarvis.App.Tools;

/// <summary>Every PC tool the model can use, with plain descriptions. Results are always what really happened.</summary>
internal sealed class PcTools
{
    private readonly DesktopControl _desktop = new();
    private readonly AppLauncher _apps;
    private readonly SystemTools _system;
    private readonly SoundControl _sound;
    private readonly FileTools _files;
    private readonly TimerBook _timers;

    public PcTools(IntPtr window, Jarvis.Core.Infrastructure.AppPaths paths, ProtectedProcesses protectedProcesses, TimerBook timers, Action<string> log)
    {
        _apps = new AppLauncher(log);
        _system = new SystemTools(protectedProcesses);
        _sound = new SoundControl(window);
        _files = new FileTools(paths);
        _timers = timers;
        Registry = Build();
    }

    public ToolRegistry Registry { get; }

    /// <summary>Reads the installed-app list ahead of time (it takes a few seconds the first time).</summary>
    public void WarmUp() => _apps.Names();

    /// <summary>The app JARVIS last acted on, for "it" and "that".</summary>
    public string? LastApp { get; private set; }

    /// <summary>What's on screen right now, for the model's instructions (read-only).</summary>
    public string Context()
    {
        var monitors = _desktop.Monitors();
        var windows = _desktop.Windows();
        var foreground = _desktop.Foreground();
        var sb = new StringBuilder();
        sb.AppendLine("Monitors: " + string.Join("; ", monitors.Select(m => m.Describe(monitors.Count))) + ".");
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

        r.Add(new ToolSpec("open_app", "Start an installed app by name (anything in Start, plus Settings, Task Manager, Terminal...).",
            [new ToolParam("name", "string", "The app's name as Salem said it.")], Risk.Change,
            (a, _) =>
            {
                var (ok, message, name) = _apps.Open(a.Text("name")!);
                if (ok) LastApp = name;
                return Task.FromResult(ok ? ToolResult.Done(message, $"Opening {name}.") : ToolResult.Fail(message));
            }, QuickAction: true));

        r.Add(new ToolSpec("open_website", "Open a website in Salem's browser, or search Google, YouTube, Amazon, GitHub or Maps.",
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

        r.Add(new ToolSpec("media", "Control whatever is playing (YouTube, Spotify...): play/pause, next, previous, stop.",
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

        r.Add(new ToolSpec("open_admin_terminal", "Open an administrator PowerShell window. Windows shows its own approval prompt; it runs no command.", [], Risk.Admin,
            (_, _) => Task.FromResult(Wrap(_files.AdminTerminal(), null)), QuickAction: true));

        return r;
    }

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
