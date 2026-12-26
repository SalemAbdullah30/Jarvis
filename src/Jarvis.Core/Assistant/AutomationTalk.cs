using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Devices;
using Jarvis.Core.Watch;

namespace Jarvis.Core.Assistant;

/// <summary>"Notify me if RAM stays above 85 percent": which measurement of which machine, from what on, and for how long.</summary>
public sealed class WatchRule
{
    public string Device { get; set; } = "";
    public string DeviceName { get; set; } = "";
    /// <summary>One of <see cref="Metrics"/>.</summary>
    public string Metric { get; set; } = "";
    public bool Below { get; set; }
    public double Value { get; set; }
    public int Minutes { get; set; } = 5;

    public static readonly IReadOnlyDictionary<string, (string Name, string Unit, Regex Words)> Metrics = new Dictionary<string, (string, string, Regex)>
    {
        ["vram"] = ("video memory", "percent", new(@"\b(?:vram|video memory|gpu memory)\b")),
        ["gpu_temperature"] = ("the graphics card", "degrees", new(@"\b(?:gpu|graphics card)(?:'s)? (?:temp(?:erature)?|heat)\b")),
        ["gpu"] = ("graphics card use", "percent", new(@"\b(?:gpu|graphics card)\b")),
        ["swap"] = ("swap", "percent", new(@"\bswap\b")),
        ["memory"] = ("RAM", "percent", new(@"\b(?:ram|memory)\b")),
        ["temperature"] = ("the processor's temperature", "degrees", new(@"\b(?:temp(?:erature)?|heat|degrees|hot)\b")),
        ["cpu"] = ("the processor", "percent", new(@"\b(?:cpu|processor)\b")),
        ["disk"] = ("the disk", "percent", new(@"\b(?:disk|storage|drive|ssd)\b")),
    };

    public string Say => $"{Metrics[Metric].Name} {(Below ? "below" : "above")} {Value.ToString("0.#", CultureInfo.InvariantCulture)} {Metrics[Metric].Unit} on {DeviceName}";

    public static double? Read(string metric, DeviceReading r) => metric switch
    {
        "memory" => r.MemPercent, "cpu" => r.CpuPercent, "temperature" => r.CpuTempC, "gpu" => r.Gpu?.Percent, "gpu_temperature" => r.Gpu?.TempC,
        "vram" => r.Gpu is { VramUsedGb: { } u, VramTotalGb: > 0 and { } t } ? 100 * u / t : null, "swap" => r is { SwapUsedGb: { } su, SwapTotalGb: > 0 and { } st } ? 100 * su / st : null,
        "disk" => r.MainDisk is { TotalGb: > 0 } d ? 100 * (1 - d.FreeGb / d.TotalGb) : null, _ => null,
    };
}

/// <summary>His own alerts against each reading: it has to last, it's told once, and again only after it was fine for a while.</summary>
public sealed class RuleWatch(Agenda agenda)
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(1);
    private readonly Dictionary<string, (DateTime Since, DateTime Last)> _over = [];

    /// <summary>What to tell now. Only call <see cref="Told"/> once it really went out: during quiet hours it waits.</summary>
    public IReadOnlyList<(AgendaItem Item, double Value, bool Over)> Look(DeviceAnswer a, DateTime now)
    {
        var tell = new List<(AgendaItem, double, bool)>();
        foreach (var i in agenda.Items.Where(i => i is { Kind: AgendaItem.Watch, Paused: false, Rule: not null } && i.Rule.Device == a.Device.Id))
        {
            var rule = i.Rule!;
            if (a.Reading is not { } r || WatchRule.Read(rule.Metric, r) is not { } v) { if (_over.TryGetValue(i.Id, out var old) && now - old.Last > TimeSpan.FromMinutes(5)) _over.Remove(i.Id); continue; }
            // Told already: it has to come clearly back before it counts as over, so it doesn't flicker.
            var slack = i.Told ? rule.Below ? 4 : -4 : 0;
            if (rule.Below ? v < rule.Value + slack : v > rule.Value + slack)
            {
                var since = _over.TryGetValue(i.Id, out var o) && now - o.Last < TimeSpan.FromMinutes(5) ? o.Since : now;
                _over[i.Id] = (since, now);
                if (!i.Told && now - since >= TimeSpan.FromMinutes(rule.Minutes) && !(now - i.LastRun < Cooldown)) tell.Add((i, v, true));
            }
            else { _over.Remove(i.Id); if (i.Told) tell.Add((i, v, false)); }
        }
        return tell;
    }

    public void Told(AgendaItem item, bool over, DateTime now) => agenda.Edit(item.Id, i => { i.Told = over; i.LastOk = !over; if (over) i.LastRun = now; });

    public static string Say(WatchRule r, double value, bool over)
    {
        var (name, unit, _) = WatchRule.Metrics[r.Metric];
        var v = value.ToString("0", CultureInfo.InvariantCulture);
        return over ? $"{char.ToUpperInvariant(name[0])}{name[1..]} on {r.DeviceName} has been {(r.Below ? "below" : "above")} {r.Value:0.#} {unit} for {r.Minutes} minute{(r.Minutes == 1 ? "" : "s")}: it's at {v} {unit} now."
            : $"{char.ToUpperInvariant(name[0])}{name[1..]} on {r.DeviceName} is back at {v} {unit}.";
    }
}

/// <summary>One run of something automatic: what it was, how it went, and the beginning of what it said.</summary>
/// <param name="Kind">schedule, alert, briefing, workflow or notice.</param>
public sealed record AutomationRun(DateTime At, string Id, string Name, string Kind, bool Ok, string Said, double Seconds = 0);

/// <summary>data/automation-log.json: the last 300 runs.</summary>
public sealed class RunLog(string? file = null)
{
    public const int Keep = 300;
    private readonly Lock _lock = new();
    private readonly List<AutomationRun> _all = Stored.Read<List<AutomationRun>>(file) ?? [];

    public IReadOnlyList<AutomationRun> All { get { lock (_lock) return _all.ToList(); } }

    public void Add(AutomationRun run)
    {
        lock (_lock)
        {
            _all.Add(run with { Said = run.Said.Length > 240 ? run.Said[..240] + "…" : run.Said });
            if (_all.Count > Keep) _all.RemoveRange(0, _all.Count - Keep);
            try { Stored.Write(file, _all); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>What failed again and again: the same thing at least three times in a row, the last time within a day.</summary>
    public IReadOnlyList<(string Name, int Times, string Said)> Failing(DateTime now) => All.Where(r => r.Kind is "schedule" or "workflow" or "briefing").GroupBy(r => r.Name)
        .Select(g => (g.Key, Runs: g.Reverse().TakeWhile(r => !r.Ok).ToList())).Where(g => g.Runs.Count >= 3 && now - g.Runs[0].At < TimeSpan.FromDays(1)).Select(g => (g.Key, g.Runs.Count, g.Runs[0].Said)).ToList();
}

/// <summary>
/// His automations, by talking: "notify me if RAM stays above 85 percent", "show me my automations", "pause the server health check", "stop
/// sending that notification", "did any automation fail?". What they can do is only what he can ask for by rule: nothing here runs code.
/// </summary>
public sealed partial class AutomationTalk(Agenda agenda, AgendaTalk talk, RunLog runs, DeviceRegistry registry, DeviceTalk machines, PrefsBook prefs)
{
    /// <summary>Carries out one of them now ("run it now"); wired up by the server.</summary>
    public Action<AgendaItem>? RunNow { get; set; }
    /// <summary>The last notification that came from the watch on his servers: its incident's key and title.</summary>
    public Func<DateTime, (string Key, string Title)?>? LastIncident { get; set; }
    /// <summary>The last notification that wasn't an incident: one of his automations by its id, or a kind of <see cref="Prefs.Kinds"/>.</summary>
    private (string Id, DateTime At)? _sent;
    public void Sent(string id, DateTime now) => _sent = (id, now);
    /// <summary>After a restart: from the history.</summary>
    private (string Id, DateTime At)? LastSent() => _sent ?? (runs.All.LastOrDefault(r => r.Kind == "notice" ? Prefs.Kinds.ContainsKey(r.Id) : r.Kind == "alert" || r.Kind is "schedule" or "briefing" && agenda.Find(r.Id) is { OnlyProblems: false }) is { } r ? (r.Id, r.At) : null);

    private static readonly AgendaReply Only = new("Only the owner can change my automations. Ask me from your phone, or record your voice with jarvis enroll.", false);

    /// <summary>A look at his servers as a whole.</summary>
    public static bool AsksHealth(string request) => Health().IsMatch(Words.Plain(request));
    /// <summary>Something whose answer can be "it's fine": then only trouble is worth a notification.</summary>
    public static bool Judges(string request) => AsksHealth(request) || Site().IsMatch(Words.Plain(request));
    /// <summary>What Judges says about an answer: whether it means trouble.</summary>
    public static bool Trouble(string request, string reply, string? problem) => problem is not null || Site().IsMatch(Words.Plain(request)) && !Regex.IsMatch(reply, @"\bis up\b");
    public static bool Creates(string request) => When().IsMatch(Words.Plain(request));

    public AgendaReply? Handle(string request, bool his, DateTime now)
    {
        var t = Words.Plain(request);
        if (When().Match(t) is { Success: true } when) return Alert(when.Groups["x"].Value, request, his, now);
        if (Listing().IsMatch(t)) return his ? new(List(now)) : Only;
        if (History().IsMatch(t)) return his ? new(Past(t, now)) : Only;

        if (Regex.IsMatch(t, @"^(?:tell|notify) me (?:every time|each time|always)$|^(?:tell|notify) me only (?:when|if) (?:something(?:'s| is) wrong|there(?:'s| is) (?:a problem|trouble)|it fails)$|^only (?:tell|notify) me (?:when|if) (?:something(?:'s| is) wrong|there(?:'s| is) (?:a problem|trouble))$") && talk.Last(now) is { Kind: AgendaItem.Do } about)
        {
            if (!his) return Only;
            var only = t.Contains("only");
            agenda.Edit(about.Id, i => i.OnlyProblems = only);
            return new(only ? $"I'll only notify you about \"{about.Text}\" when something is wrong." : $"I'll send you every result of \"{about.Text}\".");
        }

        if (StopThat().IsMatch(t))
        {
            if (!his) return Only;
            // What came last: his own automation, or the watch on his servers.
            var last = LastSent() is { } s && now - s.At < TimeSpan.FromHours(24) ? s : ((string Id, DateTime At)?)null;
            var kind = last is { } k && Prefs.Kinds.ContainsKey(k.Id) ? k.Id : null;
            var mine = talk.Last(now) is { Automatic: true } said ? said : last is { } its && kind is null ? agenda.Find(its.Id) : null;
            if (talk.Last(now) is null && LastIncident?.Invoke(now) is { } server && (mine is null && kind is null || last!.Value.At < LastAt(now)))
            {
                prefs.Edit(p => { if (!p.Hushed.Contains(server.Key)) p.Hushed.Add(server.Key); });
                return new($"I won't send \"{server.Title}\" again unless it gets critical. It's still written down. Say \"resume all alerts\" to undo this.");
            }
            if (mine is not null) return Pause(mine, true, now);
            if (kind is not null)
            {
                prefs.Edit(p => p.On[kind] = false);
                return new($"Off: no more notifications about {kind}. Say \"turn on {kind}\" to have them back.");
            }
            // Never on to the model: it would guess at something to stop.
            return Regex.IsMatch(t, @"\b(?:notifications?|alerts?)\b") ? new("I haven't sent you one in the last day. Say \"show me my automations\", and then which one to pause.", false) : null;
        }
        if (Regex.IsMatch(t, @"^(?:resume|turn on|enable|unmute|bring back) (?:all )?(?:the |my )?(?:silenced |server )?(?:alerts|notifications)(?: again)?$") && prefs.Now.Hushed.Count > 0)
        {
            if (!his) return Only;
            prefs.Edit(p => p.Hushed.Clear());
            return t.Contains("notifications") ? null : new("All server alerts are on again.");
        }

        if (Manage().Match(t) is { Success: true } m) return Manage_(m, his, now);
        if (Limit().Match(t) is { Success: true } l && Match(l.Groups["x"].Value, now, onlyRules: true) is { Rule: { } rule } alert)
        {
            if (!his) return Only;
            var n = double.Parse(l.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (n is < 1 or > 120) return new("Say a number from 1 to 120.", false);
            agenda.Edit(alert.Id, i => { i.Rule!.Value = n; i.Told = false; });
            talk.About(alert, now);
            return new($"Changed: I'll tell you about {agenda.Find(alert.Id)!.Rule!.Say}, when it lasts {Minutes(rule.Minutes)}.");
        }
        return null;
    }

    private DateTime LastAt(DateTime now) => LastIncidentAt?.Invoke() ?? DateTime.MinValue;
    public Func<DateTime?>? LastIncidentAt { get; set; }

    private static string Minutes(int n) => n == 1 ? "a minute" : n == 60 ? "an hour" : n % 60 == 0 ? $"{n / 60} hours" : $"{n} minutes";

    private AgendaReply? Alert(string x, string request, bool his, DateTime now)
    {
        // "Notify me if github.com goes down": the approved website check, every quarter of an hour.
        if (!Regex.IsMatch(x, @"\d") && Regex.IsMatch(request, @"\b(?:tell|let) me\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(x, @"\b(?:down|offline|unreachable|stops?|fails?|crash\w*|breaks?)\b")) return null; // "tell me if the server is hot" is a question for now
        if (Regex.Match(x, @"^(?:the (?:website|site) )?(?<s>(?:https?://)?[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}(?:/\S*)?) (?:goes|is|gets|stops|becomes)\b.*\b(?:down|offline|unreachable|responding|answering|working|available)$") is { Success: true } site)
        {
            if (!his) return Only;
            var text = $"is {site.Groups["s"].Value} up";
            if (agenda.Items.FirstOrDefault(i => i.Kind == AgendaItem.Do && i.Text == text) is { } there) { talk.About(there, now); return new($"I already check {site.Groups["s"].Value}, {there.Every?.Say(there.Due)}{(there.Paused ? ", but it's paused" : "")}."); }
            var item = agenda.Add(AgendaItem.Do, text, now.AddMinutes(1), new Repeat(15));
            agenda.Edit(item.Id, i => i.OnlyProblems = true);
            talk.About(item, now);
            return new($"I'll check {site.Groups["s"].Value} every 15 minutes, and tell you when it's down and when it's back.");
        }
        var metric = WatchRule.Metrics.FirstOrDefault(k => k.Value.Words.IsMatch(x)).Key;
        var number = Regex.Match(x, @"\b(?<d>above|over|exceeds?|higher than|more than|greater than|past|reach(?:es)?|hits?|goes to|gets to|below|under|less than|lower than|drops? to)\s+(?<n>\d{1,3}(?:\.\d+)?)\s*(?<u>%|percent|degrees|°|c\b)?");
        if (metric is null || !number.Success)
        {
            if (Regex.IsMatch(x, @"\b(?:servers?|services?|containers?|something|anything|website|project)\b.*\b(?:goes? down|is down|stops?|fails?|crash(?:es)?|goes wrong|breaks?|offline|restarts?)\b")) return new("I already watch that: when a server, a service or a container goes down on your machines, your phone hears it.");
            return metric is null ? null : new($"From what number on? Say, for example: notify me if {WatchRule.Metrics[metric].Name} stays above {(WatchRule.Metrics[metric].Unit == "degrees" ? 80 : 85)}.", false);
        }
        if (!his) return Only;
        var value = double.Parse(number.Groups["n"].Value, CultureInfo.InvariantCulture);
        if (value is < 1 or > 120 || WatchRule.Metrics[metric].Unit == "percent" && value >= 100) return new($"{value:0.#} isn't something {WatchRule.Metrics[metric].Name} can pass.", false);
        var lasting = Regex.Match(x, @"\bfor (?:more than |at least |over )?(?<n>\w+(?: few)?) (?<u>minutes?|hours?)\b");
        var minutes = lasting.Success ? (int)TimeWords.Number(lasting.Groups["n"].Value) * (lasting.Groups["u"].Value.StartsWith('h') ? 60 : 1) : Regex.IsMatch(x, @"\b(?:stays?|remains?|keeps?|is constantly)\b") ? 10 : 3;
        if (minutes is < 1 or > 1440) return new("For how long? Between a minute and a day.", false);
        var named = machines.Named(request);
        var on = named.Count > 0 ? named : registry.Self is { } self ? [self] : registry.All.Take(1).ToList();
        var made = new List<AgendaItem>();
        foreach (var d in on)
        {
            var rule = new WatchRule { Device = d.Id, DeviceName = d.Name, Metric = metric, Value = value, Minutes = minutes, Below = Regex.IsMatch(number.Groups["d"].Value, "below|under|less|lower|drop") };
            // The same thing about the same machine again is a change, not a second alert.
            foreach (var old in agenda.Items.Where(i => i.Rule is { } r && r.Device == d.Id && r.Metric == metric && r.Below == rule.Below)) agenda.Remove(old.Id);
            made.Add(agenda.Watch(rule));
        }
        talk.About(made[0], now);
        return new($"I'll tell you when {string.Join(" or ", made.Select(i => i.Rule!.Say.Replace(" below ", " stays below ").Replace(" above ", " stays above ")))} for {Minutes(minutes)}: once, and again when it's over.{(named.Count == 0 && registry.Servers.Count > 1 ? $" Say \"on both servers\" with it to watch {string.Join(" and ", registry.Servers.Where(s => !on.Contains(s)).Select(s => s.Name))} too." : "")}");
    }

    private AgendaReply? Manage_(Match m, bool his, DateTime now)
    {
        var v = m.Groups["v"].Value;
        var x = m.Groups["x"].Value.Trim();
        var noun = m.Groups["noun"].Success;
        var pause = Regex.IsMatch(v, @"^(?:pause|stop|turn off|switch off|disable|suspend|stop sending(?: me)?)$");
        var resume = Regex.IsMatch(v, @"^(?:resume|unpause|continue|turn on|switch on|enable|restart|reactivate)$");
        var run = Regex.IsMatch(v, "^(?:run|start|test|try)$");
        // "Turn off my briefings" takes them all off the agenda, and "turn off all notifications" is about the watch on his servers.
        if (Regex.IsMatch(x, @"\bbrief") && !Regex.IsMatch(v, "^(?:pause|suspend|resume|unpause|continue|reactivate|enable|turn on|switch on|run|start|test|try|restart)$")) return null;
        if (Regex.IsMatch(x, @"^(?:all|every)(?: (?:of )?(?:my|the))?$") && m.Groups["noun"].Value.StartsWith("automation", StringComparison.Ordinal) || Regex.IsMatch(x, "^(?:all (?:of )?(?:my|the) |all )?automations$"))
        {
            if (run) return null;
            if (!his) return Only;
            var all = agenda.Items.Where(i => i.Automatic && (pause ? !i.Paused : !resume || i.Paused)).ToList();
            if (all.Count == 0) return new(resume ? "None of your automations is paused." : "You have no automations running.");
            foreach (var i in all) { if (pause || resume) agenda.Pause(i.Id, pause, now); else agenda.Remove(i.Id); }
            return new($"{(pause ? "Paused" : resume ? "Going again" : "Deleted")}: {string.Join("; ", all.Take(6).Select(Name))}{(all.Count > 6 ? $"; and {all.Count - 6} more" : "")}.");
        }
        var it = Regex.IsMatch(x, "^(?:it|that|this|that one|this one|the last one|that|the|this)$");
        if (it && v is "stop" or "start" or "continue" && !noun) return null; // "stop it" means stop
        // Without "alert", "check", "automation"… only what can't be anything else: "pause the music" and "start Firefox" are for the desktop.
        if (!it && !noun && (run || !Regex.IsMatch(x, @"\b(?:briefings?|brief|summary|health|research|weather|news|automations?|checking)\b|\.[a-z]{2,}\b"))) return null;
        var item = it ? talk.Last(now) is { Automatic: true } l ? l : noun && LastSent() is { } s ? agenda.Find(s.Id) : null : Match(x, now);
        if (item is null) return noun && !it && Regex.IsMatch(m.Groups["noun"].Value, "^(?:automation|alert)s?$") ? new($"I have no automation about {x}. Say \"show me my automations\" to hear them.", false) : null;
        // A reminder is cancelled where reminders are; this is for what comes back by itself.
        if (!pause && !resume && !run && item.Kind == AgendaItem.Remind) return null;
        if (!his) return Only;
        talk.About(item, now);
        if (run)
        {
            if (item.Kind != AgendaItem.Do || RunNow is null) return item.Kind == AgendaItem.Do ? null : new("That one waits for something to happen, so there's nothing to run.", false);
            RunNow(item);
            return new($"Running \"{Name(item)}\" now. The result comes to your phone.");
        }
        if (pause || resume) return Pause(item, pause, now);
        agenda.Remove(item.Id);
        return new($"Deleted: {Name(item)}.");
    }

    private AgendaReply Pause(AgendaItem item, bool pause, DateTime now)
    {
        if (!agenda.Pause(item.Id, pause, now)) return new("That one is gone already.", false);
        talk.About(item, now);
        return new(pause ? $"Paused: {Name(item)}. It stays quiet until you say \"resume {Short(item)}\"." : $"Going again: {Name(item)}{(item.Every is { } e ? $", {e.Say(agenda.Find(item.Id)!.Due)}" : "")}.");
    }

    private static string Short(AgendaItem i) => i.Rule is { } r ? $"the {Regex.Replace(WatchRule.Metrics[r.Metric].Name, "^the ", "")} alert" : i.Text.StartsWith("is ", StringComparison.Ordinal) ? "the website check" : $"the {Regex.Replace(i.Text, @"^(?:check|give me|tell me|show me|read me) (?:your |my |the )?", "")}";
    public static string Name(AgendaItem i) => i.Rule?.Say is { } s ? $"alert for {s}" : i.Kind == AgendaItem.Remind ? $"reminder: {i.Text}" : i.Text;
    /// <summary>With when it comes, for lists and the dashboard.</summary>
    public static string When_(AgendaItem i) => i.Rule is { } r ? $"when it lasts {Minutes(r.Minutes)}" : $"{i.Every?.Say(i.Due) ?? TimeWords.Say(i.Due, DateTime.Now)}{(i.OnlyProblems ? ", told only when something is wrong" : "")}";

    private AgendaItem? Match(string x, DateTime now, bool onlyRules = false)
    {
        var all = agenda.Items.Where(i => i.Automatic && (!onlyRules || i.Rule is not null)).ToList();
        if (Regex.IsMatch(x, "^(?:it|that|this|that one)$")) return talk.Last(now) is { Automatic: true } l && (!onlyRules || l.Rule is not null) ? l : null;
        var metric = WatchRule.Metrics.FirstOrDefault(k => k.Value.Words.IsMatch(x)).Key;
        if (metric is not null && all.Where(i => i.Rule?.Metric == metric).ToList() is { Count: > 0 } rules) return rules.FirstOrDefault(i => machines.Named(x).Any(d => d.Id == i.Rule!.Device)) ?? rules[0];
        var words = Regex.Matches(x.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}").Select(w => w.Value).Except(["the", "my", "your", "about", "to", "of", "for", "that", "automation", "automatic", "scheduled", "daily", "hourly", "every", "day", "alert", "notification", "report", "check", "me", "and"]).ToList();
        if (words.Count == 0) return null;
        return all.Select(i => (i, Text: $"{Name(i)} {(i.Text.StartsWith("is ", StringComparison.Ordinal) ? "website site" : "")} {(AsksHealth(i.Text) ? "server health" : "")}", i.Paused)).Select(p => (p.i, p.Paused, Hits: words.Count(w => p.Text.Contains(w.Length > 4 && w.EndsWith('s') ? w[..^1] : w, StringComparison.OrdinalIgnoreCase))))
            .Where(p => p.Hits * 3 >= words.Count * 2).OrderByDescending(p => p.Hits).Select(p => p.i).FirstOrDefault();
    }

    private string List(DateTime now)
    {
        var all = agenda.Items.Where(i => i.Automatic).ToList();
        if (all.Count == 0) return "You have no automations yet. Say, for example: every morning at 8 give me my briefing; or: notify me if RAM stays above 85 percent.";
        var (on, off) = (all.Where(i => !i.Paused).ToList(), all.Where(i => i.Paused).ToList());
        if (all.Count == 1) talk.About(all[0], now);
        return $"{(on.Count == 0 ? "None are active" : on.Count == 1 ? "One is active" : $"{on.Count} are active")}{(on.Count > 0 ? ": " + string.Join("; ", on.Take(10).Select(i => $"{Name(i)}, {When_(i)}")) : "")}.{(off.Count > 0 ? $" Paused: {string.Join("; ", off.Take(6).Select(Name))}." : "")}";
    }

    private string Past(string t, DateTime now)
    {
        var from = t.Contains("week") ? now.AddDays(-7) : t.Contains("yesterday") ? now.Date.AddDays(-1) : t.Contains("today") ? now.Date : now.AddDays(-1);
        var all = runs.All.Where(r => r.At >= from && r.Kind != "notice").ToList();
        var bad = all.Where(r => !r.Ok && r.Kind != "alert").ToList();
        var span = t.Contains("week") ? "in the last 7 days" : t.Contains("yesterday") ? "since yesterday" : t.Contains("today") ? "today" : "in the last 24 hours";
        if (Failed().IsMatch(t)) return bad.Count == 0 ? $"Nothing failed {span}{(all.Count > 0 ? $", out of {all.Count} run{(all.Count == 1 ? "" : "s")}" : "")}." : $"{bad.Count} of {all.Count} failed {span}: {string.Join("; ", bad.TakeLast(4).Select(r => $"{r.Name}, {TimeWords.Clock(r.At)}: {r.Said.TrimEnd('.')}"))}.";
        return all.Count == 0 ? $"Nothing ran {span}." : $"{all.Count} run{(all.Count == 1 ? "" : "s")} {span}, {(bad.Count == 0 ? "none failed" : $"{bad.Count} failed")}. The last: {string.Join("; ", all.TakeLast(5).Reverse().Select(r => $"{r.Name}, {TimeWords.Clock(r.At)}, {(r.Ok ? "fine" : r.Kind == "alert" ? "alerted" : "failed")}"))}.";
    }

    [GeneratedRegex(@"^(?:please )?(?:notify|alert|tell|warn|message|let|ping|text) me (?:know )?(?:on my (?:phone|iphone) )?(?:if|when(?:ever)?|once|as soon as|every time) (?:the |my |your )?(?<x>.+)$")]
    private static partial Regex When();
    [GeneratedRegex(@"^(?:(?:show|list|tell|read|give) (?:me )?)?(?:what (?:are |of )?|which (?:are |of )?|what's |what is )?(?:all )?(?:of )?(?:my |the )?(?:(?:active|paused|running|scheduled|current|own) ?)*(?<!your )automations(?: (?:are|is|do i have|i have)(?: (?:active|paused|running|on|scheduled|set up))?)?$")]
    private static partial Regex Listing();
    [GeneratedRegex(@"^(?:(?:show me |what's |tell me |read me )?(?:the |my |your )?(?:automation|workflow|execution|run) (?:history|log|results?|runs)|what (?:did|have) (?:my|your|the) automations (?:do|done|run)|(?:did|have|has) (?:any|some|all|my)(?: of)?(?: my| the)? (?:automations?|workflows?|scheduled \w+)\b.*|(?:which|what|any|show me|list)(?: me)?(?: my| the)? (?:failed )?(?:automations?|workflows?)(?: that)? (?:failed|have failed|broke|went wrong)|(?:show me |list |any )?(?:the |my )?failed (?:automations|workflows))(?: (?:today|yesterday|this week|lately|recently))?$")]
    private static partial Regex History();
    [GeneratedRegex(@"\b(?:fail\w*|broke|wrong|problems?|errors?)\b")]
    private static partial Regex Failed();
    [GeneratedRegex(@"^(?:stop|quit|don't|do not|no more) (?:sending|send|giving|give|showing|show|telling|tell)?(?: me)? ?(?:that|this|those|these|such) (?:notifications?|alerts?|messages?|reports?|updates?|again)(?: again| anymore| any more)?$|^(?:stop|don't) (?:notifying|alerting|telling|notify|alert|tell) me about (?:that|this|it)(?: again| anymore)?$|^(?:mute|silence|turn off|switch off|disable) (?:that|this) (?:notification|alert)$")]
    private static partial Regex StopThat();
    [GeneratedRegex(@"^(?<v>pause|stop sending(?: me)?|stop|resume|unpause|continue|restart|reactivate|delete|remove|cancel|turn off|turn on|switch off|switch on|disable|enable|suspend|run|start|test|try) (?:the |my |that |this )?(?<x>.+?)(?: (?<noun>automations?|alerts?|notifications?|schedules?|checks?|reports?|warnings?))?(?: now| again| for now)?$")]
    private static partial Regex Manage();
    [GeneratedRegex(@"^(?:change|set|raise|lower|move|make) (?:the |my )?(?<x>.+?)(?: (?:alert|notification|warning|limit|threshold|automation))*(?: (?:limit|threshold))? (?:to|at) (?<n>\d{1,3}(?:\.\d+)?) ?(?:%|percent|degrees)?$")]
    private static partial Regex Limit();
    [GeneratedRegex(@"^(?:(?:check|report|run|do|give me|show me|tell me)(?: on)? )?(?:a |the |your |my |this |our )?(?:own )?(?:servers?(?:'s?)? (?:health|status|condition)(?: check| report)?|health check|health of (?:the|your|my) servers?)$")]
    private static partial Regex Health();
    [GeneratedRegex(@"^(?:is|check|check if|check whether) (?:the (?:website|site) )?(?:https?://)?[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}(?:/\S*)?(?: (?:is )?(?:up|down|online|working))?$")]
    private static partial Regex Site();
}
