using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Schedule;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Tasks, his own automations and alerts, preferences, research, accounts and what he's told by himself: the sentences he'd say, and what must come of them.</summary>
internal static class AutomationTalkTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 14, 0, 0); // a Saturday
    private static bool Can(string s) => DayBrief.Asks(s, Now) is not null || AutomationTalk.Judges(s) || TaskTalk.Creates(s) || TaskTalk.Reports(s) || ResearchTalk.Topic(s) is not null || Regex.IsMatch(s, "^(?:tell me the news|news about .+)$");

    private sealed class Desk
    {
        public Agenda Agenda { get; } = new();
        public TaskBook Tasks { get; } = new();
        public PrefsBook Prefs { get; } = new();
        public RunLog Runs { get; } = new();
        public AgendaTalk Talk { get; }
        public TaskTalk TaskTalk { get; }
        public AutomationTalk Automations { get; }
        public PrefsTalk PrefsTalk { get; }
        public DeviceRegistry Registry { get; }
        public DateTime At = Now;
        public Desk()
        {
            Registry = new([new Device { Id = "server1", Name = "Server One" }, new Device { Id = "server2", Name = "Server Two", Source = "local" }]);
            Talk = new(Agenda, Can);
            TaskTalk = new(Tasks, Talk.On);
            Automations = new(Agenda, Talk, Runs, Registry, new DeviceTalk(Registry), Prefs);
            PrefsTalk = new(Prefs, z => z == "America/Los_Angeles");
        }
        /// <summary>In the order the server asks them.</summary>
        public string Say(string s, bool his = true) => (PrefsTalk.Handle(s, his, At) ?? (TaskTalk.Creates(s) ? TaskTalk.Handle(s, his, At) : null) ?? Automations.Handle(s, his, At) ?? TaskTalk.Handle(s, his, At) ?? Talk.Handle(s, his, At))?.Say ?? "";
    }

    public static void Add(TestRunner t)
    {
        t.Test("Tasks: making one, in his own words", () =>
        {
            foreach (var (said, title, due, rest) in new[]
            {
                ("Add a task to finish the essay by Friday", "Finish the essay", "01/01", ""), ("add a high priority task: call the bank tomorrow at 10", "Call the bank", "27/12 10:00", "high"), ("create a task buy groceries", "Buy groceries", "", ""),
                ("add milk to my to-do list", "Milk", "", ""), ("I need to submit the lab report by Monday at 5 pm", "Submit the lab report", "28/12 17:00", ""), ("add a task to renew my passport before January 15, urgent", "Renew my passport", "15/01", "high"),
                ("add a weekly task to clean my room every Friday", "Clean my room", "01/01", "every Friday"), ("add a task called study for the exam due tomorrow, low priority", "Study for the exam", "27/12", "low"), ("Please add a task to pay rent by the end of the month", "Pay rent", "31/12", ""),
                ("I have a math assignment due on Tuesday", "Math assignment", "29/12", ""), ("add a task to plan the trip with subtasks book flights, reserve a hotel and pack, high priority", "Plan the trip", "", "3 steps"),
            })
            {
                var d = new Desk(); var say = d.Say(said);
                var made = d.Tasks.Open(Now); t.Equal(1, made.Count, said + " → " + say); if (made.Count == 0) continue;
                t.Equal(title, made[0].Title.Replace("A math", "Math"), said); t.Equal(due, made[0].Due is { } x ? x.ToString(made[0].AtTime ? "dd/MM HH:mm" : "dd/MM") : "", said); t.Contains(rest, say);
            }
            foreach (var no in new[] { "add a task", "I need to go", "I have to say you're good", "show me the task manager", "what's running on my server", "remind me to call mum at 5", "add a reminder to call mum at 5" }) { var d = new Desk(); d.Say(no); t.Equal(0, d.Tasks.Open(Now).Count, no); }
            t.Contains("won't keep passwords", new Desk().Say("add a task to use password hunter22 for the bank")); t.Contains("only for you", new Desk().Say("what are my tasks", his: false));
        });
        t.Test("Tasks: steps, changes, done, summaries", () =>
        {
            var d = new Desk();
            d.Say("add a task to write the essay by tomorrow at 5 pm"); d.Say("add a step find sources to it"); d.Say("add a subtask write the outline to the essay task");
            t.Equal(2, d.Tasks.Open(Now)[0].Steps.Count); t.Contains("1 step", d.Say("I finished find sources")); t.True(d.Tasks.Open(Now)[0].Steps[0].Done);
            d.Say("add a task to pay the rent"); d.Say("make it high priority"); t.Equal(1, d.Tasks.Open(Now).First(x => x.Title == "Pay the rent").Priority);
            d.Say("it's due Monday"); t.Equal(new DateTime(2026, 12, 28), d.Tasks.Open(Now).First(x => x.Title == "Pay the rent").Due!.Value);
            d.Say("move the essay to Sunday"); t.Equal(new DateTime(2026, 12, 27), d.Tasks.Open(Now).First(x => x.Title.Contains("essay")).Due!.Value.Date);
            t.Contains("2 tasks", d.Say("what are my tasks?")); t.Contains("Done: ", d.Say("mark number 2 as done")); t.Equal(1, d.Tasks.Open(Now).Count);
            t.Contains("Open again", d.Say("undo that")); t.Equal(2, d.Tasks.Open(Now).Count);
            d.At = Now.AddDays(5); t.Contains("overdue", d.Say("what's overdue?")); t.Contains("Overdue: ", d.Say("give me a weekly task summary"));
            t.Contains("Done: ", d.Say("the rent is done")); t.Contains("Off your list", d.Say("remove the essay task")); t.Equal(0, d.Tasks.Open(d.At).Count); t.Contains("finished 1", d.Say("what did I finish this week").Replace("tasks ", ""));
            // Nothing of his: said about something else.
            foreach (var no in new[] { "I'm done with dinner", "the download is finished", "I finished work" }) t.Equal("", d.Say(no), no);
            var r = new Desk(); r.Say("add a task to water the plants every Friday"); r.Say("I watered nothing"); r.Say("mark water the plants as done"); t.Equal(new DateTime(2027, 1, 8), r.Tasks.Open(Now)[0].Due!.Value, "the next one, not gone");
        });
        t.Test("Automations: made, changed, paused and deleted by talking", () =>
        {
            var d = new Desk();
            t.Contains("morning briefing will come every day at 8 AM", d.Say("Every morning at 8, give me my daily briefing.")); t.Contains("only notify you when something is wrong", d.Say("Every two hours, check your server health."));
            t.Contains("RAM stays above 85 percent on Server Two", d.Say("Notify me if RAM usage stays above 85%.")); var rule = d.Agenda.Items.First(i => i.Rule is not null).Rule!; t.Equal("memory", rule.Metric); t.Equal(10, rule.Minutes);
            t.Contains("3 are active", d.Say("Show me all my active automations.")); d.Say("Change my morning briefing to 9 AM."); t.Equal(9, d.Agenda.Items.First(i => i.Text == DayBrief.MorningRequest).Due.Hour);
            t.Contains("Paused", d.Say("pause the server health check")); t.Contains("Paused: check your server health", d.Say("list my automations")); t.Contains("Going again", d.Say("resume the server health check"));
            t.Contains("90 percent", d.Say("change the RAM alert to 90")); t.Equal(90.0, rule.Value); t.Contains("RAM", d.Say("delete the RAM alert")); t.Equal(2, d.Agenda.Items.Count);
            d.Say("notify me if the CPU temperature goes above 80 on server one for 5 minutes"); t.Equal("server1/temperature/5", d.Agenda.Items.First(i => i.Rule is not null).Rule is { } x ? $"{x.Device}/{x.Metric}/{x.Minutes}" : "");
            d.Automations.Sent(d.Agenda.Items.First(i => i.Text == "check your server health").Id, Now); d.Talk.Elsewhere(); t.Contains("Paused", d.Say("Stop sending that notification."));
            t.Contains("every 15 minutes", d.Say("notify me if github.com goes down")); d.Say("every two hours check your server health"); t.Equal(1, d.Agenda.Items.Count(i => i.Text == "check your server health"), "the same again is a change");
            foreach (var no in new[] { "stop the music", "start firefox", "pause it", "turn off notifications", "tell me if the server is hot", "restart the docker service", "turn off my pc", "what automations do you have", "resume the video", "delete the file" }) { var e = new Desk(); t.Equal("", e.Automations.Handle(no, true, Now)?.Say ?? "", no); }
            t.Contains("Only the owner", d.Say("notify me if RAM stays above 70%", his: false));
            d.Runs.Add(new(Now.AddHours(-1), "x", "the news", "workflow", false, "n8n unavailable")); t.Contains("the news", d.Say("did any automation fail?"));
        });
        t.Test("Automations: \"stop sending that\" after a restart and about what he wasn't asked for; what was missed", () =>
        {
            var d = new Desk(); t.Contains("haven't sent you one", d.Say("Stop sending that notification."));
            d.Say("every morning at 8 give me my briefing"); d.Runs.Add(new(Now.AddHours(-2), d.Agenda.Items[0].Id, "morning briefing", "briefing", true, "")); d.Talk.Elsewhere(); t.Contains("Paused: morning briefing", d.Say("stop sending me that notification"));
            d = new Desk(); d.Runs.Add(new(Now.AddHours(-1), Prefs.Unusual, "Unusual on Server Two", "notice", true, "")); t.Contains("no more notifications about unusual usage", d.Say("stop sending that notification")); t.False(d.Prefs.Now.Wants(Prefs.Unusual));
            var a = new Agenda(); var missed = new List<string>(); a.Missed = i => missed.Add(i.Text); a.Add(AgendaItem.Do, DayBrief.MorningRequest, Now, new Repeat(Days: Enum.GetValues<DayOfWeek>())); a.Add(AgendaItem.Do, "open firefox", Now, new Repeat(Days: Enum.GetValues<DayOfWeek>())); a.Add(AgendaItem.Do, "check your server health", Now, new Repeat(120));
            t.Equal("morning briefing", string.Join(",", a.TakeDue(Now.AddHours(1)).Select(x => x.Item.Text))); t.Equal("open firefox", string.Join(",", missed));
            foreach (var (heard, meant) in new[] { ("Wanna diagnose on my server too", "Check your server health"), ("run a diagnostic on server one", "How is Server One doing?"), ("How was my server too is doing", "How was my server two is doing"), ("add the server to my list", "add the server to my list"), ("diagnose my car", "diagnose my car") }) t.Equal(meant, DeviceTalk.Heard(heard));
        });
        t.Test("Automations: an alert has to last, comes once, and again only after it was over", () =>
        {
            var d = new Desk(); d.Say("notify me if RAM goes above 85% for 5 minutes"); var w = new RuleWatch(d.Agenda); var told = new List<string>();
            foreach (var (minute, percent) in Enumerable.Range(0, 100).Select(m => (m, m is < 10 or > 60 ? 50.0 : m % 7 == 0 ? 84 : 95)))
                foreach (var (item, v, over) in w.Look(new DeviceAnswer(d.Registry.Self!, new DeviceReading { MemUsedGb = percent * 0.16, MemTotalGb = 16 }), Now.AddMinutes(minute))) { w.Told(item, over, Now.AddMinutes(minute)); told.Add($"{minute} {over}"); }
            t.Equal("20 True,61 False", string.Join(",", told));
        });
        t.Test("Preferences: quiet hours, sections, time zone, notifications", () =>
        {
            var d = new Desk(); d.Say("quiet hours from 11 pm to 7:30 am"); t.True(d.Prefs.Now.Quiet(Now.Date.AddHours(2))); t.False(d.Prefs.Now.Quiet(Now)); t.True(d.Prefs.Now.QuietChosen);
            d.Say("set quiet hours from 10 to 6"); t.Equal("22:00-06:00", $"{d.Prefs.Now.QuietFrom}-{d.Prefs.Now.QuietTo}"); d.Say("turn off quiet hours"); t.False(d.Prefs.Now.Quiet(Now.Date.AddHours(2)));
            d.Say("remove news and email from my morning briefing"); t.False(d.Prefs.Now.For("morning").Contains("news")); t.True(d.Prefs.Now.For("evening").Contains("tasks")); d.Say("add prayer times to my weekly briefing"); t.True(d.Prefs.Now.For("weekly").Contains("prayer times")); t.Contains("weather", d.Say("what's in my morning briefing?"));
            t.Contains("Los Angeles", d.Say("set my time zone to Oregon")); t.Equal("America/Los_Angeles", d.Prefs.Now.TimeZone); t.Contains("don't know the time zone", d.Say("change my timezone to Atlantis"));
            t.False(d.Prefs.Now.Wants(Prefs.Nudges)); d.Say("turn on task nudges"); t.True(d.Prefs.Now.Wants(Prefs.Nudges)); d.Say("stop unusual usage notifications"); t.False(d.Prefs.Now.Wants(Prefs.Unusual)); t.Contains("task nudges", d.Say("show me my notification settings"));
            d.Say("weekly briefing every Sunday at 6 pm"); t.Equal("Sunday 18", d.Agenda.Items[^1].Due.ToString("dddd HH")); t.Equal("weekly", DayBrief.Asks("give me my weekly briefing", Now).ToString()!.ToLowerInvariant());
        });
        t.Test("Speaking up: once, at the right time, not at night, not too often", () =>
        {
            var d = new Desk(); d.Tasks.Add(new() { Title = "Essay", Due = Now.AddHours(1), AtTime = true, Created = Now.AddDays(-1) }); d.Tasks.Add(new() { Title = "Rent", Due = Now.Date.AddDays(-1), Priority = 1, Created = Now.AddDays(-3) }); d.Agenda.Add(AgendaItem.Remind, "dentist appointment", Now.AddMinutes(50));
            string Told(DateTime at, bool muted = false) => string.Join(",", Heads.Due(d.Tasks, d.Agenda, [], at).Where(n => Tact.Now(n, d.Prefs.Now, d.Agenda, muted, at)).Select(n => n.Title).Order());
            t.Equal("", Told(Now, muted: true)); t.Equal("Coming up,Due soon,Overdue", Told(Now)); t.Equal("", Told(Now.AddMinutes(1)), "once"); t.Equal("Overdue", Told(Now.AddMinutes(61)), "the essay too now"); t.Equal("", Told(Now.Date.AddHours(18)), "nudges only when he wants them");
            d.Prefs.Edit(p => p.On[Prefs.Nudges] = true); t.Equal("Still open", Told(Now.Date.AddHours(18)));
            d.Tasks.Add(new() { Title = "Late one", Due = Now.Date.AddHours(23.5), AtTime = true, Created = Now }); t.Equal("", Told(Now.Date.AddDays(1).AddHours(2)), "quiet hours"); t.Equal("Overdue", Told(Now.Date.AddDays(1).AddHours(8)), "held back, not lost");
            var u = new Usual(); var calm = new DeviceReading { MemUsedGb = 5, MemTotalGb = 16 }; var at = Now; for (var i = 0; i < 2 * 24 * 60 + 20; i++, at = at.AddMinutes(1)) t.Equal(0, u.Look(new(d.Registry.Self!, calm), false, at).Count);
            var odd = 0; for (var i = 0; i < 20; i++, at = at.AddMinutes(1)) odd += u.Look(new(d.Registry.Self!, calm with { MemUsedGb = 13 }), false, at).Count > 0 && i < 13 ? 100 : 0; t.Equal(0, odd, "not before a quarter of an hour"); t.Equal(1, u.Look(new(d.Registry.Self!, calm with { MemUsedGb = 13 }), false, at).Count);
        });
        t.Test("Research: who says what, and what's only expected", () =>
        {
            var body = JsonNode.Parse("""
            {"ok":true,"sources":[
             {"title":"Acme battery plant opens","publisher":"Reuters","url":"https://a.example/1","published":"2026-12-20T10:00:00Z","kind":"news","known":true,"text":"Acme opened its battery factory in Ohio on Monday with 1200 workers. The company may start selling cars with the battery in 2028, analysts say. Sign up for our newsletter to read more about batteries every day."},
             {"title":"Battery factory in Ohio","publisher":"BBC News","url":"https://b.example/2","published":"2026-12-21T10:00:00Z","kind":"news","known":true,"text":"On Monday the plant in Ohio was opened by Acme; the battery factory gives jobs to 1200 workers and cost two billion dollars. The battery holds twice the energy of older cells, the firm told the BBC."},
             {"title":"Bad link","publisher":"X","url":"javascript:alert(1)","text":"no"}]}
            """)!.AsObject();
            var asked = new List<string>(); var r = new ResearchTalk(null, (q, _, _) => { asked.Add(q); return Task.FromResult<JsonObject?>(body); });
            string Say(string s) => (r.HandleAsync(s, true, false, Now, default).Result ?? r.FollowUpAsync(s, false, Now, default).Result)?.Say ?? "";
            var said = Say("Research the Acme battery"); t.Equal("the Acme battery", asked[0]); t.Contains("I read 2 sources", said); t.Contains("Confirmed by more than one: Acme opened its battery factory in Ohio on Monday with 1200 workers (Reuters and BBC News).", said);
            t.Contains("not established: The company may start selling", said); t.Contains("twice the energy of older cells, the firm told the BBC (BBC News", said); t.False(said.Contains("newsletter") || said.Contains("javascript")); t.Contains("1. Acme battery plant opens. Reuters, 20 December. https://a.example/1", said);
            t.False(ResearchTalk.Spoken(said).Contains("https")); t.Contains("Sources:", Say("give me the sources")); t.Contains("BBC News, 21 December: ", Say("what does the BBC say about it")); t.Contains("1 point is confirmed", Say("how sure are you")); t.Contains("1200 workers", Say("and how many workers?")); t.Equal(1, asked.Count);
            r.Elsewhere(); t.Equal("", Say("what about dinner")); t.Null(ResearchTalk.Topic("look into it")); t.Contains("the Acme battery", Say("what did you research"));
        });
        t.Test("Accounts: read only, and only when connected", () =>
        {
            var link = "https://canvas.oregonstate.edu/feeds/calendars/user_AbC123.ics"; t.True(Ics.CanvasLink(link, "canvas.oregonstate.edu"));
            foreach (var bad in new[] { link.Replace("https", "http"), link.Replace(".edu/", ".edu.evil.com/"), "https://canvas.oregonstate.edu/api/v1/courses", "https://x@canvas.oregonstate.edu/feeds/calendars/a.ics", "file:///etc/passwd" }) t.False(Ics.CanvasLink(bad, "canvas.oregonstate.edu"), bad);
            var items = Ics.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:event-assignment-77\r\nDTSTART;VALUE=DATE:20261228\r\nSUMMARY:Lab 3\\, part\r\n  two [CS_271_001]\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:event-calendar-event-5\r\nDTSTART:20261227T180000Z\r\nSUMMARY:Lecture\r\nEND:VEVENT\r\nEND:VCALENDAR");
            t.Equal(2, items.Count); t.Equal("Lab 3, part two|CS_271_001|True", $"{items[1].Title}|{items[1].Course}|{items[1].Assignment}"); t.Equal(1, AccountsTalk.Coming(items, Now, 8).Count);
            var off = new AccountsTalk(new Nobody()); string Say(string s) => off.HandleAsync(s, true, Now, default).Result?.Say ?? "";
            t.Contains("isn't connected", Say("any important emails?")); t.Contains("isn't connected", Say("what's on my calendar tomorrow")); t.Contains("isn't connected", Say("what assignments are due this week")); t.Contains("only read", Say("send an email to my professor"));
            foreach (var no in new[] { "open my email in firefox", "what's the most important event in history", "what time is it", "write a poem", "when is my exam" }) t.Equal("", Say(no), no);
        });
        t.Test("Memory: the same thing twice is one, and can be corrected", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"jarvis-memory-{Guid.NewGuid():N}.json"); var m = new LongTermMemory(file);
            m.Put("I like football", Now); m.Put("I like football a lot", Now); m.Put("I like football", Now); m.Put("My sister lives in Portland", Now); t.Equal(2, m.All().Count); m.Put("the gym opens at 9", Now); m.Put("the gym closes at 10", Now); var n = m.All().Count; t.Equal(4, n); t.True(m.Remove(m.All()[3].Id)); t.True(m.Remove(m.All()[2].Id)); n = 2;
            t.Equal("", MemoryOrders.Parse("what do you remember about me")!.Text); t.True(m.Correct(m.Numbered(n)!.Id, "My sister lives in Seattle").Ok); t.Contains("Seattle", m.All()[n - 1].Text); t.True(m.Remove(m.All()[0].Id)); t.Equal(n - 1, m.All().Count); t.Equal("football", Asking.Interests(["I like football"])[0]); File.Delete(file);
        });
    }

    private sealed class Nobody : IAccounts
    {
        public bool Google => false;
        public bool Canvas => false;
        public Task<IReadOnlyList<CalendarEvent>?> EventsAsync(DateTime from, int days, CancellationToken ct) => Task.FromResult<IReadOnlyList<CalendarEvent>?>(null);
        public Task<(IReadOnlyList<MailItem> Items, int Count)?> MailAsync(bool important, CancellationToken ct) => Task.FromResult<(IReadOnlyList<MailItem>, int)?>(null);
        public Task<IReadOnlyList<CourseItem>?> CourseworkAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<CourseItem>?>(null);
        public Task DisconnectAsync(string which) => Task.CompletedTask;
    }
}
