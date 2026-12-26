using Jarvis.Core.Vision;

namespace Jarvis.Tests;

/// <summary>Being shown pictures: of what, from which device, and where; and how long they're kept.</summary>
internal static class PictureTests
{
    private static string Of(string said, bool recent = false) => PictureTalk.Parse(said, recent) is not { } o ? "-"
        : $"{o.Verb} {o.Source}{(o.Roles.Count > 0 ? ":" + string.Join("+", o.Roles) : "")}{(o.To is { } to ? $" >{to}" : "")}{(o.Live ? " live" : "")}{(o.Tell ? " tell" : "")}";

    public static void Add(TestRunner t)
    {
        t.Test("pictures: a photo is the camera's and a screenshot the computer's, also when desk was heard as desktop", () =>
        {
            t.Equal("Show Camera:desk >Tv", Of("Look at my desktop take a screenshot of the camera and show it to me on the TV monitor"));
            t.Equal("Show Camera:desk", Of("Look at the desktop take a photo and show it to me"));
            t.Equal("Show Camera:desk", Of("Look at my desktop through the camera take a photo and show it to me"));
            t.Equal("Show Camera:desk >Tv", Of("Look at my desk, take a picture and show it to me on the TV"));
            t.Equal("Show Camera:user >Phone", Of("Take a photo of me and send it to my phone"));
            t.Equal("Show Camera", Of("Take a picture and show me"));
            t.Equal("Show Camera:desk", Of("Show me what the desk camera sees"));
            t.Equal("Show Camera:user", Of("can you take a selfie of me"));
            t.Equal("Show Camera:desk tell", Of("Take a photo of my desk, show it to me and tell me what's on it"));
            t.Equal("Show Camera:user+desk", Of("take a picture of me and my desk"));
            t.Equal("Show Camera:user+desk live", Of("Show both cameras side by side"));
            t.Equal("Show Camera:desk >Tv live", Of("Show me a live view of the desk camera on my TV"));
            t.Equal("Show Camera:user+desk live", Of("Open both cameras"));
            t.Equal("Show Screen >Phone", Of("Take a screenshot of my desktop and send it to my phone"));
            t.Equal("Show Screen >Phone", Of("show my screen on my iPhone"));
            t.Equal("Show Screen", Of("Take a screenshot of the Ubuntu desktop and show it to me"));
            t.Equal("Take Screen", Of("Take a screenshot of my desktop"));
            t.Equal("Take Screen", Of("take a screenshot"));
            t.Equal("Show Screen >Tv", Of("take a picture of the screen and put it on the TV"));
        });

        t.Test("pictures: the one there is already, only while there is one, and putting them away", () =>
        {
            t.Equal("Show Last", Of("Show me that screenshot", true));
            t.Equal("-", Of("Show me that screenshot"));
            t.Equal("Show Last >Phone", Of("send it to my phone", true));
            t.Equal("Show Last >Tv", Of("put that picture on the TV", true));
            t.Equal("-", Of("send it to my phone"));
            t.Equal("Close Last", Of("close the pictures"));
            t.Equal("Close Last", Of("Close both cameras"));
            t.Equal("Close Last", Of("hide the camera preview"));
        });

        t.Test("pictures: files, windows, questions and plain looking stay what they were", () =>
        {
            foreach (var said in new[]
            {
                "Look at my desk", "What am I holding?", "Take a picture and tell me what's on my desk", "How do I take a screenshot?", "open the pictures folder", "show me my pictures",
                "show me a picture of a cat", "find the photo I downloaded yesterday", "open Firefox", "show me the weather", "are the cameras connected?", "switch cameras", "use the desk camera",
                "put Firefox on the TV", "show my downloads", "take a break", "open the camera app", "close Firefox", "remove the pictures from my downloads", "show me my tasks", "what's on my screen?",
                "show the desktop", "turn on my PC", "send me the news", "read this", "take a look at me", "get me a picture frame price",
            }) t.Equal("-", Of(said, true), said);
        });

        t.Test("pictures: kept in memory for a quarter of an hour, the ones taken together stay together, and never too many", () =>
        {
            var now = new DateTime(2026, 12, 26, 20, 0, 0);
            var shelf = new PictureShelf(3, 100);
            var one = shelf.Add([("desk", "Desk", new byte[10])], now)[0];
            t.Equal(32, one.Id.Length);
            t.True(shelf.Find(one.Id, now.AddMinutes(14)) is not null);
            t.True(shelf.Find("0", now) is null);
            var two = shelf.Add([("user", "You", new byte[10]), ("desk", "Desk", new byte[10])], now.AddMinutes(1));
            t.Equal(2, shelf.Last(now.AddMinutes(1)).Count);
            t.True(two[0].Id != two[1].Id);
            shelf.Add([("screen", "Screen", new byte[95])], now.AddMinutes(2));
            t.True(shelf.Find(one.Id, now.AddMinutes(2)) is null, "the oldest goes when there are too many");
            t.Equal(1, shelf.Last(now.AddMinutes(2)).Count);
            t.Equal(0, shelf.Last(now.AddMinutes(17)).Count);
            shelf.Add([("screen", "Screen", new byte[500])], now);
            t.Equal(1, shelf.Last(now).Count); // a big one alone is still kept
            shelf.Clear();
            t.Equal(0, shelf.Last(now).Count);
        });
    }
}
