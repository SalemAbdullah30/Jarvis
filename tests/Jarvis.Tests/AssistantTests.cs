using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Automations;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Reminders, scheduling, routines, briefings, recall, upkeep and Arabic: the sentences he'd say, and what must come of them.</summary>
internal static class AssistantTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 14, 0, 0); // a Saturday
    private static bool Can(string s) => ComputerOrders.Parse(s) is not null || ContextOrders.ParseAll(s).Count > 0 || DayBrief.Asks(s, Now) is not null || s.StartsWith("tell me the news", StringComparison.OrdinalIgnoreCase);

    public static void Add(TestRunner t)
    {
        t.Test("Assistant: times as people say them", () =>
        {
            foreach (var (said, at, rest) in new[]
            {
                ("in 20 minutes call mum", "26 14:20", "call mum"), ("call mum in an hour and a half", "26 15:30", "call mum"), ("in half an hour", "26 14:30", ""), ("tomorrow at 5 buy milk", "27 17:00", "buy milk"),
                ("tomorrow at 9", "27 09:00", ""), ("at 5 pm", "26 17:00", ""), ("at 1", "27 13:00", ""), ("at 3", "26 15:00", ""), ("at half past seven", "26 19:30", ""), ("at quarter to eight tomorrow morning", "27 07:45", ""), ("tonight at 10", "26 22:00", ""),
                ("tonight", "26 21:00", ""), ("on Monday at 8 am", "28 08:00", ""), ("next friday evening", "01 19:00", ""), ("at noon", "27 12:00", ""), ("at midnight", "27 00:00", ""), ("tomorrow morning", "27 08:00", ""), ("at 17:45", "26 17:45", ""), ("on 5 January at 6 p.m.", "05 18:00", ""), ("the day after tomorrow", "28 09:00", ""),
            })
            {
                var w = TimeWords.Find(said, Now);
                t.NotNull(w); t.Equal(at, w!.At.ToString("dd HH:mm"), said); t.Equal(rest, AgendaTalk.Label(w.Rest), said);
            }
            foreach (var none in new[] { "call mum", "put it at 50 percent", "five things", "open the second one" }) t.True(TimeWords.Find(none, Now) is null, none);
        });
        t.Test("Assistant: things that come back", () =>
        {
            TimeWords.Weekend = TimeWords.WeekendIn("Asia/Kuwait"); // also on a build machine elsewhere
            foreach (var (said, at, say) in new[]
            {
                ("every day at 9", "27 09:00", "every day at 9 AM"), ("every weekday at 7:30", "27 07:30", null), ("every monday and thursday at 6", "28 18:00", "every Monday and Thursday at 6 PM"), ("every morning", "27 08:00", "every day at 8 AM"),
                ("every 2 hours", "26 16:00", "every 2 hours"), ("every month on the 1st at 10 am", "01 10:00", "every month on day 1 at 10 AM"), ("every hour", "26 15:00", "every hour"), ("on sundays at noon", "27 12:00", "every Sunday at 12 PM"),
            })
            {
                var w = TimeWords.Find(said, Now);
                t.Equal(at, w?.At.ToString("dd HH:mm"), said); if (say is not null) t.Equal(say, w!.Every!.Say(w.At));
            }
            t.Equal(28, new Repeat(MonthDay: 31).Next(new(2027, 1, 31, 9, 0, 0), new(2027, 2, 1)).Day);
        });
        t.Test("Assistant: reminders, from saying to going off", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"jarvis-agenda-{Guid.NewGuid():N}.json");
            try
            {
                var a = new Agenda(file); var d = new AgendaTalk(a, Can); var now = Now;
                string Say(string s, bool his = true) => d.Handle(s, his, now)?.Say ?? "";
                t.Equal("I'll remind you at 5 PM: call mum.", Say("Remind me to call mum at 5"));
                t.Equal("Moved: call mum, at 6 PM.", Say("make it 6"));
                t.Equal("When should I remind you?", Say("remind me to water the plants"));
                t.Equal("I'll remind you tomorrow at 9 AM: water the plants.", Say("tomorrow at 9"));
                t.Equal("I'll remind you every day at 8 AM, starting tomorrow: take the vitamins.", Say("remind me every morning to take the vitamins"));
                t.Equal("10 minutes, starting now.", Say("set a timer for 10 minutes")); t.Equal("5 minutes, starting now.", Say("set a pasta timer for five minutes"));
                t.Equal("Alarm set tomorrow at 6:30 AM.", Say("wake me up at 6:30 tomorrow morning"));
                t.Equal("Scheduled every day at 9 AM, starting tomorrow: open firefox.", Say("every day at 9 am open firefox"));
                t.Equal("Scheduled at 2:10 PM: close the browser.", Say("in ten minutes close the browser"));
                t.Contains("pasta", Say("what timers do i have")); t.Contains("water the plants", Say("what's on my agenda tomorrow"));
                t.Contains("passwords", Say("remind me at 5 that my password is hunter22"));
                t.Contains("Only the owner", Say("remind me at 5 to leave", his: false));
                foreach (var other in new[] { "how are you", "what is the weather tomorrow", "remember that I like tea", "stop it", "open firefox", "who called at 5", "set the volume to 20", "move firefox to the left", "type meet me at 5", "set the volume at 20", "translate see you at 5 to arabic" }) t.Equal("", Say(other), other);

                a = new Agenda(file); d = new AgendaTalk(a, Can); // after a restart
                now = Now.AddMinutes(6);
                var due = a.TakeDue(now);
                t.Equal("Your pasta timer is done", due.Single().Item.Text); d.Fired(due[0].Item, now);
                t.Equal("I'll remind you again at 2:16 PM: Your pasta timer is done.", Say("snooze"));
                t.Equal("Cancelled: water the plants.", Say("cancel the reminder about the plants"));
                now = Now.AddDays(3);
                t.False(a.TakeDue(now).Any(x => x.Item.Kind == AgendaItem.Do), "a missed request isn't carried out days late");
                t.True(a.Items.All(i => i.Due > now) && a.Items.Count == 2, "what repeats goes on");
                t.Contains("Cancelled", Say("cancel all my reminders"));
            }
            finally { File.Delete(file); }
        });
        t.Test("Assistant: routines and several requests at once", () =>
        {
            var r = new RoutineBook(null, Can);
            t.Equal("Saved. When you say \"movie night\", I'll open Firefox, then make it full screen, then set the volume to 60.", r.Handle("Create a routine called movie night: open Firefox, make it full screen and set the volume to 60.", true)?.Say);
            t.Equal(3, r.Called("start movie night")?.Steps.Count); t.NotNull(r.Called("Jarvis, movie night please")); t.Null(r.Called("what's a good movie for the night"));
            t.Contains("can't do", r.Handle("create a routine called x mode: open firefox, juggle three balls", true)!.Say);
            t.Null(r.Handle("when I say brief, keep it short", true));
            t.Equal("The routine movie night is gone.", r.Handle("delete the routine movie night", true)?.Say);
            t.Equal(2, RoutineBook.Steps("open firefox and tell me the news", Can).Count);
            t.False(RoutineBook.Several(["how is server one", "server two"]));
            t.Equal(1, RoutineBook.Steps("put firefox and files side by side", Can).Count);
        });
        t.Test("Assistant: the briefing says only what it was given", () =>
        {
            t.Equal<Brief?>(Brief.Morning, DayBrief.Asks("Good morning, Jarvis.", Now)); t.Equal<Brief?>(Brief.Evening, DayBrief.Asks("good night", Now)); t.Equal<Brief?>(Brief.Morning, DayBrief.Asks("brief me", Now)); t.Null(DayBrief.Asks("good morning show on tv", Now));
            var f = new BriefingFacts(new(2026, 12, 26, 7, 30, 0), "It's 12 degrees.", ["A", "B", "C", "D"], [(new(2026, 12, 26, 17, 0, 0), "call mum")], [], ["Server One: low memory"], []);
            t.Equal("Good morning, Salem. It's Saturday, December 26. It's 12 degrees. Today you have call mum, at 5 PM. Your servers are all fine. Overnight, since solved: Server One: low memory. In the news: A; B; C.", DayBrief.Compose(Brief.Morning, f, "Salem"));
            var none = DayBrief.Compose(Brief.Morning, f with { Weather = null, News = null, Wrong = null }, "Salem");
            t.Contains("couldn't get the weather", none); t.Contains("no fresh readings", none); t.False(none.Contains("all fine"));
            t.Contains("السيرفرات كلها تمام", DayBrief.Compose(Brief.Morning, f, "Salem", arabic: true));
        });
        t.Test("Assistant: automatic briefings only at the times he chose", () =>
        {
            var a = new Agenda(); var d = new AgendaTalk(a, Can); string Say(string s) => d.Handle(s, true, Now)?.Say ?? "";
            t.Contains("No automatic briefing is set", Say("when is my morning briefing?")); t.Equal("", Say("morning briefing")); t.Equal("", Say("give me my evening briefing")); t.Equal(0, a.Items.Count);
            t.Contains("every day at 7:30 AM", Say("Set my morning briefing to 7:30")); t.Contains("every day at 9 PM", Say("evening briefing every day at 9")); t.Contains("every day at 8 AM", Say("move my morning briefing to 8"));
            t.Contains("every day at 6 AM", Say(ArabicRequests.ToEnglish("كل يوم الساعة 6 موجز الصباح")!)); t.Equal("evening briefing|morning briefing", string.Join("|", a.Items.Select(i => i.Text))); t.Contains("9 PM", Say("when is my evening briefing")); t.Contains("At what time", Say("turn on my morning briefing"));
            t.Contains("Switched off: evening briefing", Say("cancel my evening briefing")); Say("turn off my briefings"); t.Equal(0, a.Items.Count);
        });
        t.Test("Assistant: maintenance worth doing", () =>
        {
            t.Equal<(int?, int?)>((12, 3), Upkeep.Waiting("12 updates can be applied immediately.\n3 of these updates are standard security updates.")); t.Equal<(int?, int?)>((null, null), Upkeep.Waiting(null));
            var fine = new UpkeepFacts(199, 232, TimeSpan.FromDays(1), false, 0, 0, (Now.AddHours(-10), true));
            t.Contains("No maintenance needed", Upkeep.Say(fine, Now));
            var bad = Upkeep.Say(fine with { DiskFreeGb = 15, RestartNeeded = true, Security = 2, Backup = (Now, false) }, Now);
            foreach (var x in new[] { "percent full", "restart", "2 security updates", "failed" }) t.Contains(x, bad);
            foreach (var yes in new[] { "is any maintenance needed", "are there any updates", "do I need to restart the server", "what maintenance do you recommend" }) t.True(Upkeep.Asks(yes), yes);
            foreach (var no in new[] { "is maintenance going on", "maintenance on server one for two hours", "restart nginx on Server One", "any updates on the war" }) t.False(Upkeep.Asks(no), no);
        });
        t.Test("Assistant: what was said before", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"jarvis-history-{Guid.NewGuid():N}.jsonl");
            try
            {
                var h = new ConversationHistory(file); var r = new RecallTalk(h);
                h.Add(new(Now.AddDays(-1), "how do I reset the router", "Hold the button for ten seconds.", Talk: true), Now);
                for (var i = 1; i < 6; i++) h.Add(new(Now.Date.AddDays(-i).AddHours(9), "Open Firefox.", "Done."), Now);
                t.Contains("Hold the button", r.Handle("what did you tell me about the router?", true, Now)!.Say);
                t.Contains("reset the router", r.Handle("What did I ask you yesterday?", true, Now)!.Say);
                t.Contains("nothing about", r.Handle("what did we say about elephants", true, Now)!.Say);
                t.Contains("only talk", r.Handle("what did I ask you yesterday", false, Now)!.Say);
                t.Equal("open firefox", r.Habit(Now, Can)?.Request); t.Contains("router", r.Note("as you told me yesterday about the router, does it work?", Now)!);
                t.Contains("Shall I", r.Handle("forget our conversations", true, Now)!.Say); r.Handle("yes", true, Now); t.Equal(0, h.Count);
            }
            finally { File.Delete(file); }
        });
        t.Test("Assistant: Arabic requests and answers", () =>
        {
            foreach (var (said, means) in new[]
            {
                ("ذكرني بكرة الساعة 5 أتصل بأمي", "remind me tomorrow at 5 أتصل بأمي"), ("ذكرني بعد عشر دقايق أطفي الفرن", "remind me in 10 minutes أطفي الفرن"), ("جارفس، ذكرني كل يوم الساعة ٨ ونص الصبح باخذ الدوا", "remind me every day at 8:30 in the morning اخذ الدوا"),
                ("حط مؤقت 10 دقايق", "set a timer for 10 minutes"), ("صحني الساعة 6 ونص الصبح", "wake me at 6:30 in the morning"), ("صباح الخير", "morning briefing"), ("شلون الجو بكرة؟", "what's the weather tomorrow"), ("الجو في دبي", "what's the weather in دبي"),
                ("شنو الأخبار؟", "what's the news"), ("أخبار الكويت", "news about الكويت"), ("متى صلاة المغرب", "when is maghrib"), ("مواقيت الصلاة", "prayer times"), ("كم 100 دولار بالدينار", "convert 100 دولار to دينار"), ("شنو عندي بكرة", "what's on my agenda tomorrow"),
                ("شلون السيرفرات", "how are my servers"), ("ليش الرام عالية", "why is the memory so high on my server"), ("الغ كل التذكيرات", "cancel all my reminders"), ("كل يوم الساعة 9 الصبح افتح المتصفح", "every day at 9 in the morning open browser"),
            }) t.Equal(means, ArabicRequests.ToEnglish(said), said);
            foreach (var window in new[] { "افتح المتصفح", "حط المتصفح على اليسار", "كيف أطبخ الرز" }) t.True(ArabicRequests.ToEnglish(window) is null, window);
            var d = new AgendaTalk(new Agenda(), Can);
            t.Equal("راح أذكرك بكرة الساعة 5 مساءً: أتصل بأمي.", ArabicRequests.Answer(d.Handle(ArabicRequests.ToEnglish("ذكرني بكرة الساعة 5 أتصل بأمي")!, true, Now)!.Say));
        });
        t.Test("Assistant: the workflows that come with him", () =>
        {
            var root = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(root, "scripts/linux/n8n/workflows/registry.json"))) root = Path.GetDirectoryName(root)!;
            var folder = Path.Combine(root, "scripts/linux/n8n/workflows");
            var list = AutomationRegistry.Parse(File.ReadAllText(Path.Combine(folder, "registry.json")));
            t.Null(list.Problem());
            foreach (var w in list.Workflows)
            {
                var hook = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, w.Id + ".json")))!["nodes"]![0]!;
                t.Equal(w.Path, hook["parameters"]!["path"]!.ToString()); t.Equal("headerAuth", hook["parameters"]!["authentication"]!.ToString()); t.True(hook["typeVersion"]!.GetValue<double>() >= 2.3, "older webhooks write the key into the run");
            }
            var ran = ""; var answer = """{"message":"Done","items":[{"title":"One","text":"first"},{"title":"Two","text":"second"}]}""";
            var d = new AutomationDialog(list, (w, v, _) => { ran = $"{w.Id} {string.Join(",", v.Where(x => $"{x.Value}" != "en").Select(x => x.Value))}"; return Task.FromResult(new RunResult(RunOutcome.Answered, JsonNode.Parse(answer), 200, default, "x")); });
            static string Sorted(string r) => r.Split(' ', 2) is [var id, var v] ? $"{id} {string.Join(",", v.Split(',').Order())}" : r;
            string Say(string s, bool ar = false) { ran = ""; return d.HandleAsync(s, "Phone", true, Now, default, ar).Result?.Say ?? ""; }
            foreach (var (said, runs) in new[]
            {
                ("What's the weather?", "weather today,Kuwait City"), ("what is the weather in New York tomorrow", "weather New York,tomorrow"), ("and in Dubai?", "weather Dubai,tomorrow"), ("what about today", "weather Dubai,today"), ("will it rain tomorrow", "weather tomorrow,Kuwait City"),
                ("what's the news about football", "news football"), ("tech news", "news tech"), ("convert 100 us dollars to dinars", "currency 100,us dollars,dinars"), ("how much is 50 euros in dollars", "currency 50,euros,dollars"), ("when is maghrib", "prayer-times maghrib,Kuwait City"), ("When is the next prayer?", "prayer-times next,Kuwait City"), ("how long until the next prayer", "prayer-times next,Kuwait City"), ("prayer times in Mecca", "prayer-times Mecca,all"),
                ("who was Ibn Battuta", "lookup Ibn Battuta"), ("is github.com up", "website-check github.com"), ("translate where is the airport to arabic", "translate where is the airport,arabic"), ("what time is it in Tokyo", "world-time Tokyo"),
                ("is my server up", ""), ("who is my doctor", ""), ("who are you", ""), ("how much is 5 miles in km", ""), ("what time is it", ""), ("good news", ""), ("open the news", ""), ("is firefox up", ""),
            }) { Say(said); t.Equal(Sorted(runs.ToLowerInvariant()), Sorted(ran.ToLowerInvariant()), said); if (runs.Length == 0) d.Elsewhere(); }
            Say("what's the news"); t.Equal("Two. second", Say("tell me more about the second one")); Say("what's the weather", ar: true); t.Contains("ar", ran);
            t.True(d.Knows("tell me the news")); t.False(d.Knows("tell me a joke"));
            d.Ask = (_, _, _, _) => Task.FromResult<string?>("""{"workflow":"weather","day":"tomorrow","city":"Paris"}""");
            t.NotNull(d.InterpretAsync("do I need an umbrella tomorrow", "Phone", true, Now, default).Result); t.Equal(Sorted("weather tomorrow,Kuwait City"), Sorted(ran), "a city he didn't say doesn't count");
            t.Null(d.InterpretAsync("do I need a haircut", "Phone", true, Now, default).Result);
        });
        t.Test("Assistant: things in the house that aren't connected", () =>
        {
            var none = new HomeDevices([], []);
            t.Equal("No lights are connected to me yet, so I can't switch them.", none.HandleAsync("turn on the living room lights", true, default).Result?.Say);
            t.Equal(30, HomeDevices.Parse("dim the lights to 30 percent")?.Level); foreach (var no in new[] { "turn on my pc", "turn off notifications", "what is a light year" }) t.Null(HomeDevices.Parse(no));
        });
    }
}
