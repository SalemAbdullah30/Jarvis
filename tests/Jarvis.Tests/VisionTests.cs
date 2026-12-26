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
        public Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct) => Task.FromResult(Shot);
    }

    private static CameraInfo Cam(string role, string place = "", string? problem = null) => new($"{(place.Length > 0 ? "pc" : "here")}:{role}", role, role == "user" ? "Logitech" : "Microsoft", place, problem);

    // 16x16 pictures made with Pillow: all black, and half dark half light (mean 120, spread 100).
    private static readonly byte[] Black = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD+f+iiigD/2Q==");
    private static readonly byte[] Grey = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8T6/sgr+N+v7IKAP/2Q==");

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
            foreach (var exact in new[] { "is my phone on my desk?", "how many cups are on my desk" }) t.True(VisionTalk.Ask(VisionTalk.Parse(exact)!).Contains(exact));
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
