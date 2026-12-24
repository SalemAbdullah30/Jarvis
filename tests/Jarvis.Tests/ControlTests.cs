using Jarvis.Core.Control;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Changing things on his machines: only what's approved, only after his yes, and only said to be done when it was seen.</summary>
internal static class ControlTests
{
    private const string Key = "ssh-ed25519 AAAA";
    private static readonly DeviceRegistry Two = new([
        new Device { Id = "server1", Name = "Server One", Url = "https://one.example", MachineId = "m1", Control = new() { Host = "one", HostKey = Key }, Services = [new() { Name = "WCS", Url = "https://wcs.example" }] },
        new Device { Id = "server2", Name = "Server Two", Source = "local", Control = new() { Via = "local" } },
    ]);

    /// <summary>The helpers on both machines, strict as the real ones: a confirmation is for one thing, once.</summary>
    private sealed class Pretend : IRemoteHands
    {
        public readonly Dictionary<string, List<ControlTarget>> On = new()
        {
            ["server1"] = [T("container", "kuwaitgates-mysql", "running", ControlVerb.Logs), T("container", "kuwaitgates-web", "running", ControlVerb.Logs, ControlVerb.Restart), T("container", "wcs-web", "running", ControlVerb.Logs, ControlVerb.Start, ControlVerb.Stop, ControlVerb.Restart),
                T("service", "nmbd", "failed", ControlVerb.Logs, ControlVerb.Restart), T("container", "twin", "running", ControlVerb.Restart), T("service", "twin", "running", ControlVerb.Restart), T("app", "firefox", "running", ControlVerb.Close)],
            ["server2"] = [T("container", "jarvis-test", "running", ControlVerb.Logs, ControlVerb.Start, ControlVerb.Stop, ControlVerb.Restart)],
        };
        public readonly List<string> Did = [], Asked = [];
        public string Log = "log|2026-12-25T00:00:01Z all good";
        public bool Silent, SilentOnDo, Off, Dies;
        private readonly Dictionary<string, string> _ready = [];
        private static ControlTarget T(string kind, string name, string state, params ControlVerb[] may) => new(kind, name, may, state);

        public Task<string?> AskAsync(Device d, string line, TimeSpan limit, CancellationToken ct)
        {
            Asked.Add(line);
            if (Silent) return Task.FromResult<string?>(null);
            var w = line.Split(' ');
            var all = On[d.Id];
            ControlTarget? Find(string kind, string name) => all.FirstOrDefault(x => x.Kind == kind && x.Name == name);
            string? Answer()
            {
                switch (w[1])
                {
                    case "list": return $"jarvis-control|1\nchanges|{(Off ? "off" : "on")}\n" + string.Join("\n", all.Select(x => $"target|{x.Kind}|{x.Name}|{string.Join(',', x.Allowed.Where(v => !Off || v == ControlVerb.Logs)).ToLowerInvariant()}|{x.State}|{x.Health}"));
                    case "logs": return $"logs|{w[2]}|{w[3]}\n{Log}";
                    case "prepare":
                        if (Off) return "error|changes off|";
                        var t = Find(w[3], w[4])!;
                        if (!t.Allowed.Contains(Enum.Parse<ControlVerb>(w[2], true))) return "error|not allowed|";
                        var token = (_ready.Count + 1).ToString("x32");
                        _ready[token] = string.Join(' ', w[2..]);
                        return $"ready|{token}|{t.State}|{t.Health}";
                    default:
                        if (!_ready.Remove(w[2], out var for_) || for_ != string.Join(' ', w[3..])) return "error|not confirmed|";
                        Did.Add($"{d.Id}: {for_}");
                        var i = all.IndexOf(Find(w[4], w[5])!);
                        var was = all[i].State;
                        all[i] = all[i] with { State = Dies ? "exited" : w[3] is "stop" or "close" ? "stopped" : "running" };
                        return SilentOnDo ? null : $"did|{(Dies ? "no" : "yes")}|{was}|{all[i].State}|";
                }
            }
            return Task.FromResult(Answer());
        }
    }

    private sealed class Talk
    {
        public readonly Pretend Hands = new();
        public readonly ActionMemory Did;
        public readonly DeviceTalk Devices = new(Two);
        private readonly ControlDialog _dialog;
        public readonly List<string> Changed = [];
        public DateTime Now = new(2026, 12, 25, 1, 0, 0);
        public Talk(string? file = null)
        {
            Did = new(file);
            _dialog = new(Two, Devices, Hands, Did) { Changed = (d, t, v) => Changed.Add($"{v} {t.Name}") };
        }

        public string Late(string said) => _dialog.TooLate(said, Now)?.Say ?? "";

        /// <summary>One sentence, as the brain passes it on. "" when it isn't for these controls.</summary>
        public string Say(string said, double after = 5, string from = "Phone", bool his = true)
        {
            Now = Now.AddSeconds(after);
            return (_dialog.AnswerAsync(said, from, his, Now, default).Result ?? _dialog.HandleAsync(said, from, his, Now, default).Result)?.Say ?? "";
        }
    }

    public static void Add(TestRunner t)
    {
        t.Test("control: a restart is asked about by name, done once after a yes, checked and remembered", () =>
        {
            var c = new Talk();
            t.Equal("Shall I restart the container wcs-web on Server One? It's running now, and will be away for a moment.", c.Say("Jarvis, restart the WCS web container on server one"));
            t.Equal(0, c.Hands.Did.Count);
            t.Equal("Restarted the container wcs-web on Server One. I checked: it's running again.", c.Say("Yes"));
            t.Equal("server1: restart container wcs-web", c.Hands.Did.Single());
            t.Equal("", c.Say("Yes")); // once
            t.Equal(1, c.Hands.Did.Count);
            t.True(c.Did.Last is { Ok: true, Device: "server1", Verb: "restart", Target: "wcs-web" });
            t.Contains("can't be taken back", c.Say("undo that"));
            t.Contains("Shall I restart the container wcs-web on Server One?", c.Say("do it again"));
        });

        t.Test("control: what isn't a yes to exactly that question does nothing", () =>
        {
            var c = new Talk();
            void Ask() => t.Contains("Shall I restart the container wcs-web", c.Say("restart wcs-web on server one"));
            foreach (var no in new[] { "no", "No, thanks.", "leave it", "how is server one doing?", "yes, stop it", "yes, restart nmbd", "yes, restart it on server two", "what does yes mean" })
            {
                Ask();
                c.Say(no);
                c.Say("yes"); // too late: the question is gone
                t.Equal(0, c.Hands.Did.Count);
            }
            Ask();
            t.Equal("", c.Say("yes", from: "Room"));          // from elsewhere
            Ask();
            t.Equal("", c.Say("yes", his: false));            // not him
            Ask();
            t.Contains("a while ago", c.Say("yes", after: 90)); // too late
            t.Contains("Only Salem", c.Say("restart wcs-web on server one", from: "Room", his: false));
            t.Equal(0, c.Hands.Did.Count);
            foreach (var yes in new[] { "yes please", "Yes, restart it.", "yes, restart wcs-web on Server One", "go ahead" }) { Ask(); c.Say(yes); }
            t.Equal(4, c.Hands.Did.Count);
        });

        t.Test("control: only what's approved; the refusal says how to approve it", () =>
        {
            var c = new Talk();
            t.Equal("You haven't approved that: I may not restart the container kuwaitgates-mysql on Server One. To approve it, run on it: sudo jarvis-control allow container kuwaitgates-mysql restart", c.Say("restart the kuwaitgates database on server one"));
            t.Contains("not stop", c.Say("stop kuwaitgates-web"));
            t.Contains("I don't restart or switch off Server One itself", c.Say("Restart server one"));
            t.Contains("don't see a container called postgres on Server One", c.Say("restart the postgres container on server one"));
            c.Hands.Off = true;
            c.Now = c.Now.AddMinutes(5);
            t.Contains("changes are switched off", c.Say("restart wcs-web on server one"));
            t.Contains("I may only look", c.Say("what can you control on server one?"));
            t.Equal(0, c.Hands.Did.Count);
        });

        t.Test("control: stop, undo, and undo is asked about too", () =>
        {
            var c = new Talk();
            t.Contains("stays off until it's started again", c.Say("stop the wcs web container"));
            t.Contains("I checked: it's off", c.Say("yes"));
            t.Equal("Stop wcs-web", c.Changed.Single());
            t.Equal("Shall I start the container wcs-web on Server One? It's off now.", c.Say("undo that"));
            t.Equal("Started the container wcs-web on Server One. I checked: it's running.", c.Say("yes"));
            t.Equal(2, c.Hands.Did.Count);
            t.True(c.Did.All()[0].Undone);
            t.Equal("The container wcs-web on Server One is already running, so there's nothing to do.", c.Say("start wcs-web on server one"));
            t.Contains("Shall I stop", c.Say("stop it"));
        });

        t.Test("control: said as it is when it fails, or when nobody knows", () =>
        {
            var c = new Talk { Hands = { Dies = true } };
            c.Say("restart wcs-web");
            t.Equal("The container wcs-web on Server One didn't come up properly: it's off. Ask me for its logs.", c.Say("yes"));
            t.True(c.Did.Last is { Ok: false });
            c = new Talk { Hands = { SilentOnDo = true } };
            c.Say("restart wcs-web");
            t.Contains("I lost contact with Server One", c.Say("yes"));
            t.Equal(1, c.Hands.Did.Count); // never twice
            t.True(c.Did.Last is { Ok: false });
            c = new Talk { Hands = { Silent = true } };
            t.Contains("can't reach Server One's controls", c.Say("restart wcs-web on server one"));
            var knocks = c.Hands.Asked.Count;
            t.Equal("", c.Say("start the music"));
            t.Equal("", c.Say("start the music"));
            t.Equal(knocks + 1, c.Hands.Asked.Count); // server two once, server one not again
        });

        t.Test("control: two things with one name, and more than one that fits", () =>
        {
            var c = new Talk();
            t.Equal("Which one: the container twin or the service twin?", c.Say("restart twin on server one"));
            t.Contains("Shall I restart the service twin", c.Say("the service"));
            t.Equal("Which one: the container kuwaitgates-web or the container wcs-web?", c.Say("restart the web container on server one"));
            t.Contains("Shall I restart the container kuwaitgates-web", c.Say("the kuwaitgates one"));
            c.Say("yes");
            t.Equal("server1: restart container kuwaitgates-web", c.Hands.Did.Single());
        });

        t.Test("control: his own name inside a name, and a yes that comes after the question is gone", () =>
        {
            var c = new Talk();
            c.Hands.On["server2"].Add(new("container", "jarvis-selftest", [ControlVerb.Restart], "running"));
            t.Contains("Shall I restart the container jarvis-test on my server?", c.Say("Jarvis, restart the container jarvis-test on server two"));
            t.Contains("leave it", c.Say("no"));
            t.Contains("haven't done anything", c.Late("yes"));
            t.Equal("", c.Late("yes")); // said once
        });

        t.Test("control: closing an app on another machine; here it stays with the desktop", () =>
        {
            var c = new Talk();
            t.Contains("Shall I close firefox on Server One? It's running now. Anything unsaved", c.Say("Close Firefox on server one"));
            t.Equal("Closed firefox on Server One. I checked: it's gone.", c.Say("yes"));
            t.Contains("can't open firefox", c.Say("undo that"));
            foreach (var mine in new[] { "close firefox", "open firefox", "close it", "start the music", "stop the music", "stop", "start a timer for five minutes", "undo that please and thanks", "turn on my PC", "turn off the lights", "restart the song", "is WCS up?", "log in to the website", "how is server one doing?", "stop talking" })
                t.Equal("", new Talk().Say(mine), mine);
        });

        t.Test("control: logs at once, in a sentence, with nothing secret in it", () =>
        {
            var c = new Talk();
            t.Contains("The container wcs-web on Server One: no errors in 1 line", c.Say("show me the logs of wcs-web on server one"));
            c.Hands.Log = "log|2026-12-25T00:00:01Z ready\nlog|2026-12-25T00:00:02Z Error: login failed for a@b.com password=hunter2 at 10.0.0.1:5432\nlog|2026-12-25T00:00:09Z Error: login failed for c@d.com password=x at 10.0.0.1:5439\nlog|2026-12-25T00:01:00Z 0 errors";
            var said = c.Say("any errors in its logs?");
            t.Contains("2 lines look like trouble in 4 lines", said);
            t.Contains("login failed for [address] password=[hidden]", said);
            t.False(said.Contains("hunter2") || said.Contains("a@b"));
            t.Contains("the last 2 lines", c.Say("read the last 2 lines of its logs"));
            t.Equal(0, c.Hands.Did.Count);
            t.Contains("Whose logs", new Talk().Say("show me the logs"));
            t.Contains("The container wcs-web on Server One is running", c.Say("is the container wcs-web running?"));
        });

        t.Test("control: secrets in logs, in the shapes they come in", () =>
        {
            foreach (var (raw, clean) in new[]
            {
                ("connect postgres://app:s3cret@db:5432/x", "connect postgres://[hidden]@db:5432/x"), ("Authorization: Bearer abc.def-123456", "Authorization: [hidden]"),
                ("{\"api_key\":\"sk-12345\",\"ok\":1}", "{\"api_key\":\"[hidden]\",\"ok\":1}"), ("your code is 482913", "your code is [hidden]"), ("jwt eyJhbGciOi.eyJzdWIi.abc", "jwt [hidden]"),
                ("call +965 5555 1234 now", "call [number] now"), ("key 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b", "key [hidden]"), ("GET /index.html 200 in 12ms", "GET /index.html 200 in 12ms"),
            }) t.Equal(clean, LogReading.Clean(raw), raw);
        });

        t.Test("control: nothing but a fixed verb and a plain name can go over the line", () =>
        {
            foreach (var bad in new[] { "a b", "a;b", "$(id)", "--help", "../x", "a\nb", "", "a|b" })
                t.True(Throws(() => ControlProtocol.Logs(new("container", bad, []), 5)), bad);
            t.True(Throws(() => ControlProtocol.Prepare(ControlVerb.Logs, new("container", "a", []))));
            t.True(Throws(() => ControlProtocol.Do("x", ControlVerb.Stop, new("container", "a", []))));
            t.Null(ControlProtocol.ParseList("bash: no such file"));
            t.Null(DeviceRegistry.Problem(Two.All));
            t.NotNull(DeviceRegistry.Problem([Two.All[1], new Device { Id = "x", Name = "X", Url = "https://x", MachineId = "m", Control = new() { Host = "-oProxyCommand=x", HostKey = Key } }]));
            t.NotNull(DeviceRegistry.Problem([Two.All[1], new Device { Id = "x", Name = "X", Url = "https://x", MachineId = "m", Control = new() { Via = "local" } }]));
        });

        t.Test("the model's instructions stay the same from minute to minute, so they're read once", () =>
        {
            var talk = new Jarvis.Core.Chat.Conversation("You are JARVIS.", 4, TimeSpan.FromMinutes(5));
            var a = talk.Build("hi", new(2026, 12, 25, 1, 0, 0), "Home.", steady: true);
            var b = talk.Build("what time is it?", new(2026, 12, 25, 1, 7, 0), "Home.", steady: true);
            t.Equal(a[0].Content, b[0].Content);
            t.Contains("1:07", b[^1].Content);
            t.Contains("Today is Friday 25 December 2026", b[0].Content);
            t.Equal("hi", a[^1].Content);
        });

        t.Test("control: remembered after a restart, and undone then", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"jarvis-control-{Guid.NewGuid():N}.json");
            try
            {
                var c = new Talk(file);
                c.Say("stop wcs-web on server one");
                c.Say("yes");
                var later = new Talk(file);
                later.Hands.On["server1"][2] = later.Hands.On["server1"][2] with { State = "exited" };
                t.Contains("Shall I start the container wcs-web on Server One?", later.Say("undo that", after: 60));
            }
            finally { File.Delete(file); }
        });
    }

    private static bool Throws(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
}
