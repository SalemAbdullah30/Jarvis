using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Files;
using Jarvis.Core.Server;
using static Jarvis.Agent.Native;

namespace Jarvis.Agent;

/// <summary>What the PC does with one order. The part before signing in ("system") only knows how the PC is doing, and restarting or shutting down.</summary>
internal sealed class Worker(bool system, bool production, Action<string> log) : IAgentWorker
{
    private CancellationTokenSource _running = new();
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly HomeFiles _files = new(Home, p => Task.FromResult(Trash(p)), _ => Task.FromResult(false), production ? p => AgentGuard.Project(Home, p) : null);
    public static string Version => typeof(Worker).Assembly.GetName().Version?.ToString(3) ?? "?";

    public Task<JsonObject> HelloAsync(CancellationToken ct) => Task.FromResult(Status());

    private JsonObject Status()
    {
        string[] can = system ? [AgentAbility.Power, AgentAbility.Health]
            : [AgentAbility.Windows, AgentAbility.Place, AgentAbility.Input, AgentAbility.ReadScreen, AgentAbility.Ocr, AgentAbility.Clipboard, AgentAbility.Sound, AgentAbility.Media, AgentAbility.Files, AgentAbility.Web, AgentAbility.Commands, AgentAbility.Halt, AgentAbility.Live, AgentAbility.Power, AgentAbility.Health];
        var o = new JsonObject
        {
            ["protocol"] = 1, ["agent"] = Version, ["platform"] = "windows", ["desktop"] = $"Windows {Environment.OSVersion.Version}", ["session"] = system ? "before signing in" : "desktop", ["extension"] = !system, ["user"] = system ? "" : Environment.UserName,
            ["locked"] = !system && Hands.Locked(), ["abilities"] = new JsonArray([.. can.Select(c => (JsonNode)c)]), ["production"] = production, ["card"] = Card(),
        };
        if (!system) o["screens"] = Windows.State(false)["screen"]!["list"]!.DeepClone();
        return o;
    }

    private static JsonObject? Card()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)))
        {
            if (n.GetIPProperties() is not { GatewayAddresses.Count: > 0 } ip || ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) is not { } at) continue;
            var (address, mask) = (at.Address.GetAddressBytes(), at.IPv4Mask.GetAddressBytes());
            return new() { ["mac"] = n.GetPhysicalAddress().ToString(), ["broadcast"] = string.Join('.', address.Select((x, i) => (byte)(x | ~mask[i]))), ["wireless"] = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 };
        }
        return null;
    }

    private static JsonObject Say(bool ok, string say) => new() { ["ok"] = ok, ["say"] = say };

    public async Task<(int Status, JsonObject Body)> DoAsync(string method, string path, JsonObject o, CancellationToken ct)
    {
        using var stoppable = CancellationTokenSource.CreateLinkedTokenSource(ct, _running.Token);
        try { return await OneAsync(method, path, o, path == "/desktop/halt" ? ct : stoppable.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (200, new() { ["ok"] = false, ["say"] = "Stopped.", ["error"] = "stopped" }); }
    }

    private async Task<(int, JsonObject)> OneAsync(string method, string path, JsonObject o, CancellationToken ct)
    {
        string S(string n) => o[n] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        bool B(string n) => o[n] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        if (system && path is not ("/desktop/status" or "/desktop/power" or "/desktop/health")) return (403, new() { ["error"] = "Nobody is signed in on that PC." });
        switch (path)
        {
            case "/desktop/status": return (200, Status());
            case "/desktop/health": return (200, await HealthAsync(ct));
            case "/desktop/power": return (200, Power(S("what"), B("confirmed")));
            case "/desktop/state": return Hands.Locked() ? (200, new() { ["ok"] = false, ["error"] = "that PC is locked" }) : (200, Windows.State(true));
            case "/desktop/windows": return (200, Windows.State(false));
            case "/desktop/halt":
                Interlocked.Exchange(ref _running, new CancellationTokenSource()).Cancel();
                Hands.Button(false);
                log("Stopped by him.");
                return (200, Say(true, ""));
            case "/desktop/do":
                if (!Enum.TryParse<DesktopKind>(S("kind"), true, out var kind)) return (400, new() { ["error"] = "unknown kind" });
                var c = new DesktopCommand(kind, S("target"), S("value"), S("window"), S("app"));
                if (production && AgentGuard.Refuse(c, [.. Windows.List().Select(w => new WindowInfo(((long)w.Handle).ToString(CultureInfo.InvariantCulture), w.App, w.AppId + " " + Path.GetFileName(w.Exe), "", w.Focused))]) is { } no) return (200, Say(false, no));
                var sound = kind is DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute ? Level() : null;
                var (ok, say) = await CommandAsync(c, ct);
                var done = Say(ok, say);
                (done["volume_before"], done["muted_before"]) = (sound?.Percent, sound?.Muted);
                return (200, done);
            case "/desktop/input": return (200, Hands.Refused() is { } off ? Say(false, off) : Touch(o));
            case "/desktop/read":
                if (Hands.Locked()) return (200, new() { ["ok"] = false, ["error"] = "that PC is locked" });
                if (Find(S("window")) is not { } seen) return (200, new() { ["ok"] = false, ["error"] = "there's no window in front" });
                if (await Eyes.ReadAsync(seen.Frame) is not { } lines) return (200, new() { ["ok"] = false, ["error"] = "Windows' text recognition isn't installed for its language" });
                return (200, new() { ["ok"] = true, ["app"] = seen.App, ["title"] = seen.Title, ["source"] = "ocr", ["things"] = new JsonArray([.. lines.Select((l, i) => (JsonNode)new JsonObject { ["path"] = $"ocr{i}", ["role"] = "text", ["name"] = l.Text, ["pressable"] = false, ["x"] = l.At.X - seen.Frame.X, ["y"] = l.At.Y - seen.Frame.Y, ["width"] = l.At.Width, ["height"] = l.At.Height })]) });
            case "/desktop/capture":
                if (Hands.Locked()) return (200, new() { ["ok"] = false, ["error"] = "that PC is locked" });
                var all = Windows.Screens();
                var whole = new Box(all.Min(s => s.Full.X), all.Min(s => s.Full.Y), all.Max(s => s.Full.Right) - all.Min(s => s.Full.X), all.Max(s => s.Full.Bottom) - all.Min(s => s.Full.Y));
                return await Eyes.JpegAsync(whole, 1920, 0.85, false) is { } jpeg ? (200, new() { ["ok"] = true, ["jpeg"] = Convert.ToBase64String(jpeg) }) : (200, new() { ["ok"] = false, ["error"] = "Windows didn't give the picture" });
            case "/desktop/files":
                if (!Enum.TryParse<FileVerb>(S("verb"), true, out var verb)) return (400, new() { ["error"] = "unknown verb" });
                if (verb == FileVerb.Restore) return (200, Say(false, "Windows doesn't let me take things out of the Recycle Bin. It's in there; right-click it and choose Restore."));
                var f = B("back") ? _files.MoveBack(S("name"), S("to")) : await _files.DoAsync(new(verb, S("name"), S("place"), S("to"), S("pick")), ct);
                if (f is { Ok: true, Open.Length: > 0 } && !Launch(f.Open)) f = f with { Ok = false, Say = "That's a program, or nothing here opens it. I only open documents, pictures and folders." };
                return (200, new() { ["ok"] = f.Ok, ["say"] = f.Say, ["from"] = f.From, ["to"] = f.To, ["many"] = f.Many is { } many ? new JsonArray([.. many.Select(x => (JsonNode)x)]) : null });
            case "/desktop/folder": return (200, Folder(S("path"), B("open")));
            case "/desktop/run":
                if (S("command").Trim().Length == 0) return (400, new() { ["error"] = "no command" });
                log("Running a command he said yes to.");
                var r = await Run.PowerShell(S("command"), TimeSpan.FromSeconds(120), ct);
                return (200, new() { ["exit"] = r.Exit, ["output"] = r.Output, ["timed_out"] = r.TimedOut });
            case "/desktop/notify": return (200, Say(false, ""));
            default: return (404, new() { ["error"] = "not found" });
        }
    }

    public async Task StreamAsync(JsonObject order, Stream to, CancellationToken ct)
    {
        try
        {
            var why = system ? "nobody is signed in on that PC" : await Eyes.StreamAsync(order["source"]?.ToString() ?? "", order["width"]?.GetValue<int>() ?? 1280, order["fps"]?.GetValue<int>() ?? 15, to, ct);
            if (why is not null) await to.WriteAsync(AgentWire.Picture(Encoding.UTF8.GetBytes(why), DateTime.UtcNow, words: true), ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private static Windows.Open? Find(string id) => Windows.List() is var all && id.Length == 0 ? all.Find(w => w.Focused) : all.Find(w => ((long)w.Handle).ToString(CultureInfo.InvariantCulture) == id);

    // ------------------------------------------------------------ one desktop order

    private async Task<(bool Ok, string Say)> CommandAsync(DesktopCommand c, CancellationToken ct)
    {
        if (Hands.Locked() && c.Kind is not (DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute)) return (false, "That PC is locked. Unlock it yourself first.");
        if (c.Kind == DesktopKind.Open)
        {
            var apps = Programs.All();
            var app = apps.FirstOrDefault(a => a.Id == c.AppId) ?? (AppMatcher.Best(c.Target, [.. apps.Select(a => new DesktopApp(a.Id, a.Name))]) is { } best ? apps.First(a => a.Id == best.Id) : null);
            if (app is null) return (false, $"I can't find an app called {c.Target} on that PC.");
            using var p = Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Id}") { UseShellExecute = false });
            return (true, $"Opening {app.Name}.");
        }
        if (ContextOrders.TakesWindow(c.Kind))
        {
            var w = c.WindowId.Length > 0 || c.OnThis ? Find(c.WindowId) : AppMatcher.Best(c.Target, [.. Windows.List().Select(x => new DesktopApp(((long)x.Handle).ToString(CultureInfo.InvariantCulture), x.App))]) is { } named ? Find(named.Id) : null;
            if (w is null) return (false, $"{(c.Target.Length > 0 ? c.Target : "That window")} isn't open.");
            switch (c.Kind)
            {
                case DesktopKind.SwitchTo: return await Windows.FrontAsync(w.Handle, ct) ? (true, $"{w.App}.") : (false, $"Windows didn't let me bring {w.App} to the front.");
                case DesktopKind.Close: PostMessage(w.Handle, 0x0010, 0, 0); return (true, $"Closed {w.App}."); // asks it to close: unsaved work is still asked about
                case DesktopKind.Minimize: ShowWindowAsync(w.Handle, 6); return (true, "Minimized.");
                case DesktopKind.Maximize: ShowWindowAsync(w.Handle, 3); return (true, "Maximized.");
                case DesktopKind.Restore: ShowWindowAsync(w.Handle, 9); return (true, "Restored.");
                case DesktopKind.Fullscreen or DesktopKind.ExitFullscreen:
                    // Windows has no full screen of its own; nearly every program's is F11.
                    if (w.Fullscreen == (c.Kind == DesktopKind.Fullscreen)) return (true, "It is already.");
                    if (Hands.Refused() is { } no) return (false, no);
                    return await Windows.FrontAsync(w.Handle, ct) && Hands.Press(["f11"]) ? (true, c.Kind == DesktopKind.Fullscreen ? "Full screen." : "Out of full screen.") : (false, "That didn't work.");
                case DesktopKind.Place:
                    if (Box.Parse(c.Value) is not { } to) return (false, "I can't tell where to put it.");
                    await Windows.PlaceAsync(w.Handle, to, ct);
                    return (true, "Moved.");
                case DesktopKind.MoveTo:
                    var screens = Windows.Screens();
                    if (!int.TryParse(c.Value, out var n) || n < 0 || n >= screens.Count) return (false, "There's no such screen.");
                    var (from, on, max) = (screens[w.Monitor].Work, screens[n].Work, w.Maximized);
                    await Windows.PlaceAsync(w.Handle, Part.Of(max ? from : w.Frame, from).On(on), ct);
                    if (max) ShowWindowAsync(w.Handle, 3);
                    return (true, "Moved.");
                default: return (false, "Windows has no workspaces I can move things to.");
            }
        }
        switch (c.Kind)
        {
            case DesktopKind.OpenUrl:
                if (ComputerOrders.Address(c.Value) is not { } url) return (false, "That isn't a web address I can open.");
                using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) return (true, "Opening it.");
            case DesktopKind.Lock: return LockWorkStation() ? (true, "It's locked.") : (false, "Windows didn't lock.");
            case DesktopKind.Settings:
                using (Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true })) return (true, "Opening the settings.");
            case DesktopKind.ReadClipboard: return Hands.Clipboard() is { } text ? (true, text) : (false, "The clipboard is in use just now.");
            case DesktopKind.SetClipboard: return Hands.SetClipboard(c.Value) ? (true, "") : (false, "The clipboard is in use just now.");
            case DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute: return Sound(c);
            case DesktopKind.ListSound or DesktopKind.SetSound: return (false, "Windows has no official way to change what sound comes out of. Do that one in its sound settings.");
            case DesktopKind.Workspace: return (false, "Windows has no workspaces I can switch.");
            case DesktopKind.ListWindows: return (true, DesktopSpeech.OpenWindows([.. Windows.List().Select(w => (w.App, w.Focused))]));
            case DesktopKind.Screenshot:
                var s = Windows.Screens();
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                Directory.CreateDirectory(folder);
                if (await Eyes.JpegAsync((s.Find(x => x.Primary) ?? s[0]).Full, int.MaxValue, 0.95, false) is not { } jpeg) return (false, "Windows didn't give the picture.");
                await File.WriteAllBytesAsync(Path.Combine(folder, $"JARVIS {DateTime.Now:yyyy-MM-dd HH-mm-ss}.jpg"), jpeg, ct);
                return (true, "Screenshot saved in Pictures, Screenshots.");
        }
        // From here on: his keyboard and mouse.
        if (Hands.Refused() is { } off) return (false, off);
        switch (c.Kind)
        {
            case DesktopKind.Type: return Hands.Type(c.Value) ? (true, "Typed.") : (false, Blocked);
            case DesktopKind.Press:
                var keys = DesktopSpeech.Keys(c.Value);
                return Hands.Press(keys) ? (true, $"Pressed {string.Join(" plus ", keys)}.") : (false, "I don't know that key, or that window takes none from me.");
            case DesktopKind.PlayPause or DesktopKind.Play or DesktopKind.Pause: return Hands.Press(["play"]) ? (true, "I pressed play/pause.") : (false, Blocked);
            case DesktopKind.Next or DesktopKind.Previous: return Hands.Press([c.Kind == DesktopKind.Next ? "next" : "previous"]) ? (true, c.Kind == DesktopKind.Next ? "Next." : "Previous.") : (false, Blocked);
            case DesktopKind.ScrollUp or DesktopKind.ScrollDown or DesktopKind.ScrollLeft or DesktopKind.ScrollRight: return Hands.Scroll(c.Kind.ToString()[6..].ToLowerInvariant(), 5) ? (true, "Scrolled.") : (false, Blocked);
            case DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick or DesktopKind.Drag:
                var (right, count) = (c.Kind == DesktopKind.RightClick, c.Kind == DesktopKind.DoubleClick ? 2 : 1);
                if (c.AppId.Length == 0) return Hands.Click(null, null, right, count) ? (true, "Clicked.") : (false, Blocked);
                if (Find(c.WindowId) is not { } w) return (false, "That window is gone.");
                if (!w.Focused && !await Windows.FrontAsync(w.Handle, ct)) return (false, $"Windows didn't let me bring {w.App} to the front.");
                // Read again: where it is now, not where it was.
                var lines = await Eyes.ReadAsync(Windows.Frame(w.Handle)) ?? [];
                (int X, int Y)? Middle(string p, string? name) => int.TryParse(p.AsSpan(p.StartsWith("ocr", StringComparison.Ordinal) ? 3 : 0), out var i) && (i < lines.Count && (name is null || lines[i].Text == name) ? lines[i] : name is null ? default : lines.Find(l => l.Text == name)) is { At: { } at } ? (at.X + at.Width / 2, at.Y + at.Height / 2) : null;
                if (Middle(c.AppId, c.Target) is not { } spot) return (false, $"I can't see {c.Target} any more, so I didn't click.");
                if (c.Kind == DesktopKind.Drag) return Middle(c.Value, null) is { } onto ? await Hands.DragAsync(spot, onto, ct) ? (true, "Dragged.") : (false, Blocked) : (false, "I can't tell where to drop it.");
                return Hands.Click(spot.X, spot.Y, right, count) ? (true, "Clicked.") : (false, Blocked);
            default: return (false, "I can't do that on Windows yet.");
        }
    }

    private const string Blocked = "That window doesn't take input from me; it probably runs as administrator.";

    private static (int Percent, bool Muted)? Level()
    {
        if (Volume() is not { } v) return null;
        v.GetMasterVolumeLevelScalar(out var level);
        v.GetMute(out var muted);
        return ((int)Math.Round(level * 100), muted);
    }

    private static (bool, string) Sound(DesktopCommand c)
    {
        if (Volume() is not { } v || Level() is not { } now) return (false, "That PC has no sound output just now.");
        var none = Guid.Empty;
        if (c.Kind is DesktopKind.Mute or DesktopKind.Unmute) v.SetMute(c.Kind == DesktopKind.Mute, ref none);
        else
        {
            if ((c.Kind == DesktopKind.VolumeSet ? DesktopCommands.Percent(c.Value) : now.Percent + (c.Kind == DesktopKind.VolumeUp ? 10 : -10)) is not { } to) return (false, $"\"{c.Value}\" isn't a volume I can set. Say a number up to a hundred.");
            v.SetMasterVolumeLevelScalar(Math.Clamp(to, 0, 100) / 100f, ref none);
        }
        return Level() is { } then ? (true, c.Kind == DesktopKind.Mute ? "Muted." : then.Muted ? $"Volume {then.Percent}, muted." : $"Volume {then.Percent}.") : (true, "Done.");
    }

    /// <summary>His finger and keyboard in the app. A place is a part, 0 to 1, of all screens together, or of one ("screen": its number, or -1 for the main one).</summary>
    private static JsonObject Touch(JsonObject o)
    {
        double? D(string n) => o[n] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
        string S(string n) => o[n] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        static JsonObject Did(bool ok) => Say(ok, ok ? "" : Blocked);
        switch (S("type"))
        {
            case "text": return S("text") is { Length: > 0 and <= 500 } text ? Did(Hands.Type(text)) : Say(false, "There's nothing to type.");
            case "keys": return Hands.Press(DesktopSpeech.Keys(S("keys"))) ? Say(true, "") : Say(false, "I don't know that key.");
            case "scroll": return Did(Hands.Scroll(S("direction") is "up" or "left" or "right" ? S("direction") : "down", Math.Clamp((int)(D("steps") ?? 3), 1, 15)));
            case "move" or "click":
                if (D("x") is not (>= 0 and <= 1 and var x) || D("y") is not (>= 0 and <= 1 and var y)) return Say(false, "That's outside the screen.");
                var all = Windows.Screens();
                if (D("screen") is { } only) all = [.. all.Where(s => only < 0 ? s.Primary : s.Index == (int)only)];
                if (all.Count == 0) return Say(false, "There's no such screen.");
                var (left, top, right, bottom) = (all.Min(s => s.Full.X), all.Min(s => s.Full.Y), all.Max(s => s.Full.Right), all.Max(s => s.Full.Bottom));
                var (px, py) = (left + (int)Math.Min(right - left - 1, x * (right - left)), top + (int)Math.Min(bottom - top - 1, y * (bottom - top)));
                return Did(S("type") == "move" ? Hands.Move(px, py) : Hands.Click(px, py, S("button") == "right", S("button") == "double" ? 2 : 1));
            default: return Say(false, "I can't do that.");
        }
    }

    // ------------------------------------------------------------ files, power, health

    private static readonly HashSet<string> Runs = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse", ".wsf", ".scr", ".com", ".lnk", ".url", ".reg", ".hta", ".msix", ".appx", ".jar", ".cpl", ".msc", ".pif", ".appref-ms", ".library-ms", ".settingcontent-ms" };

    /// <summary>Documents, pictures and folders: never a program or a script.</summary>
    private static bool Launch(string path)
    {
        if (File.Exists(path) && Runs.Contains(Path.GetExtension(path))) return false;
        try { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool Trash(string path)
    {
        var o = new FileOperation { What = 3, From = path + "\0", Flags = 0x0040 | 0x0010 | 0x0400 | 0x0004 }; // to the Recycle Bin, without questions
        return SHFileOperation(ref o) == 0 && o.Aborted == 0 && !Path.Exists(path);
    }

    private static JsonObject Folder(string path, bool open)
    {
        var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.StartsWith('.') || p.Contains(':') || p.Contains('\0')) || parts is ["AppData", ..]) return Say(false, "That folder isn't shown.");
        var at = Path.Combine([Home, .. parts]);
        try
        {
            for (var up = at; up.Length > Home.Length; up = Path.GetDirectoryName(up)!) if (Path.Exists(up) && new FileInfo(up).LinkTarget is not null) return Say(false, "That's a link to somewhere else, so it isn't opened from here.");
            if (open) return !Path.Exists(at) ? Say(false, "It's gone.") : Launch(at) ? Say(true, $"I asked Windows to open {Path.GetFileName(at)}.") : Say(false, "That's a program, or nothing opens it. I only open documents, pictures and folders from here.");
            var all = new DirectoryInfo(at).EnumerateFileSystemInfos().Where(f => !f.Name.StartsWith('.') && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && f.LinkTarget is null).OrderBy(f => f is FileInfo).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return new() { ["ok"] = true, ["say"] = "", ["path"] = string.Join('/', parts), ["more"] = Math.Max(0, all.Count - 500), ["items"] = new JsonArray([.. all.Take(500).Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["folder"] = f is DirectoryInfo, ["bytes"] = f is FileInfo x ? x.Length : null, ["changed"] = f.LastWriteTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) })]) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Say(false, "That folder can't be read."); }
    }

    private JsonObject Power(string what, bool confirmed)
    {
        if (!confirmed) return Say(false, "That needs your yes first.");
        if (OpenProcessToken(GetCurrentProcess(), 0x28, out var token) && LookupPrivilegeValue(null, "SeShutdownPrivilege", out var id))
        {
            var p = new Privilege { Count = 1, Id = id, Attributes = 2 };
            AdjustTokenPrivileges(token, false, ref p, 0, 0, 0);
            CloseHandle(token);
        }
        log($"Power: {what}, with his yes.");
        if (what == "sleep") return Task.Run(() => SetSuspendState(false, false, false)).Wait(300) ? Say(true, "") : Say(true, "");
        if (what is not ("restart" or "shutdown")) return Say(false, "I can't do that.");
        // Not forced: a program with unsaved work may still hold it back, and then he hears that it's still running.
        return InitiateSystemShutdownEx(null, null, 3, false, what == "restart", 0x80000000) ? Say(true, "") : Say(false, $"Windows refused: {new System.ComponentModel.Win32Exception().Message}");
    }

    private static async Task<JsonObject> HealthAsync(CancellationToken ct)
    {
        static (double Busy, double All) Cpu() { GetSystemTimes(out var idle, out var kernel, out var user); return (kernel + user - idle, kernel + user); }
        var a = Cpu();
        await Task.Delay(400, ct);
        var b = Cpu();
        var m = new MemoryStatus { Size = 64 };
        GlobalMemoryStatusEx(ref m);
        var disk = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var top = new List<(string Name, long Memory)>();
        foreach (var p in Process.GetProcesses()) using (p) try { top.Add((p.ProcessName, p.WorkingSet64)); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        const double gb = 1024.0 * 1024 * 1024;
        return new()
        {
            ["cpu"] = Math.Round(100 * (b.Busy - a.Busy) / Math.Max(1, b.All - a.All), 1), ["mem_used"] = Math.Round((m.Total - m.Free) / gb, 1), ["mem_total"] = Math.Round(m.Total / gb, 1), ["disk_free"] = disk.AvailableFreeSpace / 1_000_000_000, ["disk_total"] = disk.TotalSize / 1_000_000_000, ["uptime"] = Environment.TickCount64 / 1000,
            ["processes"] = new JsonArray([.. top.GroupBy(p => p.Name).Select(g => (g.Key, Memory: g.Sum(x => x.Memory))).OrderByDescending(g => g.Memory).Take(12).Select(g => (JsonNode)new JsonObject { ["name"] = g.Key, ["mem"] = g.Memory / 1024 / 1024 })]),
        };
    }
}
