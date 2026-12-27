using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;
using Jarvis.Core.Tv;

namespace Jarvis.Server;

/// <summary>Which computer an order is for: the one he names, else the one he named in the last minutes, else the one he chose. Never quietly another one.</summary>
internal sealed partial class ServerBrain
{
    private Seat _seat = hub.SeatOf(ComputerBook.Home);
    private DesktopLink desktop => _seat.Desktop;
    private ActionMemory actions => _seat.Actions;
    private DesktopDialog _dialog => _seat.Dialog;
    private FileTalk _files => _seat.Files;
    private (string Id, PowerVerb Verb, DateTime Until)? _pendingPower;
    private string _pendingCommandOn = ComputerBook.Home;


    /// <summary>Something done on a computer's desktop, as rules know it. How a machine is doing, its containers and its services are asked elsewhere.</summary>
    private bool ForDesktop(string s) => OnDesktop(s) || Jarvis.Core.Files.FileOrders.Parse(s) is not null || ComputerOrders.AsksAboutScreen(s) || ServerRouter.CommandIn(s) is not null || Pictured(s) is { Source: Jarvis.Core.Vision.PictureSource.Screen };
    private bool AnyForDesktop(string s) => ForDesktop(s) || RoutineBook.Steps(s, Step) is { Count: > 1 } parts && parts.Any(ForDesktop);

    private async Task<TurnResult> DecideAsync(string request, From from, bool his, CancellationToken ct)
    {
        var now = DateTime.Now;
        if (his && await PowerAsync(request, from, now, ct).ConfigureAwait(false) is { } power) return power;
        // His own devices by their names, before "pause" or "turn it up" is taken for the desktop.
        if (await home.NamedAsync(request, his, ct).ConfigureAwait(false) is { } switched) return new TurnResult(ServerAct.Control, switched.Say, switched.Ok ? null : "home device");
        if (his && Jarvis.Core.Home.HomeTalk.Camera(request, sight.Book.All().Where(c => c.Role == Jarvis.Core.Home.HomeCameras.Role).Select(c => (c.Id, c.Name))) is var (cam, watch) && sight.Book.All().FirstOrDefault(c => c.Id == cam) is { } camera)
        {
            _looked = true;
            if (!watch) return Saw((await sight.ShowAsync(Jarvis.Core.Vision.VisionTalk.ForPhone("", "What do you see?"), cam, null, now, ct).ConfigureAwait(false)).Seen, request, his);
            var (show, off) = await video.ShowCameraAsync(camera, from == From.Phone ? _phone : video.Near, ct).ConfigureAwait(false);
            return new TurnResult(ServerAct.Look, show, off);
        }
        if (his && await ComputerAsync(request, ct).ConfigureAwait(false) is { } chosen) return chosen;
        if (his && ComputerTalk.Screen(request, hub.Book.All) is { } screen)
        {
            var (say, problem) = await video.ShowScreenAsync(screen.Length > 0 ? $"screen:{screen}" : $"screen:{hub.Focus.For(tv.Settings.Active, now)}", from == From.Phone ? _phone : video.Near, ct).ConfigureAwait(false);
            if (screen.Length > 0 && problem is null) hub.Focus.Name(screen, tv.Settings.Active, now);
            return new TurnResult(ServerAct.Look, say, problem);
        }
        // What he said on a schedule means the computer he chose, not the one he happened to speak of last.
        var id = from == From.Schedule ? tv.Settings.Active : hub.Focus.For(tv.Settings.Active, now);
        var named = false;
        if (ComputerTalk.Named(request, hub.Book.All) is { } n)
        {
            var known = devices.Talk.Parse(request, now) is not null;
            if (AnyForDesktop(n.Order) && !(known && ServerRouter.CommandIn(n.Order) is null && !OnDesktop(n.Order)))
            {
                (id, request, named) = (n.Id, n.Order, true);
                hub.Focus.Name(id, tv.Settings.Active, now);
            }
            // In words no rule knows: still for that computer, if it's something to do and not a question about the machine.
            // Not there, and nothing a rule knows: he hears that, instead of an answer that makes something up.
            else if (!known && TalkKind.AsksToDo(n.Order) && n.Id != ComputerBook.Home && hub.Away(n.Id) is { } gone && !(n.Id == ComputerBook.Pc && pc.Paired)) return new TurnResult(ServerAct.Desktop, gone, "not reachable");
            else if (!known && TalkKind.AsksToDo(n.Order) && (id == n.Id || hub.Away(n.Id) is null)) { (id, request, named) = (n.Id, n.Order, true); hub.Focus.Name(id, tv.Settings.Active, now); }
        }
        // "How full is Main Server's disk?": the watching knows that machine by the name in devices.json.
        if (!named && devices.Talk.Parse(request, now) is null && !AnyForDesktop(request))
            foreach (var c in hub.Book.All)
                if (c.Aliases.Count > 0 && ComputerTalk.CalledAs(request, c, c.Aliases[0]) is { } other && devices.Talk.Parse(other, now) is not null) { request = other; break; }
        _seat = hub.SeatOf(id);
        pictures.Screen = desktop;
        // The Windows JARVIS of before, linked and without the agent: it does the PC's orders itself.
        var oldPc = id == ComputerBook.Pc && hub.Book.Find(id) is null && pc.Paired;
        if (oldPc && AnyForDesktop(request)) return await ToPcAsync(request, from, ct).ConfigureAwait(false);
        _elsewhere = hub.Away(id) is not null;
        if (_elsewhere && AnyForDesktop(request) && !RoutineBook.Steps(request, Step).Any(TvTalk.Knows))
            return new TurnResult(ServerAct.Desktop, hub.Away(id)! + (named ? "" : " Add \"on Server 2\" to do it here."), "not reachable");
        var before = actions.Last?.Id;
        var result = await DecideThereAsync(request, from, his, ct).ConfigureAwait(false);
        if (_seat.Id == id && actions.Last?.Id != before) hub.Focus.Used(id, DateTime.Now);
        // He hears which one it was whenever it isn't the one he chose.
        return id != tv.Settings.Active && _seat.Id == id && result is { Act: ServerAct.Desktop, Reply.Length: > 0 } && !result.Reply.StartsWith("On ", StringComparison.Ordinal) && !result.Reply.Contains(hub.NameOf(id), StringComparison.OrdinalIgnoreCase)
            ? result with { Reply = $"On {hub.NameOf(id)}: {result.Reply}" } : result;
    }

    /// <summary>"Restart Server 1" … "Shall I?" … "Yes." → asked of its agent, and only said to be done once it's really gone.</summary>
    private async Task<TurnResult?> PowerAsync(string request, From from, DateTime now, CancellationToken ct)
    {
        if (_pendingPower is { } p)
        {
            _pendingPower = null;
            if (now < p.Until && Jarvis.Core.Files.Answer.YesNo(request) is { } yes) return yes ? await DoPowerAsync(p.Id, p.Verb, ct).ConfigureAwait(false) : new TurnResult(ServerAct.Control, "Very well, I'll leave it on.", null);
        }
        if (_pendingUpdate is { } u)
        {
            _pendingUpdate = null;
            if (now < u.Until && Jarvis.Core.Files.Answer.YesNo(request) is { } yes) return yes ? await UpdateAsync(u.Id, ct).ConfigureAwait(false) : new TurnResult(ServerAct.Control, "Very well, I'll leave it as it is.", null);
        }
        if (ComputerTalk.Update(request, hub.Book.All) is { } old)
        {
            if (hub.WhyNoUpdate(old) is { } not) return new TurnResult(ServerAct.Control, not, null);
            _pendingUpdate = (old, now.AddSeconds(60));
            return new TurnResult(ServerAct.Control, hub.AskUpdate(old), null);
        }
        if (ComputerTalk.Health(request, hub.Book.All.Where(c => c.Id != "server1")) is { } asked) return await HealthAsync(asked, ct).ConfigureAwait(false);
        if (ComputerTalk.Power(request, hub.Book.All) is not { } order) return null;
        if (order.Verb == PowerVerb.Wake) return await WakeAsync(order.Id).ConfigureAwait(false);
        if (Refused(order.Id) is { } no) return new TurnResult(ServerAct.Control, no, "not reachable");
        _pendingPower = (order.Id, order.Verb, now.AddSeconds(60));
        return new TurnResult(ServerAct.Control, AskPower(order.Id, order.Verb), null);
    }

    private (string Id, DateTime Until)? _pendingUpdate;

    /// <summary>After his yes. Done only when the agent has come back and says it's the new one.</summary>
    public async Task<TurnResult> UpdateAsync(string id, CancellationToken ct) =>
        await hub.UpdateAsync(id, ct).ConfigureAwait(false) is { } no ? new TurnResult(ServerAct.Control, no, "not updated") : new TurnResult(ServerAct.Control, $"{Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id))}'s agent is version {hub.VersionOf(id)} now.", null);

    private string? Refused(string id) => hub.Desk(id) is null && hub.System(id) is null ? hub.Away(id) : null;

    public string AskPower(string id, PowerVerb verb)
    {
        var what = verb switch { PowerVerb.Restart => "restart it", PowerVerb.Sleep => "put it to sleep", _ => "shut it down" };
        return $"{(hub.Book.Find(id)?.Production == true ? $"{hub.NameOf(id)} has production on it: everything that runs there stops{(verb == PowerVerb.Restart ? " until it's back up" : "")}." : $"Whatever isn't saved on {hub.NameOf(id)} is lost.")} Shall I {what}?";
    }

    /// <summary>After his yes, said or pressed.</summary>
    public async Task<TurnResult> DoPowerAsync(string id, PowerVerb verb, CancellationToken ct)
    {
        if (verb == PowerVerb.Wake) return await WakeAsync(id).ConfigureAwait(false);
        if (Refused(id) is { } no) return new TurnResult(ServerAct.Control, no, "not reachable");
        var name = Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id));
        var r = await hub.AskAsync(id, "/desktop/power", new JsonObject { ["what"] = verb switch { PowerVerb.Restart => "restart", PowerVerb.Sleep => "sleep", _ => "shutdown" }, ["confirmed"] = true }, ct).ConfigureAwait(false);
        // It may go down before it can answer: then it's gone, which is what was asked.
        if (r is not null && r["ok"]?.GetValue<bool>() != true) return new TurnResult(ServerAct.Control, r["say"]?.ToString() ?? $"{name} wouldn't do that.", "refused");
        if (!await hub.UntilAsync(id, false, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false)) return new TurnResult(ServerAct.Control, $"I asked for it, but {hub.NameOf(id)} is still running.", "still on");
        if (verb == PowerVerb.Restart) _ = Task.Run(() => TellWhenUpAsync(id), CancellationToken.None);
        return new TurnResult(ServerAct.Control, verb switch { PowerVerb.Restart => $"{name} is restarting. I'll tell you when it's back.", PowerVerb.Sleep => $"{name} is asleep.", _ => $"{name} is shutting down." }, null);
    }

    private async Task<TurnResult> WakeAsync(string id)
    {
        var name = Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id));
        if (Refused(id) is null) return new TurnResult(ServerAct.WakePc, $"{name} is already on.", null);
        if (hub.Book.Find(id) is null) return new TurnResult(ServerAct.WakePc, hub.Away(id)!, "not paired");
        if (await hub.WakeAsync(id).ConfigureAwait(false) is { } cant) return new TurnResult(ServerAct.WakePc, $"I can't wake it: {cant}.", "can't wake");
        _ = Task.Run(() => TellWhenUpAsync(id), CancellationToken.None);
        return new TurnResult(ServerAct.WakePc, $"I sent {hub.NameOf(id)} its wake-up call. I'll tell you when it's up.", null);
    }

    private async Task TellWhenUpAsync(string id)
    {
        var up = await hub.UntilAsync(id, true, TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
        await SpeakNoticeAsync(up ? $"{Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id))} is up." : $"{Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id))} hasn't come back in five minutes. Have a look at it, please.", CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<TurnResult> HealthAsync(string id, CancellationToken ct)
    {
        if (Refused(id) is { } no) return new TurnResult(ServerAct.PcStatus, no, "not reachable");
        if (await hub.AskAsync(id, "/desktop/health", null, ct).ConfigureAwait(false) is not JsonObject h || h["cpu"] is null) return new TurnResult(ServerAct.PcStatus, $"{Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id))} is on, but didn't tell me how it's doing.", "no answer");
        var top = (h["processes"] as JsonArray)?.FirstOrDefault();
        return new TurnResult(ServerAct.PcStatus, $"{Jarvis.Core.Vision.VisionTalk.Capital(hub.NameOf(id))} is on: processor {h["cpu"]} percent{(h["cpu_temp"]?.GetValue<double>() is { } t ? $" at {t:0} degrees" : "")}, memory {h["mem_used"]} of {h["mem_total"]} gigabytes, {h["disk_free"]} gigabytes free.{(top is null ? "" : $" {top["name"]} uses the most memory.")}", null);
    }

    /// <summary>"Switch to my PC", "which computer are you controlling?"; and "switch to Server 1" where no TV can go along.</summary>
    private async Task<TurnResult?> ComputerAsync(string request, CancellationToken ct)
    {
        var t = Words.Plain(request);
        if (Regex.IsMatch(t, "^(?:which|what) computer (?:are you|am i|is) (?:controlling|on|using|active|selected)(?: now)?$"))
            return new TurnResult(ServerAct.Control, $"Your orders are for {tv.ActiveName}{(hub.Focus.For(tv.Settings.Active, DateTime.Now) is var on && on != tv.Settings.Active ? $", and we were just on {hub.NameOf(on)}" : "")}.", null);
        if (Regex.IsMatch(t, "^(?:which|what) (?:computers|devices) (?:do (?:you|i) have|are (?:there|connected|online|paired)|can you control)$"))
            return new TurnResult(ServerAct.Control, "Server 2, where I live" + string.Concat(hub.Book.All.Select(c => $"; {c.Name}, {(Refused(c.Id) is null ? "online" : "offline")}")) + ".", null);
        // His dashboard lives on Server 2, so the TV goes to Server 2's input for it.
        if (Regex.Match(t, "^(?:please )?(?:show|open|put|display)(?: me)? (?:the |your |my )?(?:(?:jarvis|server|status)(?: s)? )?dashboard(?<tv> (?:up )?on (?:the |my )?(?:tv|television))?$") is { Success: true } board)
        {
            var there = hub.SeatOf(ComputerBook.Home).Desktop;
            var opened = await there.DoAsync(new(Jarvis.Core.Server.DesktopKind.OpenUrl, Value: $"http://127.0.0.1:{config.Link.Port}/"), ct).ConfigureAwait(false);
            if (!opened.Ok) return new TurnResult(ServerAct.Desktop, opened.Say, "dashboard");
            if (!board.Groups["tv"].Success) return new TurnResult(ServerAct.Desktop, "The dashboard is open on Server 2.", null);
            var on = await tv.DoAsync(new(TvVerb.Input, ComputerBook.Home), DateTime.Now, ct).ConfigureAwait(false);
            return new TurnResult(ServerAct.Control, on.Ok ? "The dashboard is on the TV." : $"The dashboard is open on Server 2, but the TV didn't go there: {on.Say}", on.Ok ? null : "tv");
        }
        if (Regex.Match(t, "^(?:(?:switch|change|go)(?: me)?(?: back)?(?: over)? to|control|use|work on|select) (?<to>.+)$") is not { Success: true } to) return null;
        var name = to.Groups["to"].Value;
        var id = ComputerTalk.IsHome(name) ? ComputerBook.Home : ComputerTalk.Called(name, hub.Book.All)?.Id
            ?? ComputerTalk.Called(name, [new Computer("server1", "Server 1"), new Computer(ComputerBook.Pc, "main PC")])?.Id;
        if (id is null) return null;
        if (id == ComputerBook.Pc && hub.Book.Find(id) is null)
        {
            if (!pc.Paired) return new TurnResult(ServerAct.Control, hub.Away(id)!, "not paired");
            if (!await pc.OnlineAsync(ct).ConfigureAwait(false)) return new TurnResult(ServerAct.Control, "Your PC is off, or I'm not running there.", "pc off");
        }
        // With a TV that answers, and an input for that computer, the TV goes there as well.
        if (tv.Paired && tv.State is { Connected: true, On: true } && tv.Settings.Inputs.Exists(i => i.Computer == id && i.Link.Length > 0) && TvTalk.Knows(request)) return null;
        var chosen = tv.Choose(id);
        hub.Focus.Clear();
        return new TurnResult(ServerAct.Control, chosen.Say + (hub.Away(id) is { } away ? " " + away : ""), null);
    }
}
