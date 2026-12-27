using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Assistant;
using Jarvis.Core.Schedule;
using Jarvis.Core.Automations;
using Jarvis.Core.Devices;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// What JARVIS does without being spoken to: reminders and timers, scheduled requests, the briefings, and advice when something needs
/// looking after. A look at the clock every few seconds; the model isn't involved.
/// </summary>
internal sealed class Assistant(Agenda agenda, AgendaTalk talk, AutomationDialog automations, Watcher watcher, Incidents incidents, DeviceRegistry registry,
    RecallTalk recall, RoomVoice voice, string owner, PrefsBook prefs, TaskBook tasks, TaskTalk taskTalk, RunLog runs, AutomationTalk managed, ResearchTalk research, Accounts accounts, AccountsTalk accountsTalk,
    Jarvis.Core.Chat.LongTermMemory memory, Jarvis.Core.Chat.ConversationHistory history, Usual usual) : IDisposable
{
    private readonly RuleWatch _rules = new(agenda);
    /// <summary>What runs now belongs to something scheduled: that has its own line in the history.</summary>
    private readonly AsyncLocal<bool> _scheduled = new();
    /// <summary>What runs now is one of the checks after an update: it doesn't belong in his history. One request at a time.</summary>
    public bool Checking { get; set; }
    private DateTime _lookedAt;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Carries out a request as if he had said it; wired up by the server.</summary>
    public Func<string, bool, CancellationToken, Task<TurnResult>>? Do { get; set; }
    public Func<string, bool>? Runnable { get; set; }

    public void Start()
    {
        Log.Write($"Agenda: {agenda.Items.Count} entries; the next is {(agenda.Items.FirstOrDefault() is { } next ? $"\"{ServerBrain.Loggable(next.Text)}\", {TimeWords.Say(next.Due, DateTime.Now)}" : "nothing")}.");
        automations.Ran = (w, ok, said, took) => { if (!Checking && (!ok || !_scheduled.Value)) runs.Add(new(DateTime.Now, w.Id, w.Name, "workflow", ok, said, Math.Round(took.TotalSeconds, 1))); };
        agenda.Missed = i => runs.Add(new(i.Due, i.Id, i.Text, "schedule", false, "Skipped: the server was off at that time."));
        watcher.Seen = SeenAsync;
        watcher.Hushed = i => prefs.Now.Hushed.Contains(i.Key);
        _ = Task.Run(LoopAsync);
    }

    /// <summary>For the dashboard: only numbers, never what they're about.</summary>
    public System.Text.Json.Nodes.JsonObject Counts()
    {
        var now = DateTime.Now;
        var week = runs.All.Where(r => r.Kind is not ("notice" or "alert") && now - r.At < TimeSpan.FromDays(7)).ToList();
        var open = tasks.Open(now);
        return new()
        {
            ["active"] = agenda.Items.Count(i => i is { Automatic: true, Paused: false }), ["paused"] = agenda.Items.Count(i => i is { Automatic: true, Paused: true }),
            ["reminders"] = agenda.Items.Count(i => i is { Kind: not AgendaItem.Watch, Paused: false } && i.Due < now.AddDays(7)),
            ["tasks"] = open.Count, ["overdue"] = open.Count(t => t.Overdue(now)), ["runs"] = week.Count, ["failed"] = week.Count(r => !r.Ok),
        };
    }

    public void RunNow(AgendaItem item) => _ = Task.Run(() => SafelyAsync(() => FireAsync(item, TimeSpan.Zero, DateTime.Now, asked: true)));

    /// <summary>His own alerts, and what's far from usual, from each reading.</summary>
    private async Task SeenAsync(DeviceAnswer a, DateTime now)
    {
        var muted = incidents.MutedUntil(now) is not null;
        foreach (var (item, value, over) in _rules.Look(a, now))
        {
            // At night and while muted it waits: it's told afterwards if it's still so. That it's over isn't worth waiting for.
            if (muted || prefs.Now.Quiet(now)) { if (!over) _rules.Told(item, false, now); continue; }
            var say = RuleWatch.Say(item.Rule!, value, over);
            _rules.Told(item, over, now);
            managed.Sent(item.Id, now);
            runs.Add(new(now, item.Id, AutomationTalk.Name(item), "alert", !over, say));
            Log.Write($"Alert: {say}");
            await watcher.NotifyAsync(over ? $"{(item.Rule!.Below ? "Low" : "High")} on {item.Rule.DeviceName}" : $"Back to normal on {item.Rule!.DeviceName}", say, "alert-" + item.Id, over, _stop.Token).ConfigureAwait(false);
        }
        foreach (var n in usual.Look(a, incidents.OpenNow.Any(i => i.Device == a.Device.Id), now)) await TellAsync(n, now).ConfigureAwait(false);
    }

    /// <summary>Something he didn't ask for: only as often, and at such hours, as he wants.</summary>
    private async Task TellAsync(Nudge n, DateTime now)
    {
        if (!watcher.Reaches || !Tact.Now(n, prefs.Now, agenda, incidents.MutedUntil(now) is not null, now)) return;
        runs.Add(new(now, n.Kind, n.Title, "notice", true, n.Say));
        managed.Sent(n.Kind, now);
        // The push service wants a short name of plain letters, the same for the same thing.
        var topic = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(n.Key)))[..20].ToLowerInvariant();
        await watcher.NotifyAsync(n.Title, n.Say, topic, n.Urgent, _stop.Token, n.Kind switch { Prefs.Deadlines or Prefs.Moved => "deadlines", Prefs.Mail => "email", Prefs.Meetings => "calendar", Prefs.HeadsUp or Prefs.Nudges => "reminders", _ => "servers" }).ConfigureAwait(false);
    }

    private async Task LookAheadAsync(DateTime now)
    {
        var course = accounts.Canvas ? await accounts.CourseworkAsync(_stop.Token).ConfigureAwait(false) ?? [] : [];
        // An assignment with only a date is due at the end of that day.
        var due = course.Where(c => c.Assignment).Select(c => (c.Id, Title: c.Course.Length > 0 ? $"{c.Title} for {c.Course.Replace('_', ' ')}" : c.Title, Due: c.AllDay ? c.At.Date.AddDays(1).AddMinutes(-1) : c.At)).ToList();
        foreach (var n in await ComingAsync(now).ConfigureAwait(false)) await TellAsync(n, now).ConfigureAwait(false);
        foreach (var n in Heads.Due(tasks, agenda, due, now).Concat(Heads.Failing(incidents.All, runs, Name, prefs.Now.Hushed, now)).ToList()) await TellAsync(n, now).ConfigureAwait(false);
    }

    private DateTime _mailAt, _calendarAt;
    private IReadOnlyList<CalItem> _soon = [];

    /// <summary>Important new email, looked for every five minutes, and what's about to start. Only of accounts he wants to hear about; each once.</summary>
    private async Task<IReadOnlyList<Nudge>> ComingAsync(DateTime now)
    {
        var some = new List<Nudge>();
        var loud = accounts.All.Where(a => a.Notify).ToList();
        if (prefs.Now.Wants(Prefs.Mail) && loud.Exists(a => a.Provider != "feed") && now - _mailAt >= TimeSpan.FromMinutes(5))
        {
            _mailAt = now;
            foreach (var a in loud.Where(a => a.Provider != "feed"))
                foreach (var m in (await accounts.ListAsync(new(a.Id, Unread: true, Important: true, Most: 5), _stop.Token).ConfigureAwait(false)).Items.Where(m => now - m.At < TimeSpan.FromHours(1)))
                    some.Add(new($"mail-{a.Id}-{m.Id}", Prefs.Mail, $"{m.From}{(loud.Count > 1 ? $" ({a.Name})" : "")}", m.Subject.Length > 0 ? m.Subject : m.Snippet, TimeSpan.FromDays(59)));
        }
        if (!prefs.Now.Wants(Prefs.Meetings) || !accounts.Google && !accounts.Canvas) return some;
        if (now - _calendarAt >= TimeSpan.FromMinutes(10)) { _calendarAt = now; _soon = (await accounts.ItemsAsync(now, now.AddHours(2), _stop.Token).ConfigureAwait(false)) ?? _soon; }
        some.AddRange(_soon.Where(i => !i.AllDay && !i.Assignment && i.Start > now && i.Start - now <= TimeSpan.FromMinutes(15) && accounts.All.All(a => a.Notify || !i.Calendar.StartsWith(a.Id + "/", StringComparison.Ordinal)))
            .Select(i => new Nudge($"cal-{i.Id}-{i.Start:MMddHHmm}", Prefs.Meetings, i.Title, $"Starts at {TimeWords.Clock(i.Start)}{(i.Place.Length > 0 ? $", {i.Place}" : "")}.", TimeSpan.FromDays(59), Urgent: true)));
        return some;
    }

    public void DeadlineMoved(CourseItem i, DateTime was)
    {
        var now = DateTime.Now;
        _ = Task.Run(() => SafelyAsync(() => TellAsync(new($"moved-{i.Id}-{i.At:yyyyMMddHHmm}", Prefs.Moved, $"Deadline moved: {i.Title}", $"It's due {TimeWords.Say(i.At, now)} now; before, {TimeWords.Say(was, now)}.{(i.Course.Length > 0 ? $" {i.Course.Replace('_', ' ')}." : "")}", TimeSpan.FromDays(59)), now)));
    }

    private string Name(string id) => registry.Find(id)?.Name ?? id;

    /// <summary>In his quiet hours only the phone is told, except for what he set for that very moment.</summary>
    private bool Night(DateTime now) => prefs.Now.Quiet(now);

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.Now;
                foreach (var (item, late) in agenda.TakeDue(now)) _ = Task.Run(() => SafelyAsync(() => FireAsync(item, late, now)));
                if (now - _lookedAt >= TimeSpan.FromMinutes(1) || now < _lookedAt) { _lookedAt = now; _ = Task.Run(() => SafelyAsync(() => LookAheadAsync(now))); }
                if (now.Hour == 11 && !prefs.Now.Quiet(now) && agenda.Proactive && agenda.FirstIn("upkeep-day", TimeSpan.FromHours(20), now)) await SafelyAsync(() => LookAfterAsync(now)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Agenda: {ex.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task SafelyAsync(Func<Task> what)
    {
        try { await what().ConfigureAwait(false); }
        catch (Exception ex) { Log.Write($"Assistant: that failed ({ex.GetType().Name}: {ex.Message})."); }
    }

    private async Task FireAsync(AgendaItem item, TimeSpan late, DateTime now, bool asked = false)
    {
        var ct = _stop.Token;
        if (item.Kind == AgendaItem.Do)
        {
            Log.Write($"Scheduled: \"{ServerBrain.Loggable(item.Text)}\"");
            _scheduled.Value = true;
            var clock = Stopwatch.StartNew();
            var often = item.Every is { Minutes: > 0 and < 1440 };
            var done = await Do!(item.Text, agenda.Aloud && !Night(now) && !item.OnlyProblems, ct).ConfigureAwait(false);
            var brief = done.Act == Core.Server.ServerAct.Briefing;
            var trouble = item.OnlyProblems && AutomationTalk.Trouble(item.Text, done.Reply, done.Problem);
            runs.Add(new(now, item.Id, item.Text, item.OnlyProblems && trouble ? "alert" : brief ? "briefing" : "schedule", item.OnlyProblems ? !trouble : done.Problem is null, done.Private ? "(private)" : done.Reply, Math.Round(clock.Elapsed.TotalSeconds, 1)));
            agenda.Edit(item.Id, i => { i.LastRun = now; i.LastOk = item.OnlyProblems ? !trouble : done.Problem is null; });
            var title = brief ? $"{char.ToUpperInvariant(item.Text[0])}{item.Text[1..]}" : done.Problem is null ? $"Jarvis: {item.Text}" : $"Not done: {item.Text}";
            if (!asked)
            {
                // What comes several times a day keeps quiet at night; trouble that's still there is told afterwards.
                if (often && (prefs.Now.Quiet(now) || incidents.MutedUntil(now) is not null)) return;
                if (item.OnlyProblems)
                {
                    if (trouble == (agenda.Find(item.Id)?.Told == true)) return;
                    agenda.Edit(item.Id, i => i.Told = trouble);
                    title = trouble ? $"Problem: {item.Text}" : $"Fine again: {item.Text}";
                }
            }
            managed.Sent(item.Id, DateTime.Now);
            // A desktop order that worked shows by itself; anything with something to say, or that failed, goes to the phone too.
            if (asked || done.Problem is not null || done.Act != Core.Server.ServerAct.Desktop)
                await watcher.NotifyAsync(title, done.Reply, "agenda-" + item.Id, false, ct, DayBrief.Asks(item.Text, now) is not null ? "briefings" : "automations").ConfigureAwait(false);
            return;
        }
        talk.Fired(item, now);
        var words = item.Text + (late > TimeSpan.FromMinutes(5) ? $" (it was due {TimeWords.Say(item.Due, now)}; I was off)" : "");
        var timed = item.Kind == AgendaItem.Timer || item.Text is AgendaTalk.Alarm or AgendaTalk.Wake;
        Log.Write($"Reminder: \"{ServerBrain.Loggable(item.Text)}\"");
        var told = watcher.NotifyAsync(item.Kind == AgendaItem.Timer ? "Timer" : timed ? "Alarm" : "Reminder", words, "agenda-" + item.Id, true, ct);
        if (agenda.Aloud && (timed || !Night(now)) && await voice.SayAsync(timed ? $"{owner}, {char.ToLowerInvariant(words[0])}{words[1..]}." : $"{owner}, a reminder: {words}.", ct).ConfigureAwait(false) is { } problem) Log.Write($"Voice: {problem}");
        await told.ConfigureAwait(false);
    }

    private async Task LookAfterAsync(DateTime now)
    {
        foreach (var (key, say, _) in Upkeep.Advice(await FactsAsync(_stop.Token).ConfigureAwait(false), now).Where(a => a.Urgent))
            if (agenda.FirstIn("upkeep-" + key, TimeSpan.FromDays(7), now)) await watcher.NotifyAsync("Maintenance on your server", say, "upkeep-" + key, false, _stop.Token).ConfigureAwait(false);
    }

    public async Task<string> UpkeepAsync(CancellationToken ct) => Upkeep.Say(await FactsAsync(ct).ConfigureAwait(false), DateTime.Now);

    private static async Task<UpkeepFacts> FactsAsync(CancellationToken ct)
    {
        var h = await HealthReader.ReadAsync(ct).ConfigureAwait(false);
        string? updates = null;
        try { updates = await File.ReadAllTextAsync("/var/lib/update-notifier/updates-available", ct).ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var (all, security) = Upkeep.Waiting(updates);
        return new(h.DiskFreeGb, h.DiskTotalGb, h.Uptime, File.Exists("/run/reboot-required"), all, security, await BackupAsync(ct).ConfigureAwait(false));
    }

    /// <summary>How n8n's nightly backup went, from systemd; reading that needs no rights.</summary>
    private static async Task<(DateTime, bool)?> BackupAsync(CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("systemctl", ["show", "n8n-backup.service", "-p", "Result", "-p", "ExecMainExitTimestamp", "--timestamp=unix"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = await p.StandardOutput.ReadToEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return Regex.Match(said, @"ExecMainExitTimestamp=@(\d+)") is { Success: true } at
                ? (DateTimeOffset.FromUnixTimeSeconds(long.Parse(at.Groups[1].Value, CultureInfo.InvariantCulture)).LocalDateTime, said.Contains("Result=success")) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException or IOException) { return null; }
    }

    /// <summary>This server measured now, and anything open on any of his machines. Problem: what's wrong, or null.</summary>
    public async Task<(string Say, string? Problem)> HealthAsync(CancellationToken ct)
    {
        var now = DateTime.Now;
        var health = (await HealthReader.ReadAsync(ct).ConfigureAwait(false)).Spoken();
        var wrong = Wrong();
        var fresh = Fresh(now);
        var advice = Upkeep.Advice(await FactsAsync(ct).ConfigureAwait(false), now).Where(a => a.Urgent).Select(a => a.Say).ToList();
        var say = wrong.Count > 0 ? $"{(wrong.Count == 1 ? "One thing needs" : $"{wrong.Count} things need")} attention: {string.Join("; ", wrong.Take(5))}. {health}" : fresh ? $"Everything I watch is fine. {health}" : $"{health} My watch on the other machines hasn't reported in the last 10 minutes.";
        return ($"{say}{(advice.Count > 0 ? " " + string.Join(" ", advice) : "")}", wrong.Count > 0 ? "needs attention" : null);
    }

    private bool Fresh(DateTime now) => watcher.LastRound is { } round && now - round < TimeSpan.FromMinutes(10);
    private List<string> Wrong() => incidents.OpenNow.Where(i => !i.Maintenance && i.Known.Length == 0 && i.Level > Level.Notice).OrderByDescending(i => i.Level).Select(i => Telling.Title(i, Name(i.Device))).ToList();

    /// <summary>"What's unfinished?": open tasks, paused automations, what he last talked about and looked into.</summary>
    public string Unfinished()
    {
        var now = DateTime.Now;
        var say = new List<string>();
        if (tasks.Open(now).Count > 0) say.Add(taskTalk.Summarize(now, week: true));
        var started = tasks.Open(now).Where(t => t.Steps.Any(s => s.Done)).Take(3).Select(t => $"{t.Title}, {t.Steps.Count(s => !s.Done)} left").ToList();
        if (started.Count > 0) say.Add($"Started but not finished: {string.Join("; ", started)}.");
        if (agenda.Items.Where(i => i.Paused).Select(AutomationTalk.Name).ToList() is { Count: > 0 } paused) say.Add($"Paused: {string.Join("; ", paused.Take(4))}.");
        if (research.All.LastOrDefault() is { } r && now - r.At < TimeSpan.FromDays(7)) say.Add($"The last thing I researched for you was {r.Topic}, {Telling.When(r.At, now)}.");
        var talked = history.Search("", null, now, 12).Where(t => t.Talk && now - t.At < TimeSpan.FromDays(3)).MaxBy(t => t.At);
        if (talked is not null) say.Add($"The last thing we talked about: \"{(talked.Said.Length > 90 ? talked.Said[..90] + "…" : talked.Said)}\", {Telling.When(talked.At, now)}.");
        return say.Count == 0 ? "Nothing is unfinished that I know of." : string.Join(" ", say);
    }

    /// <summary>"Any suggestions?": only from what's really there, the most pressing first.</summary>
    public async Task<string> SuggestAsync(CancellationToken ct)
    {
        var now = DateTime.Now;
        var say = new List<string>();
        var open = tasks.Open(now);
        if (open.FirstOrDefault(t => t.Overdue(now)) is { } late) say.Add($"Start with what's overdue: {TaskTalk.Describe(late, now)}.");
        else if (open.FirstOrDefault(t => t.Priority > 0 || t.Deadline < now.AddDays(2)) is { } next) say.Add($"Work on this first: {TaskTalk.Describe(next, now)}.");
        if (accounts.Canvas && AccountsTalk.Coming(await accounts.CourseworkAsync(ct).ConfigureAwait(false) ?? [], now, 4) is { Count: > 0 } due) say.Add($"Coming up on Canvas: {string.Join("; ", due.Take(2).Select(d => d.Title))}.");
        if (Wrong() is { Count: > 0 } wrong) say.Add($"Look at your servers: {wrong[0]}.");
        say.AddRange(Upkeep.Advice(await FactsAsync(ct).ConfigureAwait(false), now).Select(a => a.Say).Take(1));
        if (runs.Failing(now) is [var failing, ..]) say.Add($"\"{failing.Name}\" has failed {failing.Times} times in a row.");
        if (HabitAdvice(now, once: false) is { } habit) say.Add(habit);
        if (say.Count < 3 && Asking.Interests(memory.All().Select(f => f.Text)) is { Count: > 0 } likes) say.Add($"You told me you like {likes[now.DayOfYear % likes.Count]}: ask me for the news about it, or say \"every morning at 8 news about {likes[now.DayOfYear % likes.Count]}\".");
        if (say.Count < 3 && !agenda.Items.Any(i => i.Text == DayBrief.MorningRequest)) say.Add("You have no automatic morning briefing yet. Say \"set my morning briefing to 8\" if you'd like one.");
        return say.Count == 0 ? "Nothing pressing: no open tasks that are due, and your servers are fine." : string.Join(" ", say.Take(3));
    }

    private string? HabitAdvice(DateTime now, bool once) =>
        agenda.Proactive && Runnable is { } runnable && recall.Habit(now, runnable) is { } habit && !agenda.Items.Any(i => i.Text.Equals(habit.Request, StringComparison.OrdinalIgnoreCase)) && (!once || agenda.FirstIn("habit-" + habit.Request, TimeSpan.FromDays(30), now))
            ? $"By the way, on {habit.Days} days lately you said \"{habit.Request}\" around {TimeWords.Clock(habit.At)}. Say \"every day at {TimeWords.Clock(habit.At)} {habit.Request}\" and I'll do it by myself." : null;

    public async Task<string> BriefAsync(Brief kind, bool arabic, CancellationToken ct)
    {
        var now = DateTime.Now;
        var (evening, week) = (kind == Brief.Evening, kind == Brief.Weekly);
        var sections = prefs.Now.For(week ? "weekly" : evening ? "evening" : "morning");
        bool Has(string s) => sections.Contains(s);
        // Each on its own: one that fails or is slow doesn't take the others with it.
        async Task<T?> Try<T>(string section, Func<Task<T?>> get)
        {
            if (!Has(section)) return default;
            try { return await get().ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Log.Write($"Briefing: {section} failed ({ex.GetType().Name})."); return default; }
        }
        async Task<string?> Said(string id, Dictionary<string, object?> values) => (await automations.FetchAsync(id, values, arabic, ct).ConfigureAwait(false))?.Say;
        var weather = Try("weather", () => Said("weather", new() { ["day"] = week ? "this week" : evening ? "tomorrow" : "today" }));
        var prayer = Try("prayer times", () => Said("prayer-times", new() { ["prayer"] = evening ? "next" : "all" }));
        var news = Try("news", async () => (await automations.FetchAsync("news", new(), arabic, ct).ConfigureAwait(false))?.Titles);
        // One headline about something he said he follows, another one each day.
        var likes = Asking.Interests(memory.All().Select(f => f.Text));
        var mine = likes.Count == 0 ? Task.FromResult<string?>(null) : Try("news", async () => (await automations.FetchAsync("news", new() { ["topic"] = likes[now.DayOfYear % likes.Count] }, arabic, ct).ConfigureAwait(false))?.Titles is [var first, ..] ? $"{likes[now.DayOfYear % likes.Count]}: {first}" : null);
        var from = evening ? now.Date.AddDays(1) : now.Date;
        var calendar = Try("calendar", () => accountsTalk.EventsAsync(from, week ? 7 : 1, now, false, ct));
        var mail = Try("email", () => accountsTalk.MailAsync(true, ct));
        var course = Try("assignments", () => accountsTalk.CourseworkAsync(now, week ? 8 : 3, false, ct));
        var facts = FactsAsync(ct);
        await Task.WhenAll(weather, prayer, news, mine, calendar, mail, course, facts).ConfigureAwait(false);

        var over = incidents.All.Where(i => !i.Open && !i.Maintenance && i.Level > Level.Notice && i.Ended is { } e && now - e < (week ? TimeSpan.FromDays(7) : TimeSpan.FromHours(12))).Select(i => Telling.Title(i, Name(i.Device))).Distinct().ToList();
        var advice = Upkeep.Advice(await facts.ConfigureAwait(false), now).Where(a => a.Urgent).Select(a => a.Say).ToList();
        if (!week && evening && Has("suggestions") && HabitAdvice(now, once: true) is { } habit) advice.Add(habit);
        var reminders = week ? Enumerable.Range(0, 7).SelectMany(d => talk.On(now.Date.AddDays(d), now)).ToList() : talk.On(from, now);
        var titles = await news.ConfigureAwait(false);
        if (await mine.ConfigureAwait(false) is { } liked && titles is not null) titles = [liked, .. titles];
        var open = tasks.Open(now).Count;
        return DayBrief.Compose(kind, new(now, await weather.ConfigureAwait(false), titles, reminders, Fresh(now) ? Wrong() : null, over, advice)
        {
            Sections = sections, Tasks = open == 0 && !week && !evening ? null : taskTalk.Summarize(now, week), Prayer = await prayer.ConfigureAwait(false),
            Calendar = await calendar.ConfigureAwait(false), Mail = await mail.ConfigureAwait(false), Assignments = await course.ConfigureAwait(false),
        }, owner, arabic);
    }

    public void Dispose() => _stop.Cancel();
}
