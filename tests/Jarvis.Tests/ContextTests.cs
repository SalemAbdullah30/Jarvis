using System.Text.Json.Nodes;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Context on the server: what "it" is, undo and again, the real desktop, and lasting memory, over whole conversations.</summary>
internal static class ContextTests
{
    /// <summary>A desktop that behaves like GNOME's: a minimized window loses the front, a closed one is gone.</summary>
    internal sealed class PretendDesktop(params string[] installed) : IDesktop
    {
        public List<WindowInfo> Windows = [];
        public readonly List<DesktopCommand> Orders = [];
        public int Monitors = 1, Volume = 40, Delay, Swallow;
        public bool Stuck, Unreachable;
        /// <summary>With places: a full-HD screen (or two, side by side) with GNOME's bar and dock, and apps with a least size.</summary>
        public bool Places;
        public int Workspaces = 1, Workspace;
        public readonly Dictionary<string, (int W, int H)> Least = [];
        public ScreenReading? Reading;
        public string Clipboard = "";
        public Action<DesktopCommand>? Pressed;
        public static readonly Box Work = new(66, 32, 1854, 1048);
        private int _next = 100, _late;
        private Action? _coming;

        public Task<DesktopState?> StateAsync(CancellationToken ct)
        {
            if (_coming is not null && --_late <= 0) { _coming(); _coming = null; }
            return Task.FromResult(Unreachable ? null : new DesktopState(Windows.ToList(), installed.Select(a => new DesktopApp(Id(a), a)).ToList(), Monitors,
                Screens: !Places ? null : Enumerable.Range(0, Monitors).Select(i => new ScreenInfo(i, i == 0, new(i * 1920, 0, 1920, 1080), i == 0 ? Work : new(1920, 32, 1920, 1048))).ToList(), Workspaces: Workspaces, Workspace: Workspace));
        }

        public Task<ScreenReading?> ReadAsync(string windowId, CancellationToken ct) => Task.FromResult(Reading);

        public static string Id(string app) => $"org.test.{app.Replace(" ", "")}.desktop";

        public void Front(string app)
        {
            var w = Windows.First(x => x.App == app);
            Windows = [w with { Focused = true, Minimized = false }, .. Windows.Where(x => x.Id != w.Id).Select(x => x with { Focused = false })];
        }

        private void Set(string id, Func<WindowInfo, WindowInfo> how) => Windows = Windows.Select(w => w.Id == id ? how(w) : w).ToList();

        public Task<DesktopOutcome> DoAsync(DesktopCommand c, CancellationToken ct)
        {
            Orders.Add(c);
            if (c.Kind == DesktopKind.ReadClipboard) return Task.FromResult(new DesktopOutcome(true, Clipboard));
            if (Stuck) return Task.FromResult(new DesktopOutcome(true, "Done.")); // says yes, does nothing
            void Now()
            {
                switch (c.Kind)
                {
                    case DesktopKind.Open:
                        if (Swallow-- > 0) break;
                        var app = installed.First(a => Id(a) == c.AppId);
                        if (Windows.All(w => w.App != app)) Windows.Add(new WindowInfo((_next++).ToString(), app, c.AppId, app, Frame: Places ? new(300 + Windows.Count * 40, 200, 900, 600) : null, Workspace: Workspace));
                        Front(app);
                        break;
                    case DesktopKind.SwitchTo: Front(Windows.First(w => w.Id == c.WindowId).App); break;
                    case DesktopKind.Close: Windows.RemoveAll(w => w.Id == c.WindowId); break;
                    case DesktopKind.Minimize: Set(c.WindowId, w => w with { Minimized = true, Focused = false }); break;
                    case DesktopKind.Maximize: Set(c.WindowId, w => w with { Maximized = true, Minimized = false }); /* no focus, like GNOME */ break;
                    case DesktopKind.Restore: Set(c.WindowId, w => w with { Maximized = false, Fullscreen = false, Minimized = false }); break;
                    case DesktopKind.Fullscreen: Set(c.WindowId, w => w with { Fullscreen = true, Minimized = false }); break;
                    case DesktopKind.ExitFullscreen: Set(c.WindowId, w => w with { Fullscreen = false }); break;
                    case DesktopKind.Place:
                        var at = Box.Parse(c.Value)!;
                        var least = Least.GetValueOrDefault(Windows.First(w => w.Id == c.WindowId).App);
                        Set(c.WindowId, w => w with { Frame = at with { Width = Math.Max(at.Width, least.W), Height = Math.Max(at.Height, least.H) }, Minimized = false, Maximized = false, Fullscreen = false });
                        break;
                    case DesktopKind.ToWorkspace: Set(c.WindowId, w => w with { Workspace = int.Parse(c.Value) }); break;
                    case DesktopKind.Workspace: Workspace = int.Parse(c.Value); break;
                    case DesktopKind.SetClipboard: Clipboard = c.Value; break;
                    case DesktopKind.Press or DesktopKind.Click or DesktopKind.OpenUrl: Pressed?.Invoke(c); break;
                    case DesktopKind.MoveTo: Set(c.WindowId, w => w with { Monitor = int.Parse(c.Value) }); break;
                }
            }
            var was = Volume;
            Volume = c.Kind switch { DesktopKind.VolumeUp => Volume + 10, DesktopKind.VolumeDown => Volume - 10, DesktopKind.VolumeSet => int.Parse(c.Value), _ => Volume };
            if (Delay > 0) { (_coming, _late) = (Now, Delay); } else Now();
            return Task.FromResult(new DesktopOutcome(true, c.Kind is DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet ? $"Volume {Volume}." : "Done.", was, false));
        }

        public WindowInfo? Of(string app) => Windows.FirstOrDefault(w => w.App == app);
    }

    internal sealed class Talk
    {
        public readonly PretendDesktop Desk;
        public readonly ActionMemory Did;
        public readonly DesktopDialog Dialog;
        public DateTime Now = new(2026, 12, 24, 21, 11, 0);

        public Talk(string? file = null, Func<string, string, JsonObject, CancellationToken, Task<string?>>? model = null, params string[] open) : this(false, null, file, model, open) { }

        public Talk(bool places, LayoutBook? layouts, string? file, Func<string, string, JsonObject, CancellationToken, Task<string?>>? model, params string[] open)
        {
            Desk = new PretendDesktop("Firefox", "Calculator", "Text Editor", "Files") { Places = places };
            Did = new ActionMemory(file);
            Dialog = new DesktopDialog(Desk, Did, model, (_, _) => Task.CompletedTask, layouts);
            foreach (var app in open) Say($"open {app}");
        }

        /// <summary>One sentence, ten seconds after the last. "" when it isn't for the desktop.</summary>
        public string Say(string said, double after = 10)
        {
            Now = Now.AddSeconds(after);
            return (Dialog.AnswerAsync(said, Now, default).Result ?? Dialog.HandleAsync(said, Now, default).Result)?.Say ?? "";
        }
    }

    public static void Add(TestRunner t)
    {
        t.Test("context: the live session of 24 Dec, with the browser minimized and brought back", () =>
        {
            var c = new Talk();
            t.Equal("Firefox is open.", c.Say("Open browser"));
            t.Equal("Firefox: minimized.", c.Say("Minimize it"));
            t.True(c.Desk.Of("Firefox")!.Minimized);
            t.Equal("Firefox is in front.", c.Say("Bring it back", 89));
            t.True(c.Desk.Of("Firefox") is { Focused: true, Minimized: false });
            c.Say("minimize it");
            t.Equal("Firefox is in front.", c.Say("No bring back the browser"));
            t.Equal("Firefox: maximized.", c.Say("Maximize it"));
            t.Equal("Firefox: at its normal size.", c.Say("Make the browser smaller"));
            t.Contains("only one screen", c.Say("Move it to the right screen"));
        });

        t.Test("context: the same meaning in many wordings, none of them listed anywhere", () =>
        {
            foreach (var said in new[]
                     {
                         "Bring it back", "bring that back up", "can you get it back please", "Show it again", "show me that window", "pull it up", "Pull that back up for me",
                         "restore it", "unhide that", "bring the window back", "get that window back up", "Jarvis, bring it to the front", "put it in the foreground",
                         "switch back to it", "go back to that window", "bring back the one you minimized", "open it again", "Undo that", "undo", "put it back", "put it back how it was",
                         "take that back", "bring back Firefox", "bring the browser back up", "bring back the last one", "let me see it",
                     })
            {
                var c = new Talk(open: "firefox");
                c.Say("minimize it");
                var reply = c.Say(said);
                t.True(c.Desk.Of("Firefox") is { Focused: true, Minimized: false }, $"{said} => {reply}");
            }
        });

        t.Test("context: opening and closing again, by pointing", () =>
        {
            var c = new Talk(open: "calculator");
            t.Equal("Closed Calculator.", c.Say("close it"));
            t.Equal("Calculator is open.", c.Say("open it again"));
            t.Equal("Closed Calculator.", c.Say("now close that"));
            t.Contains("open again", c.Say("undo that"));
            t.NotNull(c.Desk.Of("Calculator"));
            t.Equal("Closed Calculator.", c.Say("do it again"));
            t.Equal("Calculator is open.", c.Say("reopen the one you closed"));
            c.Say("close it");
            c.Desk.Swallow = 1; // still on its way out: the first request is lost
            t.Equal("Calculator is open.", c.Say("open it again"));
            c.Say("minimize it");
            c.Say("maximize it");
            t.True(c.Desk.Of("Calculator")!.Focused);
            c.Say("close it");
            t.Equal("Calculator is already closed.", c.Say("close it"));
        });

        t.Test("context: the previous one, both, and the same for another", () =>
        {
            var c = new Talk(open: ["firefox", "calculator"]);
            t.Equal("Firefox is in front.", c.Say("go back to the previous one"));
            t.Equal("Calculator is in front.", c.Say("go back"));
            t.Equal("Calculator: minimized.", c.Say("hide it"));
            t.Equal("Firefox: minimized.", c.Say("and the browser too"));
            t.Equal("Calculator is in front. Firefox is in front.", c.Say("bring them both back"));
            t.Equal("Calculator: maximized.", c.Say("maximize the other one"));
            t.Equal("Firefox: maximized.", c.Say("same for firefox"));
            t.Equal("", c.Say("what about tomorrow"));
            t.Equal("Closed Firefox.", c.Say("close it"));
            t.Equal("Closed Calculator.", c.Say("no, the calculator"));
        });

        t.Test("context: everything: closed only after a yes (25 Dec)", () =>
        {
            var c = new Talk(open: ["firefox", "calculator", "files"]);
            t.Equal("That closes 3 windows: Files, Calculator, Firefox. Shall I?", c.Say("Close everything"));
            t.Equal("Very well, I'll leave it.", c.Say("no"));
            t.Equal(3, c.Desk.Windows.Count);
            c.Say("Minimize all the windows");
            t.True(c.Desk.Windows.All(w => w.Minimized));
            t.Contains("Shall I?", c.Say("close all my apps"));
            c.Say("yes");
            t.Equal(0, c.Desk.Windows.Count);
            t.Equal("Nothing is open.", c.Say("close everything"));
            c.Say("open firefox");
            t.Equal("Closed Firefox.", c.Say("close all windows")); // only one: nothing to ask
        });

        t.Test("context: undo puts back exactly what was, one step at a time", () =>
        {
            var c = new Talk(open: "firefox");
            c.Say("maximize it");
            c.Say("minimize it");
            c.Say("undo that");
            t.True(c.Desk.Of("Firefox") is { Maximized: true, Minimized: false, Focused: true });
            c.Say("undo that");
            t.True(c.Desk.Of("Firefox") is { Maximized: false, Minimized: false });
            c.Say("undo");
            t.Null(c.Desk.Of("Firefox")); // it wasn't open before
            t.Contains("nothing recent", c.Say("undo that"));
            c.Say("volume to 70");
            c.Say("turn it up");
            t.Equal("Volume 70.", c.Say("undo that"));
            t.Equal("Volume 40.", c.Say("undo that"));
            t.Equal("Volume 50.", c.Say("louder"));
            t.Equal("Volume 60.", c.Say("do that again"));
        });

        t.Test("context: several steps in one sentence, each about the one before", () =>
        {
            var c = new Talk();
            t.Equal("Firefox is open. Firefox: maximized.", c.Say("open firefox and maximize it"));
            t.Equal("Firefox: minimized. Calculator is open.", c.Say("minimize it then open the calculator"));
            t.Equal("Closed Calculator. Firefox is in front.", c.Say("close it and bring back the browser"));
            t.Equal("", c.Say("open the file and tell me what it says"));
            t.Equal(DesktopKind.Type, ContextOrders.ParseAll("type close it and bring it back")[0].Kind);
        });

        t.Test("context: what's really on the desktop wins over what was said", () =>
        {
            var c = new Talk(open: ["firefox", "calculator"]);
            c.Desk.Front("Firefox");               // he clicked Firefox himself, just now: "it" is still the calculator
            t.Equal("Calculator: minimized.", c.Say("minimize it"));
            t.Equal("Firefox: minimized.", c.Say("minimize it")); // the calculator already is, so only Firefox can be meant
            c.Desk.Windows.RemoveAll(w => w.App == "Calculator"); // closed by hand
            t.Equal("Calculator isn't open.", c.Say("maximize the calculator"));
            t.Equal("Calculator is open.", c.Say("bring back the calculator"));
            c.Say("minimize firefox"); // already so
            t.Contains("already", c.Say("minimize firefox"));
        });

        t.Test("context: two equally likely windows are asked about, and the answer is understood", () =>
        {
            Talk Moved()
            {
                var c = new Talk(open: ["firefox", "calculator"]);
                c.Now = c.Now.AddMinutes(5);
                c.Desk.Front("Firefox");
                t.Equal("Do you mean Firefox or Calculator?", c.Say("close it"));
                t.Equal(2, c.Desk.Windows.Count);
                return c;
            }
            t.Equal("Closed Calculator.", Moved().Say("the calculator"));
            t.Equal("Closed Firefox.", Moved().Say("The first one."));
            t.Equal("Closed Firefox.", Moved().Say("the browser"));
            t.Contains("leave it", Moved().Say("never mind"));
            t.Equal("Text Editor is open.", Moved().Say("open the text editor")); // a new order drops the question
            var late = Moved();
            t.Equal("", late.Say("calculator", 90));
            t.Equal(2, late.Desk.Windows.Count);
            var fresh = new Talk();
            t.Equal("Which app do you mean?", fresh.Say("open it"));
            t.Equal("Files is open.", fresh.Say("files"));
        });

        t.Test("context: only what the desktop shows is recorded as done", () =>
        {
            var c = new Talk(open: "firefox");
            t.Contains("Firefox is open", c.Say("What did you just do?"));
            c.Desk.Stuck = true;
            t.Contains("isn't minimized", c.Say("minimize it"));
            t.Contains("didn't work", c.Say("did that work?"));
            t.False(c.Did.Last!.Ok);
            t.Contains("hasn't closed", c.Say("close it"));
            t.False(c.Did.Last!.Ok);
            c.Desk.Stuck = false;
            c.Say("undo that");                    // the failed ones don't count: this takes back the opening
            t.Null(c.Desk.Of("Firefox"));
            c.Desk.Delay = 6;                      // slow to show, still seen
            t.Equal("Calculator is open.", c.Say("open calculator"));
            t.True(c.Did.Last!.Ok);
            c.Desk.Unreachable = true;
            t.Contains("can't reach the desktop", c.Say("minimize it"));
        });

        t.Test("context: talk with pointing words in it is still talk", () =>
        {
            var c = new Talk(open: "firefox");
            foreach (var said in new[]
                     {
                         "I like it", "that's great", "tell me more about that", "what is it", "do it", "I'll bring it back tomorrow", "she closed it", "how was it", "see you later",
                         "find my phone", "show me how to cook rice", "shut it down", "what about you", "me too", "turn it off", "bring me a coffee", "get well soon",
                     })
                t.Equal("", c.Say(said), said);
            t.Equal(1, c.Desk.Orders.Count);
        });

        t.Test("context: words the rules don't know go to the model, with a list to choose from; closing is asked first", () =>
        {
            JsonObject? asked = null;
            var answer = """{"action":"minimize","app":"Firefox"}""";
            var c = new Talk(null, (_, _, schema, _) => { asked = schema; return Task.FromResult<string?>(answer); }, "firefox");
            string Guess(string said) => c.Dialog.InterpretAsync(said, c.Now = c.Now.AddSeconds(5), default).Result?.Say ?? "";
            t.Equal("Firefox: minimized.", Guess("get that thing out of my face"));
            t.Contains("not_about_a_window", asked!.ToJsonString());
            t.Equal("", Guess("get that thing out of my face")); // it already is: a misreading, so nothing
            answer = """{"action":"close","app":"Firefox"}""";
            t.Equal("Shall I close Firefox?", Guess("get rid of that"));
            t.NotNull(c.Desk.Of("Firefox"));
            t.Equal("Closed Firefox.", c.Say("yes"));
            answer = """{"action":"not_about_a_window","app":"Firefox"}""";
            t.Equal("", Guess("make that sound nicer"));
            answer = "nonsense";
            t.Equal("", Guess("make that sound nicer"));
            asked = null;
            Guess("what do you think of that?");
            t.Null(asked); // a question isn't an order: the model isn't even asked
        });

        t.Test("context: the model gets the desktop's facts only for a request that could be about it", () =>
        {
            var c = new Talk(open: "firefox");
            c.Say("minimize it");
            t.Contains("Firefox (minimized)", c.Dialog.NoteForAsync("What did you just do?", c.Now, default).Result!);
            t.Contains("Minimize Firefox: worked", c.Dialog.NoteForAsync("which apps are open", c.Now, default).Result!);
            t.Null(c.Dialog.NoteForAsync("What's the capital of France?", c.Now, default).Result);
        });

        t.Test("context: actions survive a restart, and nothing typed, run or secret is written down", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "jarvis-test-" + Guid.NewGuid().ToString("N"), "actions.json");
            try
            {
                var c = new Talk(file, null, "firefox", "calculator");
                c.Say("type hunter2 is what I use");
                c.Did.Add(new ActionRecord(c.Now, ActionMemory.Command, "(a command you confirmed)", true, "exit code 0") { Value = "echo topsecret" });
                c.Did.Add(new ActionRecord(c.Now, "Chat", "my password is swordfish", true, "ok"));
                var text = File.ReadAllText(file);
                foreach (var secret in new[] { "hunter2", "topsecret", "swordfish" }) t.False(text.Contains(secret), secret);
                var again = new ActionMemory(file);
                t.Equal(c.Did.All().Count, again.All().Count);
                t.Equal("Calculator", again.Subjects(c.Now, TimeSpan.FromHours(1))[0].App);
                for (var i = 0; i < 60; i++) again.Add(new ActionRecord(c.Now, "Chat", "x", true, "y"));
                t.Equal(ActionMemory.Max, new ActionMemory(file).All().Count);
                File.WriteAllText(file, "{broken");
                t.Equal(0, new ActionMemory(file).All().Count);
            }
            finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
        });

        t.Test("context in the room: \"bring it back\" is for him only just after he did something", () =>
        {
            var now = new DateTime(2026, 12, 24, 21, 0, 0);
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            t.False(gate.Judge("Bring it back.", now).ForJarvis);
            t.False(gate.Judge("Undo that.", now).ForJarvis);
            gate.Did(now);
            t.True(gate.Judge("Bring it back.", now.AddSeconds(60)).ForJarvis);
            t.True(gate.Judge("Undo that.", now.AddSeconds(60)).ForJarvis);
            t.False(gate.Judge("Bring it back.", now.AddSeconds(60), ownerVoice: false).ForJarvis);
            t.False(gate.Judge("Do you want some tea?", now.AddSeconds(60)).ForJarvis);
            t.False(gate.Judge("Bring it back.", now.AddMinutes(3)).ForJarvis);
            t.Equal(ServerAct.Desktop, ServerRouter.Route("Bring it back"));
            t.Equal(ServerAct.Stop, ServerRouter.Route("Stop"));
            t.Equal(ServerAct.Chat, ServerRouter.Route("How are you"));
        });

        t.Test("lasting memory: preferences, instructions and facts are noticed; moods, plans and secrets aren't", () =>
        {
            foreach (var keep in new[]
                     {
                         "I prefer dark mode", "From now on call me boss", "My favourite colour is teal", "By the way, I'm allergic to peanuts", "I live in Kuwait City",
                         "Always answer in one sentence", "My wife's name is Sara", "I really like black coffee", "Never open Steam during work",
                     })
                t.NotNull(MemoryTalk.Lasting(keep));
            foreach (var pass in new[]
                     {
                         "I'm tired", "I like it", "I love that song", "My head is killing me", "My internet is slow", "I'm going to the shop", "What do I prefer?", "I use my PC now",
                         "my password is hunter2", "my wifi code is 12345", "I work late tonight", "My sister is coming over", "Open Firefox", "call me later", "my PIN is 4321",
                     })
                t.True(MemoryTalk.Lasting(pass) is null, pass);
        });

        t.Test("lasting memory: corrected, taken back and deleted in conversation, and still there after a restart", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "jarvis-test-" + Guid.NewGuid().ToString("N"), "memory.json");
            try
            {
                var now = new DateTime(2026, 12, 24, 21, 0, 0);
                var m = new LongTermMemory(file);
                var talk = new MemoryTalk(m, new ActionMemory());
                t.Null(talk.Handle("forget that", now));
                t.True(talk.Remember("my favourite colour is teal", "", now).Ok);
                t.Contains("My favourite colour is blue", talk.Handle("No, it's blue", now)!.Value.Say);
                t.Equal("My favourite colour is blue", m.All().Single().Text);
                t.Contains("My favourite colour is teal", talk.Handle("undo that", now)!.Value.Say);
                t.Contains("green", talk.Handle("Change my favourite colour to green", now)!.Value.Say);
                t.Null(talk.Handle("no, I don't think so", now));
                t.Null(talk.Handle("minimize it", now));
                t.Null(talk.Handle("it's cold", now));
                t.Null(talk.Handle("no, it's fine", now));
                t.Equal("My favourite colour is green", new LongTermMemory(file).All().Single().Text);
                t.Contains("Forgotten", talk.Handle("forget that", now)!.Value.Say);
                t.Equal(0, new LongTermMemory(file).All().Count);
                t.Null(talk.Handle("forget that", now));
                talk.Remember("I live in Kuwait", "", now);
                talk.Remember("I live in Texas", "", now);
                t.Equal("I live in Texas", m.All().Single().Text); // one place at a time
                t.False(talk.Remember("my wifi password is hunter2", "", now).Ok);
                t.False(File.ReadAllText(file).Contains("hunter2"));
                t.False(talk.Remember("the alarm code is 4471", "", now).Ok);
                m.Add("Always answer in Arabic numerals", now);
                for (var i = 0; i < 12; i++) m.Add($"The shed holds box number {i}", now);
                t.Contains("Always answer", m.Note("what's for dinner")!); // an instruction counts whatever the subject
            }
            finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
        });
    }
}
