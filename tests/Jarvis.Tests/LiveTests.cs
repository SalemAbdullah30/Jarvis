using Jarvis.Core.Vision;

namespace Jarvis.Tests;

/// <summary>Looking on: starting and stopping it in his words, noticing movement without a model, and remembering the last few minutes.</summary>
internal static class LiveTests
{
    private static string Of(string said, bool on = false) => LiveTalk.Parse(said, on) is not { } o ? "-" : $"{o.Verb}{(o.Roles.Count > 0 ? " " + string.Join("+", o.Roles) : "")}";

    public static void Add(TestRunner t)
    {
        t.Test("live vision: looking on is told from one look, and from watching something else", () =>
        {
            t.Equal("Start user", Of("Keep looking at me"));
            t.Equal("Start desk", Of("Watch my desk"));
            t.Equal("Start desk", Of("Can you keep an eye on my desk?"));
            t.Equal("Start user", Of("Let's have a conversation while you look at me"));
            t.Equal("Start user+desk", Of("Keep watching me and my desk"));
            t.Equal("Start user", Of("Start live vision"));
            t.Equal("Start user+desk", Of("start live vision with both cameras"));
            t.Equal("Stop desk", Of("Stop looking at my desk"));
            t.Equal("Stop user", Of("stop watching me", true));
            t.Equal("Stop", Of("you can stop looking now", true));
            t.Equal("Stop user+desk", Of("Close both cameras", true));
            t.Equal("Status", Of("Are you still watching?"));
            t.Equal("Recent", Of("Did you see what I just did?", true));
            t.Equal("Recent", Of("What changed?", true));
            t.Equal("Recent desk", Of("what did I just put on my desk?", true));
            foreach (var said in new[] { "Look at me", "Look at my desk", "What do you see?", "watch a movie", "keep an eye on the server", "stop the video", "watch my server", "What changed?", "Did you see what I just did?",
                "start a timer", "close Firefox", "Close both cameras", "stop", "turn off the TV", "keep the volume low", "open YouTube", "show me my desk" })
                t.Equal("-", Of(said), said);
            foreach (var said in new[] { "What am I holding?", "open Firefox", "what's the weather?", "stop the music", "close Firefox", "what time is it?" }) t.Equal("-", Of(said, true), said);
        });

        t.Test("live vision: movement is noticed, noise and a change of light aren't, and a lasting change is told from a passing one", () =>
        {
            const int n = MotionWatch.Columns * MotionWatch.Rows;
            var at = new DateTime(2026, 12, 26, 20, 0, 0);
            var random = new Random(4);
            byte[] Scene(int light = 0, params int[] thing) => [.. Enumerable.Range(0, n).Select(i => (byte)(90 + light + random.Next(-3, 4) + (thing.Contains(i) ? 70 : 0)))];
            var watch = new MotionWatch();
            MotionWatch.Seen Next(byte[] map) => watch.Feed(map, at = at.AddMilliseconds(500));
            for (var i = 0; i < 20; i++) t.True(!Next(Scene()).Moving, "noise");
            t.True(!Next(Scene(40)).Moving, "the lamp");
            int[] cup = [.. Enumerable.Range(100, 10)];
            var first = Next(Scene(40, cup));
            t.True(first is { Moving: true, Peak: true, Over: false });
            var over = Enumerable.Range(0, 6).Select(_ => Next(Scene(40, cup))).Single(s => s.Over);
            t.True(over is { Lasting: true, Moving: false }, "the cup stays");
            Next(Scene(40, [.. cup, .. Enumerable.Range(300, 40)])); // a hand passes
            t.True(Enumerable.Range(0, 6).Select(_ => Next(Scene(40, cup))).Single(s => s.Over) is { Lasting: false }, "nothing is different after the hand");
            var overs = 0;
            for (var i = 0; i < 40; i++) if (Next(Scene(40, [.. Enumerable.Range(i % 2 * 50, 40)])).Over) overs++;
            t.True(overs is 3, $"20 s of moving is looked at now and then: {overs}");
        });

        t.Test("live vision: the map of a picture says where it's bright, and what happened is kept for minutes only", () =>
        {
            t.True(JpegPicture.Map([1, 2, 3], 4, 2) is null);
            var map = JpegPicture.Map(VisionTests.Grey, 2, 1)!;
            t.True(Math.Abs(map[0] - map[1]) > 80, $"one half is dark, the other light: {map[0]}, {map[1]}");
            var now = new DateTime(2026, 12, 26, 20, 0, 0);
            var log = new LiveLog();
            for (var i = 0; i < 12; i++) log.Add(new(now.AddSeconds(i), i % 2 == 0 ? "user" : "desk", [], false));
            t.Equal(LiveLog.Most, log.Last(null, now.AddSeconds(12)).Count);
            var last = log.Last("desk", now.AddSeconds(12))[0];
            t.Equal(now.AddSeconds(11), last.At);
            log.Tell(last, "a cup");
            t.Equal("a cup", log.Last(null, now.AddSeconds(12))[0].Said);
            t.Equal("about 20 seconds ago", LiveLog.Ago(now, now.AddSeconds(21)));
            t.Equal(0, log.Last(null, now.AddMinutes(6)).Count);
        });
    }
}
