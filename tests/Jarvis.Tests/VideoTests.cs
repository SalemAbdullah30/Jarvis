using Jarvis.Core.Vision;

namespace Jarvis.Tests;

internal static class VideoTests
{
    private static string P(string said, bool watching = false) => VideoTalk.Parse(said, watching) is not { } o ? "-" : $"{o.Verb}{(o.Role is { } r ? " " + r : "")}{(o.Both ? " both" : "")}{(o.Tv ? " tv" : "")}";

    public static void Add(TestRunner t)
    {
        t.Test("video: his own sentences of 27 December, and others nobody wrote down as rules", () =>
        {
            foreach (var said in new[]
            {
                "Jarvis, show me my desk live", "Show me a live video of my desk", "Open the live video on my desk", "Using the desk camera show me a live video", "Give me a live video of my desk", "Open the live video of my desk",
                "Turn on desk video I wanna see it live", "Turn on desk camera I wanna see it live", "I want to see my desk view live not a picture", "Start the desk camera stream", "Stream the desk camera", "show me the live video from the desk camera",
                "I don't want a picture, I want to watch my desk in real time", "let me watch my desk live", "can you put my desk on my phone as a live feed", "pull up the desk cam", "I'd like to see what's happening on the table, live stream please",
                "desk camera live", "my desk, live please", "show me my desk continuously", "open the desk camera and keep it running", "get the desk feed up on my phone screen", "show me a life video of my desk", "turn the desk camera on", "stream my desk to my phone",
                "show me a moving picture of my desk, not a still photo", "I need eyes on my desk right now, start the stream", "show my desk video in the app",
                "ورني مكتبي مباشر", "افتح بث مباشر للمكتب",
            }) t.Equal("Show desk", P(said), said);
            foreach (var said in new[] { "Show me a live video of myself", "stream my face", "show me myself live", "open the front camera live" }) t.Equal("Show user", P(said), said);
            foreach (var said in new[] { "Show me a live video", "I wanna live", "Show me the real-time webcam feed.", "Enable continuous camera monitoring.", "Open the camera preview and keep it running.", "go live", "start the live stream", "open the camera", "show me the camera", "I want a live feed" }) t.Equal("Show", P(said), said);
            t.Equal("Show both", P("show me both cameras live"));
        });

        t.Test("video: a photo, a question about what's there, his watching over something, and other videos are not this", () =>
        {
            foreach (var said in new[]
            {
                "take a picture of my desk", "show me a photo of my desk", "take a photo of me and show it to me", "what's on my desk?", "what do you see on my desk", "look at my desk", "tell me what the desk camera sees", "what am I holding", "identify what's on my desk", "read the note on my desk",
                "keep looking at my desk", "watch my desk", "start live vision", "are the cameras connected", "switch to the desk camera", "use the desk camera", "switch cameras", "turn off the desk camera", "is the desk camera live",
                "play a video on youtube", "open the first video", "search youtube for live music", "show me live football", "what's the live score", "I live in Kuwait", "open my videos folder", "start a video call", "show me the live news", "record a video of my desk", "open camera settings",
                "the camera feed was broken yesterday", "open Firefox", "clean my desk", "close it", "stop", "stop the music", "close Firefox", "show me my files", "show me the server logs live", "how do I stream my desk", "turn on the TV", "remind me to go live at 5",
            }) t.Equal("-", P(said), said);
            t.Equal("Show desk tv", P("show my desk live on the TV")); t.Equal("Show tv", P("put the camera on the big TV")); t.Equal("Show desk tv", P("show my desk live on the TV", true)); t.Equal("-", P("open Netflix on the TV")); t.Equal("-", P("take a photo of my desk and show it to me on the TV"));
            t.Equal("Stop", P("stop the live video")); t.Equal("Stop desk", P("close the desk camera stream"));
        });

        t.Test("video: while it's open, he closes it, turns to the other camera or makes it bigger, and can still ask", () =>
        {
            foreach (var said in new[] { "stop", "close it", "stop the video", "close the camera", "that's enough", "turn it off", "stop streaming", "end the live stream", "turn off the camera", "close the live feed please", "I'm done", "stop showing me my desk", "exit the video", "turn the camera off", "Jarvis, stop it now" }) t.True(P(said, true).StartsWith("Stop"), said);
            foreach (var said in new[] { "switch cameras", "switch camera", "the other camera", "show me the other one", "flip it", "now the other side" }) t.Equal("Switch", P(said, true), said);
            foreach (var said in new[] { "show me my face now", "switch to the front camera", "now show me myself" }) t.Equal("Switch user", P(said, true), said);
            foreach (var said in new[] { "now show me my desk", "switch to the desk camera", "go to the desk", "show me my desk live" }) t.Equal("Switch desk", P(said, true), said);
            t.Equal("Full", P("make it full screen", true)); t.Equal("Full", P("fullscreen", true)); t.Equal("Small", P("exit full screen", true)); t.Equal("Small", P("make it smaller", true));
            foreach (var said in new[] { "what's on my desk?", "what is that red thing", "take a picture of my desk", "what am I holding", "stop the music", "close Firefox", "open Firefox", "what time is it", "read the label", "turn off the TV", "switch to Server 1", "stop the timer", "how many cables are there" }) t.Equal("-", P(said, true), said);
        });

        t.Test("video: a picture a decoder can begin with", () =>
        {
            t.True(H264.Whole([0, 0, 0, 1, 9, 0x10, 0, 0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x68, 3, 0, 0, 1, 0x65, 9]) && !H264.Whole([0, 0, 0, 1, 9, 0x30, 0, 0, 1, 0x41, 5]) && !H264.Whole([0, 0, 1]) && !H264.Whole([]));
        });
    }
}
