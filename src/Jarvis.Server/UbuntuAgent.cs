using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Files;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// Which desktop this is, looked up before anything is tried: GNOME (on Wayland or X11) is driven through the JARVIS extension. On another
/// desktop only what doesn't need the window manager works, and JARVIS says so rather than guess.
/// </summary>
internal static class DesktopSession
{
    public static string Kind => (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "").ToLowerInvariant() is { Length: > 0 } t and not "tty" ? t
        : Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } ? "wayland" : Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } ? "x11" : "none";
    public static string Desktop => (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':')[^1] is { Length: > 0 } d ? d : "unknown";

    public static async Task<bool> LockedAsync(CancellationToken ct)
    {
        var r = await Tool.RunAsync("busctl", ["--user", "--json=short", "call", "org.gnome.ScreenSaver", "/org/gnome/ScreenSaver", "org.gnome.ScreenSaver", "GetActive"], TimeSpan.FromSeconds(3), ct);
        return r.Exit == 0 && r.Output.Contains("true", StringComparison.Ordinal);
    }

    /// <summary>What this agent can do right now: the extension he's logged in with may be older than this program.</summary>
    public static async Task<JsonObject> InfoAsync(CancellationToken ct, ServerDesktopSettings? settings = null)
    {
        var shell = await GnomeShell.CallAsync("Version", ct);
        var version = shell?["ok"]?.GetValue<bool>() == true ? shell["version"]?.GetValue<int>() ?? 1 : 0;
        var can = new List<string> { AgentAbility.Files, AgentAbility.Web, AgentAbility.Commands, AgentAbility.Halt };
        if (version >= 1) can.AddRange([AgentAbility.Windows, AgentAbility.Input]);
        if (version >= 2) can.AddRange([AgentAbility.Place, AgentAbility.Workspaces, AgentAbility.Clipboard]);
        if (version >= 1 && UiReader.Available) can.Add(AgentAbility.ReadScreen);
        if (Tool.Exists("tesseract")) can.Add(AgentAbility.Ocr);
        if (Tool.Exists("wpctl")) can.Add(AgentAbility.Sound);
        if (Tool.Exists("playerctl")) can.Add(AgentAbility.Media);
        if (settings is { Limited: false }) { can.AddRange([AgentAbility.Power, AgentAbility.Health]); if (ScreenStream.Ready) can.Add(AgentAbility.Live); if (settings.Cameras) can.Add(AgentAbility.Cameras); }
        return new JsonObject
        {
            ["protocol"] = 1, ["platform"] = "ubuntu", ["desktop"] = Desktop, ["session"] = Kind, ["locked"] = await LockedAsync(ct), ["user"] = Environment.UserName,
            ["extension"] = version > 0, ["extension_version"] = version, ["shell"] = shell?["shell"]?.DeepClone(), ["playerctl"] = Tool.Exists("playerctl"), ["wpctl"] = Tool.Exists("wpctl"),
            ["abilities"] = new JsonArray(can.Select(c => (JsonNode)c).ToArray()),
            ["cameras"] = settings?.Cameras == true ? new JsonArray([.. ScreenStream.Cameras().Select(c => (JsonNode)c.Name)]) : null,
        };
    }
}

/// <summary>What's in a window: from the app itself (accessibility), or, when it says nothing, read from a picture of the window if tesseract is installed.</summary>
internal static class UiReader
{
    private static string Script => Path.Combine(AppContext.BaseDirectory, "ui-reader.js");
    public static bool Available => File.Exists(Script) && Tool.Exists("gjs");

    private static async Task<JsonNode?> AskAsync(CancellationToken ct, params string[] args)
    {
        var r = await Tool.RunAsync("gjs", ["-m", Script, .. args], TimeSpan.FromSeconds(8), ct, 512 * 1024, errors: false);
        try { return r.Exit == 0 ? JsonNode.Parse(r.Output) : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static async Task<JsonObject> ReadAsync(string id, CancellationToken ct)
    {
        static JsonObject Not(string why) => new() { ["ok"] = false, ["error"] = why };
        if (await WindowAsync(id, ct) is not { } w) return Not("there's no window in front");
        var (title, pid) = (w["title"]?.ToString() ?? "", w["pid"]?.ToString() ?? "0");
        var reading = Available ? await AskAsync(ct, "read", pid, title) : null;
        var things = reading?["ok"]?.GetValue<bool>() == true ? reading["things"] as JsonArray : null;
        var source = "accessibility";
        if (things is null or { Count: < 2 } && Tool.Exists("tesseract") && await OcrAsync(w, ct) is { Count: > 0 } seen) (things, source) = (seen, "ocr");
        if (things is null) return Not(reading?["error"]?.ToString() ?? "it can't be read");
        return new JsonObject { ["ok"] = true, ["app"] = w["app"]?.ToString(), ["title"] = title, ["source"] = source, ["things"] = things.DeepClone(), ["window"] = source == "ocr" ? null : reading?["window"]?.DeepClone() };
    }

    private static async Task<JsonNode?> WindowAsync(string id, CancellationToken ct) =>
        ((await GnomeShell.CallAsync("Windows", ct))?["windows"] as JsonArray)?.FirstOrDefault(x => id.Length == 0 ? x?["focused"]?.GetValue<bool>() == true : x?["id"]?.ToString() == id);

    /// <summary>The thing's own action where it has one (no pointer, so nothing in between can catch it), else a click on its middle.</summary>
    public static async Task<(bool Ok, string Say)> PressAsync(DesktopCommand c, CancellationToken ct)
    {
        if (await WindowAsync(c.WindowId, ct) is not { } w) return (false, "That window is gone.");
        var (title, pid) = (w["title"]?.ToString() ?? "", w["pid"]?.ToString() ?? "0");
        if (c.Kind == DesktopKind.Click && !c.AppId.StartsWith("ocr", StringComparison.Ordinal))
        {
            var r = await AskAsync(ct, "press", pid, title, c.AppId, c.Value, c.Target);
            if (r?["ok"]?.GetValue<bool>() == true) return (true, "Clicked.");
            if (r is null || r["pointer"]?.GetValue<bool>() != true) return (false, $"{c.Target} isn't there any more.");
        }
        // Where it is now, not where it was: the window may have moved or the page scrolled.
        if (w["focused"]?.GetValue<bool>() != true) await GnomeShell.CallAsync("Window", ct, "ss", c.WindowId, "focus");
        var now = await ReadAsync(c.WindowId, ct);
        var things = now["things"] as JsonArray;
        (int X, int Y)? Middle(string path, string? name)
        {
            var t = things?.FirstOrDefault(x => x?["path"]?.ToString() == path && (name is null || x["name"]?.ToString() == name));
            int N(JsonNode? n, string key) => n?[key]?.GetValue<int>() ?? 0;
            if (t is null || N(t, "width") < 1) return null;
            var f = w["frame"];
            var said = now["window"];
            var from = said is null || Math.Abs(N(said, "width") - N(f, "width")) > 4 || Math.Abs(N(said, "height") - N(f, "height")) > 4 ? w["surface"] ?? f : f;
            var (x, y) = (N(from, "x") - N(said, "x") + N(t, "x") + N(t, "width") / 2, N(from, "y") - N(said, "y") + N(t, "y") + N(t, "height") / 2);
            return x >= N(f, "x") && x < N(f, "x") + N(f, "width") && y >= N(f, "y") && y < N(f, "y") + N(f, "height") ? (x, y) : null; // never outside its window
        }
        if (Middle(c.AppId, c.Target) is not { } at) return (false, $"I can see {c.Target}, but not exactly where it is, so I didn't click.");
        if (c.Kind == DesktopKind.Drag) return Middle(c.Value, null) is { } to ? await DragAsync(at, to, ct) : (false, "I can't tell where to drop it.");
        var r2 = await InputAsync(new JsonObject { ["type"] = "click", ["x"] = at.X, ["y"] = at.Y, ["button"] = c.Kind == DesktopKind.RightClick ? 3 : 1, ["count"] = c.Kind == DesktopKind.DoubleClick ? 2 : 1 }, ct);
        return r2 ? (true, "Clicked.") : (false, "The desktop didn't take the click.");
    }

    public static async Task<bool> InputAsync(JsonObject request, CancellationToken ct) => (await GnomeShell.CallAsync("Input", ct, "s", request.ToJsonString()))?["ok"]?.GetValue<bool>() == true;

    /// <summary>Down, along in small steps as a hand does (apps only start a drag once it moves), and up. The button is let go whatever happens.</summary>
    private static async Task<(bool, string)> DragAsync((int X, int Y) from, (int X, int Y) to, CancellationToken ct)
    {
        Task<bool> Move(int x, int y) => InputAsync(new JsonObject { ["type"] = "move", ["x"] = x, ["y"] = y }, ct);
        await Move(from.X, from.Y);
        if (!await InputAsync(new JsonObject { ["type"] = "button", ["down"] = true }, ct)) return (false, "The desktop didn't take the drag.");
        try
        {
            for (var i = 1; i <= 12; i++)
            {
                await Task.Delay(25, ct);
                await Move(from.X + (to.X - from.X) * i / 12, from.Y + (to.Y - from.Y) * i / 12);
            }
            await Task.Delay(150, ct);
        }
        finally
        {
            await InputAsync(new JsonObject { ["type"] = "button", ["down"] = false }, CancellationToken.None);
        }
        return (true, "Dragged.");
    }

    /// <summary>The words in the window as lines, from one picture that's deleted right after.</summary>
    private static async Task<JsonArray?> OcrAsync(JsonNode w, CancellationToken ct)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath(), $"jarvis-{Guid.NewGuid():N}.png"); // in memory, his alone
        try
        {
            if ((await GnomeShell.CallAsync("Screenshot", ct, "s", file))?["ok"]?.GetValue<bool>() != true) return null;
            var r = await Tool.RunAsync("tesseract", [file, "stdout", "--psm", "11", "tsv"], TimeSpan.FromSeconds(20), ct, 1024 * 1024, errors: false);
            var surface = w["surface"] ?? w["frame"];
            var frame = w["frame"];
            int N(JsonNode? n, string key) => n?[key]?.GetValue<int>() ?? 0;
            return new JsonArray(OcrLines.Read(r.Output).Where(l => l.At is { } b && b.X >= N(frame, "x") && b.Right <= N(frame, "x") + N(frame, "width") && b.Y >= N(frame, "y") && b.Bottom <= N(frame, "y") + N(frame, "height"))
                .Select(l => (JsonNode)new JsonObject
                {
                    ["path"] = l.Path, ["role"] = l.Role, ["name"] = l.Name, ["pressable"] = false,
                    ["x"] = l.At!.X - N(surface, "x"), ["y"] = l.At.Y - N(surface, "y"), ["width"] = l.At.Width, ["height"] = l.At.Height,
                }).ToArray());
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>
/// Opens a page or a file with his default app. In a scope of its own (systemd), so the app isn't part of the agent and outlives a restart
/// of it, and with its output let go, or the wait for "gio open" would last as long as the app.
/// </summary>
internal static class Launch
{
    public static Task<bool> OpenAsync(string what, CancellationToken ct) => RunAsync(["gio", "open", what], ct);

    private static readonly bool NoNewRights = File.Exists("/proc/self/status") && File.ReadLines("/proc/self/status").Any(l => l.StartsWith("NoNewPrivs:", StringComparison.Ordinal) && l.EndsWith('1'));

    /// <summary>A program of its own, that goes on when this one stops. Fixed programs only: nothing he or a model says is ever run.</summary>
    public static async Task<bool> RunAsync(string[] open, CancellationToken ct)
    {
        const string quiet = "exec \"$@\" >/dev/null 2>&1 </dev/null";
        // systemd-run --scope stays as long as the app does, so it's left running and what counts is whether it began well.
        if (File.Exists(Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "", "systemd", "private")))
        {
            open = ["systemd-run", "--user", "--scope", "--quiet", "--collect", .. open];
            // An agent may gain no rights, and neither may what it starts itself; Firefox and other snaps need that to start at all. So the person's own systemd starts them, as if he had.
            if (NoNewRights) open = ["systemd-run", "--user", "--quiet", "--collect", "--wait", .. open];
        }
        return (await Tool.RunAsync("bash", ["-c", quiet, "jarvis", .. open], TimeSpan.FromSeconds(15), ct)).Exit == 0;
    }
}

/// <summary>His files, as him: HomeFiles does the work and keeps the limits; GNOME's own trash, so he can get things back by hand too.</summary>
internal static class AgentFiles
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly HomeFiles Free = new(Home, TrashAsync, UntrashAsync), Careful = new(Home, TrashAsync, UntrashAsync, path => Jarvis.Core.Devices.AgentGuard.Project(Home, path));

    public static async Task<FileOutcome> DoAsync(bool production, FileOrder order, bool back, CancellationToken ct)
    {
        var Files = production ? Careful : Free;
        if (back) return Files.MoveBack(order.Name, order.To);
        var done = await Files.DoAsync(order, ct);
        if (!done.Ok || done.Open.Length == 0) return done;
        return await Launch.OpenAsync(done.Open, ct) ? done : done with { Ok = false, Say = "No app here opens that." };
    }

    private static async Task<bool> TrashAsync(string path) => (await Tool.RunAsync("gio", ["trash", "--", path], TimeSpan.FromSeconds(20), CancellationToken.None)).Exit == 0;

    private static async Task<bool> UntrashAsync(string path)
    {
        var list = await Tool.RunAsync("gio", ["trash", "--list"], TimeSpan.FromSeconds(20), CancellationToken.None, 1024 * 1024);
        var uri = list.Output.Split('\n').Select(l => l.Split('\t')).LastOrDefault(l => l.Length == 2 && l[1].Trim() == path)?[0];
        return uri is not null && (await Tool.RunAsync("gio", ["trash", "--restore", uri], TimeSpan.FromSeconds(20), CancellationToken.None)).Exit == 0;
    }
}
