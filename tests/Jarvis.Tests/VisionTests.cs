using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Tests;

/// <summary>Cameras: what he says, which camera is meant, pictures with nothing in them, and cameras on another computer.</summary>
internal static class VisionTests
{
    private sealed class Fake(params CameraInfo[] cameras) : ICameraSource
    {
        public CameraInfo[] Now = cameras;
        public CameraShot Shot = new(Grey, null);
        public IReadOnlyList<CameraInfo> Cameras() => Now;
        public Func<CameraShot>? Next;
        public Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct) => Task.FromResult(Next?.Invoke() ?? Shot);
    }

    /// <summary>"SeeMe user + Look other": what he asked for, in a line.</summary>
    private static string Said(IReadOnlyList<LookOrder> orders) => orders.Count == 0 ? "-" : string.Join(" + ", orders.Select(o => $"{o.Kind} {(o.Other ? "other" : o.Role ?? "-")}{(o.Claim is null ? "" : $" [{o.Claim}]")}"));

    private static CameraInfo Cam(string role, string place = "", string? problem = null) => new($"{(place.Length > 0 ? "pc" : "here")}:{role}", role, role == "user" ? "Logitech" : "Microsoft", place, problem);

    // 16x16 pictures made with Pillow: all black, and half dark half light (mean 120, spread 100).
    private static readonly byte[] Black = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD+f+iiigD/2Q==");
    internal static readonly byte[] Grey = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8T6/sgr+N+v7IKAP/2Q==");

    public static void Add(TestRunner t)
    {
        var now = new DateTime(2026, 12, 26, 20, 0, 0);

        t.Test("vision: what he says is understood, and the screen, the desktop and other talk stay what they were", () =>
        {
            void Is(string said, LookKind kind, string? role, bool? pc = null)
            {
                var o = VisionTalk.Parse(said);
                t.True(o is not null, said);
                t.Equal(kind, o!.Kind, said);
                t.Equal(role, o.Role, said);
                t.Equal(pc, o.OnPc, said);
            }
            Is("What am I holding?", LookKind.Holding, null);
            Is("Jarvis, what's in my hand?", LookKind.Holding, null);
            Is("What is on my desk?", LookKind.Look, "desk");
            Is("Can you read this?", LookKind.Read, null);
            Is("Read what's written on this", LookKind.Read, null);
            Is("Look at me.", LookKind.SeeMe, "user");
            Is("Look at my desk.", LookKind.Look, "desk");
            Is("Look at my desk and tell me what's there", LookKind.Look, "desk");
            Is("Can you see me?", LookKind.SeeMe, "user");
            Is("Can you see me on my PC?", LookKind.SeeMe, "user", true);
            Is("Switch cameras.", LookKind.Switch, null);
            Is("Switch the camera", LookKind.Switch, null);
            Is("use the desk camera", LookKind.Switch, "desk");
            Is("switch to the Logitech camera", LookKind.Switch, "user");
            Is("Are the cameras connected?", LookKind.Status, null);
            Is("What do you see?", LookKind.Look, null);
            Is("what do you see through the desk camera?", LookKind.Look, "desk");
            Is("What is this?", LookKind.Look, null);
            Is("Is there a phone on my desk?", LookKind.Look, "desk");
            Is("look again", LookKind.Again, null);
            t.True(VisionTalk.Parse("Remember what's on my desk")!.Keep);
            foreach (var other in new[] { "What's on my screen?", "look at this window", "what's on my desktop?", "read this page", "read my email", "can you read this article?", "switch to Firefox", "what am I doing tomorrow?",
                "remember that my keys are on my desk", "open the camera app", "is my PC on?", "what do you see in the logs of web?", "turn on my PC", "what's this song?", "take a screenshot", "what's the weather", "close this", "what's in my morning briefing", "remind me to clean what's on my desk" })
                t.True(VisionTalk.Parse(other) is null, other);
            t.True(VisionTalk.FollowsUp("What colour is it?"));
            t.False(VisionTalk.FollowsUp("How much does it cost?"));
            t.False(VisionTalk.FollowsUp("Thank you"));
            t.True(ListenGate.IsRequest("What am I holding?"));
            foreach (var (arabic, kind) in new[] { ("شنو ماسك؟", LookKind.Holding), ("شنو على مكتبي؟", LookKind.Look), ("تشوفني؟", LookKind.SeeMe), ("اقرأ لي هذا", LookKind.Read), ("بدل الكاميرا", LookKind.Switch) })
                t.True(VisionTalk.Parse(Jarvis.Core.Assistant.ArabicRequests.ToEnglish(arabic) ?? "") is { } o && o.Kind == kind, arabic);
        });

        t.Test("vision: any wording of a look at him, at his desk or at a thing, in English", () =>
        {
            var wrong = new List<string>();
            void Is(string said, string want, bool lately = false) { if (Said(VisionTalk.ParseAll(said, lately)) is var got && got != want) wrong.Add($"\"{said}\": {got}, not {want}"); }
            foreach (var (said, want) in new[]
            {
                // The desk, whatever camera was used before.
                ("Looking at the desk what do you see", "Look desk"), ("Look at my desk and tell me where you see", "Look desk"), ("have a look at my desk would you", "Look desk"), ("what's lying on my table right now?", "Look desk"),
                ("Could you check the desk and tell me if my phone is there?", "Look desk"), ("tell me what's on the table", "Look desk"), ("is my desk messy", "Look desk"), ("I put something on my desk. What is it?", "Look desk"),
                ("describe my desk", "Look desk"), ("how many cups are there on my desk", "Look desk"), ("do you see anything on the desk", "Look desk"), ("take a picture of my desk and describe it", "Look desk"),
                // Him.
                ("look at me again", "SeeMe user"), ("take another look at me", "SeeMe user"), ("describe me", "SeeMe user"), ("can you still see me?", "SeeMe user"), ("what do you see when you look at me", "SeeMe user"),
                ("what am I doing right now", "AboutMe user"), ("which hand am I raising", "AboutMe user"), ("what gesture am I making", "AboutMe user"), ("tell me what I'm wearing", "AboutMe user"), ("how do I look", "AboutMe user"),
                ("am I smiling", "AboutMe user"), ("what colour is my shirt", "AboutMe user"), ("how many fingers am I holding up", "AboutMe user"), ("is there somebody behind me", "AboutMe user"),
                ("look at me and tell me what I'm holding", "Holding user"), ("guess what I'm holding", "Holding -"), ("what have I got in my hand", "Holding -"), ("what's this in my hand", "Holding -"),
                // Several steps.
                ("OK switch cameras and look at me", "SeeMe user"), ("Switch back, switch cameras and look at me again.", "SeeMe user"), ("switch cameras and tell me what you see", "Look other"),
                ("go to the other camera, what's there?", "Look other"), ("use the desk camera and tell me what you see", "Look desk"), ("look at me, then look at my desk", "SeeMe user + Look desk"),
                ("look at my desk and then at me", "Look desk"), ("look at me and then switch cameras and describe what you see", "SeeMe user + Look other"), ("flip the camera", "Switch other"), ("change to the other camera", "Switch other"),
                ("what do you see now", "Look -"), ("tell me what you can see", "Look -"), ("read what's on my desk", "Read desk"), ("can you read the label", "Read -"), ("look closely at this", "Look -"),
                // Before now: from memory, no picture.
                ("what was I holding before", "Past user"), ("what was on my desk earlier", "Past desk"), ("what did you see", "Past -"), ("when did you last see me", "Past user"), ("was my phone on the desk earlier", "Past desk"), ("what was I wearing yesterday", "Past user"),
                ("what changed on my desk", "Changed desk"), ("am I still giving a thumbs up", "Still user [giving a thumbs up]"),
            }) Is(said, want);
            // Only just after a look.
            foreach (var (said, want) in new[]
            {
                ("what about now?", "Again -"), ("and now", "Again -"), ("how about now", "Again -"), ("look again", "Again -"), ("check again please", "Again -"), ("what changed?", "Changed -"), ("is anything different", "Changed -"), ("did anything change", "Changed -"),
                ("notice anything different?", "Changed -"), ("what's missing now", "Changed -"), ("switch back", "Switch other"), ("go back", "Switch other"), ("switch back to me", "SeeMe user"), ("back to my desk", "Look desk"), ("now the other one", "-"),
                ("am I still doing that?", "Still user"), ("am I still doing it", "Still user"), ("am I doing the same thing", "Still user"), ("am I still holding it", "Still user"), ("is it still there", "Still -"), ("is the juice box still there", "Still - [the juice box]"),
            }) Is(said, want, lately: true);
            foreach (var alone in new[] { "what about now?", "what changed?", "switch back", "go back", "is it still there" }) Is(alone, "-");
            t.Equal("", string.Join("\n", wrong));
        });

        t.Test("vision: any wording in Arabic, standard and spoken", () =>
        {
            var wrong = new List<string>();
            void Is(string said, string want, bool lately = false) { if (Said(VisionTalk.ParseAll(said, lately)) is var got && got != want) wrong.Add($"\"{said}\": {got}, not {want}"); }
            foreach (var (said, want) in new[]
            {
                ("شوف مكتبي وقل لي شنو تشوف", "Look desk"), ("طالع الطاولة وخبرني شنو عليها", "Look desk"), ("ماذا يوجد على مكتبي؟", "Look desk"), ("في شي على الطاولة؟", "Look desk"), ("هل تراني الآن؟", "SeeMe user"),
                ("بدل الكاميرا وشوفني", "SeeMe user"), ("ارجع للكاميرا الثانية", "Switch other"), ("انظر إلي", "SeeMe user"), ("شنو لابس؟", "AboutMe user"), ("شنو قاعد أسوي؟", "AboutMe user"), ("جارفس، شنو ماسك بيدي؟", "Holding -"),
                ("شنو كنت ماسك قبل شوي؟", "Past user"), ("شنو كان على مكتبي؟", "Past desk"), ("ماذا ترى؟", "Look -"), ("شو شايف هلا؟", "Look -"), ("شنو تغير على مكتبي؟", "Changed desk"), ("بدل الكاميرا", "Switch other"),
            }) Is(said, want);
            foreach (var (said, want) in new[] { ("والحين؟", "Again -"), ("شوف مرة ثانية", "Again -"), ("شنو تغير؟", "Changed -"), ("لازلت أسوي نفس الشي؟", "Still user"), ("بعدني ماسكه؟", "Still user") }) Is(said, want, true);
            foreach (var other in new[] { "ذكرني أنظف مكتبي بكرة", "افتح المتصفح", "شنو أحسن كاميرا أشتري", "شلون الجو", "شنو على الشاشة" }) Is(other, "-", true);
            t.Equal("", string.Join("\n", wrong));
        });

        t.Test("vision: what only sounds like it opens no camera, and what might be is left to the judge", () =>
        {
            var wrong = new List<string>();
            foreach (var other in new[] { "how do I organize my desk", "look up the price of a desk", "I need to clean my desk", "I need a new desk", "what's the best camera for beginners", "tell me about the history of cameras", "I'm holding a meeting tomorrow, how do I start it",
                "what movies should I see", "what does love look like", "how far can an eagle see", "what should I wear in this weather", "can you see the future", "what am I doing wrong", "what changed on the server", "what's new in version 3", "is my server still on",
                "switch to Firefox and close the calculator", "look at the logs of web", "are my containers still running", "what did you say", "what did I ask you yesterday", "what did we talk about", "read my email", "read me a story", "remind me to look at my desk", "open the camera app",
                "how do I read faster", "what's the weather now", "show me my tasks", "check the server again", "what is this song", "am I free tomorrow", "am I late", "what do I have today", "tell me what changed on github", "have you seen the new movie", "I see", "see you later", "go back to Firefox" })
            {
                if (Said(VisionTalk.ParseAll(other)) is var got && got != "-") wrong.Add($"\"{other}\": {got}");
                if (VisionTalk.MaybeVisual(other)) wrong.Add($"\"{other}\": maybe");
            }
            // With another order in it, the sentence is taken apart by the brain; each half is still understood.
            t.Equal("-", Said(VisionTalk.ParseAll("look at my desk and remind me in 5 minutes to clean it")));
            foreach (var maybe in new[] { "does my hair look messy", "is this tie straight", "can you spot my keys anywhere", "did I leave my wallet on the table", "does my shirt match my jacket", "is there anything next to me", "do you see my keys" })
                if (!VisionTalk.MaybeVisual(maybe) && VisionTalk.Parse(maybe) is null) wrong.Add($"\"{maybe}\": not even maybe");
            t.Equal("", string.Join("\n", wrong));
            t.True(VisionTalk.ClaimsSight("I'm switching cameras. You are sitting on a rug in a living room, giving a thumbs-up.") && VisionTalk.ClaimsSight("I can see you holding a phone."));
            t.False(VisionTalk.ClaimsSight("Paris is the capital of France.") || VisionTalk.ClaimsSight("I see what you mean."));
        });

        t.Test("vision: what's compared are claims, each checked in the new picture", () =>
        {
            t.Equal("sitting on a rug in a living room|wearing a black hoodie|holding a phone|giving a thumbs-up", string.Join("|", VisionChat.Doings("Yes, I can see you. You are sitting on a rug in a living room, wearing a black hoodie and holding a phone, giving a thumbs-up.")));
            t.Equal("juice box|rug|cable", string.Join("|", VisionChat.Things("Juice box, rug, cable.")));
            t.Equal("Is the person giving a thumbs-up in this picture? Answer yes or no.", VisionChat.Check("giving a thumbs-up"));
            t.Equal("Is there a juice box in this picture? Answer yes or no.", VisionChat.Check("juice box"));
            t.Equal("Is there an apple in this picture? Answer yes or no.", VisionChat.Check("the apple").Replace("the apple", "an apple"));
            t.True(VisionChat.Yes("Yes.") && !VisionChat.Yes("no") && !VisionChat.Yes("I can't tell"));
            t.Equal("You're not giving a thumbs-up any more. The juice box is gone. There's a mug now.", VisionChat.Difference(["giving a thumbs-up", "juice box"], ["mug"], "at 10:48 PM"));
            t.Equal("You're not giving a thumbs-up any more.", VisionChat.Difference(["giving a thumbs-up", "thumb up"], [], "at 10:48 PM"));
            t.Equal("You are wearing a suit, giving a thumbs-up.", VisionChat.Spoken("You are a man wearing a suit, giving a thumbs-up."));
            t.Equal("You're holding a phone now.", VisionChat.Difference([], ["holding a phone"], "at 10:48 PM"));
            t.Equal("I can't make out any change since at 10:48 PM.".Replace("since at", "since"), VisionChat.Difference([], [], "at 10:48 PM"));
            t.Equal("Yes, you're still giving a thumbs-up.", VisionChat.StillSo(["giving a thumbs-up"], []));
            t.Equal("No, you're not giving a thumbs-up any more. You're still holding a phone.", VisionChat.StillSo(["holding a phone"], ["giving a thumbs-up"]));
            t.Equal("No, the juice box isn't there any more.", VisionChat.StillSo([], ["juice box"]));
        });

        t.Test("vision memory: what was seen is told with its time, never as now; words only", () =>
        {
            var seen = new VisualMemory(null);
            t.True(seen.Tell("what did you see", null, now).Contains("haven't looked"));
            seen.Add(new(now.AddDays(-1), "desk", "the Microsoft camera", "A red mug on a table."));
            seen.Add(new(now.AddMinutes(-12), "user", "the Logitech camera", "Yes, I can see you. You are sitting on a rug, giving a thumbs-up."));
            seen.Add(new(now.AddMinutes(-3), "desk", "the Microsoft camera", "I see a juice box on a rug."));
            t.Equal("At 7:48 PM, through the Logitech camera: you were sitting on a rug, giving a thumbs-up.", seen.Tell("what was I doing before", "user", now));
            seen.Add(new(now.AddMinutes(-2), "user", "the Logitech camera", "You are sitting on a rug and looking at a phone."));
            seen.Add(new(now.AddMinutes(-1), "user", "the Logitech camera", "You are sitting on a rug and looking at a phone."));
            t.Equal("At 7:48 PM, through the Logitech camera: you were sitting on a rug, giving a thumbs-up.", seen.Tell("what was I doing before", "user", now));
            t.Equal("At 7:59 PM, through the Logitech camera: you were sitting on a rug and looking at a phone.", seen.Tell("when did you last see me", "user", now));
            t.Equal("Yesterday at 8:00 PM, through the Microsoft camera: a red mug on a table.", seen.Tell("what was on my desk yesterday", "desk", now));
            t.True(seen.Tell("did you see my keys", "desk", now).StartsWith("Not that I noticed. At 7:57 PM", StringComparison.Ordinal));
            t.True(seen.Tell("was there a mug on my desk earlier", "desk", now).StartsWith("Yesterday", StringComparison.Ordinal));
            seen.Forget();
            t.Equal(0, seen.All.Count);
        });

        t.Test("vision: a picture from before the question, or the same one twice, is never used", () =>
        {
            var one = new Fake(Cam("user"));
            var book = new CameraBook(one);
            CameraShot Take() => book.TakeAsync(book.All()[0], false, default).GetAwaiter().GetResult();
            one.Shot = new(Grey, null) { Taken = DateTime.UtcNow.AddSeconds(-5) };
            t.True(Take() is { Jpeg: null, Problem: var old } && old!.Contains("old picture"));
            one.Next = () => new([Grey[0], Grey[1], 0xFF, 0xFE, 0, 3, 7, .. Grey[2..]], null) { Taken = DateTime.UtcNow };
            t.True(Take().Jpeg is not null);
            t.True(Take() is { Jpeg: null, Problem: var stuck } && stuck!.Contains("same picture"));
        });

        t.Test("vision: which camera was used last, and back again", () =>
        {
            var book = new CameraBook(new Fake(Cam("user"), Cam("desk")));
            t.Equal("here:desk", book.Next(book.Current(now) ?? book.For("user", null, now))!.Id);
            book.Used(Cam("desk"), now);
            t.Equal("here:desk", book.Current(now)!.Id);
            t.Equal("here:user", book.Next(book.Current(now))!.Id);
            book.Used(Cam("user"), now.AddSeconds(5));
            t.Equal("here:desk", book.Next(book.Current(now.AddSeconds(6)))!.Id);
            t.True(book.Current(now.AddMinutes(20)) is null && book.Chosen(now) is null);
        });

        t.Test("vision: the right camera, by job and place, and another computer's when this one's is away", () =>
        {
            var here = new Fake(Cam("user"), Cam("desk"));
            var far = new Fake(Cam("user", "SALEM"), Cam("desk", "SALEM"));
            var book = new CameraBook(here, far);
            t.Equal("here:user", book.For("user", null, now)!.Id);
            t.Equal("pc:user", book.For("user", true, now)!.Id);
            here.Now = [Cam("user", problem: "the Logitech camera isn't connected"), Cam("desk")];
            t.Equal("pc:user", book.For("user", null, now)!.Id);
            t.False(book.For("user", false, now)!.Connected);
            far.Now = [];
            t.Equal("here:user", book.For("user", null, now)!.Id);
            t.True(book.For("user", true, now) is null);
            t.Equal("here:desk", book.Next(book.For("user", null, now))!.Id);
            t.True(book.Next(book.For("desk", null, now)) is null);
            book.Choose(Cam("desk"), now);
            t.Equal("here:desk", book.Chosen(now.AddMinutes(5))!.Id);
            t.True(book.Chosen(now.AddMinutes(20)) is null);
        });

        t.Test("vision: a disconnected camera, a black picture and a broken one are problems, never answers", () =>
        {
            var one = new Fake(Cam("user"));
            var book = new CameraBook(one);
            CameraShot Take() => book.TakeAsync(book.All()[0], false, default).GetAwaiter().GetResult();
            t.True(Take().Jpeg is not null);
            one.Shot = new(Black, null);
            t.True(Take() is { Jpeg: null, Problem: var p } && p!.Contains("black"));
            one.Shot = new(Grey[..^40], null);
            t.True(Take() is { Jpeg: null, Problem: var q } && q!.Contains("broken"));
            one.Shot = new(Encoding.ASCII.GetBytes("<html>not a picture</html>"), null);
            t.True(Take().Jpeg is null);
            one.Now = [Cam("user", problem: "the Logitech camera isn't connected")];
            t.True(Take() is { Jpeg: null, Problem: "the Logitech camera isn't connected" });
            var read = JpegPicture.Read(Grey)!;
            t.Equal(16, read.Width);
            t.True(Math.Abs(read.Brightness - 120) < 3, $"{read.Brightness}");
            t.True(Math.Abs(read.Contrast - 100) < 4, $"{read.Contrast}");
        });

        t.Test("vision: a webcam's frame without Huffman tables is completed and reads the same", () =>
        {
            var bare = new List<byte>();
            for (var i = 0; i < Grey.Length;)
            {
                if (i >= 2 && Grey[i] == 0xFF && Grey[i + 1] == 0xDA) { bare.AddRange(Grey[i..]); break; }
                if (i < 2) { bare.Add(Grey[i++]); continue; }
                var length = 2 + (Grey[i + 2] << 8 | Grey[i + 3]);
                if (Grey[i + 1] != 0xC4) bare.AddRange(Grey[i..(i + length)]);
                i += length;
            }
            t.True(JpegPicture.Read(bare.ToArray()) is null);
            t.Equal(JpegPicture.Read(Grey), JpegPicture.Read(JpegPicture.Complete(bare.ToArray())!));
        });

        t.Test("vision: pictures travel through Tailscale or on this machine only", () =>
        {
            foreach (var (address, ok) in new[] { ("100.64.0.9", true), ("127.0.0.1", true), ("::1", true), ("fd7a:115c:a1e0::1", true), ("192.168.1.20", false), ("8.8.8.8", false), ("fd00::1", false), ("::ffff:100.100.1.1", true), ("::ffff:192.168.1.5", false) })
                t.Equal(ok, CameraNetwork.Private(IPAddress.Parse(address)), address);
        });

        t.Test("vision: a camera on another computer: reports in, takes one picture when asked, and is away when it goes silent", () =>
        {
            var clock = now;
            var far = new RemoteCameras(() => clock);
            var cameras = JsonNode.Parse("""[{"role":"user","name":"Logitech","connected":true},{"role":"desk","name":"Microsoft","connected":false},{"role":"spy","name":"x","connected":true}]""")!.AsArray();
            using var gone = new CancellationTokenSource();
            var poll = far.PollAsync("abcdef0123456789", "SALEM", cameras, gone.Token);
            t.Equal(2, far.Cameras().Count);
            t.True(far.Cameras()[1].Problem!.Contains("isn't connected"));
            var picture = far.TakeAsync(far.Cameras()[0].Id, false, default);
            var order = poll.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            t.Equal("user", order["role"]!.GetValue<string>());
            t.False(far.Answer("another-device-000", order["order"]!.GetValue<string>(), new(Grey, null)));
            t.True(far.Answer("abcdef0123456789", order["order"]!.GetValue<string>(), new(Grey, null)));
            t.Equal(Grey.Length, picture.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Jpeg!.Length);
            t.False(far.Answer("abcdef0123456789", order["order"]!.GetValue<string>(), new(Grey, null)));
            clock = now.AddMinutes(1);
            t.True(far.Cameras().All(c => !c.Connected));
        });

        t.Test("vision answers: a foot isn't a person, no hand holds nothing, and questions assume nobody", () =>
        {
            t.Equal("You're holding a pen.", VisionChat.Held("yes, the object is a pen.")!);
            t.Equal("You're holding a pen.", VisionChat.Held("Yes, pen")!);
            t.True(VisionChat.Held("no") is null && VisionChat.Held("No.") is null && VisionChat.Held("a phone") is null && VisionChat.Held("yes, a hand") is null);
            t.Equal(0, VisionChat.Parts("none").Count);
            t.Equal(0, VisionChat.Parts("You are sitting on a white floor and wearing a shirt with your hands on your lap").Count);
            t.True(VisionChat.OnlyPart(VisionChat.Parts("face, body, hands")) is null);
            t.Equal("I can only see a foot, not your face.", VisionChat.OnlyPart(VisionChat.Parts("foot"))!);
            t.Equal("I see a rug. It is 4.5 m long.", VisionChat.Spoken("This image shows a rug. It is 4.5 m long. The rug appears to"));
            t.Equal("No, there's nobody.", VisionChat.Spoken("You: No, there's nobody."));
            t.Equal("A red cup", VisionChat.Spoken("a red cup"));
            t.Equal("Hi", VisionChat.Answer("""{"choices":[{"message":{"content":" Hi "}}]}""")!);
            t.True(VisionChat.Answer("{}") is null && VisionChat.Answer("no") is null);
            t.Equal(VisionTalk.WhoIsThere, VisionTalk.Ask(VisionTalk.Parse("can you see me?")!));
            t.Equal(VisionTalk.WhoIsThere, VisionTalk.Ask(VisionTalk.Parse("what am I wearing?")!));
            foreach (var plain in new[] { "What's on my desk?", "look at my desk", "What is on my desk?", "what do you see", "remember what's on my desk" }) t.False(VisionTalk.Ask(VisionTalk.Parse(plain)!).Contains("question"));
            t.True(VisionTalk.Ask(VisionTalk.Parse("is my phone on my desk?")!).Contains("is my phone in this picture?") && VisionTalk.Ask(VisionTalk.Parse("how many cups are on my desk")!).Contains("how many cups are in this picture"));
            t.Equal("a cup, phone, keys, a cat, -, -", string.Join(", ", new[] { "did I leave a cup on the table", "is my phone on my desk?", "do you see my keys", "is there a cat here", "is my desk clean", "what's on my desk" }.Select(q => VisionTalk.Wanted(q) ?? "-")));
            t.True(VisionTalk.Lost("I can't see the table or what is on it from the picture.") && !VisionTalk.Lost("I can't see a cup."));
            t.Equal("You're not making a hand gesture.", VisionChat.Spoken("You're asking if you're making a hand gesture. You're not making a hand gesture."));
            t.True(VisionChat.Request("q", Grey, 10)["messages"]![0]!["content"]![0]!["image_url"]!["url"]!.GetValue<string>().StartsWith("data:image/jpeg;base64,/9j"));
        });

        t.Test("vision settings: the two cameras by USB identity; bad ones are named", () =>
        {
            var config = new ServerConfig();
            t.Equal(0, config.Validate().Count);
            t.Equal("046d:086b", config.Vision.Cameras.Single(c => c.Role == "user").Usb);
            t.Equal("045e:0811", config.Vision.Cameras.Single(c => c.Role == "desk").Usb);
            config.Vision.Cameras[1].Role = "user";
            t.True(config.Validate().Any(p => p.Contains("role")));
            config.Vision.Cameras[1].Role = "desk";
            config.Vision.Cameras[1].Usb = "/dev/video2";
            t.True(config.Validate().Any(p => p.Contains("usb")));
            t.Equal(8 * 1024 * 1024, BrainRoutes.MaxBody("/camera/frame/abc"));
            t.Equal(16 * 1024, BrainRoutes.MaxBody("/camera/poll"));
        });
    }
}
