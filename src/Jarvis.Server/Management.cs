using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// The management part of the Jarvis Alerts page: his automations, tasks, history, preferences and memory, to look at and change. Only for a phone
/// that signed up for notifications: it shows the secret its push subscription was made with, which only it and this server have.
/// </summary>
internal sealed class Management(Agenda agenda, TaskBook tasks, RunLog runs, PrefsBook prefs, LongTermMemory memory, Accounts accounts, PushSender push, Assistant assistant)
{
    public bool Knows(string auth) => auth.Length >= 16 && push.Targets.Aggregate(false, (known, t) => known | CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(t.Auth), Encoding.UTF8.GetBytes(auth)));

    /// <summary>One change, then how everything is. Null: no such thing to do.</summary>
    public JsonObject? Do(string what, string id, string value)
    {
        var now = DateTime.Now;
        var problem = "";
        switch (what)
        {
            case "": break;
            case "pause": agenda.Pause(id, true, now); break;
            case "resume": agenda.Pause(id, false, now); break;
            case "delete": agenda.Remove(id); break;
            case "run": if (agenda.Find(id) is { Kind: AgendaItem.Do } item) assistant.RunNow(item); break;
            case "done": tasks.Complete(id, now); break;
            case "drop": tasks.Remove(id); break;
            case "step": if (int.TryParse(value, CultureInfo.InvariantCulture, out var n)) tasks.Edit(id, t => { if (n >= 0 && n < t.Steps.Count) t.Steps[n].Done = !t.Steps[n].Done; }); break;
            case "tell": if (Prefs.Kinds.ContainsKey(id)) prefs.Edit(p => p.On[id] = value == "on"); break;
            case "quiet":
                if (value.Split('-') is [var a, var b] && TimeOnly.TryParseExact(a, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && TimeOnly.TryParseExact(b, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) prefs.Edit(p => (p.QuietFrom, p.QuietTo, p.QuietChosen) = (a, b, true));
                else problem = "Those aren't two times.";
                break;
            case "hushed": prefs.Edit(p => p.Hushed.Clear()); break;
            case "forget": memory.Remove(id); break;
            default: return null;
        }
        if (what.Length > 0) Log.Write($"Jarvis Alerts page: {what}.");
        var state = State(now);
        if (problem.Length > 0) state["problem"] = problem;
        return state;
    }

    private static string Brief(string kind) => char.ToUpperInvariant(kind[0]) + kind[1..];

    private JsonObject State(DateTime now)
    {
        var p = prefs.Now;
        static JsonArray Rows(IEnumerable<JsonObject> rows) => new([.. rows]);
        var all = runs.All.Where(r => r.Kind != "notice").Reverse().ToList();
        JsonObject Run(AutomationRun r) => new() { ["name"] = r.Name, ["at"] = Telling.When(r.At, now), ["ok"] = r.Ok, ["alert"] = r.Kind == "alert", ["said"] = r.Said };
        return new()
        {
            ["automations"] = Rows(agenda.Items.Where(i => i.Automatic).OrderBy(i => i.Paused).ThenBy(i => i.Kind == AgendaItem.Watch).Select(i => new JsonObject
            {
                ["id"] = i.Id, ["name"] = Brief(AutomationTalk.Name(i)), ["when"] = AutomationTalk.When_(i), ["paused"] = i.Paused, ["can_run"] = i.Kind == AgendaItem.Do,
                ["last"] = i.LastRun is { } l ? $"{Telling.When(l, now)}{(i.LastOk == false ? i.Kind == AgendaItem.Watch ? ", alerted" : ", failed" : "")}" : null,
            })),
            ["upcoming"] = Rows(agenda.Items.Where(i => i is { Paused: false, Kind: not AgendaItem.Watch } && i.Due < now.AddDays(7)).Take(20).Select(i => new JsonObject { ["id"] = i.Id, ["name"] = i.Text, ["when"] = TimeWords.Say(i.Due, now), ["repeats"] = i.Every is not null })),
            ["tasks"] = Rows(tasks.Open(now).Take(50).Select(t => new JsonObject { ["id"] = t.Id, ["name"] = t.Title, ["about"] = TaskTalk.Describe(t, now) is var d && d.Length > t.Title.Length ? d[(t.Title.Length + 2)..] : "", ["late"] = t.Overdue(now), ["high"] = t.Priority > 0, ["steps"] = Rows(t.Steps.Select(s => new JsonObject { ["name"] = s.Title, ["done"] = s.Done })) })),
            ["history"] = Rows(all.Take(25).Select(Run)),
            ["failed"] = Rows(all.Where(r => !r.Ok && r.Kind != "alert" && now - r.At < TimeSpan.FromDays(7)).Take(15).Select(Run)),
            ["tells"] = Rows(Prefs.Kinds.Select(k => new JsonObject { ["id"] = k.Key, ["name"] = Brief(k.Key), ["what"] = Brief(k.Value.What) + ".", ["on"] = p.Wants(k.Key) })),
            ["quiet_from"] = p.QuietFrom, ["quiet_to"] = p.QuietTo, ["hushed"] = p.Hushed.Count,
            ["memory"] = Rows(memory.All().Reverse().Take(60).Select(f => new JsonObject { ["id"] = f.Id, ["name"] = f.Text })),
            ["accounts"] = $"Google: {(accounts.Google ? "connected, read only" : "not connected")}. Canvas: {(accounts.Canvas ? "connected, read only" : "not connected")}.",
            ["zone"] = PrefsTalk.ZoneName(TimeZoneInfo.Local.Id),
        };
    }
}
