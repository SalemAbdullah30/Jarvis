using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Automations;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;
using Jarvis.Core.Watch;
using static Jarvis.Core.Phone.PhoneForms;

namespace Jarvis.Server;

/// <summary>What the app shows and changes, all of it already kept or measured by the rest of the server.</summary>
internal sealed record PhoneParts(ServerConfig Config, string Version, Agenda Agenda, TaskBook Tasks, RunLog Runs, PrefsBook Prefs, LongTermMemory Memory, ConversationHistory History,
    RoutineBook Routines, Accounts Accounts, Management Management, Assistant Assistant, AutomationRegistry Workflows, AutomationDialog Automations, DeviceRegistry Machines, DeviceMonitor Monitor,
    Incidents Incidents, Watcher Watcher, PushSender Push, Sight Sight, Pictures Pictures, LiveVision Live, LiveVideo Video, VisionProcess Eyes, ServerBrain Brain, RoomVoice Voice, PcLink Pc, HomeDevices Home, Func<string, bool> Runnable, string WorkflowsOff,
    Func<CancellationToken, Task<JsonObject>> Room, Func<string, string, CancellationToken, Task<JsonObject>> ChangeRoom, Func<string, string, CancellationToken, Task<JsonObject>> Tv);

/// <summary>
/// The iPhone app's screens (version 2 of the app): cameras, machines, his day, automations, memory. Every request is already checked as signed by a
/// paired phone. What's private travels through Tailscale only, like the cameras; talking (/phone/ask) stays as it was.
/// </summary>
internal sealed partial class PhoneApi(PhoneParts p, PhoneExtras x)
{
    public const int Level = 3;
    public const string LookPath = "/phone/look";

    private static readonly HttpClient Local = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, (DateTime At, JsonObject Body)> _kept = [];

    public async Task<Reply?> HandleAsync(string method, string path, JsonObject? json, IPAddress remote, CancellationToken ct, string phone = "")
    {
        if ((method, path) is ("GET", "/phone/about")) return Reply.Json(200, await AboutAsync(CameraNetwork.Private(remote), ct).ConfigureAwait(false));
        if (!IsMore(method, path) && (method, path) is not (("GET", "/phone/cameras" or "/phone/devices" or "/phone/alerts" or "/phone/manage" or "/phone/workflows" or "/phone/audio" or "/phone/tools" or "/phone/tv") or
            ("POST", "/phone/tv" or "/phone/audio" or "/phone/camera" or LookPath or "/phone/device" or "/phone/alerts" or "/phone/day" or "/phone/manage" or "/phone/workflows" or "/phone/history" or "/phone/speech" or "/phone/picture" or "/phone/live" or "/phone/video"))) return null;
        if (!CameraNetwork.Private(remote)) return Reply.Error(403, "This works through Tailscale only. Turn Tailscale on, and pair with the server's Tailscale name.");
        if (await MoreAsync(method, path, json, phone, ct).ConfigureAwait(false) is { } more) return more;
        return (method, path) switch
        {
            ("GET", "/phone/tv") => Reply.Json(200, await p.Tv("", "", ct).ConfigureAwait(false)),
            ("POST", "/phone/tv") => Reply.Json(200, await p.Tv(S(json, "what"), S(json, "value"), ct).ConfigureAwait(false)),
            ("GET", "/phone/audio") => Reply.Json(200, await p.Room(ct).ConfigureAwait(false)),
            ("POST", "/phone/audio") => Reply.Json(200, await p.ChangeRoom(S(json, "what"), S(json, "value"), ct).ConfigureAwait(false)),
            ("GET", "/phone/cameras") => Reply.Json(200, Cameras()),
            ("POST", "/phone/camera") => await PictureAsync(S(json, "camera"), ct).ConfigureAwait(false),
            ("POST", LookPath) => await LookAsync(json, ct).ConfigureAwait(false),
            ("GET", "/phone/tools") => Reply.Json(200, new JsonObject
            {
                ["tools"] = new JsonArray([.. ToolBook.All.Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t.Name, ["area"] = t.Area, ["does"] = t.Does, ["what"] = t.What, ["where"] = t.Where, ["permission"] = t.Permission switch { ToolPermission.Free => "free", ToolPermission.Confirm => "confirm", _ => "only_his" }, ["checked"] = t.Checked,
                })]),
            }),
            ("GET", "/phone/devices") => Reply.Json(200, await MachinesAsync(ct).ConfigureAwait(false)),
            ("POST", "/phone/device") => await MachineAsync(S(json, "id"), ct).ConfigureAwait(false),
            ("GET", "/phone/alerts") => Reply.Json(200, Alerts()),
            ("POST", "/phone/alerts") => await ChangeAlertsAsync(json, ct).ConfigureAwait(false),
            ("POST", "/phone/day") => await DayAsync(S(json, "part"), S(json, "kind"), S(json, "language") == "ar", ct).ConfigureAwait(false),
            ("GET", "/phone/manage") => Reply.Json(200, Manage()),
            ("POST", "/phone/manage") => Change(S(json, "what"), S(json, "id"), S(json, "value"), json?["item"] as JsonObject),
            ("GET", "/phone/workflows") => Reply.Json(200, await WorkflowsAsync(ct).ConfigureAwait(false)),
            ("POST", "/phone/workflows") => await RunOrSwitchAsync(json, ct).ConfigureAwait(false),
            ("POST", "/phone/picture") => p.Pictures.Shelf.Find(S(json, "id"), DateTime.Now) is { } kept ? Reply.Json(200, Picture(kept, true)) : Reply.Error(404, "That picture is gone. Pictures are kept for a quarter of an hour."),
            ("POST", "/phone/video") => p.Video.Choose(S(json, "camera")) is (var camera, var problem) && camera is null ? Reply.Error(503, problem!)
                : new Reply(200, "application/octet-stream", []) { Goes = (to, stop) => p.Video.ServeAsync(phone, camera!, to, stop) },
            ("POST", "/phone/live") => await LiveAsync(json, ct).ConfigureAwait(false),
            ("POST", "/phone/history") => Reply.Json(200, Sessions(S(json, "query"))),
            _ => await SpeechAsync(S(json, "text"), ct).ConfigureAwait(false),
        };
    }

    private static JsonArray Rows(IEnumerable<JsonNode?> rows) => new([.. rows]);
    private static string At(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    private static string? At(DateTime? t) => t is { } x ? At(x) : null;
    private static double? R(double? v, int digits = 1) => v is { } x && double.IsFinite(x) ? Math.Round(x, digits) : null;

    // ------------------------------------------------------------ the server itself

    private async Task<JsonObject> AboutAsync(bool isPrivate, CancellationToken ct)
    {
        var pc = p.Pc.Paired && await p.Pc.OnlineAsync(ct).ConfigureAwait(false);
        JsonObject Output(string id, string name, string kind, string? problem) => new() { ["id"] = id, ["name"] = name, ["kind"] = kind, ["available"] = problem is null, ["problem"] = problem };
        return new()
        {
            ["api"] = Level, ["version"] = p.Version, ["private"] = isPrivate, ["now"] = At(DateTime.Now), ["zone"] = TimeZoneInfo.Local.Id, ["owner"] = p.Config.OwnerName,
            ["model"] = p.Config.Model.Name, ["vision"] = p.Config.Vision.Enabled, ["listen_mode"] = p.Brain.ListenMode, ["pictures"] = true, ["video"] = true,
            // Where he can be heard. A place without a way to speak there is listed with the reason, never as if it worked.
            ["outputs"] = Rows(
            [
                Output("server", "Server 2", "server", p.Voice.MissingFiles()),
                Output("pc", "Main PC", "pc", !p.Pc.Paired ? "Your PC isn't linked to the server yet." : !pc ? "Your PC is off, or JARVIS isn't running there." : "JARVIS on the PC can't be told to speak from here yet."),
                Output("tv", x.Tvs.Now.Settings.Name is "the TV" ? "TV" : x.Tvs.Now.Settings.Name, "tv", !x.Tvs.Now.Paired ? "The TV isn't paired yet." : x.Tvs.Now.ShowsMe != true ? "The TV isn't showing Server 2 now, so he can't be heard on it." : p.Voice.MissingFiles()),
                .. p.Home.All.Where(h => h.Kind is "speaker").Select(h => Output("home-" + h.Id, h.Name, h.Kind, "I can set its volume and pause it, but not speak through it yet.")),
            ]),
        };
    }

    private async Task<Reply> SpeechAsync(string text, CancellationToken ct)
    {
        if (text.Length is 0 or > 2000) return Reply.Error(400, "no text to say");
        if (p.Voice.MissingFiles() is { } missing) return Reply.Error(503, missing);
        var (wav, problem) = await p.Voice.RenderAsync(text, null, null, ct).ConfigureAwait(false);
        return wav is null ? Reply.Error(503, problem ?? "the voice made no sound") : new Reply(200, "audio/wav", wav);
    }

    private JsonObject Sessions(string query) => new()
    {
        ["sessions"] = Rows(PhoneSession.From(p.History.All(), query.Length > 100 ? query[..100] : query, 200, x.Sessions.Marks).Select(s => new JsonObject
        {
            ["name"] = x.Sessions.Name(s.Started),
            ["started"] = At(s.Started), ["ended"] = At(s.Ended), ["turns"] = Rows(s.Turns.Select(t => new JsonObject { ["at"] = At(t.At), ["said"] = t.Said, ["reply"] = t.Reply })),
        })),
    };

    // ------------------------------------------------------------ cameras

    private static JsonObject Camera(CameraInfo c) => new() { ["id"] = c.Id, ["role"] = c.Role, ["name"] = c.Name, ["place"] = c.Place, ["connected"] = c.Connected, ["problem"] = c.Problem is { } why ? VisionTalk.Capital(why) + "." : null };

    /// <summary>A picture he asked to be shown. In an answer only its number; the picture itself is fetched with it.</summary>
    public static JsonObject Picture(KeptPicture k, bool whole)
    {
        var o = new JsonObject { ["id"] = k.Id, ["source"] = k.Source, ["caption"] = k.Caption, ["taken"] = At(k.At) };
        if (whole) o["jpeg"] = Convert.ToBase64String(k.Jpeg);
        return o;
    }

    /// <summary>The app's switch for live vision: {"on":true,"cameras":["user","desk"]}, {"on":false}. The same as saying it.</summary>
    private async Task<Reply> LiveAsync(JsonObject? json, CancellationToken ct)
    {
        var on = json?["on"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var roles = (json?["cameras"] as JsonArray ?? []).Select(r => r?.ToString() ?? "").Where(CameraRole.Valid).Distinct().ToList();
        var said = await p.Live.HandleAsync(!on ? "stop live vision" : roles.Count > 1 ? "start live vision with both cameras" : roles.Contains(CameraRole.Desk) ? "keep looking at my desk" : "keep looking at me", DateTime.Now, ct).ConfigureAwait(false);
        return Reply.Json(200, new JsonObject { ["say"] = said?.Say, ["problem"] = said?.Problem, ["live"] = Rows(p.Live.Roles.Select(r => (JsonNode)r)), ["until"] = At(p.Live.Until) });
    }

    private JsonObject Cameras() => new()
    {
        ["enabled"] = p.Config.Vision.Enabled, ["ready"] = p.Eyes.Ready, ["problem"] = p.Eyes.Problem, ["model"] = p.Config.Vision.Model,
        ["cameras"] = Rows(p.Config.Vision.Enabled ? p.Sight.Book.All().Select(Camera) : []),
    };

    /// <summary>One picture for a preview, taken now. The app asks for the next one only while he's looking at it.</summary>
    private async Task<Reply> PictureAsync(string camera, CancellationToken ct)
    {
        if (!p.Config.Vision.Enabled) return Reply.Error(403, "Cameras are turned off on the server.");
        if (p.Sight.Book.All().FirstOrDefault(c => c.Id == camera) is not { } chosen) return Reply.Error(404, "No such camera.");
        var shot = await p.Sight.Book.TakeAsync(chosen, false, ct).ConfigureAwait(false);
        return shot.Jpeg is not { } jpeg ? Reply.Error(503, VisionTalk.Capital(shot.Problem ?? "no picture") + ".")
            : Reply.Json(200, new JsonObject { ["taken"] = At(DateTime.Now), ["camera"] = Camera(chosen), ["jpeg"] = Convert.ToBase64String(jpeg) });
    }

    /// <summary>A question about a picture taken for it, or about one from the phone. The app gets the very picture that was looked at; here it's gone.</summary>
    private async Task<Reply> LookAsync(JsonObject? json, CancellationToken ct)
    {
        if (!p.Config.Vision.Enabled) return Reply.Error(403, "Cameras are turned off on the server.");
        var question = S(json, "question");
        if (question.Length > 400) return Reply.Error(400, "Ask it in fewer words.");
        byte[]? own = null;
        if (S(json, "jpeg") is { Length: > 0 } sent)
        {
            try { own = Convert.FromBase64String(sent); } catch (FormatException) { }
            if (own is null || JpegPicture.Complete(own) is not { } whole || JpegPicture.Read(whole) is null) return Reply.Error(400, "That picture can't be read.");
            own = whole;
        }
        var order = VisionTalk.ForPhone(S(json, "kind"), question);
        var (seen, jpeg) = await p.Brain.LookAsync(order, own is null ? S(json, "camera") : null, own, ct).ConfigureAwait(false);
        return Reply.Json(200, new JsonObject
        {
            ["answer"] = seen.Say, ["problem"] = seen.Problem, ["taken"] = own is null && jpeg is not null ? At(DateTime.Now) : null,
            ["camera"] = seen.Camera is { } c ? Camera(c) : null, ["jpeg"] = own is null && jpeg is not null ? Convert.ToBase64String(jpeg) : null,
        });
    }

    // ------------------------------------------------------------ machines

    private async Task<JsonObject> MachinesAsync(CancellationToken ct) => new()
    {
        ["devices"] = Rows(p.Machines.All.Select(d => new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["kind"] = d.Kind, ["role"] = d.Role, ["self"] = d.IsSelf, ["control"] = d.Control is not null })),
        ["pc"] = new JsonObject { ["linked"] = p.Pc.Paired, ["name"] = p.Pc.PcName, ["online"] = p.Pc.Paired && await p.Pc.OnlineAsync(ct).ConfigureAwait(false), ["can_wake"] = p.Pc.CanWake },
        ["home"] = Rows(p.Home.All.Select(h => new JsonObject { ["id"] = h.Id, ["name"] = h.Name, ["kind"] = h.Kind, ["room"] = h.Room })),
    };

    private async Task<Reply> MachineAsync(string id, CancellationToken ct)
    {
        if (p.Machines.Find(id) is not { } d) return Reply.Error(404, "I don't know that machine.");
        var failed = d.IsSelf ? OwnFailedAsync(ct) : Task.FromResult<IReadOnlyList<string>?>(null);
        var a = await p.Monitor.ReadAsync(d, ct).ConfigureAwait(false);
        var r = a.Reading;
        var units = r?.FailedUnits ?? await failed.ConfigureAwait(false);
        return Reply.Json(200, new JsonObject
        {
            ["id"] = d.Id, ["measured"] = At(DateTime.Now), ["online"] = r is not null, ["problem"] = a.Problem is { } why ? VisionTalk.Capital(why) + "." : null,
            ["upkeep"] = d.IsSelf ? Upkeep() : null, ["maintenance_until"] = At(p.Incidents.MaintenanceUntil(d.Id, DateTime.Now)),
            ["services"] = a.Services is { } s ? Rows(s.Select(x => new JsonObject { ["name"] = x.Name, ["ok"] = x.Ok, ["detail"] = x.Detail })) : null,
            ["reading"] = r is null ? null : new JsonObject
            {
                ["cpu"] = R(r.CpuPercent), ["cpu_temp"] = R(r.CpuTempC), ["mem_used"] = R(r.MemUsedGb, 2), ["mem_total"] = R(r.MemTotalGb, 2), ["swap_used"] = R(r.SwapUsedGb, 2), ["swap_total"] = R(r.SwapTotalGb, 2),
                ["net_in"] = R(r.NetInMbps, 2), ["net_out"] = R(r.NetOutMbps, 2), ["uptime"] = R(r.Uptime?.TotalSeconds, 0),
                ["gpu"] = r.Gpu is not { } g ? null : new JsonObject { ["name"] = g.Name, ["percent"] = R(g.Percent), ["temp"] = R(g.TempC), ["vram_used"] = R(g.VramUsedGb, 2), ["vram_total"] = R(g.VramTotalGb, 2) },
                ["disks"] = r.Disks is { } disks ? Rows(disks.Select(x => new JsonObject { ["name"] = x.Name, ["used"] = R(x.UsedGb), ["total"] = R(x.TotalGb), ["free"] = R(x.FreeGb) })) : null,
                ["containers"] = r.Containers is { } boxes ? Rows(boxes.Select(x => new JsonObject { ["id"] = x.Id.Length > 12 ? x.Id[..12] : x.Id, ["name"] = x.Name, ["state"] = x.State, ["health"] = x.Health, ["status"] = x.Status, ["cpu"] = R(x.CpuPercent), ["mem"] = R(x.MemMb, 0) })) : null,
                ["failed_units"] = units is not null ? Rows(units.Select(u => (JsonNode)u)) : null,
                ["alarms"] = r.Alarms is { } alarms ? Rows(alarms.Select(x => (JsonNode)x)) : null,
                ["processes"] = r.Processes is { } running ? Rows(running.OrderByDescending(x => x.MemMb).Take(6).Select(x => new JsonObject { ["name"] = x.Name, ["mem"] = R(x.MemMb, 0), ["cpu"] = R(x.CpuPercent) })) : null,
            },
        });
    }

    /// <summary>This server's failed services; systemd tells anyone. Null: it couldn't be asked, which isn't the same as none.</summary>
    private static async Task<IReadOnlyList<string>?> OwnFailedAsync(CancellationToken ct)
    {
        try
        {
            using var run = Process.Start(new ProcessStartInfo("systemctl", ["list-units", "--failed", "--plain", "--no-legend", "--no-pager"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = await run.StandardOutput.ReadToEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            await run.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            return run.ExitCode != 0 ? null : [.. said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(' ')[0]).Where(u => u.Length > 0)];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException or IOException) { return null; }
    }

    // ------------------------------------------------------------ alerts

    private JsonObject Alerts()
    {
        var now = DateTime.Now;
        string Name(string id) => p.Machines.Find(id)?.Name ?? id;
        return new()
        {
            ["last_round"] = At(p.Watcher.LastRound), ["delivery"] = p.Watcher.Delivery(now), ["phones"] = p.Push.Targets.Count, ["muted_until"] = At(p.Incidents.MutedUntil(now)),
            ["incidents"] = Rows(p.Incidents.All.OrderByDescending(i => i.Open).ThenByDescending(i => i.Started).Take(40).Select(i => new JsonObject
            {
                ["id"] = i.Id, ["device"] = i.Device, ["device_name"] = Name(i.Device), ["title"] = Telling.Title(i, Name(i.Device)), ["level"] = i.Level.ToString().ToLowerInvariant(), ["open"] = i.Open,
                ["started"] = At(i.Started), ["ended"] = At(i.Ended), ["what"] = i.What, ["why"] = i.Why, ["do"] = i.Do, ["known"] = i.Known.Length > 0 || i.Maintenance,
            })),
            ["notices"] = Rows(p.Incidents.Notices.TakeLast(40).Reverse().Select(n => new JsonObject { ["id"] = n.Id, ["title"] = n.Title, ["body"] = n.Body, ["made"] = At(n.Made), ["arrived"] = n.Arrived is not null, ["problem"] = n.Problem })),
        };
    }

    private async Task<Reply> ChangeAlertsAsync(JsonObject? json, CancellationToken ct)
    {
        switch (S(json, "what"))
        {
            case "mute":
                var minutes = N(json, "minutes");
                if (minutes is < 0 or > 7 * 1440) return Reply.Error(400, "At most a week.");
                p.Incidents.Mute(minutes == 0 ? null : DateTime.Now.AddMinutes(minutes));
                p.Incidents.Save();
                break;
            case "test":
                if (p.Push.Targets.Count == 0) return Reply.Error(400, "No phone is signed up for notifications yet.");
                var test = await p.Watcher.TestAsync(ct).ConfigureAwait(false);
                if (test.Sent is null) return Reply.Error(503, test.Problem.Length > 0 ? test.Problem : "It couldn't be sent.");
                break;
            default: return Reply.Error(400, "no such thing to do");
        }
        return Reply.Json(200, Alerts());
    }

    // ------------------------------------------------------------ his day

    private static JsonObject Item(AgendaItem i, DateTime now) => new()
    {
        ["id"] = i.Id, ["kind"] = i.Kind, ["text"] = i.Text, ["name"] = VisionTalk.Capital(i.Rule is null ? i.Text : AutomationTalk.Name(i)), ["when"] = AutomationTalk.When_(i),
        ["due"] = i.Kind == AgendaItem.Watch ? null : At(i.Due), ["paused"] = i.Paused, ["only_problems"] = i.OnlyProblems, ["automatic"] = i.Automatic, ["can_run"] = i.Kind == AgendaItem.Do,
        ["minutes"] = i.Every?.Minutes ?? 0, ["month_day"] = i.Every?.MonthDay ?? 0, ["days"] = Rows((i.Every?.Days ?? []).Select(d => (JsonNode)(int)d)),
        ["rule"] = i.Rule is { } r ? new JsonObject { ["device"] = r.Device, ["metric"] = r.Metric, ["below"] = r.Below, ["value"] = r.Value, ["minutes"] = r.Minutes } : null,
        ["last"] = i.LastRun is { } l ? Telling.When(l, now) : null, ["last_ok"] = i.LastOk,
    };

    private static JsonObject Task_(TaskItem t, DateTime now) => new()
    {
        ["id"] = t.Id, ["title"] = t.Title, ["priority"] = t.Priority, ["due"] = At(t.Due), ["at_time"] = t.AtTime, ["overdue"] = t.Overdue(now), ["done"] = t.Done is not null, ["repeats"] = t.Every is not null,
        ["steps"] = Rows(t.Steps.Select(s => new JsonObject { ["title"] = s.Title, ["done"] = s.Done })),
    };

    /// <summary>One part of the day at a time: a slow or missing one doesn't hold up the others. "state": ok, off (not connected) or failed.</summary>
    private async Task<Reply> DayAsync(string part, string kind, bool arabic, CancellationToken ct)
    {
        var now = DateTime.Now;
        static JsonObject Off(string account) => new() { ["state"] = "off", ["account"] = account };
        static JsonObject Failed(string why) => new() { ["state"] = "failed", ["say"] = why };
        switch (part)
        {
            case "agenda":
                return Reply.Json(200, new JsonObject
                {
                    ["state"] = "ok", ["now"] = At(now), ["google"] = p.Accounts.Google, ["canvas"] = p.Accounts.Canvas, ["city"] = p.Agenda.City,
                    ["tasks"] = Rows(p.Tasks.Open(now).Take(60).Select(t => Task_(t, now))), ["finished"] = Rows(p.Tasks.LatelyDone.Take(10).Select(t => Task_(t, now))),
                    ["reminders"] = Rows(p.Agenda.Items.Where(i => i is { Paused: false, Kind: AgendaItem.Remind or AgendaItem.Timer } && i.Due < now.AddDays(7)).Take(20).Select(i => Item(i, now))),
                });
            case "weather":
                var today = Report("weather", new() { ["day"] = "today" }, TimeSpan.FromMinutes(15), arabic, ct);
                var tomorrow = Report("weather", new() { ["day"] = "tomorrow" }, TimeSpan.FromMinutes(30), arabic, ct);
                await Task.WhenAll(today, tomorrow).ConfigureAwait(false);
                if (await today.ConfigureAwait(false) is not { } sky) return Reply.Json(200, Failed("The weather couldn't be fetched just now."));
                return Reply.Json(200, new JsonObject { ["state"] = "ok", ["say"] = Text(sky), ["more"] = await tomorrow.ConfigureAwait(false) is { } next ? Text(next) : null, ["place"] = S(sky["place"] as JsonObject, "name") });
            case "prayer":
                var all = Report("prayer-times", new() { ["prayer"] = "all" }, TimeSpan.FromMinutes(30), arabic, ct);
                var coming = Report("prayer-times", new() { ["prayer"] = "next" }, TimeSpan.FromSeconds(50), arabic, ct);
                await Task.WhenAll(all, coming).ConfigureAwait(false);
                if (await all.ConfigureAwait(false) is not { } times) return Reply.Json(200, Failed("The prayer times couldn't be fetched just now."));
                return Reply.Json(200, new JsonObject { ["state"] = "ok", ["say"] = Text(times), ["more"] = await coming.ConfigureAwait(false) is { } soon ? Text(soon) : null, ["place"] = S(times["place"] as JsonObject, "name") });
            case "news":
                if (await Report("news", new(), TimeSpan.FromMinutes(15), arabic, ct).ConfigureAwait(false) is not { } news) return Reply.Json(200, Failed("The news couldn't be fetched just now."));
                return Reply.Json(200, new JsonObject
                {
                    ["state"] = "ok",
                    ["items"] = Rows((news["items"] as JsonArray ?? []).OfType<JsonObject>().Take(8).Select(i => new JsonObject { ["title"] = S(i, "title"), ["text"] = S(i, "text"), ["source"] = S(i, "source"), ["link"] = S(i, "link").StartsWith("https://", StringComparison.Ordinal) ? S(i, "link") : "", ["date"] = S(i, "date") })),
                });
            case "calendar":
                if (p.Accounts.Known.Count == 0 && !p.Accounts.Google) return Reply.Json(200, Off("google"));
                if (await p.Accounts.EventsAsync(now.Date, 7, ct).ConfigureAwait(false) is not { } events) return Reply.Json(200, Failed("Your calendars couldn't be read just now."));
                return Reply.Json(200, new JsonObject
                {
                    ["state"] = "ok",
                    ["items"] = Rows(events.Take(40).Select(e => new JsonObject { ["title"] = e.Title, ["at"] = e.Start is { } s ? At(s.LocalDateTime) : e.Day is { } day ? At(day.ToDateTime(TimeOnly.MinValue)) : null, ["all_day"] = e.AllDay })),
                });
            case "email":
                if (!p.Accounts.Google) return Reply.Json(200, Off("google"));
                if (await p.Accounts.MailAsync(kind == "important", ct).ConfigureAwait(false) is not { } mail) return Reply.Json(200, Failed("Your email couldn't be read just now."));
                return Reply.Json(200, new JsonObject { ["state"] = "ok", ["count"] = mail.Count, ["items"] = Rows(mail.Items.Select(m => new JsonObject { ["title"] = m.Subject, ["source"] = m.From, ["text"] = m.Snippet })) });
            case "assignments":
                if (!p.Accounts.Canvas) return Reply.Json(200, Off("canvas"));
                if (await p.Accounts.CourseworkAsync(ct).ConfigureAwait(false) is not { } course || !p.Accounts.CanvasNow.Connected) return Reply.Json(200, Failed($"{p.Accounts.CanvasNow.Say} {p.Accounts.CanvasNow.Detail}".Trim()));
                return Reply.Json(200, new JsonObject
                {
                    ["state"] = "ok", ["say"] = p.Accounts.CanvasNow.Say, ["more"] = p.Accounts.CanvasNow.Detail,
                    ["items"] = Rows(AccountsTalk.Coming(course, now, 22).Take(40).Select(c => new JsonObject { ["title"] = c.Title, ["source"] = c.Course.Replace('_', ' '), ["at"] = At(c.At), ["all_day"] = c.AllDay })),
                });
            case "briefing":
                var brief = kind switch { "evening" => Brief.Evening, "weekly" => Brief.Weekly, _ => Brief.Morning };
                return Reply.Json(200, new JsonObject { ["state"] = "ok", ["say"] = await p.Assistant.BriefAsync(brief, arabic, ct).ConfigureAwait(false) });
            default:
                return Reply.Error(400, "no such part of the day");
        }
    }

    private static string Text(JsonObject body) => S(body, "message");

    /// <summary>An approved report from n8n. Kept for a while, so opening the screen again doesn't ask the outside world again; not in his automation history.</summary>
    private async Task<JsonObject?> Report(string id, Dictionary<string, object?> values, TimeSpan fresh, bool arabic, CancellationToken ct)
    {
        var key = $"{id}|{string.Join('|', values.Values)}|{arabic}|{p.Agenda.City}";
        lock (_kept) if (_kept.TryGetValue(key, out var kept) && DateTime.UtcNow - kept.At < fresh) return kept.Body;
        if (await p.Automations.BodyAsync(id, values, arabic, ct, quietly: true).ConfigureAwait(false) is not { } body || body["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var fine) && !fine) return null;
        lock (_kept) { if (_kept.Count > 40) _kept.Clear(); _kept[key] = (DateTime.UtcNow, body); }
        return body;
    }

    // ------------------------------------------------------------ automations, tasks, memory, notification settings

    private JsonObject Manage(string problem = "")
    {
        var now = DateTime.Now;
        var prefs = p.Prefs.Now;
        return new()
        {
            ["problem"] = problem.Length > 0 ? problem : null, ["now"] = At(now), ["zone"] = TimeZoneInfo.Local.Id, ["city"] = p.Agenda.City,
            ["items"] = Rows(p.Agenda.Items.OrderBy(i => i.Paused).ThenBy(i => i.Due).Select(i => Item(i, now))),
            ["history"] = Rows(p.Runs.All.Where(r => r.Kind != "notice").Reverse().Take(60).Select(r => new JsonObject { ["name"] = VisionTalk.Capital(r.Name), ["kind"] = r.Kind, ["at"] = At(r.At), ["ok"] = r.Ok, ["said"] = r.Said })),
            ["memory"] = Rows(p.Memory.All().Reverse().Select(f => new JsonObject { ["id"] = f.Id, ["text"] = f.Text, ["category"] = f.Category ?? MemoryKinds.Of(f.Text), ["created"] = At(f.Created) })),
            ["tells"] = Rows(Prefs.Kinds.Select(k => new JsonObject { ["id"] = k.Key, ["name"] = VisionTalk.Capital(k.Key), ["what"] = VisionTalk.Capital(k.Value.What) + ".", ["on"] = prefs.Wants(k.Key) })),
            ["quiet_from"] = prefs.QuietFrom, ["quiet_to"] = prefs.QuietTo, ["most_per_day"] = prefs.MostPerDay, ["hushed"] = prefs.Hushed.Count, ["aloud"] = p.Agenda.Aloud,
            ["metrics"] = Rows(WatchRule.Metrics.Select(m => new JsonObject { ["id"] = m.Key, ["name"] = VisionTalk.Capital(m.Value.Name), ["unit"] = m.Value.Unit })),
            ["machines"] = Rows(p.Machines.All.Select(d => new JsonObject { ["id"] = d.Id, ["name"] = d.Name })),
            ["routines"] = Rows(p.Routines.All.Select(r => new JsonObject { ["name"] = r.Name, ["steps"] = Rows(r.Steps.Select(s => (JsonNode)s)) })),
            ["sections"] = Rows(Prefs.Sections.Select(s => (JsonNode)s)),
            ["briefings"] = new JsonObject(new[] { "morning", "evening", "weekly" }.Select(k => KeyValuePair.Create(k, (JsonNode?)Rows(prefs.For(k).Select(s => (JsonNode)s))))),
        };
    }

    private Reply Change(string what, string id, string value, JsonObject? item)
    {
        if (what.Length == 0) return Reply.Error(400, "nothing to change");
        var now = DateTime.Now;
        string? problem;
        switch (what)
        {
            case "save_item": problem = SaveItem(id, item, now); break;
            case "save_task": problem = SaveTask(id, item, now); break;
            case "reopen": problem = p.Tasks.Reopen(id) ? null : "That task is gone."; break;
            case "save_memory":
                var (ok, said) = id.Length > 0 ? p.Memory.Correct(id, value) : p.Memory.Add(value, now);
                problem = ok ? null : said;
                break;
            case "city":
                if (value.Length is < 2 or > 40 || !value.All(c => char.IsLetter(c) || c is ' ' or '\'' or '-')) problem = "That isn't the name of a city.";
                else { p.Agenda.City = value; problem = null; }
                break;
            case "sort_memory": problem = MemoryKinds.All.Contains(value) && p.Memory.Sort(id, value) ? null : "That one is gone."; break;
            case "aloud": p.Agenda.Aloud = value == "on"; problem = null; break;
            case "most":
                problem = int.TryParse(value, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 50 ? null : "Choose 1 to 50.";
                if (problem is null) p.Prefs.Edit(x => x.MostPerDay = n);
                break;
            case "briefing":
                problem = id is "morning" or "evening" or "weekly" ? null : "Which briefing?";
                if (problem is null) p.Prefs.Edit(x => x.Briefings[id] = Prefs.Sections.Where(value.Split(',').Contains).ToList());
                break;
            default:
                // What the notifications page can do, done by the same code.
                if (p.Management.Do(what, id, value) is not { } state) return Reply.Error(400, "no such thing to do");
                problem = state["problem"]?.GetValue<string>();
                break;
        }
        Log.Write($"Phone: {what}{(problem is null ? "" : " (refused)")}.");
        return Reply.Json(200, Manage(problem ?? ""));
    }

    private string? SaveItem(string id, JsonObject? o, DateTime now)
    {
        var before = id.Length > 0 ? p.Agenda.Find(id) : null;
        if (id.Length > 0 && before is null) return "That one is gone.";
        var kind = before?.Kind ?? S(o, "kind");
        if (kind == AgendaItem.Watch)
        {
            if (Rule(o, d => p.Machines.Find(d)?.Name, out var bad) is not { } rule) return bad;
            if (before is null) p.Agenda.Watch(rule);
            else p.Agenda.Edit(id, i => (i.Rule, i.Told) = (rule, false));
            return null;
        }
        if (kind is not (AgendaItem.Remind or AgendaItem.Do)) return "A reminder, a scheduled request or an alert?";
        var text = S(o, "text");
        if (text.Length is < 2 or > 300) return "Say what it is, in up to 300 characters.";
        if (LongTermMemory.HasSecret(text)) return "I won't keep passwords, keys, codes or card numbers.";
        if (kind == AgendaItem.Do && !p.Runnable(text)) return "I can't do that by myself on a schedule. Use something I do by rule, like \"morning briefing\", \"check your server health\", \"open Firefox\" or \"news about football\".";
        if (When(o, now, out var wrong) is not var (due, every)) return wrong;
        var made = before ?? p.Agenda.Add(kind, text, due, every);
        p.Agenda.Edit(made.Id, i => (i.Text, i.Due, i.Every, i.OnlyProblems) = (text, due, every, kind == AgendaItem.Do && B(o, "only_problems")));
        return null;
    }

    private string? SaveTask(string id, JsonObject? o, DateTime now)
    {
        var title = S(o, "title");
        if (title.Length is < 1 or > 200) return "Give the task a name.";
        if (LongTermMemory.HasSecret(title)) return "I won't keep passwords, keys, codes or card numbers.";
        DateTime? due = null;
        if (S(o, "due") is { Length: > 0 } said)
        {
            if (!DateTime.TryParseExact(said, Clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return "That isn't a date.";
            due = B(o, "at_time") ? at : at.Date;
        }
        var steps = (o?["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(s => new SubTask { Title = S(s, "title"), Done = B(s, "done") }).Where(s => s.Title.Length is > 0 and <= 200).Take(30).ToList();
        void Fill(TaskItem t) => (t.Title, t.Priority, t.Due, t.AtTime, t.Steps) = (title, Math.Clamp(N(o, "priority"), -1, 1), due, due is not null && B(o, "at_time"), steps);
        if (id.Length > 0) return p.Tasks.Edit(id, Fill) ? null : "That task is gone.";
        var made = new TaskItem { Created = now };
        Fill(made);
        p.Tasks.Add(made);
        return null;
    }

    // ------------------------------------------------------------ n8n

    private async Task<JsonObject> WorkflowsAsync(CancellationToken ct, string? say = null, string? problem = null)
    {
        var up = false;
        try { using var r = await Local.GetAsync(p.Workflows.N8nUrl.TrimEnd('/') + "/healthz", ct).ConfigureAwait(false); up = r.IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
        var last = p.Runs.All.Where(r => r.Kind == "workflow").GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Last());
        return new()
        {
            ["online"] = up, ["say"] = say, ["problem"] = problem,
            ["workflows"] = Rows(p.Workflows.Workflows.Select(w => new JsonObject
            {
                ["id"] = w.Id, ["name"] = VisionTalk.Capital(w.Name), ["description"] = w.Description, ["enabled"] = w.Enabled, ["permission"] = w.Permission,
                ["last"] = last.TryGetValue(w.Id, out var l) ? At(l.At) : null, ["last_ok"] = last.TryGetValue(w.Id, out var m) ? m.Ok : null,
                ["parameters"] = Rows(w.Parameters.Where(x => x.Name != "language").Select(x => new JsonObject { ["name"] = x.Name, ["type"] = x.Type, ["required"] = x.Required && x.Default is null, ["standard"] = x.Default, ["options"] = Rows(x.Options.Select(o => (JsonNode)o)) })),
            })),
        };
    }

    private async Task<Reply> RunOrSwitchAsync(JsonObject? json, CancellationToken ct)
    {
        if (p.Workflows.Workflows.FirstOrDefault(w => w.Id == S(json, "id")) is not { } w) return Reply.Error(404, "That workflow isn't on the approved list.");
        switch (S(json, "what"))
        {
            case "on" or "off":
                w.Enabled = S(json, "what") == "on";
                Stored.Write(p.WorkflowsOff, p.Workflows.Workflows.Where(x => !x.Enabled).Select(x => x.Id).ToList());
                Log.Write($"Phone: workflow {w.Id} is {(w.Enabled ? "on" : "off")}.");
                return Reply.Json(200, await WorkflowsAsync(ct).ConfigureAwait(false));
            case "run":
                if (!w.Enabled) return Reply.Error(400, "It's turned off.");
                // The app has shown what will run and asked: that's his yes to exactly this.
                if (w.Permission == Automation.Confirm && !B(json, "confirmed")) return Reply.Error(400, "That one needs your confirmation first.");
                var given = new Dictionary<string, object?>();
                foreach (var x in w.Parameters)
                {
                    if (S(json?["values"] as JsonObject, x.Name) is not { Length: > 0 } text) { if (x.Required && x.Default is null) return Reply.Error(400, $"It needs the {x.Spoken}."); continue; }
                    var (value, bad) = x.Read(text);
                    if (bad is not null || !x.Fits(text)) return Reply.Error(400, VisionTalk.Capital(bad ?? $"that isn't a possible {x.Spoken}") + ".");
                    given[x.Name] = value;
                }
                var told = await p.Automations.RunForPhoneAsync(w, given, ct).ConfigureAwait(false);
                return Reply.Json(200, await WorkflowsAsync(ct, told.Say, told.Problem).ConfigureAwait(false));
            default: return Reply.Error(400, "no such thing to do");
        }
    }
}
