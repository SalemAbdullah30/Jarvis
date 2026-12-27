using System.Diagnostics;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Home;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;
using static Jarvis.Core.Phone.PhoneForms;

namespace Jarvis.Server;

/// <summary>
/// "Add device" and each device's own page in the app: what can be added, finding and pairing, his names, rooms and permissions, and what's wrong when something doesn't
/// work. docs/APP_DEVICES_API.md. The permissions are kept here and looked at where the orders go through (ComputerHub, HomeDevices, CameraBook, TvTalk).
/// </summary>
internal sealed partial class PhoneApi
{
    private JsonObject Integrations() => new()
    {
        ["integrations"] = Rows(x.Setup.Brands.Select(b => new JsonObject
        {
            ["id"] = b.Name, ["name"] = b.Title, ["category"] = b.Category, ["detail"] = b.Detail, ["discover"] = b.Discovers, ["available"] = b.Off is null, ["problem"] = b.Off, ["steps"] = new JsonArray([.. b.Steps.Select(s => (JsonNode)s)]),
            ["fields"] = Rows(b.Fields.Select(f => new JsonObject { ["key"] = f.Key, ["label"] = f.Label, ["kind"] = f.Kind, ["required"] = f.Required, ["hint"] = f.Hint, ["options"] = f.Options is { } o ? new JsonArray([.. o.Select(v => (JsonNode)v)]) : null })),
        })),
    };

    private async Task<Reply> AddingAsync(JsonObject? json, CancellationToken ct)
    {
        switch (S(json, "what"))
        {
            case "discover":
                if (await x.Setup.DiscoverAsync(S(json, "id"), ct).ConfigureAwait(false) is not var (say, all)) return Reply.Error(400, "no such kind of device");
                return Told(null, new() { ["say"] = say, ["found"] = Rows(all.Select(f => new JsonObject { ["key"] = f.What.Key, ["integration"] = f.What.Brand, ["name"] = f.What.Name, ["category"] = f.What.Category, ["detail"] = f.What.Detail, ["known"] = f.Known })) });
            case "begin":
                var fields = (json?["fields"] as JsonObject ?? []).Where(f => f.Value is JsonValue).ToDictionary(f => f.Key, f => f.Value!.ToString());
                return Step(await x.Setup.BeginAsync(S(json, "id"), fields, S(json, "found"), ct).ConfigureAwait(false), $"add {S(json, "id")}");
            case "finish": return Step(await x.Setup.FinishAsync(S(json, "pairing"), S(json, "code"), ct).ConfigureAwait(false), "finish adding a device");
            default: return Reply.Error(400, "no such thing to do");
        }
    }

    private Reply Step(AddReply r, string what)
    {
        if (!r.Ok || r.Step == "done") p.Brain.Logged(what, "house", new(ServerAct.Control, r.Say, r.Ok ? null : "not added"));
        string? Some(string s) => s.Length > 0 ? s : null;
        return Reply.Json(200, new JsonObject { ["ok"] = r.Ok, ["say"] = r.Say, ["step"] = Some(r.Step), ["pairing"] = Some(r.Pairing), ["prompt"] = Some(r.Prompt), ["device"] = Some(r.Device) });
    }

    // ------------------------------------------------------------ what he set for each

    private const string Control = "control", Look = "look";
    private sealed record Entry(string Id, string Name, string Room, string[] Can, IReadOnlyList<(string Id, string Name, string Detail, bool Locked)> Rights);

    private async Task<List<Entry>> EntriesAsync(CancellationToken ct)
    {
        var all = new List<Entry>();
        foreach (var c in (await ComputersAsync(null, ct).ConfigureAwait(false))["computers"]!.AsArray())
        {
            var (id, paired, home) = (c!["id"]!.ToString(), c["paired"]?.GetValue<bool>() == true, c["id"]!.ToString() == ComputerBook.Home);
            var can = (x.Hub.Desk(id)?.Hello["abilities"] as JsonArray)?.Select(a => a!.ToString()).ToHashSet();
            var rights = new List<(string, string, string, bool)>();
            if (paired || home)
            {
                // What it can do and what he forbade; away, all of it: a permission can be taken back from a computer that's off.
                rights.AddRange(AgentRights.All.Where(r => (r.Id != AgentRights.Update || !home && c["platform"]?.ToString() == "ubuntu") && (r.Id == AgentRights.Update || home || can is null || can.Contains(r.Id) || !x.Hub.Allowed(id, r.Id))).Select(r => (r.Id, r.Name, r.Detail, false)));
                if (c["production"]?.GetValue<bool>() == true) rights.Add((AgentRights.Asks, "Ask before what could stop production", "Chosen when the agent was installed there", true));
            }
            all.Add(new($"computer:{id}", c["name"]!.ToString(), Room($"computer:{id}"), paired ? ["rename", "arrange", "remove", "reconnect", "check"] : ["arrange", "check"], rights));
        }
        foreach (var (id, tv) in new[] { ("android", x.Tvs.Android.Settings), ("vizio", x.Tvs.Vizio.Settings) })
            if (tv.Address.Length > 0) all.Add(new($"tv:{id}", tv.Name, Room($"tv:{id}"), ["rename", "arrange", "remove", "reconnect", "check"], [(Control, "Control it", "Inputs, volume, power, apps", false)]));
        if (p.Config.Vision.Enabled)
            foreach (var c in p.Sight.Book.All())
            {
                var net = c.Id.StartsWith(HomeCameras.Prefix, StringComparison.Ordinal) ? p.Home.Find(c.Id[HomeCameras.Prefix.Length..]) : null;
                all.Add(new($"camera:{c.Id}", c.Name, net?.Room ?? Room($"camera:{c.Id}"), net is null ? ["rename", "arrange", "check"] : ["rename", "arrange", "remove", "reconnect", "check"], [(Look, "Look through it", "Pictures and live view; nothing is recorded", false)]));
            }
        foreach (var o in (await p.Room(ct).ConfigureAwait(false))["outputs"] as JsonArray ?? [])
            if (o?["name"]?.ToString() is { Length: > 0 } name) all.Add(new($"speaker:{name}", name, Room($"speaker:{name}"), ["arrange", "check"], []));
        all.AddRange(p.Home.All.Where(d => d.Kind != "camera").Select(d => new Entry($"home:{d.Id}", d.Name, d.Room, ["rename", "arrange", "remove", "reconnect", "check"], d.Kind == "hub" ? [] : [(Control, "Switch it", "By voice, in the app and in routines", false)])));
        return all;
        string Room(string id) => x.Cards.Of(id).Room;
    }

    private async Task<JsonObject> RegistryAsync(CancellationToken ct)
    {
        var all = await EntriesAsync(ct).ConfigureAwait(false);
        return new()
        {
            ["rooms"] = new JsonArray([.. all.Select(e => e.Room).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(r => (JsonNode)r)]),
            ["devices"] = Rows(all.Select(e => new JsonObject
            {
                ["id"] = e.Id, ["name"] = e.Name, ["icon"] = x.Cards.Of(e.Id).Icon is { Length: > 0 } i ? i : null, ["room"] = e.Room, ["can"] = new JsonArray([.. e.Can.Select(c => (JsonNode)c)]),
                ["permissions"] = Rows(e.Rights.Select(r => new JsonObject { ["id"] = r.Id, ["name"] = r.Name, ["detail"] = r.Detail, ["allowed"] = r.Locked || x.Cards.Allowed(e.Id, r.Id), ["locked"] = r.Locked })),
            })),
        };
    }

    private async Task<Reply> ChangeRegistryAsync(JsonObject? json, CancellationToken ct)
    {
        var (what, id) = (S(json, "what"), S(json, "id"));
        if (id.StartsWith("computer:", StringComparison.Ordinal)) id = "computer:" + x.Hub.Book.Now(id[9..]);
        if ((await EntriesAsync(ct).ConfigureAwait(false)).FirstOrDefault(e => e.Id == id) is not { } it) return Reply.Error(404, "That device isn't registered any more.");
        if (what is not "permission" && !it.Can.Contains(what)) return Told($"That can't be done with {it.Name}.");
        var (kind, own) = (id[..id.IndexOf(':')], id[(id.IndexOf(':') + 1)..]);
        var house = kind == "home" ? p.Home.Find(own) : own.StartsWith(HomeCameras.Prefix, StringComparison.Ordinal) ? p.Home.Find(own[HomeCameras.Prefix.Length..]) : null;
        // A computer is renamed and removed in one place, whichever way it's asked.
        if (kind == "computer" && what is "rename" or "remove") return await ChangeComputersAsync(new() { ["what"] = what, ["id"] = own, ["name"] = S(json, "name"), ["confirmed"] = B(json, "confirmed") }, ct).ConfigureAwait(false);
        switch (what)
        {
            case "rename":
                var name = S(json, "name");
                if (!HomeTalk.GoodName(name)) return Told("Give it a name of 2 to 40 letters, digits and spaces.");
                if (p.Home.All.Any(d => d.Id != house?.Id && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || ComputerTalk.Called(name, x.Hub.Book.All) is not null || ComputerTalk.IsHome(name)) return Told("Something else is called that already.");
                if (house is not null) p.Home.Change(d => d.Id == house.Id ? d with { Name = name } : d);
                else if (kind == "tv") { (own == "vizio" ? x.Tvs.Vizio.Settings : x.Tvs.Android.Settings).Name = name; if (own == "vizio") x.Tvs.Vizio.Save(); else x.Tvs.Android.Save(); }
                else x.Cards.Set(id, c => c with { Name = name });
                return Done($"It's called {name} now.");
            case "arrange":
                var (icon, room) = (S(json, "icon"), S(json, "room"));
                if (icon.Length > 60 || !icon.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')) return Told("That icon isn't possible.");
                if (room.Length > 0 && !HomeTalk.GoodName(room)) return Told("Give the room a name of 2 to 40 letters, digits and spaces.");
                // "office" and "Office" are one room.
                room = (await EntriesAsync(ct).ConfigureAwait(false)).Select(e => e.Room).FirstOrDefault(r => r.Equals(room, StringComparison.OrdinalIgnoreCase)) ?? room;
                if (house is not null) p.Home.Change(d => d.Id == house.Id ? d with { Room = room } : d);
                x.Cards.Set(id, c => c with { Icon = icon, Room = house is null ? room : "" });
                return Done(room.Length > 0 ? $"{it.Name} is in the {room}." : "Saved.");
            case "permission":
                var (which, on) = (S(json, "permission"), B(json, "on"));
                if (it.Rights.FirstOrDefault(r => r.Id == which) is not { Id: not null } right) return Reply.Error(400, "no such permission");
                if (right.Locked) return Told("That can't be changed here: it was set when the agent was installed.");
                if (on && kind == "computer" && x.Hub.Book.Find(own)?.Production == true && !x.Cards.Allowed(id, which) && !B(json, "confirmed")) return Confirm($"Production runs on {it.Name}. Allow me \"{right.Name}\" there again?");
                x.Cards.Set(id, c => c with { Denied = on ? [.. c.Denied.Where(d => d != which)] : [.. c.Denied.Append(which).Distinct()] });
                // What's open now was allowed before.
                if (!on && which is Look or AgentAbility.Live or AgentAbility.Cameras) p.Video.Stop("he took the permission back");
                return Done(on ? $"\"{right.Name}\" is allowed for {it.Name}." : $"\"{right.Name}\" is off for {it.Name}, whoever asks.");
            case "remove":
                var on_ = p.Home.All.Count(d => house is { Kind: "hub" } && d.Hub == house.Id);
                if (!B(json, "confirmed")) return Confirm($"Remove {it.Name}{(on_ > 0 ? $" and the {on_} device{(on_ == 1 ? "" : "s")} on it" : "")}? I can't control it any more until you add it again.");
                if (house is not null)
                {
                    var gone = p.Home.All.Where(d => d.Id == house.Id || house.Kind == "hub" && d.Hub == house.Id).ToList();
                    var key = await x.Setup.RemoveAsync(house, ct).ConfigureAwait(false);
                    foreach (var d in gone) x.Cards.Forget(HomeSetup.IdOf(d));
                    return Done($"{it.Name} is removed.{key}");
                }
                if (x.Tvs.Forget(own) is { } no) return Told(no);
                x.Cards.Forget(id);
                return Done($"{it.Name} is removed, and the key for it is erased here.");
            case "reconnect":
                var lost = kind switch
                {
                    "computer" => await x.Hub.ReconnectAsync(own, ct).ConfigureAwait(false), "tv" => await TvBackAsync(own, ct).ConfigureAwait(false),
                    _ => house is null ? "it can't be done with this one" : await x.Setup.ReconnectAsync(house, ct).ConfigureAwait(false) ?? (house.Kind == "camera" ? await x.NetCameras.CheckAsync(p.Home.Find(house.Id) ?? house, ct).ConfigureAwait(false) : null),
                };
                return lost is null ? Done($"{it.Name} answers.") : Done(kind == "computer" ? lost : $"{it.Name}: {lost}.", false);
            case "check": return await CheckAsync(it, kind, own, house, ct).ConfigureAwait(false);
            default: return Reply.Error(400, "no such thing to do");
        }
        Reply Done(string say, bool ok = true)
        {
            p.Brain.Logged($"{what} {it.Name}{(what == "permission" ? $": {S(json, "permission")} {(B(json, "on") ? "on" : "off")}" : "")}", kind == "computer" ? own : "house", new(ServerAct.Control, say, ok ? null : "not done"));
            return Told(ok ? null : say, new() { ["say"] = say });
        }
    }

    private async Task<string?> TvBackAsync(string which, CancellationToken ct)
    {
        Jarvis.Core.Tv.ITv tv = which == "vizio" ? x.Tvs.Vizio : x.Tvs.Android;
        await tv.WakeAsync(ct).ConfigureAwait(false);
        return await tv.UntilAsync(s => s.Connected, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false) ? null : tv.State.Problem ?? "it doesn't answer";
    }

    // ------------------------------------------------------------ what's wrong with it

    /// <summary>Each step really tried, in the order in which one needs the other; the first that fails is where to look.</summary>
    private async Task<Reply> CheckAsync(Entry it, string kind, string own, HomeDevice? house, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(35));
        var all = new List<JsonObject> { Row("Registered on Server 2", true, "") };
        static JsonObject Row(string name, bool ok, string detail) => new() { ["name"] = name, ["ok"] = ok, ["detail"] = detail.Length > 0 ? VisionTalk.Capital(detail) : null };
        void Add(string name, bool ok, string detail = "") => all.Add(Row(name, ok, detail));
        try
        {
            switch (kind)
            {
                case "computer": await ComputerChecksAsync(own, Add, within.Token).ConfigureAwait(false); break;
                case "tv":
                    var lost = await TvBackAsync(own, within.Token).ConfigureAwait(false);
                    Add("Answers and is signed in", lost is null, lost ?? "");
                    var s = (own == "vizio" ? x.Tvs.Vizio.State : x.Tvs.Android.State);
                    if (lost is null) Add("Tells how it is", s.On is not null, s.On == true ? $"On{(s.Volume is { } v ? $", volume {v}" : "")}" : s.On == false ? "Off" : "It doesn't say");
                    Add("Allowed", x.Cards.Allowed(it.Id, Control), x.Cards.Allowed(it.Id, Control) ? "" : "You turned its control off");
                    break;
                case "camera":
                    var camera = p.Sight.Book.All().First(c => c.Id == own);
                    Add("Allowed", x.Cards.Allowed(it.Id, Look), x.Cards.Allowed(it.Id, Look) ? "" : "You turned it off");
                    if (house is not null && await x.NetCameras.CheckAsync(house, within.Token).ConfigureAwait(false) is { } off) { Add("Answers", false, off); break; }
                    var clock = Stopwatch.StartNew();
                    var shot = await p.Sight.Book.TakeAsync(p.Sight.Book.All().First(c => c.Id == own), false, within.Token).ConfigureAwait(false);
                    Add("Gives a picture", shot.Problem is null, shot.Problem ?? $"{shot.Detail.Split(',')[0]}, in {clock.ElapsedMilliseconds} ms");
                    break;
                case "speaker": Add("Connected to Server 2", true, "Ubuntu has it as a sound output"); break;
                default:
                    var now = await p.Home.StateAsync(house!, within.Token).ConfigureAwait(false);
                    Add("Answers", now.Problem is null, now.Problem ?? "");
                    if (now.Problem is not null && house!.Serial.Length > 0 && x.Setup.Brands.FirstOrDefault(b => b.Name == house.Driver)?.Discovers == true)
                    {
                        var back = await x.Setup.ReconnectAsync(house, within.Token).ConfigureAwait(false);
                        Add("Found on the network", back is null, back is null ? "It had another address; it's noted now" : "It doesn't show itself on the home network");
                        break;
                    }
                    if (house!.Kind == "hub") { var many = p.Home.All.Count(d => d.Hub == house.Id); Add("Devices on it", many > 0, $"{many}"); break; }
                    var allowed = x.Cards.Allowed(it.Id, Control);
                    Add("Allowed", allowed, allowed ? "" : "You turned its control off");
                    // Told to be what it is already: that shows it obeys, and nothing changes in his house.
                    if (allowed && now is { Problem: null, On: { } on } && house.Can.Contains("on")) { var (ok, say) = await p.Home.DoAsync([house], new(house.Kind, "", on ? "on" : "off"), within.Token).ConfigureAwait(false); Add("Does what it's told", ok, ok ? "" : say); }
                    else if (allowed && now is { Problem: null, Volume: { } volume } && house.Can.Contains("volume")) { var (ok, say) = await p.Home.DoAsync([house], new(house.Kind, "", "volume", volume), within.Token).ConfigureAwait(false); Add("Does what it's told", ok, ok ? "" : say); }
                    break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Add("Answers in time", false, "It took too long"); }
        var good = all.All(c => c["ok"]!.GetValue<bool>());
        return Reply.Json(200, new JsonObject { ["ok"] = good, ["say"] = good ? "Everything works." : null, ["checks"] = Rows(all) });
    }

    private async Task ComputerChecksAsync(string id, Action<string, bool, string> add, CancellationToken ct)
    {
        var home = id == ComputerBook.Home;
        if (!home)
        {
            var paired = x.Hub.Book.Find(id) is not null;
            add("Agent paired", paired, paired ? "" : "Jarvis's agent isn't installed there yet");
            if (!paired) return;
            var there = x.Hub.Desk(id) ?? x.Hub.System(id);
            add("Online", there is not null, there is null ? x.Hub.Away(id)! : $"Connected since {there.Since:HH:mm}");
            if (there is null) return;
            add("Agent up to date", !x.Hub.Older(id), $"Version {x.Hub.VersionOf(id)}{(x.Hub.Older(id) ? $"; {ComputerHub.Newest} is on Server 2. {x.Hub.WhyNoUpdate(id) ?? $"Say: update the agent on {x.Hub.NameOf(id)}"}" : "")}");
        }
        var seat = x.Hub.SeatOf(id);
        var info = await seat.Desktop.InfoAsync(ct).ConfigureAwait(false);
        add("Somebody is signed in", info is not null, info is null ? home ? DesktopDialog.Unreachable : x.Hub.Away(id) ?? "The desktop doesn't answer" : "");
        if (info is null) return;
        add("Screen unlocked", !info.Locked, info.Locked ? "It's locked; I can't get past that" : "");
        if (!info.Locked && x.Hub.Allowed(id, AgentAbility.Windows))
        {
            var state = await seat.Desktop.StateAsync(ct).ConfigureAwait(false);
            add("Sees its windows", state is not null, state is null ? x.Hub.NoWindows(id) ?? "The window extension doesn't answer; log out and in there once" : $"{state.Windows.Count} open, {(state.Screens?.Any(s => s.Virtual) == true ? "on a virtual screen, no monitor" : $"{state.Monitors} screen{(state.Monitors == 1 ? "" : "s")}")}");
        }
        if (x.Hub.Allowed(id, AgentAbility.Health)) add("Measures its health", await x.Hub.CheckHealthAsync(id, ct).ConfigureAwait(false), "");
        var off = AgentRights.All.Where(r => !x.Hub.Allowed(id, r.Id)).Select(r => r.Name.ToLowerInvariant()).ToList();
        if (off.Count > 0) add("Permissions", true, $"You turned off: {string.Join(", ", off)}");
    }
}
