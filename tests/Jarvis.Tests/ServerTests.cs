using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Model;
using Jarvis.Core.Modes;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>JARVIS on the home server (Linux): settings, listening without a wake word, routing, waking the PC, health.</summary>
internal static class ServerTests
{
    public static void Add(TestRunner t)
    {
        var now = new DateTime(2026, 12, 19, 20, 0, 0);

        t.Test("server settings: the defaults are valid, no wake word, and the model must be on the server", () =>
        {
            var config = new ServerConfig();
            t.Equal(0, config.Validate().Count, string.Join("; ", config.Validate()));
            t.Equal("addressed", config.Listen.Mode);
            t.Equal("qwen3:8b", config.Model.Name);
            config.Model.OllamaUrl = "http://192.168.1.50:11434";
            t.True(config.Validate().Any(p => p.Contains("local first")));
            config.Model.OllamaUrl = "http://127.0.0.1:11434";
            config.Listen.Mode = "always";
            t.True(config.Validate().Any(p => p.Contains("listen.mode")));
            config.Listen.Mode = "name";
            config.Pc.Mac = "not a mac";
            t.True(config.Validate().Any(p => p.Contains("pc.mac")));
            config.Pc.Mac = "A8:A1:59:12:34:56";
            config.Pc.Address = "8.8.8.8";
            t.True(config.Validate().Any(p => p.Contains("pc.address")));
            config.Pc.Address = "192.168.1.20";
            config.Listen.Microphone = "plughw:1,0; rm -rf /";
            t.True(config.Validate().Any(p => p.Contains("ALSA")));
            config.Listen.Microphone = "plughw:1,0";
            t.Equal(0, config.Validate().Count, string.Join("; ", config.Validate()));
        });

        t.Test("server settings: read from JSON with comments, snake_case names", () =>
        {
            var config = ServerConfig.Parse("""
                // home server
                { "owner_name": "Salem", "listen": { "mode": "name", "microphone": "plughw:2,0" },
                  "pc": { "mac": "a8-a1-59-12-34-56", "address": "192.168.1.20" }, "link": { "allow_tailscale": true }, }
                """);
            t.Equal("Salem", config.OwnerName);
            t.Equal("name", config.Listen.Mode);
            t.Equal("plughw:2,0", config.Listen.Microphone);
            t.Equal("192.168.1.20", config.Pc.Address);
            t.True(config.Link.AllowTailscale);
            t.Equal(0, config.Validate().Count, string.Join("; ", config.Validate()));
        });

        t.Test("server memory: remember, recall and forget are understood without the model, and other talk isn't", () =>
        {
            void Is(string said, MemoryOrderKind kind, string text)
            {
                var o = MemoryOrders.Parse(said);
                t.True(o is not null, said);
                t.Equal(kind, o!.Kind, said);
                t.Equal(text, o.Text, said);
                t.Equal(ServerAct.Memory, ServerRouter.Route(said), said);
            }
            Is("Remember that my PC is upstairs.", MemoryOrderKind.Remember, "my PC is upstairs");
            Is("please remember my favourite team is Kazma", MemoryOrderKind.Remember, "my favourite team is Kazma");
            Is("What do you remember?", MemoryOrderKind.Recall, "");
            Is("What do you remember about my PC?", MemoryOrderKind.Recall, "my PC");
            Is("Forget about my favourite team", MemoryOrderKind.Forget, "my favourite team");
            Is("Forget everything", MemoryOrderKind.ForgetAll, "");
            foreach (var other in new[] { "Remember to call mum", "Remember when we went to Dubai?", "Forget it", "Forget about that", "Do you remember him?", "Turn on my PC", "Open Firefox" })
                t.True(MemoryOrders.Parse(other) is null, other);
        });

        t.Test("server memory: a topic gives only its own facts, and they survive a restart", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "jarvis-test-" + Guid.NewGuid().ToString("N"), "memory.json");
            try
            {
                var m = new Jarvis.Core.Chat.LongTermMemory(file);
                m.Add("my PC is upstairs", now);
                m.Add("my favourite team is Kazma", now);
                var again = new Jarvis.Core.Chat.LongTermMemory(file);
                t.Equal(2, again.All().Count);
                t.Equal(1, again.Matching("favourite team").Count);
                t.Equal(0, again.Matching("holiday").Count);
            }
            finally
            {
                if (Directory.Exists(Path.GetDirectoryName(file))) Directory.Delete(Path.GetDirectoryName(file)!, true);
            }
        });

        t.Test("wake-on-LAN: card addresses in any common form, and the magic packet is FF×6 then the address ×16", () =>
        {
            t.True(WakeOnLan.TryParseMac("A8:A1:59:12:34:56", out var mac));
            t.True(WakeOnLan.TryParseMac("a8-a1-59-12-34-56", out var same));
            t.True(WakeOnLan.TryParseMac("a8a1.5912.3456", out var dotted));
            t.True(mac.SequenceEqual(same) && mac.SequenceEqual(dotted));
            t.False(WakeOnLan.TryParseMac("00:00:00:00:00:00", out _));
            t.False(WakeOnLan.TryParseMac("FF:FF:FF:FF:FF:FF", out _));
            t.False(WakeOnLan.TryParseMac("A8:A1:59:12:34", out _));
            t.False(WakeOnLan.TryParseMac("G8:A1:59:12:34:56", out _));
            var packet = WakeOnLan.MagicPacket(mac);
            t.Equal(102, packet.Length);
            t.True(packet.Take(6).All(b => b == 0xFF));
            for (var i = 0; i < 16; i++) t.True(packet.Skip(6 + i * 6).Take(6).SequenceEqual(mac), $"copy {i}");
        });

        t.Test("home network: private addresses in, public ones out, Tailscale only when turned on", () =>
        {
            foreach (var home in new[] { "192.168.1.20", "10.0.0.5", "172.16.0.1", "172.31.255.254", "127.0.0.1", "::1", "fd12:3456::1", "::ffff:192.168.1.9" })
                t.True(HomeNetwork.IsHome(IPAddress.Parse(home), false), home);
            foreach (var away in new[] { "8.8.8.8", "172.32.0.1", "100.64.0.1", "2001:4860::8888", "::ffff:1.1.1.1" })
                t.False(HomeNetwork.IsHome(IPAddress.Parse(away), false), away);
            t.True(HomeNetwork.IsHome(IPAddress.Parse("100.101.102.103"), true));
            t.False(HomeNetwork.IsHome(IPAddress.Parse("100.128.0.1"), true));
        });

        t.Test("brain routes: only JARVIS's own model and speech calls get through, never pull or delete", () =>
        {
            t.Equal(("model", "api/chat"), BrainRoutes.Route("POST", "/brain/model/api/chat"));
            t.Equal(("model", "api/tags"), BrainRoutes.Route("GET", "/brain/model/api/tags"));
            t.Equal(("speech", "inference"), BrainRoutes.Route("POST", "/brain/speech/inference"));
            t.Equal(("speech", "health"), BrainRoutes.Route("GET", "/brain/speech/health"));
            t.Equal(("voice", ""), BrainRoutes.Route("POST", "/brain/voice"));
            t.Null(BrainRoutes.Route("POST", "/brain/model/api/pull"));
            t.Null(BrainRoutes.Route("DELETE", "/brain/model/api/delete"));
            t.Null(BrainRoutes.Route("POST", "/brain/model/api/create"));
            t.Null(BrainRoutes.Route("POST", "/brain/model/../api/pull"));
            t.Null(BrainRoutes.Route("POST", "/brain/speech/load"));
            t.Null(BrainRoutes.Route("PUT", "/brain/model/api/chat"));
            t.True(BrainRoutes.MaxBody("/brain/model/api/chat") >= 8 * 1024 * 1024);
            t.True(BrainRoutes.MaxBody("/brain/speech/inference") >= 60 * 16000 * 2);
            t.Equal(16 * 1024, BrainRoutes.MaxBody("/phone/ask"));
        });

        t.Test("no wake word: requests said to him count, talk between people doesn't (whiteboard 19 Dec)", () =>
        {
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            foreach (var said in new[]
                     {
                         "Can you open Steam on my second monitor?", "Open Steam.", "Turn on my PC.", "Is my PC on?",
                         "Could you please move Brave to monitor 2?", "Okay, pause the music.", "What time is it?",
                         "How's the server doing?", "Take a screenshot.", "I need you to close Discord.", "Wake up my computer.",
                     })
                t.True(gate.Judge(said, now).ForJarvis, said);
            foreach (var said in new[]
                     {
                         "Do you want some tea?", "I opened Steam yesterday.", "The weather is nice today.", "Yeah.", "Okay.",
                         "We should play Call of Duty tonight.", "How was your day?", "She said she'd call later.",
                         "Did he check the email?", "I think the PC is fine.",
                     })
                t.False(gate.Judge(said, now).ForJarvis, said);
        });

        t.Test("no wake word: his name always counts, at the start or the end, and is taken off the request", () =>
        {
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            var start = gate.Judge("Jarvis, how are you today?", now);
            t.True(start.ForJarvis);
            t.Equal("How are you today?", start.Request);
            var end = gate.Judge("turn on my PC, Jarvis.", now);
            t.True(end.ForJarvis);
            t.Equal("Turn on my PC.", end.Request);
            t.Equal("", gate.Judge("Jarvis?", now).Request);
            t.Equal("Open steam", gate.Judge("hey jarvis open steam", now).Request);
            // the phone and the command line use the same clean-up: just his name is "Yes, sir?"
            t.Equal(ServerAct.Attention, ServerRouter.Route(ListenGate.StripName("Hey Jarvis")));
            t.Equal(ServerAct.Attention, ServerRouter.Route(ListenGate.StripName("Jarvis")));
            t.Equal(ServerAct.WakePc, ServerRouter.Route(ListenGate.StripName("Jarvis, turn on my PC")));
            t.Equal("How are you", ListenGate.StripName("How are you"));
        });

        t.Test("no wake word: a conversation continues without the name, then closes after the follow-up time", () =>
        {
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            t.False(gate.Judge("How was your day?", now).ForJarvis);
            gate.KeepOpen(now);
            t.True(gate.Judge("How was your day?", now.AddSeconds(10)).ForJarvis);
            t.False(gate.Judge("How was your day?", now.AddSeconds(25)).ForJarvis);
            gate.KeepOpen(now);
            gate.Close();
            t.False(gate.Judge("How was your day?", now.AddSeconds(1)).ForJarvis);
        });

        t.Test("no wake word: another voice (a friend, the TV) never gives orders once his voice is recorded", () =>
        {
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            t.False(gate.Judge("Open Steam.", now, ownerVoice: false).ForJarvis);
            t.False(gate.Judge("Jarvis, turn on my PC.", now, ownerVoice: false).ForJarvis);
            gate.KeepOpen(now);
            t.False(gate.Judge("Yes, do it.", now, ownerVoice: false).ForJarvis);
            t.True(gate.Judge("Yes, do it.", now, ownerVoice: true).ForJarvis);
            t.True(gate.Judge("Open Steam.", now, ownerVoice: null).ForJarvis);
        });

        t.Test("listening modes: name needs the name, off hears nothing", () =>
        {
            var name = new ListenGate("name", TimeSpan.FromSeconds(20));
            t.False(name.Judge("Open Steam.", now).ForJarvis);
            t.True(name.Judge("Jarvis, open Steam.", now).ForJarvis);
            var off = new ListenGate("off", TimeSpan.FromSeconds(20));
            t.False(off.Judge("Jarvis, open Steam.", now).ForJarvis);
        });

        t.Test("wake word: closed until it's heard, then a conversation that an action doesn't end but the clock and \"that's all\" do", () =>
        {
            var gate = new ListenGate("wake", TimeSpan.FromSeconds(45));
            t.False(gate.Judge("Open Steam.", now).ForJarvis);
            var first = gate.Judge("Hey Jarvis, open Steam.", now, woke: true);
            t.True(first.ForJarvis);
            t.Equal("Open Steam.", first.Request);
            gate.KeepOpen(now);
            t.True(gate.Judge("How was your day?", now.AddSeconds(40)).ForJarvis);
            gate.Acted(now.AddSeconds(40));
            t.True(gate.Judge("And close it again.", now.AddSeconds(80)).ForJarvis);
            t.False(gate.Judge("Is it raining?", now.AddSeconds(90)).ForJarvis);
            t.True(gate.Judge("Is it raining?", now.AddSeconds(90), open: true).ForJarvis, "began while he listened, understood later");
            t.False(gate.Judge("Hey Jarvis, open Steam.", now, ownerVoice: false, open: true, woke: true).ForJarvis, "the TV said it");
            gate.KeepOpen(now);
            gate.Close();
            t.False(gate.Judge("How was your day?", now.AddSeconds(1)).ForJarvis);
            var addressed = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            addressed.KeepOpen(now);
            addressed.Acted(now);
            t.False(addressed.Open(now), "without the wake word an action still ends the conversation");
            t.True(ServerConfig.Parse("{\"listen\":{\"mode\":\"wake\"}}").Validate().Count == 0);
        });

        t.Test("wake word: what whisper makes of it comes off the request", () =>
        {
            t.Equal("What time is it?", RoomAudio.AfterWake("Hey Jarvis, what time is it?"));
            t.Equal("What time is it in London?", RoomAudio.AfterWake("Hey, Jobs, what time is it in London?"));
            t.Equal("", RoomAudio.AfterWake("Hey Jarvis."));
            t.Equal("", RoomAudio.AfterWake("Hey Travis"));
            t.Equal("Stop.", RoomAudio.AfterWake("Hey Jarvis. Hey Jarvis, stop."));
            t.Equal("What time is it?", RoomAudio.AfterWake("What time is it?"));
            t.True(RoomAudio.OwnVoice("the weather in Kuwait is clear", "Good evening. The weather in Kuwait is clear, sir."));
            t.False(RoomAudio.OwnVoice("no, tell me about tomorrow", "Good evening. The weather in Kuwait is clear, sir."));
            t.False(RoomAudio.OwnVoice("Stop.", "I won't stop."), "too short to tell: his word counts");
        });

        t.Test("wake word: one call for one \"Hey Jarvis\", none for a single middling score", () =>
        {
            int Calls(params float[] scores) { var g = new WakeGate(0.5f); return scores.Count(g.Hear); }
            t.Equal(1, Calls(0, 0.2f, 0.97f, 0.99f, 0.98f, 0.9f, 0.6f, 0));
            t.Equal(1, Calls(0.55f, 0.6f, 0.62f));
            t.Equal(0, Calls(0, 0.6f, 0.1f, 0.6f, 0));
            t.Equal(2, Calls([0.99f, .. new float[30], 0.99f]));
            t.True(RoomAudio.WakeThreshold("high") < RoomAudio.WakeThreshold("normal") && RoomAudio.WakeThreshold("normal") < RoomAudio.WakeThreshold("low"));
        });

        t.Test("room microphone: known by maker, model and serial number, whatever its port or number", () =>
        {
            string Dump(int device, int node, string profile) => $$"""
                [{"id":{{device}},"info":{"props":{"media.class":"Audio/Device","device.name":"alsa_card.usb-Jieli_Technology_L80_00006F64096B22E7-00"} } },
                 {"id":35,"info":{"props":{"media.class":"Audio/Device","device.form-factor":"webcam"} } },
                 {"id":{{node}},"info":{"props":{"media.class":"Audio/Source","node.name":"alsa_input.usb-Jieli_Technology_L80_00006F64096B22E7-00.{{profile}}","node.description":"L80 Mono","device.id":{{device}}} } },
                 {"id":59,"info":{"props":{"media.class":"Audio/Source","node.name":"alsa_input.usb-046d_BRIO_4K_Stream_Edition_E1B94C03-02.analog-stereo","node.description":"BRIO 4K Stream Edition Analog Stereo","device.id":35} } },
                 {"id":60,"info":{"props":{"media.class":"Audio/Source","node.name":"jarvis.mic","node.description":"JARVIS microphone"} } },
                 {"id":61,"info":null}]
                """;
            var mics = RoomAudio.Mics(Dump(89, 91, "mono-fallback"));
            t.Equal(2, mics.Count);
            var l80 = RoomAudio.Find("l80", mics)!;
            t.Equal("usb-Jieli_Technology_L80_00006F64096B22E7-00", l80.Id);
            t.Equal("L80", l80.Name);
            t.False(l80.Webcam);
            t.True(mics[1].Webcam);
            t.True(RoomAudio.ValidId(l80.Id));
            t.Equal("alsa_input.usb-Jieli_Technology_L80_00006F64096B22E7-00.analog-mono", RoomAudio.Find(l80.Id, RoomAudio.Mics(Dump(120, 133, "analog-mono")))!.Node);
            t.Null(RoomAudio.Find("speaker", mics));
            t.Equal(0, RoomAudio.Mics("not json").Count);
            t.Contains("target.object = \"" + l80.Node + "\"", RoomAudio.EchoConfig(l80.Node));
        });

        t.Test("room settings: go before server.json, and refuse what isn't possible", () =>
        {
            var room = new RoomSettings();
            var listen = new ServerListenSettings { Mode = "off" };
            room.ApplyTo(listen);
            t.Equal("off", listen.Mode);
            t.Null(room.Change("mode", "wake"));
            t.Null(room.Change("conversation", "60"));
            t.Null(room.Change("interrupt", "off"));
            t.True(room.Change("mode", "loud") is not null && room.Change("conversation", "5") is not null && room.Change("nothing", "x") is not null);
            room.ApplyTo(listen);
            t.Equal("wake", listen.Mode);
            t.Equal(60, listen.ConversationSeconds);
            t.False(listen.Interrupt);
        });

        t.Test("a quiet microphone is made louder, a loud one isn't cut", () =>
        {
            byte[] Tone(int peak) => [.. Enumerable.Range(0, 1600).SelectMany(i => BitConverter.GetBytes((short)(peak * Math.Sin(i * 0.2))))];
            var gain = new AutoGain();
            var quiet = Tone(100);
            gain.Apply(quiet);
            t.True(Enumerable.Range(0, 1600).Max(i => BitConverter.ToInt16(quiet, 2 * i)) > 700);
            var loud = Tone(30000);
            gain.Apply(loud);
            t.Equal(1f, gain.Gain);
            t.True(Enumerable.Range(0, 1600).Max(i => BitConverter.ToInt16(loud, 2 * i)) < 30001);
            for (var i = 0; i < 200; i++) gain.Apply(Tone(100));
            t.Equal(8f, gain.Gain);
        });

        t.Test("a long stretch about someone else is left alone, even mid-conversation", () =>
        {
            var gate = new ListenGate("addressed", TimeSpan.FromSeconds(20));
            gate.KeepOpen(now);
            var story = "so she told me that he never answered the message and then they all went to the restaurant without him and " +
                        "he was really upset about it because nobody called him and she said it was his fault anyway";
            t.False(gate.Judge(story, now.AddSeconds(2)).ForJarvis);
        });

        t.Test("server routing: the server wakes the PC, reports on itself, and hands PC work to the PC", () =>
        {
            t.Equal(ServerAct.WakePc, ServerRouter.Route("Turn on my PC."));
            t.Equal(ServerAct.WakePc, ServerRouter.Route("Can you wake up my computer?"));
            t.Equal(ServerAct.WakePc, ServerRouter.Route("Boot the gaming PC"));
            t.Equal(ServerAct.WakePc, ServerRouter.Route("switch on my pc please"));
            t.Equal(ServerAct.ToPc, ServerRouter.Route("Turn off my PC."));
            t.Equal(ServerAct.Chat, ServerRouter.Route("Shut down the computer."));
            t.Equal(ServerAct.PcStatus, ServerRouter.Route("Is my PC on?"));
            t.Equal(ServerAct.ServerStatus, ServerRouter.Route("How's the server doing?"));
            t.Equal(ServerAct.ServerStatus, ServerRouter.Route("What's the server's temperature?"));
            t.Equal(ServerAct.Desktop, ServerRouter.Route("Can you open Steam on my second monitor?"));
            t.Equal(ServerAct.ToPc, ServerRouter.Route("Can you open Steam on my PC?"));
            t.Equal(ServerAct.Desktop, ServerRouter.Route("Close this."));
            t.Equal(ServerAct.Desktop, ServerRouter.Route("Jarvis, make it full screen"));
            t.Equal(ServerAct.Desktop, ServerRouter.Route("Move Brave to monitor 2."));
            t.Equal(ServerAct.ToPc, ServerRouter.Route("Move Brave to monitor 2 on my PC."));
            t.Equal(ServerAct.Chat, ServerRouter.Route("What time is it?"));
            t.Equal(ServerAct.Chat, ServerRouter.Route("How are you today?"));
            t.Equal(ServerAct.Stop, ServerRouter.Route("Stop."));
            t.Equal(ServerAct.Stop, ServerRouter.Route("be quiet please"));
            t.Equal(ServerAct.EndConversation, ServerRouter.Route("Stand by."));
            t.Equal(ServerAct.EndConversation, ServerRouter.Route("Thanks, that's all."));
            t.Equal(ServerAct.Attention, ServerRouter.Route(""));
            t.Equal(ServerAct.Chat, ServerRouter.Route("Yes."));
            t.Equal(ServerAct.Chat, ServerRouter.Route("You are connected to my event server can you see it"));
            t.Equal(ServerAct.Chat, ServerRouter.Route("What's running on the server?"));
            t.Equal(ServerAct.ToPc, ServerRouter.Route("Copy this file from the server to my PC"));
            t.Equal(ServerAct.Chat, ServerRouter.Route("See my desktop"));
            t.Equal(ServerAct.Chat, ServerRouter.Route("No thanks"));
        });

        t.Test("brain: the PC's pairing file is read, and only home-network or Tailscale servers are allowed (local first)", () =>
        {
            var link = BrainLink.Parse("""{ "server": "192.168.1.50", "port": 47830, "id": "abc123", "token": "c2VhbGVk" }""");
            t.NotNull(link);
            t.Equal(47830, link!.Port);
            t.Null(BrainLink.Parse("""{ "server": "", "port": 47830, "id": "a", "token": "b" }"""));
            t.Null(BrainLink.Parse("not json"));
            foreach (var ok in new[] { "192.168.1.50", "10.0.0.2", "100.101.102.103", "server.example.ts.net", "salem-1.local", "server.lan", "box.home.arpa", "fd7a:115c:a1e0::1" })
                t.True(BrainLink.AllowedServer(ok), ok);
            foreach (var bad in new[] { "8.8.8.8", "example.com", "salem-1", "evil.ts.net.example.com", "api.openai.com", "" })
                t.False(BrainLink.AllowedServer(bad), bad);
        });

        t.Test("brain: every request is signed so the server's phone-link check accepts it, and a changed body fails", async () =>
        {
            var link = new BrainLink("192.168.1.50", 47830, "pc01", PhoneAuth.NewToken());
            var seen = new List<(HttpRequestMessage Request, byte[] Body)>();
            var inner = new Capture(seen);
            using var http = new HttpClient(new BrainSigner(link, inner)) { BaseAddress = new Uri("http://192.168.1.50:47830/brain/model/") };
            using var response = await http.PostAsync("api/chat", new StringContent("""{"model":"qwen3:8b"}""", Encoding.UTF8, "application/json"));
            var (request, body) = seen[0];
            t.Equal("/brain/model/api/chat", request.RequestUri!.AbsolutePath);
            t.Equal(body.Length, (int)request.Content!.Headers.ContentLength!.Value);
            t.Contains("application/json", request.Content.Headers.ContentType!.ToString());
            string H(string name) => request.Headers.GetValues(name).Single();
            var phone = new PairedPhone("pc01", "SALEM-PC", link.Token, DateTime.UtcNow);
            var auth = new PhoneAuth();
            t.Null(auth.Check(phone, "POST", "/brain/model/api/chat", H(PhoneAuth.TimeHeader), H(PhoneAuth.NonceHeader), H(PhoneAuth.SignHeader), body, DateTime.UtcNow));
            t.Equal("repeated request", auth.Check(phone, "POST", "/brain/model/api/chat", H(PhoneAuth.TimeHeader), H(PhoneAuth.NonceHeader), H(PhoneAuth.SignHeader), body, DateTime.UtcNow));
            t.Equal("bad signature", new PhoneAuth().Check(phone, "POST", "/brain/model/api/chat", H(PhoneAuth.TimeHeader), H(PhoneAuth.NonceHeader), H(PhoneAuth.SignHeader),
                Encoding.UTF8.GetBytes("""{"model":"llama3"}"""), DateTime.UtcNow));
            using var get = await http.GetAsync("api/tags");
            t.Equal(0, seen[1].Body.Length);
        });

        t.Test("brain: a model on the server is never unloaded for gaming or standby, and stays warm", async () =>
        {
            var server = new CountingServer();
            var local = new ModelCoordinator(server, "qwen3:8b", 60);
            var remote = new ModelCoordinator(server, "qwen3:8b", 60) { OnServer = true };
            var gaming = PerformanceModes.Policy(PerformanceMode.Gaming);
            t.Equal("0", local.KeepAliveFor(gaming).ToJsonString());
            t.Equal("\"60m\"", remote.KeepAliveFor(gaming).ToJsonString());
            await remote.ApplyAsync(gaming);
            t.Equal(0, server.Unloads);
            await local.ApplyAsync(gaming);
            t.Equal(1, server.Unloads);
        });

        t.Test("server persona: JARVIS's character from persona.md without the PC tool rules, plus the server notes", () =>
        {
            var pc = "You are JARVIS, Salem's personal assistant on his Windows PC. Short replies.\n- Examples of the tone: \"Your sixth tab.\"\n\nConversation:\n- Talk back.\n\nUsing the PC:\n- You have tools for windows.";
            var built = ServerPersona.Build(pc, "Where you are:\n- The home server.");
            t.Contains("running on his home server", built);
            t.Contains("Talk back.", built);
            t.Contains("The home server.", built);
            t.False(built.Contains("tools for windows"));
            t.False(built.Contains("sixth tab"), "a small model recites the examples as answers");
            t.Contains("The PC is off", ServerPersona.Situation(false, true, "in the room"));
            t.Contains("isn't linked", ServerPersona.Situation(false, false, "in the room"));
        });

        t.Test("server: \"run the command …\" is taken word for word, without the model", () =>
        {
            t.Equal("df -h /", ServerRouter.CommandIn("Run the command df -h /"));
            t.Equal("uptime", ServerRouter.CommandIn("Jarvis, can you run the command uptime."));
            t.Equal("ls ~/Documents/..", ServerRouter.CommandIn("run this command: ls ~/Documents/.."));
            t.Null(ServerRouter.CommandIn("Run the calculator"));
            t.Null(ServerRouter.CommandIn("Who is in command of the ship?"));
        });

        t.Test("Ubuntu desktop: plain orders are understood without the model", () =>
        {
            void Is(string said, DesktopKind kind, string target = "", string value = "")
            {
                var c = DesktopCommands.Parse(said);
                t.True(c is not null, said);
                t.Equal(kind, c!.Kind, said);
                t.Equal(target, c.Target, said + " (target)");
                t.Equal(value, c.Value, said + " (value)");
            }
            Is("Close this.", DesktopKind.Close, "this");
            Is("close it", DesktopKind.Close, "this");
            Is("Close Firefox", DesktopKind.Close, "firefox");
            Is("Can you close the Home Server app?", DesktopKind.Close, "home server");
            Is("Open Firefox", DesktopKind.Open, "firefox");
            Is("open up jellyfin please", DesktopKind.Open, "jellyfin");
            Is("Launch the terminal.", DesktopKind.Open, "terminal");
            Is("Switch to Jellyfin.", DesktopKind.SwitchTo, "jellyfin");
            Is("go back to firefox", DesktopKind.SwitchTo, "firefox");
            Is("bring up the dashboard", DesktopKind.SwitchTo, "dashboard");
            Is("Make it full screen.", DesktopKind.Fullscreen, "this");
            Is("full screen", DesktopKind.Fullscreen, "");
            Is("make firefox full screen", DesktopKind.Fullscreen, "firefox");
            Is("exit full screen", DesktopKind.ExitFullscreen, "");
            Is("minimize this", DesktopKind.Minimize, "this");
            Is("hide jellyfin", DesktopKind.Minimize, "jellyfin");
            Is("maximize it", DesktopKind.Maximize, "this");
            Is("Pause.", DesktopKind.Pause);
            Is("pause the movie", DesktopKind.Pause);
            Is("resume", DesktopKind.Play);
            Is("next episode", DesktopKind.Next);
            Is("skip this song", DesktopKind.Next);
            Is("previous track", DesktopKind.Previous);
            Is("Turn it up.", DesktopKind.VolumeUp);
            Is("volume down a bit", DesktopKind.VolumeDown);
            Is("set the volume to 40", DesktopKind.VolumeSet, value: "40");
            Is("volume to fifty percent", DesktopKind.VolumeSet, value: "fifty");
            Is("mute", DesktopKind.Mute);
            Is("unmute the tv", DesktopKind.Unmute);
            Is("Type Hello, World!", DesktopKind.Type, value: "Hello, World!");
            Is("press F11", DesktopKind.Press, value: "f11");
            Is("hit ctrl plus t", DesktopKind.Press, value: "ctrl plus t");
            Is("press space", DesktopKind.Press, value: "space");
            Is("scroll down", DesktopKind.ScrollDown);
            Is("scroll up a bit", DesktopKind.ScrollUp);
            Is("What's open?", DesktopKind.ListWindows);
            Is("what apps are running", DesktopKind.ListWindows);
            Is("take a screenshot", DesktopKind.Screenshot);
        });

        t.Test("Ubuntu desktop: talk that only sounds like an order is not one", () =>
        {
            foreach (var said in new[]
                     {
                         "I closed the door", "she opened her shop yesterday", "shut down the server", "open a new tab",
                         "open the door", "I need to close the deal", "how are you", "the volume of the box is big",
                         "open it", "switch to", "start", "open the editor then full screen it", "open firefox and make it full screen",
                     })
                t.True(DesktopCommands.Parse(said) is null, $"{said} => {DesktopCommands.Parse(said)}");
            t.Equal(50, DesktopCommands.Percent("fifty"));
            t.Equal(45, DesktopCommands.Percent("forty five"));
            t.Equal(30, DesktopCommands.Percent("30 percent"));
            t.Equal(100, DesktopCommands.Percent("max"));
            t.Null(DesktopCommands.Percent("150"));
            t.Null(DesktopCommands.Percent("loud"));
        });

        t.Test("Ubuntu desktop: the app he means, from how he says it", () =>
        {
            var apps = new List<DesktopApp>
            {
                new("firefox_firefox.desktop", "Firefox"), new("org.gnome.Nautilus.desktop", "Files"),
                new("org.gnome.Ptyxis.desktop", "Terminal"), new("jellyfin-media-player.desktop", "Jellyfin Media Player"),
                new("home-server.desktop", "Home Server"), new("org.gnome.Settings.desktop", "Settings"),
                new("org.gnome.TextEditor.desktop", "Text Editor"),
            };
            t.Equal("Firefox", AppMatcher.Best("firefox", apps)?.Name);
            t.Equal("Firefox", AppMatcher.Best("fire fox", apps)?.Name);
            t.Equal("Firefox", AppMatcher.Best("the browser", apps)?.Name ?? AppMatcher.Best("browser", apps)?.Name);
            t.Equal("Jellyfin Media Player", AppMatcher.Best("jellyfin", apps)?.Name);
            t.Equal("Jellyfin Media Player", AppMatcher.Best("jelly fin", apps)?.Name);
            t.Equal("Home Server", AppMatcher.Best("home server", apps)?.Name);
            t.Equal("Home Server", AppMatcher.Best("dashboard", apps)?.Name);
            t.Equal("Files", AppMatcher.Best("file manager", apps)?.Name);
            t.Equal("Terminal", AppMatcher.Best("terminal", apps)?.Name);
            t.Equal("Text Editor", AppMatcher.Best("text editor", apps)?.Name);
            t.Null(AppMatcher.Best("photoshop", apps));
            t.Null(AppMatcher.Best("", apps));
        });

        t.Test("Ubuntu desktop: key names, the volume and what's open, in words", () =>
        {
            t.Equal("ctrl,t", string.Join(",", DesktopSpeech.Keys("ctrl plus t")));
            t.Equal("ctrl,shift,t", string.Join(",", DesktopSpeech.Keys("ctrl+shift+t")));
            t.Equal("ctrl,t", string.Join(",", DesktopSpeech.Keys("control t")));
            t.Equal("page down", string.Join(",", DesktopSpeech.Keys("page down")));
            t.Equal("f11", string.Join(",", DesktopSpeech.Keys("f11")));
            t.Equal("alt,f4", string.Join(",", DesktopSpeech.Keys("alt and f4")));
            t.Equal((40, false), DesktopSpeech.Volume("Volume: 0.40\n"));
            t.Equal((35, true), DesktopSpeech.Volume("Volume: 0.35 [MUTED]"));
            t.Null(DesktopSpeech.Volume("nothing"));
            t.Equal("Open: Firefox, Jellyfin and Files. Firefox is in front.",
                DesktopSpeech.OpenWindows([("Jellyfin", false), ("Firefox", true), ("Files", false), ("Firefox", false)]));
            t.Equal("Open: Firefox.", DesktopSpeech.OpenWindows([("Firefox", true)]));
            t.Equal("Nothing's open on the desktop.", DesktopSpeech.OpenWindows([]));
        });

        t.Test("Ubuntu desktop: the model's desktop tool maps onto the same commands", () =>
        {
            t.Equal(new DesktopCommand(DesktopKind.Close, "this"), DesktopToolActions.Command("close", "active", null));
            t.Equal(new DesktopCommand(DesktopKind.Open, "jellyfin"), DesktopToolActions.Command("open", "jellyfin", ""));
            t.Equal(new DesktopCommand(DesktopKind.VolumeSet, "", "30"), DesktopToolActions.Command("volume_set", null, " 30 "));
            t.Equal(new DesktopCommand(DesktopKind.Press, "", "ctrl+t"), DesktopToolActions.Command("PRESS", "", "ctrl+t"));
            t.Null(DesktopToolActions.Command("format_disk", "", ""));
            t.Null(DesktopToolActions.Command(null, "", ""));
            foreach (var kind in Enum.GetValues<DesktopKind>())
                t.True(DesktopToolActions.Names.Values.Contains(kind) != DesktopToolActions.OnlyHis.Contains(kind), $"{kind} is either the model's or only his");
        });

        t.Test("server health: CPU, memory, uptime and temperature read from Linux's files", () =>
        {
            var before = ServerHealth.CpuTimes("cpu  100 0 100 800 0 0 0 0 0 0\ncpu0 1 2 3 4\n")!.Value;
            var after = ServerHealth.CpuTimes("cpu  150 0 150 900 0 0 0 0 0 0\n")!.Value;
            t.Equal(50.0, ServerHealth.CpuPercent(before, after));
            t.Null(ServerHealth.CpuTimes("nothing here"));
            var (used, total) = ServerHealth.Memory("MemTotal:       16384000 kB\nMemFree:  1000 kB\nMemAvailable:    8192000 kB\n");
            t.True(Math.Abs(total - 15.625) < 0.01 && Math.Abs(used - 7.8125) < 0.01, $"{used} of {total}");
            t.Equal(TimeSpan.FromSeconds(93784.5), ServerHealth.Uptime("93784.50 180000.00\n"));
            t.Equal(54.0, ServerHealth.CpuTemp([("acpitz", "27800"), ("x86_pkg_temp", "54000")]));
            t.Equal(61.0, ServerHealth.CpuTemp([("acpitz", "27800"), ("iwlwifi_1", "61000")]));
            t.Null(ServerHealth.CpuTemp([("acpitz", "-1")]));
            t.Equal("1 day and 2 hours", ServerHealth.Duration(TimeSpan.FromHours(26.1)));
            t.Equal("3 hours", ServerHealth.Duration(TimeSpan.FromHours(3)));
            t.Equal("1 minute", ServerHealth.Duration(TimeSpan.FromSeconds(5)));
            var spoken = new ServerSnapshot(12, 6.2, 15.6, 180, 230, 48, TimeSpan.FromHours(50)).Spoken();
            t.Contains("12 percent", spoken);
            t.Contains("180 gigabytes free", spoken);
            t.Contains("48 degrees", spoken);
            t.Contains("2 days and 2 hours", spoken);
            t.Contains("nearly full", new ServerSnapshot(5, 15, 15.6, 10, 230, null, TimeSpan.FromHours(1)).Spoken());
            t.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(spoken)), spoken);
        });
    }

    private sealed class Capture(List<(HttpRequestMessage, byte[])> seen) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            seen.Add((request, request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private sealed class CountingServer : IModelServer
    {
        public int Unloads;
        public Task<bool?> IsLoadedAsync(string model, CancellationToken ct = default) => Task.FromResult<bool?>(true);
        public Task<ModelResult> UnloadAsync(string model, CancellationToken ct = default) { Unloads++; return Task.FromResult(new ModelResult(true, "")); }
        public Task<ModelResult> LoadAsync(string model, JsonNode keepAlive, CancellationToken ct = default) => Task.FromResult(new ModelResult(true, ""));
    }
}
