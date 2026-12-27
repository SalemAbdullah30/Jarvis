using Jarvis.Core.Server;
using Jarvis.Core.Tv;

namespace Jarvis.Tests;

/// <summary>The TV and the computer on it. The stand-in does what his TV did on 27 December: it names the app in front, never the HDMI input.</summary>
internal static class TvTests
{
    private sealed class Fake : ITv
    {
        public TvState State { get; set; } = new(true, true, "com.mediatek.wwtv.tvcenter", 27);
        public List<string> Sent { get; } = [];
        public bool Deaf, Asleep;
        /// <summary>The number the TV shows for each of its inputs: not the maker's number.</summary>
        public Dictionary<string, int> Sockets = new() { ["HW4"] = 1, ["HW5"] = 2, ["HW6"] = 3 };
        public int Shows;
        /// <summary>The Home key was just pressed: this many links are swallowed.</summary>
        public int Held;
        public Task<string?> KeyAsync(string key, CancellationToken ct)
        {
            Sent.Add(key);
            if (Deaf) return Task.FromResult<string?>(null);
            State = key switch
            {
                "POWER" => State with { On = !(State.On ?? false) }, "SETTINGS" => State with { App = "com.android.tv.settings" }, "HOME" => State with { App = "com.google.android.tvlauncher" }, "BACK" when State.App.EndsWith("backdrop") => State with { App = "com.google.android.tvlauncher" },
                "VOLUME_UP" => State with { Volume = State.Volume + 1 }, "VOLUME_DOWN" => State with { Volume = State.Volume - 1 }, "VOLUME_MUTE" => State with { Muted = !State.Muted, Volume = 0 }, _ => State,
            };
            return Task.FromResult<string?>(null);
        }
        public Task<string?> LinkAsync(string url, CancellationToken ct)
        {
            Sent.Add(url.Contains("HW") ? url[^3..] : url);
            if (url.Contains("twitch")) return Task.FromResult<string?>("it refuses that");
            if (Held > 0) { Held--; return Task.FromResult<string?>(null); }
            if (!Deaf && url.Contains("HW")) Shows = Sockets.GetValueOrDefault(url[^3..]);
            if (!Deaf) State = State with { App = url.Contains("HW") ? "com.mediatek.wwtv.tvcenter" : url.Contains("youtube") ? "com.google.android.youtube.tv" : url.Contains("netflix") ? "com.netflix.ninja" : "com.esaba.downloader" };
            return Task.FromResult<string?>(null);
        }
        public Task<bool> UntilAsync(Func<TvState, bool> there, TimeSpan patience, CancellationToken ct)
        {
            if (State is { Muted: false, Volume: 0 } && patience > TimeSpan.Zero && !there(State)) State = State with { Volume = 20 }; // its real volume comes a moment after unmuting
            return Task.FromResult(there(State));
        }
        public Task WakeAsync(CancellationToken ct) { if (Asleep) State = State with { Connected = true }; return Task.CompletedTask; }
    }

    private static string P(string said, bool here = true, bool steering = false) => TvTalk.Parse(said, here, steering) is not { } o ? "-" : $"{o.Verb}{(o.What.Length > 0 ? " " + o.What : "")}{(o.Port > 0 ? " " + o.Port : "")}{(o.Level > 0 ? " " + o.Level : "")}";

    public static void Add(TestRunner t)
    {
        t.Test("tv: what he says about it, and what stays the computer's", () =>
        {
            foreach (var s in new[] { "Switch to Server 1.", "Jarvis, switch the TV to server one please", "go to server won", "take me to the production server", "change over to Server 1 now", "show me server 1 on the TV", "can you switch to server one?", "control server 1" }) t.Equal("Input server1", P(s), s);
            foreach (var s in new[] { "Switch back to Jarvis.", "go back to Jarvis", "switch to server two", "back to Jarvis", "switch the TV back to your screen", "return to Jarvis" }) t.Equal("Input server2", P(s), s);
            foreach (var s in new[] { "switch to HDMI 2", "HDMI two", "change the input to HDMI 2", "put the TV on hdmi 2", "go to HDMI to" }) t.Equal("Input 2", P(s), s);
            foreach (var (said, clean) in new[] { ("Switch back to Jarvis.", "Switch back to Jarvis."), ("Jarvis, switch back to Jarvis", "Switch back to Jarvis"), ("Open Steam, Jarvis.", "Open Steam."), ("open Steam Jarvis", "Open Steam"), ("What are you up to, Jarvis?", "What are you up to?"), ("turn the TV on Jarvis", "Turn the TV on"), ("where should we go to, Jarvis?", "Where should we go to?") }) t.Equal(clean, ListenGate.StripName(said), said);
            t.Equal("Input server2", P("switch back", here: false)); t.Equal("-", P("switch back"));
            foreach (var s in new[] { "turn on the TV", "turn the TV on", "wake up the television", "Jarvis, switch on my TV" }) t.Equal("On", P(s), s);
            foreach (var s in new[] { "turn off the TV", "TV off", "switch the TV off please", "shut off the television" }) t.Equal("Off", P(s), s);
            foreach (var s in new[] { "TV volume up", "turn up the TV", "turn the TV up a bit", "make the TV louder", "turn the volume up on the TV", "raise the volume of the TV" }) t.Equal("Louder", P(s), s);
            foreach (var s in new[] { "turn the TV down", "lower the TV volume" , "TV volume down" }) t.Equal("Quieter", P(s), s);
            foreach (var s in new[] { "set the TV volume to 30", "TV volume 30", "put the volume at 30% on the TV" }) t.Equal("Volume 30", P(s), s);
            t.Equal("Mute", P("mute the TV")); t.Equal("Unmute", P("unmute the TV"));
            foreach (var s in new[] { "open YouTube on the TV", "launch Netflix on my TV", "put Netflix on the TV", "open the TV's YouTube app" }) t.True(P(s).StartsWith("App "), s);
            t.Equal("Key home", P("press home on the TV")); t.Equal("Key back", P("go back on the TV")); t.Equal("Key down", P("TV down")); t.Equal("Key home", P("go to the home screen on the TV"));
            t.Equal("Status", P("is the TV on?")); t.Equal("Status", P("what's on the TV?")); t.Equal("Status", P("which computer am I controlling?"));
            // The computer's own: unless another one is on the TV, or he's steering the TV.
            foreach (var s in new[] { "volume up", "turn it down", "mute", "go back", "down", "play", "open YouTube", "switch to Firefox", "switch to the YouTube tab", "open Netflix", "turn on my PC", "turn on server one", "how is server one", "restart server one", "show me the photo on the TV",
                "take a photo of my desk and show it to me on the TV", "switch the sound to the TV", "what is on my screen", "play the first video", "I watched TV yesterday", "the TV is too loud these days", "go to the home folder", "switch to the second monitor" }) t.Equal("-", P(s), s);
            t.Equal("Louder", P("volume up", here: false)); t.Equal("Volume 20", P("set the volume to 20", here: false)); t.Equal("Key down", P("down", steering: true)); t.Equal("Key ok", P("OK", steering: true)); t.Equal("-", P("play", steering: true));
            foreach (var s in ToolBook.All.Where(x => x.Area == "tv")) t.True(TvTalk.Knows(s.Words.Replace("{what}", s.Name == "tv_key" ? "back" : "netflix").Replace("{where}", s.Name switch { "tv_input" => "server 1", "tv_power" => "off", _ => "up" })), s.Name);
        });

        t.Test("tv: HDMI numbers are the TV's own, learned from what he reads on it, in any order its maker chose", () =>
        {
            foreach (var order in new[] { new[] { 1, 2, 3 }, [3, 1, 2], [2, 3, 1] })
            {
                var tv = new Fake { Sockets = new() { ["HW4"] = order[0], ["HW5"] = order[1], ["HW6"] = order[2] } }; var set = new TvSettings { Address = "192.168.1.9" };
                var talk = new TvTalk(set, tv, () => { }); var now = new DateTime(2026, 12, 27, 3, 0, 0);
                TvReply? Say(string s) { now = now.AddSeconds(5); return talk.HandleAsync(s, true, now, default).Result; }
                tv.Shows = 9; t.True(Say("switch to HDMI 1") is { Ok: false } first && first.Say.Contains("learn the TV inputs") && tv.Shows == 9, "nothing is guessed");
                Say("learn the TV inputs"); t.True(talk.Learning);
                Say($"HDMI {tv.Shows}"); Say($"it says HDMI {order[0]}"); t.True(talk.Learning && tv.Shows == order[1], "an answer heard twice isn't the next input's");
                Say($"{tv.Shows}"); t.True(Say($"HDMI {tv.Shows}")!.Ok && !talk.Learning);
                foreach (var from in new[] { 1, 2, 3 }) foreach (var to in new[] { 1, 2, 3 })
                {
                    Say($"switch to HDMI {from}"); t.True(Say($"switch to HDMI {to}")!.Ok); t.Equal(to, tv.Shows);
                    Say($"switch to HDMI {to}"); t.Equal(to, tv.Shows); // twice doesn't go on to another
                    tv.State = tv.State with { App = "com.google.android.tvlauncher" }; tv.Held = 1; t.True(Say($"switch to HDMI {to}")!.Ok); t.Equal(to, tv.Shows);
                    tv.State = tv.State with { App = "com.google.android.backdrop" }; tv.Shows = 0; t.True(Say($"switch to HDMI {to}")!.Ok); t.Equal(to, tv.Shows);
                }
                Say("switch to server 1"); t.Equal(2, tv.Shows); Say("switch to HDMI 3"); t.True(!talk.Here, "nothing of his is on HDMI 3"); Say("switch back to Jarvis"); t.Equal(1, tv.Shows);
                Say("server 1 is on HDMI 3"); Say("switch to server 1"); t.Equal(3, tv.Shows);
            }
        });

        t.Test("tv: he says what it shows instead, and the wrong number is forgotten; guesses from an older file aren't used", () =>
        {
            var tv = new Fake(); var set = new TvSettings { Address = "192.168.1.9", Learned = true }; set.Inputs[0].Link = TvSettings.Candidates[1]; set.Inputs[1].Link = TvSettings.Candidates[2];
            var talk = new TvTalk(set, tv, () => { }); var now = new DateTime(2026, 12, 27, 3, 0, 0);
            TvReply? Say(string s) { now = now.AddSeconds(5); return talk.HandleAsync(s, true, now, default).Result; }
            Say("switch to HDMI 2"); t.True(Say("That's HDMI 3, not 2.")!.Ok); Say("That's HDMI 3, not 2.");
            t.True(set.Inputs[2].Link.EndsWith("HW6") && set.Inputs[1].Link.Length == 0); t.True(!Say("switch to HDMI 2")!.Ok); Say("switch to HDMI 3"); t.Equal(3, tv.Shows);
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, """{"address":"192.168.1.9","inputs":[{"port":1,"computer":"server2","name":"Server 2","link":"content://x/HW5","seen":true},{"port":2,"computer":"server1","name":"Server 1","link":"content://x/HW6"}]}""");
                var old = TvSettings.Load(file); t.True(old.Inputs.Count == 3 && old.Inputs.All(i => i.Link.Length == 0 && !i.Seen) && old.Inputs[1].Computer == "server1" && old.Address == "192.168.1.9");
            }
            finally { File.Delete(file); }
        });

        t.Test("tv: an input is only reported after he has seen it, and his orders follow the computer on it", () =>
        {
            var tv = new Fake(); var set = new TvSettings { Address = "192.168.1.9", Learned = true }; var saved = 0; for (var i = 0; i < 3; i++) set.Inputs[i].Link = TvSettings.Candidates[i];
            var talk = new TvTalk(set, tv, () => saved++);
            var now = new DateTime(2026, 12, 27, 3, 0, 0);
            TvReply? Say(string s, bool his = true) { now = now.AddSeconds(5); return talk.HandleAsync(s, his, now, default).Result; }

            var asked = Say("Switch to Server 1")!;
            t.True(asked.Ok && asked.Say.EndsWith("Does the TV say HDMI 2?")); t.True(tv.Sent.SequenceEqual(["SETTINGS", "HW5"]));
            t.True(!talk.Here && !talk.Confirmed && talk.ShowsMe == false && saved == 1); t.True(talk.Refusal.Contains("Server 1"));
            t.True(Say("yes, I see it")!.Ok && talk.Confirmed && set.Inputs[1].Seen); t.Null(Say("yes")); // that was answered
            t.True(Say("volume up")!.Say.Contains("32")); // the TV's: he's not on this computer
            t.True(Say("switch back to Jarvis")!.Say.EndsWith("Does the TV say HDMI 1?") && talk.Here && talk.ShowsMe == true); Say("yep");
            t.Null(Say("volume up"));

            Say("switch to HDMI 2"); var black = Say("no, it's black")!;
            t.True(!black.Ok && talk.Here && black.Say.Contains("Which number"), "no picture: his orders stay with this computer");
            Say("switch to server 1"); t.Null(Say("what time is it")); t.True(!talk.Here && !talk.Confirmed); t.Null(Say("yes"));
            t.True(talk.Answer(true).Ok && talk.Confirmed, "the app's button");
            Say("switch back"); tv.Deaf = true; tv.Sent.Clear();
            t.True(!Say("switch to server 1")!.Ok && talk.Here, "a TV that doesn't react is not switched"); t.True(tv.Sent.SequenceEqual(["SETTINGS"]));
            tv.State = tv.State with { App = "com.netflix.ninja" }; t.True(!Say("switch to server 1")!.Ok && talk.Here);
            t.True(!Say("switch to HDMI 4")!.Ok); t.True(!Say("turn off the TV", his: false)!.Ok);
        });

        t.Test("tv: power, sound and apps are what the TV reports, and one that isn't installed is said", () =>
        {
            var tv = new Fake(); var talk = new TvTalk(new TvSettings { Address = "192.168.1.9" }, tv, () => { });
            var now = new DateTime(2026, 12, 27, 3, 0, 0);
            string Say(string s) { now = now.AddSeconds(5); return talk.HandleAsync(s, true, now, default).Result is { } r ? (r.Ok ? "" : "NOT: ") + r.Say : "-"; }
            t.Equal("The TV's volume is 20.", Say("TV volume 20")); t.Equal("The TV is muted.", Say("mute the TV")); t.Equal("The TV is already muted.", Say("mute the TV")); t.Equal("The TV's volume is 25.", Say("turn the TV up")); t.True(!tv.State.Muted);
            t.Equal("YouTube is open on the TV.", Say("open YouTube on the TV")); t.True(talk.ShowsMe == false);
            t.Equal("NOT: Spotify didn't open on the TV. It doesn't seem to be installed there.", Say("open Spotify on the TV")); t.True(Say("open Twitch on the TV").StartsWith("NOT: The TV didn't open Twitch"));
            t.Equal("The TV is on its home screen.", Say("press home on the TV")); t.Equal("Sent down to the TV.", Say("down")); t.Equal("Sent OK to the TV.", Say("ok")); t.Equal("-", Say("open Firefox")); t.Equal("-", Say("down"));
            t.Equal("The TV is off.", Say("turn off the TV")); t.True(Say("open Netflix on the TV").StartsWith("NOT: The TV is off")); t.Equal("The TV is on.", Say("turn on the TV")); t.Equal("The TV is already on.", Say("turn on the TV"));
            tv.Deaf = true; t.True(Say("turn off the TV").StartsWith("NOT: ")); t.Equal("NOT: The TV's volume is 25, not 60: it stopped reacting.", Say("TV volume 60"));
            tv.Deaf = false; tv.State = tv.State with { Connected = false, Problem = "it doesn't answer" }; t.Equal("NOT: I can't reach the TV: it doesn't answer.", Say("mute the TV")); tv.Asleep = true; t.Equal("The TV is muted.", Say("mute the TV"));
            t.Equal("NOT: I'm not paired with the TV yet. Run jarvis tv pair on the server.", new TvTalk(new(), tv, () => { }).HandleAsync("mute the TV", true, now, default).Result is { } r ? (r.Ok ? "" : "NOT: ") + r.Say : "-");
            var open = new[] { new WindowInfo("1", "Firefox", "firefox_firefox.desktop", "", true, false, false, false), new WindowInfo("2", "Ptyxis", "org.gnome.Ptyxis.desktop", "", false, false, false, false) };
            string? No(DesktopKind k, string window = "", string app = "", string value = "", string target = "") => AgentLimits.Refuse(new(k, target, value, window, app), open);
            t.True(No(DesktopKind.Minimize, "1") is null && No(DesktopKind.Close, "1") is null && No(DesktopKind.Open, app: "firefox_firefox.desktop") is null && No(DesktopKind.VolumeUp) is null && No(DesktopKind.OpenUrl, value: "https://example.com") is null);
            t.True(No(DesktopKind.Close, "2") is not null && No(DesktopKind.Close) is not null && No(DesktopKind.Close, "9") is not null && No(DesktopKind.Open, app: "org.gnome.Terminal.desktop") is not null && No(DesktopKind.Open, target: "firefox") is not null, "never a terminal, never one that isn't named exactly");
            foreach (var k in new[] { DesktopKind.Type, DesktopKind.Press, DesktopKind.Click, DesktopKind.Drag, DesktopKind.ReadClipboard, DesktopKind.Screenshot, DesktopKind.Lock, DesktopKind.Settings, DesktopKind.SetSound }) t.True(No(k, "1") is not null, k.ToString());
            t.True(!AgentLimits.Path("/desktop/run") && !AgentLimits.Path("/desktop/files") && !AgentLimits.Path("/desktop/capture") && !AgentLimits.Path("/desktop/read") && AgentLimits.Path("/desktop/state") && !AgentLimits.Sound("listen") && AgentLimits.Sound("play"));
            t.Equal("open Firefox", TvTalk.ForHome("open Firefox on Server 2")); t.Equal("close it", TvTalk.ForHome("close it on Jarvis.")); t.Null(TvTalk.ForHome("open Firefox"));
        });
    }
}
