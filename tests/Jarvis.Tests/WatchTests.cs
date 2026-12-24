using System.Security.Cryptography;
using System.Text;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Phone;
using Jarvis.Core.Push;
using Jarvis.Core.Watch;

namespace Jarvis.Tests;

/// <summary>Watching his machines: what counts as an incident, what's told, why it happened, and the notifications themselves.</summary>
internal static class WatchTests
{
    private static readonly DeviceRegistry Two = new([
        new Device { Id = "server1", Name = "Server One", Url = "https://one.example", MachineId = "m1", Role = "production", Services = [new() { Name = "WCS", Url = "https://wcs.example" }, new() { Name = "n8n", Url = "https://n8n.example" }] },
        new Device { Id = "server2", Name = "Server Two", Source = "local", Role = "JARVIS" },
    ]);

    private static DeviceReading Fine => new()
    {
        CpuPercent = 5, CpuTempC = 40, MemUsedGb = 5.5, MemTotalGb = 7.1, SwapUsedGb = 1, SwapTotalGb = 4, MemPressure = 0, SwapKbps = 5, Disks = [new("/", 100, 232, 120)], Uptime = TimeSpan.FromDays(3),
        Processes = [new("mysqld", 747, 1458, 2), new("firefox", 721, 603, 1), new("redis-server", 40, 0, 2)], FailedUnits = [], Alarms = [],
        Containers = [new("a", "wcs-final-web", 1, 100, "running", "", "Up 2 days"), new("b", "wcs-old", null, null, "exited", "", "Exited (1) 4 days ago")],
    };

    /// <summary>Two servers, a clock, and a phone that counts what it's told.</summary>
    private sealed class World
    {
        public readonly WatchSettings S = new();
        public readonly Incidents Log;
        public readonly Trend Trend = new();
        public readonly List<Notice> Phone = [];
        public DateTime Now = new(2026, 12, 25, 12, 0, 0);
        public DeviceReading? One = Fine;
        public bool Wcs = true, N8n = true;
        public readonly DeviceTalk Machines = new(Two);
        public readonly WatchTalk Talk;

        public World(string? file = null) { Log = new(file); Talk = new(Two, Log, Trend, S, Machines); }

        public DeviceAnswer Answer => new(Two.Find("server1")!, One is { } r ? r with { Services = Pages, Uptime = r.Uptime } : null, One is null ? "it doesn't answer over Tailscale" : null, Pages);
        private List<ServiceReading> Pages => [new("WCS", Wcs, Wcs ? "answers" : "answers with error 502"), new("n8n", N8n, N8n ? "answers" : "doesn't answer")];

        /// <summary>The same steps as the server's watch, a minute at a time.</summary>
        public World Pass(double minutes)
        {
            for (var i = 0; i < minutes; i++)
            {
                Now = Now.AddMinutes(1);
                if (One is { Uptime: { } up }) One = One with { Uptime = up + TimeSpan.FromMinutes(1) };
                var memory = Log.Memory("server1");
                var (wrong, judged) = Checks.Look(Answer, S, memory, (k, x) => Log.IsOpen("server1", k, x), Now);
                var changes = Log.Observe("server1", wrong, judged, Checks.Moments(Answer, memory, Now), S, Now);
                foreach (var c in changes.Where(c => c.Kind != ChangeKind.Over))
                {
                    var cause = Causes.Find(c.Incident.Kind, c.Incident.Subject, Answer, Log.OpenNow.Where(o => o != c.Incident).ToList(), Trend.Earlier("server1", Now), c.Incident.Known);
                    (c.Incident.Why, c.Incident.Serious, c.Incident.Do, c.Incident.Details) = (cause.Why, cause.Serious, cause.Do, cause.Details);
                }
                if (One is not null) Trend.Add("server1", One, Now);
                var tell = changes.Concat(Log.Held("server1").Where(h => changes.All(c => c.Incident != h.Incident))).Where(c => Log.Tell(c, S, Now)).ToList();
                if (tell.Count > 0) Phone.Add(Telling.Message(tell, "Server One", x => Log.Before(x, Now).Count, Now));
            }
            return this;
        }

        public string Ask(string said, bool follows = false) => Talk.Handle(said, Now, follows) ?? "";
        public string Why(string said) => Machines.Parse(said, Now) is { Why: true } q ? Talk.Why(q, [Answer], Now) ?? "" : "not a why";
    }

    public static void Add(TestRunner t)
    {
        t.Test("phone turns: an answer only ever goes to its own request (24 Dec)", () =>
        {
            var p = new PhoneTurns();
            PhoneTurns.Answer Reply(int turn, string text) => new(turn, "", text, null, default);
            var (first, _) = p.Ask("a", "slow question");
            var (second, fresh) = p.Ask("a", "next question"); // the app gave up on the first and asked something else
            t.True(fresh);
            t.True(p.Superseded("a", first).IsCancellationRequested);
            t.False(p.Superseded("a", second).IsCancellationRequested);
            p.Done("a", Reply(first, "slow answer"));
            t.False(p.Last("a")!.Turn > second - 1, "the slow answer must not pass for the new one");
            t.True(p.Waiting("a"));
            p.Done("a", Reply(second, "next answer"));
            t.Equal("next answer", p.Last("a")!.Reply);
            p.Done("a", Reply(first, "slow answer again"));
            t.Equal("next answer", p.Last("a")!.Reply, "an older one finishing late");
            t.Equal(1, p.Ask("b", "hello").Turn, "another phone counts for itself");
            t.Null(p.Last("b"));
            var (once, _) = p.Ask("a", "Undo that");
            var (again, twice) = p.Ask("a", "undo that"); // the connection dropped and he said it again
            t.Equal(once, again);
            t.False(twice, "an order isn't done twice");
            p.Done("a", Reply(once, "Undone."));
            t.True(p.Ask("a", "Undo that").Fresh, "once it's answered, saying it again means again");
        });

        t.Test("replies: a promise to look isn't an answer", () =>
        {
            t.Equal("The swap is high because memory is busy.", Promises.WithoutPromises("The swap is high because memory is busy. Let me check the status of the containers to see."));
            t.Equal("", Promises.WithoutPromises("Let me check that for you."));
            t.Equal("Paris, sir.", Promises.WithoutPromises("Paris, sir."));
        });

        t.Test("watch: it has to last, it's told once, and its end is told too", () =>
        {
            var w = new World().Pass(5);
            t.Equal(0, w.Phone.Count);
            w.Wcs = false;
            w.Pass(2);
            t.Equal(0, w.Phone.Count, "one bad minute isn't an incident");
            w.Pass(20);
            t.Equal(1, w.Phone.Count, "and it's told once");
            t.Equal("WCS is down on Server One", w.Phone[0].Title);
            t.Contains("the program behind it isn't answering", w.Phone[0].Body);
            t.True(w.Phone[0].Urgent);
            w.Wcs = true;
            w.Pass(5);
            t.Equal(2, w.Phone.Count);
            t.Equal("Resolved: WCS is up again", w.Phone[1].Title);
            t.Contains("It lasted", w.Phone[1].Body);
            w.Pass(30);
            t.Equal(2, w.Phone.Count);
        });

        t.Test("watch: a short peak and one missed page say nothing", () =>
        {
            var w = new World().Pass(3);
            for (var i = 0; i < 10; i++)
            {
                w.One = Fine with { CpuPercent = 99 };
                w.Wcs = false;
                w.Pass(1);
                w.One = Fine;
                w.Wcs = true;
                w.Pass(3);
            }
            t.Equal(0, w.Phone.Count);
            t.Equal(0, w.Log.All.Count);
        });

        t.Test("watch: coming and going is told once an hour, and counted", () =>
        {
            var w = new World().Pass(2);
            for (var i = 0; i < 4; i++) { w.Wcs = false; w.Pass(4); w.Wcs = true; w.Pass(6); }
            t.Equal(2, w.Phone.Count, "began and resolved, once each");
            t.Equal(4, w.Log.All.Count);
            w.Pass(40);
            w.Wcs = false;
            w.Pass(5);
            t.Equal(3, w.Phone.Count);
            t.Contains("It's happened 5 times in 30 days", w.Phone[2].Body);
        });

        t.Test("watch: a critical one that stays is told again after hours; one held back is told when the hour is over", () =>
        {
            var w = new World().Pass(2);
            w.N8n = false;
            w.Pass(7 * 60);
            t.Equal(2, w.Phone.Count);
            t.Contains("Still: n8n is down", w.Phone[1].Title);
            w = new World().Pass(2);
            w.N8n = false; w.Pass(4); w.N8n = true; w.Pass(4); w.N8n = false; w.Pass(10);
            t.Equal(2, w.Phone.Count);
            w.Pass(60);
            t.Equal(3, w.Phone.Count, "it came back within the hour and stayed");
        });

        t.Test("watch: the lent RAM stick quiets full swap, never real memory trouble", () =>
        {
            var full = Fine with { SwapUsedGb = 3.5 };
            var w = new World { One = full };
            w.Pass(15);
            t.Equal(1, w.Phone.Count, "without knowing why, full swap is worth a warning");
            w = new World { One = full };
            w.S.Known.Add(new() { Device = "server1", What = "one 8 GB RAM stick is on loan to Server Two", Kinds = [Kinds.Swap, Kinds.Hardware] });
            w.Pass(30);
            t.Equal(0, w.Phone.Count);
            t.Equal(Level.Notice, w.Log.OpenNow.Single().Level); // written down all the same
            t.Contains("on loan", w.Log.OpenNow.Single().Why);
            w.One = full with { MemPressure = 25, Uptime = w.One.Uptime };
            w.Pass(5);
            t.Equal(1, w.Phone.Count, "programs waiting for memory");
            t.Contains("waiting for memory", w.Phone[0].Title);
            w = new World { One = Fine with { SwapUsedGb = 3.9, MemUsedGb = 6.4 } };
            w.S.Known.Add(new() { Device = "server1", What = "one 8 GB RAM stick is on loan to Server Two", Kinds = [Kinds.Swap, Kinds.Hardware] });
            w.Pass(7);
            t.Contains("RAM and swap together", w.Phone.Single().Title);
        });

        t.Test("watch: a container that stops is news, one that never ran isn't; the exit code says how", () =>
        {
            var w = new World().Pass(5);
            t.Equal(0, w.Log.All.Count);
            foreach (var (status, why) in new[] { ("Exited (0) 1 minute ago", "stopped in the normal way"), ("Exited (137) 1 minute ago", "It was killed"), ("Exited (1) 1 minute ago", "ended with error 1") })
            {
                w = new World().Pass(3);
                w.One = Fine with { Containers = [new("a", "wcs-final-web", null, null, "exited", "", status)] };
                w.Wcs = false;
                w.Pass(5);
                var all = string.Join(" ", w.Phone.Select(p => p.Title + p.Body + p.Details));
                t.Contains("wcs-final-web", all);
                t.Contains(why, all);
            }
            w = new World().Pass(3);
            w.One = Fine with { Containers = [new("a2", "wcs-final-web", 1, 100, "running", "", "Up 1 second")] }; // a new version, same name
            w.Pass(10);
            t.Equal(0, w.Log.All.Count);
        });

        t.Test("watch: a machine that's gone is one message, and says whether its pages still answer", () =>
        {
            var w = new World().Pass(3);
            (w.One, w.Wcs, w.N8n) = (null, false, false);
            w.Pass(4);
            t.Equal("Server One doesn't answer", w.Phone.Last(p => p.Title.Contains("answer")).Title);
            t.Contains("off, frozen, or has no network", string.Join(" ", w.Phone.Select(p => p.Body)));
            t.True(w.Phone.Count <= 2);
            w = new World().Pass(3);
            w.One = null;
            w.Pass(4);
            t.Contains("only its monitoring", w.Phone.Single().Body);
        });

        t.Test("watch: a restart and missing RAM are noticed, also across JARVIS's own restart", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"jarvis-watch-{Guid.NewGuid():N}.json");
            try
            {
                var w = new World(file).Pass(3);
                t.Null(w.Log.Save());
                var later = new World(file) { Now = w.Now.AddMinutes(30), One = Fine with { Uptime = TimeSpan.FromMinutes(2), MemTotalGb = 3.5, MemUsedGb = 2 } };
                later.Pass(1);
                t.Equal(1, later.Phone.Count);
                var s = later.Phone[0].Title + " " + later.Phone[0].Body;
                t.Contains("has 3.5 gigabytes of RAM now instead of 7.1", s);
                t.Contains("restarted", s);
                later.Pass(10);
                t.Equal(1, later.Phone.Count);
            }
            finally { File.Delete(file); }
        });

        t.Test("watch: maintenance is written down, not told, unless it's still broken afterwards", () =>
        {
            var w = new World().Pass(3);
            t.Contains("without alerting you until 14:03", w.Ask("I'm going to restart Server One, give me two hours"));
            w.Wcs = false;
            w.Pass(30);
            t.Equal(0, w.Phone.Count);
            t.Contains("Server One until 14:03", w.Ask("Is any maintenance going on?"));
            t.Contains("as usual again", w.Ask("Maintenance is over"));
            w.Pass(1);
            t.Equal(1, w.Phone.Count);
            t.Contains("On which machine", w.Ask("start maintenance"));
        });

        t.Test("watch: muting, and quiet hours that only let critical ones through", () =>
        {
            var w = new World().Pass(3);
            t.Contains("No notifications until 12:33", w.Ask("Mute notifications for 30 minutes"));
            w.Wcs = false;
            w.Pass(20);
            t.Equal(0, w.Phone.Count);
            w.Pass(15);
            t.Equal(1, w.Phone.Count, "still down when the mute ended");
            w = new World();
            (w.S.QuietFrom, w.S.QuietTo) = ("11:00", "13:00");
            w.One = Fine with { SwapUsedGb = 3.5 };
            w.Pass(30);
            t.Equal(0, w.Phone.Count);
            w.Pass(40);
            t.Equal(1, w.Phone.Count);
        });

        t.Test("watch: why, from what's measured", () =>
        {
            var w = new World { One = Fine with { SwapUsedGb = 3.5 } };
            var s = w.Why("Why is the swap so high on Server One?");
            t.Contains("Server One: swap is 88 percent full. Most of it belongs to mysqld, 1.4 gigabytes and firefox, 603 megabytes.", s);
            t.Contains("Not serious now", s);
            t.Contains("Close firefox there: that frees about 1.3 gigabytes", w.Ask("What should I do?", true));
            t.Contains("Not serious now", w.Ask("How serious is it?", true));
            t.Contains("Measured: processor 5 percent", w.Ask("Tell me more", true));
            t.Equal("", w.Ask("How serious is it?"), "about something else in between");
            w.Talk.Noted(w.Machines.Parse("How is Server One?", w.Now)!, [w.Answer], w.Now);
            t.Equal("", w.Ask("Tell me more", true), "after an overview that's the machine's full report");
            t.Contains("Most of it belongs to mysqld", w.Ask("Why?", true));
            w = new World();
            w.Pass(1);
            w.Pass(30);
            w.One = Fine with { MemUsedGb = 6.9, Processes = [new("mysqld", 747, 1458), new("node", 2400)] };
            w.Trend.Add("server1", Fine with { Processes = [new("mysqld", 747, 1458), new("node", 300)] }, w.Now);
            t.Contains("node grew by 2.1 gigabytes", Causes.Find(Kinds.Memory, "", w.Answer, [], (Fine with { Processes = [new("mysqld", 747, 1458), new("node", 300)] }, TimeSpan.FromMinutes(40)), "").Why);
            t.Contains("more likely the cooling", Causes.Find(Kinds.Temperature, "", w.Answer with { Reading = Fine with { CpuTempC = 90 } }, [], null, "").Why);
            t.Contains("I see nothing wrong on Server One", new World().Why("Why is server one so slow?"));
        });

        t.Test("watch: asking what happened, and what's none of its business", () =>
        {
            var w = new World().Pass(5);
            t.Equal("", w.Ask("What happened?"));
            t.Contains("Nothing important on Server One since", w.Ask("Did anything go wrong on Server One today?"));
            w.Wcs = false; w.Pass(10); w.Wcs = true; w.Pass(10);
            var s = w.Ask("What happened?");
            t.Contains("WCS is down on Server One at 12:06", s);
            t.Contains("It was over after", s);
            t.Contains("log first", w.Ask("what do you recommend", true));
            t.Contains("Not in the last 30 days", w.Ask("Has this happened before?", true));
            t.Contains("Yes, it ended", w.Ask("Is it fixed?", true));
            t.Contains("WCS is down", w.Ask("What was that notification?"));
            foreach (var said in new[]
                     {
                         "What happened in the war?", "What happened to Michael Jackson?", "Why is the sky blue?", "Mute", "Mute the volume", "Turn on my PC", "Open Firefox", "Undo that", "How are you?", "What did you just do?", "Remember that maintenance costs 50 dinars",
                         "I'm going to open a new restaurant", "What's the news today?", "Why?", "Tell me more", "What should I do today?", "Set an alarm", "I'm going to work", "Any problems with my car?", "Close it",
                     })
                t.Equal("", w.Ask(said), said);
        });

        t.Test("watch: settings are checked, and one that's wrong isn't half used", () =>
        {
            var file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "config", "watch.example.json");
            var s = WatchSettings.Load(file, out var problem);
            t.Null(problem);
            t.Equal(WatchSettings.Defaults[Kinds.Cpu].Warn, s.For("server1", Kinds.Cpu).Warn);
            foreach (var (kind, limit) in s.Limits) t.Equal((WatchSettings.Defaults[kind].Warn, WatchSettings.Defaults[kind].Critical, WatchSettings.Defaults[kind].Minutes), (limit.Warn, limit.Critical, limit.Minutes), kind);
            t.NotNull(new WatchSettings { Limits = { ["speed"] = new() } }.Problem());
            t.NotNull(new WatchSettings { EverySeconds = 1 }.Problem());
            t.NotNull(new WatchSettings { QuietFrom = "late" }.Problem());
        });

        t.Test("push: encrypted exactly as the standard's own example (RFC 8291)", () =>
        {
            var mine = WebPush.Bytes("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
            using var key = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = WebPush.Bytes("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"), Q = new ECPoint { X = mine[1..33], Y = mine[33..] } });
            var made = WebPush.Encrypt("When I grow up, I want to be a watermelon"u8.ToArray(), "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", "BTBZMqHH6r4Tts7J_aSIgg", key, WebPush.Bytes("DGv6ra1nlYgDCS1FRnbzlw"));
            t.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", WebPush.Text(made));
        });

        t.Test("push: signed for one push service, and only sent to ones that are", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var token = WebPush.Authorization(key, "https://web.push.apple.com/abc", "mailto:a@example.com", DateTimeOffset.UnixEpoch)["vapid t=".Length..].Split(',')[0].Split('.');
            t.Contains("\"aud\":\"https://web.push.apple.com\"", Encoding.UTF8.GetString(WebPush.Bytes(token[1])));
            t.True(key.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), WebPush.Bytes(token[2]), HashAlgorithmName.SHA256));
            PushTarget To(string url) => new() { Endpoint = url, P256dh = WebPush.PublicKey(key), Auth = WebPush.Text(new byte[16]) };
            t.Null(To("https://web.push.apple.com/abc").Problem());
            foreach (var bad in new[] { "http://web.push.apple.com/a", "https://127.0.0.1/a", "https://push.apple.com.evil.example/a", "https://evilpush.apple.com.example/a", "https://a@web.push.apple.com/a", "https://web.push.apple.com:8443/a", "file:///etc/passwd", "" }) t.NotNull(To(bad).Problem());
        });
    }
}
