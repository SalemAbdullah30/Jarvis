using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;
using Jarvis.Core.Watch;
using static Jarvis.Core.Phone.PhoneForms;

namespace Jarvis.Server;

/// <summary>
/// His computers in the app: which there are, which one he's on, pairing and removing, and one computer's desktop. "computer" in a request names it; without it, it's the
/// one that's selected. A computer that isn't there answers with why ("problem"); nothing is ever done on another one instead.
/// </summary>
internal sealed partial class PhoneApi
{
    private string Meant(JsonObject? json) => x.Hub.Book.Now(S(json, "computer") is { Length: > 0 } id ? id : x.Tvs.Now.Settings.Active);
    private bool Exists(string id) => id == ComputerBook.Home || x.Hub.Book.Find(id) is not null;

    private async Task<JsonObject> ComputersAsync(string? say, CancellationToken ct)
    {
        var tv = x.Tvs.Now;
        var here = await x.Hub.SeatOf(ComputerBook.Home).Desktop.InfoAsync(ct).ConfigureAwait(false);
        JsonObject One(string id, string name, string kind, string platform, bool online, bool control, string detail, IEnumerable<string>? abilities = null) => new()
        {
            ["id"] = id, ["name"] = name, ["kind"] = kind, ["platform"] = platform, ["online"] = online, ["control"] = control, ["active"] = x.Hub.Book.Now(tv.Settings.Active) == id, ["detail"] = detail,
            ["abilities"] = new JsonArray([.. (abilities ?? []).Select(a => (JsonNode)a)]),
        };
        await x.Hub.RefreshAsync(ct).ConfigureAwait(false);
        var rows = new List<JsonObject> { One(ComputerBook.Home, "Server 2 (Jarvis)", "server", "ubuntu", true, here is { Locked: false }, here is null ? "Jarvis is running; nobody is signed in to its desktop" : here.Locked ? "Its desktop is locked" : "Fully controlled", here?.Abilities) };
        foreach (var c in x.Hub.Book.All)
        {
            var (desk, system) = (x.Hub.Desk(c.Id), x.Hub.System(c.Id));
            var can = x.Hub.Abilities(c.Id, (desk ?? system)?.Hello["abilities"]).Select(a => a!.ToString()).ToList();
            var row = One(c.Id, c.Name, c.Id == ComputerBook.Pc || c.Platform == "windows" ? "pc" : "server", c.Platform, (desk ?? system) is not null, desk is not null && x.Hub.NoWindows(c.Id) is null, x.Hub.Away(c.Id) ?? x.Hub.NoWindows(c.Id) ?? (c.Production ? "Fully controlled; it asks before anything that could stop production" : "Fully controlled"), can);
            (row["production"], row["seen"], row["can_wake"], row["paired"], row["cameras"]) = (c.Production, c.Seen is { } seen ? At(seen) : null, c.Mac.Length > 0, true, (desk?.Hello["cameras"] as JsonArray)?.DeepClone());
            (row["aliases"], row["was"]) = (new JsonArray([.. c.Aliases.Select(a => (JsonNode)a)]), new JsonArray([.. c.Was.Select(a => (JsonNode)a)]));
            row["update"] = desk is not null && x.Hub.Older(c.Id) ? ComputerHub.Newest : null;
            (row["agent"], row["screens"]) = ((desk ?? system)?.Hello["agent"]?.ToString(), desk?.Hello["screens"]?.DeepClone());
            rows.Add(row);
        }
        // Machines he has watched and no agent on them yet, from config/devices.json; and the PC, once the old JARVIS there is linked.
        foreach (var d in p.Machines.All.Where(d => !d.IsSelf && x.Hub.Book.Find(d.Id) is null))
        {
            var row = One(d.Id, d.Name, d.Kind, "", p.Watcher.LastRound is not null && !p.Incidents.IsOpen(d.Id, Kinds.Unreachable, ""), false, "Only watched: Jarvis's agent isn't installed there yet");
            (row["paired"], row["aliases"]) = (false, new JsonArray([.. d.Aka.Select(a => (JsonNode)a)]));
            rows.Add(row);
        }
        if (p.Pc.Paired && x.Hub.Book.Find(ComputerBook.Pc) is null)
        {
            var pc = await p.Pc.OnlineAsync(ct).ConfigureAwait(false);
            rows.Add(One(ComputerBook.Pc, p.Pc.PcName, "pc", "windows", pc, pc, pc ? "Jarvis is running there" : "Off, or Jarvis isn't running there"));
        }
        return new()
        {
            ["say"] = say, ["active"] = x.Hub.Book.Now(tv.Settings.Active), ["active_name"] = tv.ActiveName, ["computers"] = Rows(rows),
            ["tv"] = new JsonObject { ["paired"] = tv.Paired, ["connected"] = tv.State.Connected, ["on"] = tv.State.On, ["name"] = tv.Settings.Name },
        };
    }

    private async Task<Reply> ChangeComputersAsync(JsonObject? json, CancellationToken ct)
    {
        var (what, id) = (S(json, "what"), x.Hub.Book.Now(S(json, "id")));
        async Task<Reply> Now(string? problem, string? say = null) => Told(problem, await ComputersAsync(problem ?? say, ct).ConfigureAwait(false));
        switch (what)
        {
            case "" or "select": return await SwitchAsync(id, ct).ConfigureAwait(false);
            case "pair":
                Log.Write("Pairing code for a computer made in the app (good for 3 minutes).");
                return Reply.Json(200, new JsonObject { ["ok"] = true, ["code"] = x.AgentCodes.NewCode(DateTime.UtcNow), ["seconds"] = (int)PhonePairing.Lifetime.TotalSeconds, ["port"] = p.Config.Link.Port, ["addresses"] = new JsonArray([.. Reachable().Select(a => (JsonNode)a)]), ["install"] = Install() });
        }
        if (x.Hub.Book.Find(id) is not { } c) return Reply.Error(404, id == ComputerBook.Home ? "That can't be done to Server 2 itself." : "I don't know that computer.");
        switch (what)
        {
            case "rename":
                var name = S(json, "name").Trim();
                if (x.Hub.Book.Refuse(id, name) is { } no) return await Now(no).ConfigureAwait(false);
                x.Hub.Book.Put(c with { Name = name });
                return await Now(null, $"It's called {name} now.").ConfigureAwait(false);
            case "remove":
                if (!B(json, "confirmed")) return Confirm($"{c.Name} can't be controlled any more until it's paired again. Remove it?");
                if (x.Tvs.Now.Settings.Active == id) x.Tvs.Now.Choose(ComputerBook.Home);
                x.Hub.Remove(id);
                return await Now(null, $"{c.Name} is removed. What's installed on it stays until you uninstall it there; it can't connect any more.").ConfigureAwait(false);
            case "update":
                if (x.Hub.WhyNoUpdate(id) is { } not) return await Now(not).ConfigureAwait(false);
                if (!B(json, "confirmed")) return Confirm(x.Hub.AskUpdate(id));
                var updated = await p.Brain.UpdateAsync(id, ct).ConfigureAwait(false);
                p.Brain.Logged($"update the agent on {c.Name}", id, updated);
                return await Now(updated.Problem is null ? null : updated.Reply, updated.Reply).ConfigureAwait(false);
            case "wake" or "restart" or "shutdown" or "sleep":
                var verb = what switch { "wake" => PowerVerb.Wake, "restart" => PowerVerb.Restart, "sleep" => PowerVerb.Sleep, _ => PowerVerb.ShutDown };
                if (verb != PowerVerb.Wake && !B(json, "confirmed")) return Confirm(p.Brain.AskPower(id, verb));
                var done = await p.Brain.DoPowerAsync(id, verb, ct).ConfigureAwait(false);
                p.Brain.Logged($"{what} {c.Name}", id, done);
                return await Now(done.Problem is null ? null : done.Reply, done.Reply).ConfigureAwait(false);
            case "health":
                return await x.Hub.AskAsync(id, "/desktop/health", null, ct).ConfigureAwait(false) is JsonObject h && h["cpu"] is not null ? Told(null, (JsonObject)h.DeepClone()) : Told(x.Hub.Away(id) ?? "It didn't answer.");
            default: return Reply.Error(400, "no such thing to do");
        }
    }

    /// <summary>This server's Tailscale addresses, where an agent fetches its package and calls.</summary>
    private static IEnumerable<string> Reachable() => ServerApp.Addresses().Where(a => CameraNetwork.Tailscale(System.Net.IPAddress.Parse(a)));

    /// <summary>How the agent gets onto each system. A package that isn't here is said to be missing, not offered.</summary>
    private JsonArray Install()
    {
        var at = Reachable().FirstOrDefault();
        JsonObject One(string platform, string file, Func<string, string>? command, params string[] steps)
        {
            var (url, there) = (at is null ? null : $"http://{at}:{p.Config.Link.Port}/agent/get/{platform}", File.Exists(Path.Combine(x.Hub.Packages, file)));
            return new() { ["platform"] = platform, ["command"] = url is null ? null : command?.Invoke(url), ["url"] = url, ["steps"] = new JsonArray([.. steps.Select(s => (JsonNode)s)]), ["available"] = there && url is not null, ["problem"] = !there ? "The package isn't on Server 2. Run sudo ~/jarvis/deploy there once; it makes it." : url is null ? "Server 2 has no Tailscale address now." : null };
        }
        return
        [
            One("ubuntu", "jarvis-agent-ubuntu.tar.gz", url => $"cd \"$(mktemp -d)\" && curl -fsS {url} | tar xz && bash jarvis-agent/install.sh", "On that computer's own Ubuntu desktop open a terminal and paste the command below. No sudo.", "Answer its questions: the name, whether production services run on it, and its cameras.", "Type the pairing code.", "Log out and back in once, so the window control starts."),
            One("windows", "jarvis-agent-windows.zip", null, "Open the address below in a browser on that PC and unpack the zip.", "Double-click Install JARVIS Agent. Windows doesn't know the publisher, because it isn't signed: More info, Run anyway.", "Say yes to the administrator question, then type a name and the pairing code."),
        ];
    }

    /// <summary>Not done yet: the app shows "say" and sends the same again with "confirmed": true after his yes.</summary>
    private static Reply Confirm(string say) => Reply.Json(200, new JsonObject { ["ok"] = false, ["confirm"] = true, ["say"] = say });

    private async Task<Reply> SwitchAsync(string id, CancellationToken ct)
    {
        var tv = x.Tvs.Now;
        if (id == ComputerBook.Pc && x.Hub.Book.Find(id) is null && !(p.Pc.Paired && await p.Pc.OnlineAsync(ct).ConfigureAwait(false)))
            return Told(p.Pc.Paired ? "The PC is off, or Jarvis isn't running there." : x.Hub.Away(id), await ComputersAsync(null, ct).ConfigureAwait(false));
        // With the TV there it goes along; without it, only who his orders are for changes.
        var shown = tv.State is { Connected: true, On: true } && tv.Settings.Inputs.Exists(i => i.Computer == id && i.Link.Length > 0);
        var said = shown ? await tv.DoAsync(new(Jarvis.Core.Tv.TvVerb.Input, id), DateTime.Now, ct).ConfigureAwait(false) : tv.Choose(id);
        x.Hub.Focus.Clear();
        Log.Write($"Phone: the computer is now {tv.Settings.Active}.");
        var say = said.Say + (said.Ok && x.Hub.Away(id) is { } away ? " " + away : "");
        return Told(said.Ok ? null : said.Say, await ComputersAsync(say, ct).ConfigureAwait(false));
    }

    private async Task<JsonObject> DesktopAsync(string id, string? say, CancellationToken ct)
    {
        var seat = x.Hub.SeatOf(id);
        var info = await seat.Desktop.InfoAsync(ct).ConfigureAwait(false);
        var state = info is null or { Locked: true } ? null : await seat.Desktop.StateAsync(ct).ConfigureAwait(false);
        return new()
        {
            ["computer"] = id, ["name"] = VisionTalk.Capital(x.Hub.NameOf(id)), ["say"] = say, ["reachable"] = info is not null, ["locked"] = info?.Locked == true, ["problem"] = info is null ? VisionTalk.Capital(seat.Desktop.Away) : null, ["busy"] = p.Brain.Busy,
            ["abilities"] = new JsonArray([.. (info?.Abilities ?? new HashSet<string>()).Select(a => (JsonNode)a)]), ["live"] = info?.Can(AgentAbility.Live) == true ? $"screen:{id}" : null,
            ["windows"] = Rows((state?.Windows ?? []).Select(w => new JsonObject { ["id"] = w.Id, ["app"] = w.App, ["title"] = w.Title, ["focused"] = w.Focused, ["minimized"] = w.Minimized, ["maximized"] = w.Maximized, ["fullscreen"] = w.Fullscreen, ["screen"] = w.Monitor, ["workspace"] = w.Workspace, ["x"] = w.Frame?.X, ["y"] = w.Frame?.Y, ["width"] = w.Frame?.Width, ["height"] = w.Frame?.Height })),
            ["screens"] = Rows((state?.Screens ?? []).Select(s => new JsonObject { ["index"] = s.Index, ["primary"] = s.Primary, ["width"] = s.Full.Width, ["height"] = s.Full.Height, ["virtual"] = s.Virtual })),
            ["workspaces"] = state?.Workspaces ?? 1, ["workspace"] = state?.Workspace ?? 0,
            ["apps"] = Rows((state?.Apps ?? []).Select(a => new JsonObject { ["id"] = a.Id, ["name"] = a.Name })),
            ["history"] = Rows(seat.Actions.All().Reverse().Take(25).Select(a => new JsonObject { ["at"] = At(a.At), ["what"] = a.Request, ["ok"] = a.Ok, ["result"] = a.Result, ["device"] = id })),
        };
    }

    private async Task<Reply> DoDesktopAsync(JsonObject? json, CancellationToken ct)
    {
        var (what, id, name, computer, value) = (S(json, "what"), S(json, "id"), S(json, "name"), Meant(json), S(json, "value"));
        if (!Exists(computer)) return Reply.Error(404, x.Hub.Away(computer) ?? "I don't know that computer.");
        if (what is "" or "state") return Reply.Json(200, await DesktopAsync(computer, null, ct).ConfigureAwait(false));
        var seat = x.Hub.SeatOf(computer);
        if (x.Hub.Away(computer) is { } away) return Told(away, await DesktopAsync(computer, away, ct).ConfigureAwait(false));
        if (what is "folder" or "open_file") return Reply.Json(200, await seat.Desktop.FolderAsync(S(json, "path"), what == "open_file", ct).ConfigureAwait(false));
        if (what == "run")
        {
            if (value.Trim().Length is 0 or > 2000) return Reply.Error(400, "no command");
            // The app shows him the exact command and the computer; "confirmed" is his yes to that.
            if (!B(json, "confirmed")) return Confirm($"Run this on {x.Hub.NameOf(computer)}? {value}");
            var run = await seat.Desktop.RunAsync(value, ct).ConfigureAwait(false);
            seat.Actions.Add(new(DateTime.Now, ActionMemory.Command, "(a command from the app)", run is { Exit: 0, TimedOut: false }, run is { } e ? $"exit code {e.Exit}" : "no answer"));
            Log.Write($"Phone: a command ran on {computer}: {(run is { } ec ? $"exit code {ec.Exit}" : "no answer")}.");
            return run is not { } r ? Told(seat.Desktop.Away) : Told(null, new() { ["exit"] = r.Exit, ["output"] = r.Output, ["timed_out"] = r.TimedOut, ["say"] = r.TimedOut ? "It ran too long and was stopped." : r.Exit == 0 ? "Done." : $"It failed (exit code {r.Exit})." });
        }
        DesktopCommand? c = what switch
        {
            "focus" => new(DesktopKind.SwitchTo, name, WindowId: id), "minimize" => new(DesktopKind.Minimize, name, WindowId: id), "maximize" => new(DesktopKind.Maximize, name, WindowId: id), "restore" => new(DesktopKind.Restore, name, WindowId: id), "fullscreen" => new(DesktopKind.Fullscreen, name, WindowId: id),
            "close" => new(DesktopKind.Close, name, B(json, "confirmed") ? AgentGuard.Confirmed : "", id), "open" => new(DesktopKind.Open, name, AppId: id),
            "to_screen" => new(DesktopKind.MoveTo, name, value, id), "to_workspace" => new(DesktopKind.ToWorkspace, name, value, id),
            "place" => await SpotAsync(seat, id, value, ct).ConfigureAwait(false) is { } box ? new(DesktopKind.Place, name, box.ToString(), id) : null,
            "play_pause" => new(DesktopKind.PlayPause), "next" => new(DesktopKind.Next), "previous" => new(DesktopKind.Previous), "volume_up" => new(DesktopKind.VolumeUp), "volume_down" => new(DesktopKind.VolumeDown), "mute" => new(DesktopKind.Mute), "unmute" => new(DesktopKind.Unmute),
            "volume" => new(DesktopKind.VolumeSet, Value: value), "workspace" => new(DesktopKind.Workspace, Value: value), "lock" => new(DesktopKind.Lock),
            _ => null,
        };
        if (c is null || c.Kind is DesktopKind.SwitchTo or DesktopKind.Minimize or DesktopKind.Maximize or DesktopKind.Restore or DesktopKind.Fullscreen or DesktopKind.Close or DesktopKind.MoveTo or DesktopKind.ToWorkspace && id.Length == 0) return Reply.Error(400, "no such thing to do");
        var done = await seat.Desktop.DoAsync(c, ct).ConfigureAwait(false);
        if (!done.Ok && done.Say.EndsWith(AgentGuard.Asks, StringComparison.Ordinal)) return Confirm(done.Say);
        seat.Actions.Add(new(DateTime.Now, c.Kind.ToString(), $"{what.Replace('_', ' ')} {name}".Trim(), done.Ok, done.Say) { Verb = what, App = name, AppId = c.AppId, WindowId = c.WindowId });
        return Told(done.Ok ? null : done.Say, await DesktopAsync(computer, done.Say, ct).ConfigureAwait(false));
    }

    /// <summary>"left", "right", "top left", "center": the same places as in his words.</summary>
    private static async Task<Box?> SpotAsync(Seat seat, string window, string spot, CancellationToken ct) =>
        await seat.Desktop.StateAsync(ct).ConfigureAwait(false) is { } desk && desk.Window(window) is { Frame: not null } w ? Placement.Aim(spot.Replace('_', ' '), w, desk) : null;

    private async Task<Reply> PictureOfAsync(JsonObject? json, CancellationToken ct)
    {
        var id = Meant(json);
        if (x.Hub.Away(id) is { } away) return Reply.Error(503, away);
        var (jpeg, why) = await x.Hub.SeatOf(id).Desktop.CaptureAsync(ct).ConfigureAwait(false);
        return jpeg is null ? Reply.Error(503, VisionTalk.Capital(why ?? "no picture") + ".") : Reply.Json(200, new JsonObject { ["computer"] = id, ["taken"] = At(DateTime.Now), ["jpeg"] = Convert.ToBase64String(jpeg) });
    }

    /// <summary>His own hand on the picture of that screen, and his own keys. What he types is never logged.</summary>
    private async Task<Reply> TouchAsync(JsonObject? json, CancellationToken ct)
    {
        var id = Meant(json);
        if (x.Hub.Away(id) is { } away) return Told(away);
        var input = (JsonObject)(json ?? []).DeepClone();
        input.Remove("computer");
        var (ok, say) = await x.Hub.SeatOf(id).Desktop.InputAsync(input, ct).ConfigureAwait(false);
        return Reply.Json(200, new JsonObject { ["ok"] = ok, ["say"] = say, ["computer"] = id });
    }
}
