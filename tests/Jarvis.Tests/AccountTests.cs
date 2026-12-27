using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Mail;
using Jarvis.Core.Phone;
using Jarvis.Core.Schedule;

namespace Jarvis.Tests;

/// <summary>His accounts: what a feed and a mailbox answer, what's said about them, and what the app's conversations are.</summary>
internal static class AccountTests
{
    private sealed class Boxes : IMailboxes
    {
        public IReadOnlyList<MailAccount> Mailboxes { get; } = [new("g", "Gmail", "s@gmail.com", "google", false), new("h", "Hotmail", "s@hotmail.com", "microsoft", true), new("u", "University", "s@oregonstate.edu", "microsoft", false)];
        public MailWanted? Asked;
        private static MailHead Head => new("h", "1", "Dr. Smith", "smith@oregonstate.edu", "Project due", "Please send", new(2026, 12, 27, 9, 0, 0), true, true, false);
        public Task<(IReadOnlyList<MailHead> Items, string? Problem)> ListAsync(MailWanted w, CancellationToken ct) { Asked = w; return Task.FromResult<(IReadOnlyList<MailHead>, string?)>(w.From is "my professor" ? ([], null) : ([Head], null)); }
        public Task<MailText?> ReadAsync(string account, string id, CancellationToken ct) => Task.FromResult<MailText?>(new(Head, "s@hotmail.com", "Please send the report by Friday.", []));
    }

    private sealed class Cals : ICalendars
    {
        public List<string> Added = [];
        public IReadOnlyList<CalSource> Known { get; set; } = [new("g/1", "Personal", "Gmail", true), new("h/1", "Work", "Hotmail", true)];
        public Task<IReadOnlyList<CalItem>?> ItemsAsync(DateTime from, DateTime to, CancellationToken ct) => Task.FromResult<IReadOnlyList<CalItem>?>(new List<CalItem> { new("a", "g/1", "Personal", "ECE 341 lecture", new(2027, 1, 4, 10, 0, 0), new(2027, 1, 4, 11, 0, 0), false, "KEC 1001") }.Where(i => i.Touches(from, to)).ToList());
        public Task<string?> AddAsync(string calendar, string title, DateTime start, DateTime end, bool allDay, string place, CancellationToken ct) { Added.Add($"{calendar}|{title}|{start:s}"); return Task.FromResult<string?>(null); }
    }

    public static void Add(TestRunner t)
    {
        var now = new DateTime(2026, 12, 27, 12, 0, 0); // a Sunday

        t.Test("canvas: an empty calendar is a connected one, and each failure says which it is", () =>
        {
            t.Equal("Canvas connected successfully. No upcoming assignments.", CanvasReport.Empty);
            CourseItem Work(DateTime at, bool due = true) => new("event-assignment-1", "Lab", "ECE_341", at, false, due);
            t.True(CanvasReport.Read([], now) is { State: CanvasState.NoCourses, Connected: true, Say: CanvasReport.Empty });
            t.True(CanvasReport.Read([Work(now.AddDays(-15))], now) is { State: CanvasState.Break, Connected: true, Say: CanvasReport.Empty });
            t.True(CanvasReport.Read([Work(now.AddDays(-1))], now) is { State: CanvasState.Nothing, Say: CanvasReport.Empty });
            t.True(CanvasReport.Read([Work(now.AddDays(3)), Work(now.AddDays(2), false)], now) is { State: CanvasState.Upcoming, Upcoming: 1, Classes: 1 });
            t.Equal(CanvasState.Invalid, CanvasReport.Refused(404, false).State);
            t.Equal(CanvasState.Revoked, CanvasReport.Refused(404, true).State);
            t.Equal(CanvasState.Failed, CanvasReport.Refused(503, true).State);
            t.True(!CanvasReport.Offline.Connected && CanvasReport.Offline.State == CanvasState.Network);
        });

        t.Test("calendar feed: repetitions, left-out and moved dates, and the hour in the event's own time zone", () =>
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
            DateTime Here(DateTime at) => DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(at, zone, TimeZoneInfo.Local), DateTimeKind.Unspecified);
            const string feed = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:Lecture\\, room 1\r\nDTSTART;TZID=America/Los_Angeles:20270104T100000\r\nDTEND;TZID=America/Los_Angeles:20270104T105000\r\nRRULE:FREQ=WEEKLY;BYDAY=MO,WE;UNTIL=20270120T080000Z\r\nEXDATE;TZID=America/Los_Angeles:20270106T100000\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=America/Los_Angeles:20270111T100000\r\nSUMMARY:Lecture moved\r\nDTSTART;TZID=America/Los_Angeles:20270112T130000\r\nDTEND;TZID=America/Los_Angeles:20270112T135000\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:b\r\nSUMMARY:Holiday\r\nDTSTART;VALUE=DATE:20270118\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:c\r\nSUMMARY:Pay day\r\nDTSTART;VALUE=DATE:20261130\r\nRRULE:FREQ=MONTHLY;BYDAY=-1FR\r\nEND:VEVENT\r\nEND:VCALENDAR";
            var all = IcsCalendar.Between(feed, "x/feed", "X", new(2027, 1, 1), new(2027, 2, 1));
            t.Equal("Lecture, room 1,Lecture moved,Lecture, room 1,Holiday,Lecture, room 1,Pay day", string.Join(",", all.Select(i => i.Title)));
            t.Equal(Here(new(2027, 1, 4, 10, 0, 0)), all[0].Start);
            t.Equal(Here(new(2027, 1, 13, 10, 0, 0)), all[2].Start);
            t.True(all[3].AllDay && all[3].End == new DateTime(2027, 1, 19));
            t.Equal(new DateTime(2027, 1, 29), all[5].Start);
            t.True(IcsCalendar.Address("webcal://example.com/a.ics", out var tidy) && tidy == "https://example.com/a.ics");
            foreach (var bad in new[] { "http://example.com/a.ics", "https://192.168.1.1/a.ics", "https://router.local/a.ics", "https://server.tail1.ts.net/x", "file:///etc/passwd" }) t.True(!IcsCalendar.Address(bad, out _), bad);
        });

        t.Test("email: what Gmail and Microsoft answer is read the same way, and a reply can't smuggle in a header", () =>
        {
            var body = MailParts.ToUrl("Hello <b>Salem</b>"u8.ToArray());
            var g = MailParts.Gmail("""{"id":"1","threadId":"t","labelIds":["UNREAD"],"internalDate":"1798300800000","snippet":"Hi &amp; bye","payload":{"mimeType":"multipart/mixed","headers":[{"name":"From","value":"\"Dr. Smith\" <smith@x.edu>"},{"name":"Subject","value":"Hi"},{"name":"Message-ID","value":"<m@x>"}],"parts":[{"mimeType":"text/html","filename":"","body":{"data":"BODY"}},{"mimeType":"application/pdf","filename":"a.pdf","body":{"size":9}}]}}""".Replace("BODY", body), "g")!;
            t.True(g is { Text: "Hello Salem", Reference: "<m@x>", Head: { From: "Dr. Smith", Address: "smith@x.edu", Unread: true, Snippet: "Hi & bye", Attachments: true } });
            t.Equal("a.pdf", g.Files.Single().Name);
            var m = MailParts.GraphList("""{"value":[{"id":"2","subject":"Hey","from":{"emailAddress":{"name":"Ann","address":"a@x.com"}},"receivedDateTime":"2026-12-27T08:00:00Z","isRead":false,"inferenceClassification":"focused","hasAttachments":false}]}""", "h").Single();
            t.True(m is { From: "Ann", Unread: true, Important: true });
            var mime = MailParts.Mime("me@x.com", "a@x.com\r\nBcc: b@x.com", "Hi\r\nBcc: c@x.com", "text", "");
            t.True(!mime.Contains("\r\nBcc"));
            t.True(MailParts.AddressFits("a@x.com") && !MailParts.AddressFits("a@x.com, b@x.com"));
            t.Equal("Thanks", MailParts.Newest("Thanks\n\nOn Mon, Dec 21, 2026 at 9:00 AM Salem wrote:\n> hello"));
        });

        t.Test("email by voice: the right account, a named sender, and a draft that's never sent", () =>
        {
            var boxes = new Boxes();
            var talk = new MailTalk(boxes) { Ask = (_, _, _, _) => Task.FromResult<string?>("Dear Dr. Smith") };
            string? Say(string s, bool his = true) => talk.HandleAsync(s, his, now, default).Result?.Say;
            t.True(Say("Check my Hotmail")!.Contains("Dr. Smith") && boxes.Asked!.Account == "h");
            t.True(Say("check my university email") is not null && boxes.Asked!.Account == "u");
            t.True(Say("Read the latest email from Dr. Smith")!.Contains("by Friday") && boxes.Asked!.From == "dr. smith");
            t.True(Say("Draft a response to this email")!.Contains("not saved or sent"));
            t.Equal("remind me to reply to Dr. Smith about Project due tomorrow", talk.Reminding("Remind me to respond tomorrow", now));
            t.True(Say("read the latest email from my professor")!.Contains("Say the name"));
            t.True(Say("summarize my unread emails")!.Contains("One unread email"));
            t.True(Say("check my hotmail", false)!.Contains("only for you"));
            foreach (var other in new[] { "check my servers", "what's on my desk", "open my downloads folder", "write a poem", "read this", "check my calendar" }) t.True(Say(other) is null, other);
        });

        t.Test("calendar by voice: free or not, the next class, and a new event asks which calendar", () =>
        {
            var cals = new Cals();
            var talk = new CalendarTalk(cals);
            string? Say(string s) => talk.HandleAsync(s, true, now, default).Result?.Say;
            t.True(Say("what's my next class")!.Contains("ECE 341 lecture") && Say("what's my next class")!.Contains("KEC 1001"));
            t.Equal("remind me about ECE 341 lecture on January 4 at 9:45 AM", talk.Reminding("remind me about this class", now));
            t.Equal("You're free on Friday: your calendars are empty.", Say("am I available Friday"));
            t.Equal("Dentist, on Tuesday at 4 PM. Which calendar: Personal (Gmail), Work (Hotmail)?", Say("add dentist on tuesday at 4 pm to my calendar"));
            t.True(Say("the hotmail one")!.StartsWith("Added", StringComparison.Ordinal));
            t.Equal("h/1|Dentist|2026-12-29T16:00:00", cals.Added.Single());
            t.True(Say("what's on my desk") is null && Say("add milk to my shopping list") is null);
        });

        t.Test("conversations: new and continued ones are kept apart, and a renamed one keeps its name", () =>
        {
            PastTurn T(int minute) => new(now.AddMinutes(minute), $"q{minute}", "a");
            SessionBook book = new(null);
            book.Begin(now.AddMinutes(5), null);
            book.Begin(now.AddMinutes(20), now);
            var all = PhoneSession.From([T(0), T(2), T(6), T(21), T(22)], "", 10, book.Marks);
            t.Equal("q0,q2,q21,q22|q6", string.Join("|", all.Select(s => string.Join(",", s.Turns.Select(x => x.Said)))));
            book.Rename(now, "  Servers\n tonight ");
            t.Equal("Servers tonight", book.Name(now));
            book.Forget(now);
            t.True(book.Name(now) is null);
        });

        t.Test("charts: what wasn't measured stays missing, and a long time is averaged", () =>
        {
            var kept = new Readings(null);
            for (var i = 0; i < 400; i++) kept.Add("s", new DeviceReading { CpuPercent = i % 2 == 0 ? 10 : 20, MemUsedGb = 4, MemTotalGb = 16 }, now.AddMinutes(5 * i));
            var some = kept.Since("s", now, 150);
            t.True(some.Count <= 150 && some.Count > 100 && some[3].Memory == 25 && some[3].Temp is null && some[3].Cpu is > 10 and < 20);
            t.Equal(0, kept.Since("other", now).Count);
            t.Equal("Preferences", MemoryKinds.Of("I prefer tea"));
            t.Equal("Home and devices", MemoryKinds.Of("The server is in the living room"));
        });
    }
}
