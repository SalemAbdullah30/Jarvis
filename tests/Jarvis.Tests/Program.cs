using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Audio;
using Jarvis.Core.Chat;
using Jarvis.Core.Config;
using Jarvis.Core.Gaming;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Input;
using Jarvis.Core.Model;
using Jarvis.Core.Modes;
using Jarvis.Core.Speech;
using Jarvis.Tests;

var t = new TestRunner();
var t0 = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
TimeSpan S(double s) => TimeSpan.FromSeconds(s);

// ---------- Key names ----------
t.Test("default key is Mouse 5", () =>
{
    t.True(InputKey.TryParse("XButton2", out var k, out _));
    t.Equal(InputDevice.Mouse, k.Device);
    t.Equal(MouseButton.XButton2, k.Button);
});
t.Test("friendly mouse names", () =>
{
    foreach (var name in new[] { "mouse 5", "Mouse-5", "forward", "MB5" })
    {
        t.True(InputKey.TryParse(name, out var k, out _), name);
        t.Equal(MouseButton.XButton2, k.Button, name);
    }
    t.True(InputKey.TryParse("Mouse 4", out var back, out _));
    t.Equal(MouseButton.XButton1, back.Button);
    t.True(InputKey.TryParse("middle", out var mid, out _));
    t.Equal(MouseButton.Middle, mid.Button);
});
t.Test("left and right click are refused with a reason", () =>
{
    t.False(InputKey.TryParse("left click", out _, out var error));
    t.Contains("every normal click", error!);
    t.False(InputKey.TryParse("Mouse 1", out _, out _));
});
t.Test("keyboard names map to virtual keys", () =>
{
    (string, int)[] cases =
    [
        ("F13", 0x7C), ("f1", 0x70), ("F24", 0x87), ("Right Ctrl", 0xA3), ("left_alt", 0xA4),
        ("Caps Lock", 0x14), ("a", 0x41), ("Z", 0x5A), ("7", 0x37), ("numpad 5", 0x65), ("0x7C", 0x7C), ("`", 0),
    ];
    foreach (var (name, vk) in cases)
    {
        if (vk == 0) { t.False(InputKey.TryParse(name, out _, out _), name); continue; }
        t.True(InputKey.TryParse(name, out var k, out var e), $"{name}: {e}");
        t.Equal(InputDevice.Keyboard, k.Device, name);
        t.Equal(vk, k.Code, name);
    }
});
t.Test("unknown and empty keys fail with help", () =>
{
    t.False(InputKey.TryParse("F25", out _, out var e1));
    t.Contains("Examples", e1!);
    t.False(InputKey.TryParse("", out _, out _));
    t.False(InputKey.TryParse("0x01", out _, out _)); // mouse VK codes are not keys
});

// ---------- Raw input parsing ----------
const int Header64 = 24;
byte[] Keyboard(ushort make, ushort flags, ushort vkey)
{
    var b = new byte[Header64 + 16];
    BinaryPrimitives.WriteUInt32LittleEndian(b, RawInputParser.TypeKeyboard);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(Header64), make);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(Header64 + 2), flags);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(Header64 + 6), vkey);
    return b;
}
byte[] Mouse(ushort buttonFlags)
{
    var b = new byte[Header64 + 24];
    BinaryPrimitives.WriteUInt32LittleEndian(b, RawInputParser.TypeMouse);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(Header64 + 4), buttonFlags);
    return b;
}
t.Test("raw keyboard: F13 down and up", () =>
{
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x64, 0, 0x7C), Header64, out var down));
    t.Equal(new RawKeyEvent(0x7C, true), down);
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x64, 1, 0x7C), Header64, out var up));
    t.Equal(new RawKeyEvent(0x7C, false), up);
});
t.Test("raw keyboard: left/right modifiers are told apart", () =>
{
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x1D, 2, 0x11), Header64, out var rctrl));
    t.Equal(0xA3, rctrl.VirtualKey);
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x1D, 0, 0x11), Header64, out var lctrl));
    t.Equal(0xA2, lctrl.VirtualKey);
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x36, 0, 0x10), Header64, out var rshift));
    t.Equal(0xA1, rshift.VirtualKey);
    t.True(RawInputParser.TryParseKeyboard(Keyboard(0x38, 2, 0x12), Header64, out var ralt));
    t.Equal(0xA5, ralt.VirtualKey);
});
t.Test("raw keyboard: fake key and mouse data are ignored", () =>
{
    t.False(RawInputParser.TryParseKeyboard(Keyboard(0x2A, 0, 0xFF), Header64, out _));
    t.False(RawInputParser.TryParseKeyboard(Mouse(0x100), Header64, out _));
});
t.Test("raw mouse: side buttons", () =>
{
    t.Equal(0x100, RawInputParser.ReadMouseButtonFlags(Mouse(0x100), Header64));
    t.Equal(ButtonChange.Down, RawInputParser.GetChange(0x100, MouseButton.XButton2));
    t.Equal(ButtonChange.Up, RawInputParser.GetChange(0x200, MouseButton.XButton2));
    t.Equal(ButtonChange.DownUp, RawInputParser.GetChange(0x300, MouseButton.XButton2));
    t.Equal(ButtonChange.None, RawInputParser.GetChange(0x040, MouseButton.XButton2));
    t.Equal(ButtonChange.Down, RawInputParser.GetChange(0x040, MouseButton.XButton1));
    t.Equal(ButtonChange.Up, RawInputParser.GetChange(0x020, MouseButton.Middle));
    t.Equal(0, RawInputParser.ReadMouseButtonFlags(Keyboard(0, 0, 0x41), Header64));
});
t.Test("raw input works with the 32-bit header size too", () =>
{
    var b = new byte[16 + 16];
    BinaryPrimitives.WriteUInt32LittleEndian(b, RawInputParser.TypeKeyboard);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16 + 6), 0x7C);
    t.True(RawInputParser.TryParseKeyboard(b, 16, out var k));
    t.Equal(0x7C, k.VirtualKey);
});

// ---------- Push-to-talk state machine ----------
PushToTalkController Ptt(PushToTalkMode mode) => new(new PushToTalkOptions(
    mode, SilenceStop: S(1.5), NoSpeech: S(8), MaxLength: S(30), SpeechThreshold: 0.02f, StartGrace: S(0.25)));

t.Test("toggle: tap starts, held-key repeats are ignored, tap again stops", () =>
{
    var p = Ptt(PushToTalkMode.Toggle);
    t.True(p.KeyDown(t0) is ListeningStarted);
    t.Null(p.KeyDown(t0.AddMilliseconds(30)));   // auto-repeat
    t.Null(p.KeyUp(t0.AddMilliseconds(80)));
    t.Equal(PttState.Listening, p.State);
    p.AudioLevel(0.1f, t0 + S(1));
    var stop = p.KeyDown(t0 + S(2)) as ListeningStopped;
    t.NotNull(stop);
    t.Equal(StopReason.Key, stop!.Reason);
    t.True(stop.HeardSpeech);
    t.Equal(S(2), stop.Duration);
    t.Null(p.KeyUp(t0 + S(2.1)));
    t.Equal(PttState.Idle, p.State);
});
t.Test("toggle: stops by itself after you go quiet", () =>
{
    var p = Ptt(PushToTalkMode.Toggle);
    p.KeyDown(t0); p.KeyUp(t0);
    p.AudioLevel(0.2f, t0 + S(0.5));
    p.AudioLevel(0.005f, t0 + S(1.0));
    t.Null(p.Tick(t0 + S(1.9)));
    var stop = p.Tick(t0 + S(2.1)) as ListeningStopped;
    t.Equal(StopReason.Silence, stop!.Reason);
    t.Equal(0.2f, stop.PeakLevel);
});
t.Test("toggle: gives up when nothing is said", () =>
{
    var p = Ptt(PushToTalkMode.Toggle);
    p.KeyDown(t0);
    t.Null(p.Tick(t0 + S(7.9)));
    var stop = p.Tick(t0 + S(8.1)) as ListeningStopped;
    t.Equal(StopReason.NoSpeech, stop!.Reason);
    t.False(stop.HeardSpeech);
});
t.Test("the start tone does not count as speech", () =>
{
    var p = Ptt(PushToTalkMode.Toggle);
    p.KeyDown(t0);
    p.KeyUp(t0);
    p.AudioLevel(0.5f, t0 + S(0.1));
    var stop = p.KeyDown(t0 + S(0.3)) as ListeningStopped;
    t.False(stop!.HeardSpeech);
});
t.Test("hold: talk while held, stop on release; no silence stop", () =>
{
    var p = Ptt(PushToTalkMode.Hold);
    t.True(p.KeyDown(t0) is ListeningStarted);
    p.AudioLevel(0.1f, t0 + S(0.5));
    t.Null(p.Tick(t0 + S(5)));      // quiet for 4.5 s but still held
    var stop = p.KeyUp(t0 + S(6)) as ListeningStopped;
    t.Equal(StopReason.Key, stop!.Reason);
});
t.Test("max length always applies", () =>
{
    var p = Ptt(PushToTalkMode.Hold);
    p.KeyDown(t0);
    p.AudioLevel(0.1f, t0 + S(29));
    var stop = p.Tick(t0 + S(30)) as ListeningStopped;
    t.Equal(StopReason.MaxLength, stop!.Reason);
    t.Null(p.KeyUp(t0 + S(31))); // release after the cap does nothing
});
t.Test("paused push-to-talk ignores the key; cancel ends listening", () =>
{
    var p = Ptt(PushToTalkMode.Toggle) ;
    p.Enabled = false;
    t.Null(p.KeyDown(t0));
    p.KeyUp(t0);
    p.Enabled = true;
    p.KeyDown(t0 + S(1));
    var stop = p.Cancel(t0 + S(2)) as ListeningStopped;
    t.Equal(StopReason.Cancelled, stop!.Reason);
    t.Null(p.Cancel(t0 + S(3)));
});

// ---------- Audio ----------
t.Test("RMS: silence is 0, full-scale square wave is ~1", () =>
{
    t.Equal(0f, AudioLevel.Rms(new byte[320]));
    var loud = new byte[320];
    for (var i = 0; i < 160; i++)
        BinaryPrimitives.WriteInt16LittleEndian(loud.AsSpan(i * 2), i % 2 == 0 ? short.MaxValue : short.MinValue);
    t.True(AudioLevel.Rms(loud) > 0.99f);
});
t.Test("WAV header is correct", () =>
{
    var wav = WavFile.Build(new byte[3200], 16000);
    t.Equal(44 + 3200, wav.Length);
    t.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
    t.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
    t.Equal(36 + 3200, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
    t.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
    t.Equal(32000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)));
    t.Equal(3200, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
});
t.Test("chimes are short, valid and respect volume", () =>
{
    var start = ToneGenerator.Start(0.2f);
    t.Equal(44 + 160 * 22050 / 1000 * 2, start.Length);
    var pcm = start.AsSpan(44);
    var peak = 0;
    for (var i = 0; i < pcm.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..])));
    t.True(peak is > 5000 and <= 6600, $"peak {peak}");
    t.True(ToneGenerator.Build([(440, 100)], 0f).AsSpan(44).ToArray().All(b => b == 0));
});

t.Test("mic diagnosis: no audio, pure silence, or fine", () =>
{
    t.Contains("no audio at all", MicDiagnosis.Problem(0, 0f, "Mic")!);
    t.Contains("pure silence", MicDiagnosis.Problem(80, 0f, "Microphone (Voicemod)")!);
    t.Null(MicDiagnosis.Problem(80, 0.003f, "Microphone (Arctis Nova 7)"));
});
t.Test("mic choice by name part, as Windows lists them", () =>
{
    string[] names = ["Microphone (Voicemod)", "Microphone (Steam Streaming Mic", "SteelSeries Sonar - Microphone ",
        "Microphone (Arctis Nova 7)", "Microphone (e2eSoft iVCam)"];
    t.Equal(3, MicDiagnosis.Choose(names, "Arctis Nova 7"));
    t.Equal(3, MicDiagnosis.Choose(names, " arctis "));
    t.Equal(2, MicDiagnosis.Choose(names, "Sonar"));
    t.Equal(-1, MicDiagnosis.Choose(names, ""));
    t.Equal(-1, MicDiagnosis.Choose(names, "Blue Yeti"));
});

// ---------- Tray orb ----------
t.Test("orb icon resource has the right layout", () =>
{
    foreach (var size in new[] { 16, 24, 32 })
    {
        var bits = OrbIcon.Build(size, OrbState.Listening);
        var mask = (size + 31) / 32 * 4 * size;
        t.Equal(40 + size * size * 4 + mask, bits.Length);
        t.Equal(size * 2, BinaryPrimitives.ReadInt32LittleEndian(bits.AsSpan(8)));
        t.Equal((short)32, BinaryPrimitives.ReadInt16LittleEndian(bits.AsSpan(14)));
    }
    var orb = OrbIcon.Build(32, OrbState.Ready);
    t.Equal((byte)0, orb[40 + 3]);  // corner pixel transparent
    var centre = 40 + (16 * 32 + 16) * 4;
    t.True(orb[centre + 3] > 200);  // centre is lit
});

// ---------- Modes ----------
t.Test("a running game overrides the chosen mode", () =>
{
    t.Equal(PerformanceMode.Gaming, PerformanceModes.Effective(PerformanceMode.MaximumAI, true));
    t.Equal(PerformanceMode.Normal, PerformanceModes.Effective(PerformanceMode.Normal, false));
});
t.Test("mode policies match the plan", () =>
{
    t.Equal(ModelResidency.OnDemand, PerformanceModes.Policy(PerformanceMode.Gaming).Model);
    t.False(PerformanceModes.Policy(PerformanceMode.Gaming).Hud);
    t.False(PerformanceModes.Policy(PerformanceMode.Gaming).UnpromptedSpeech);
    t.Equal(ModelResidency.OnDemand, PerformanceModes.Policy(PerformanceMode.Standby).Model);
    t.Equal(ModelResidency.KeepWarm, PerformanceModes.Policy(PerformanceMode.Normal).Model);
    t.Equal(ModelResidency.Preload, PerformanceModes.Policy(PerformanceMode.MaximumAI).Model);
});
t.Test("mode names parse", () =>
{
    t.True(PerformanceModes.TryParse("Maximum AI", out var m));
    t.Equal(PerformanceMode.MaximumAI, m);
    t.True(PerformanceModes.TryParse("standby", out m));
    t.Equal(PerformanceMode.Standby, m);
    t.False(PerformanceModes.TryParse("turbo", out _));
});

// ---------- Games ----------
t.Test("game folders match whole folders, any case", () =>
{
    var g = new GameTracker([@"D:\SteamLibrary\steamapps\common", @"C:/XboxGames/"]);
    t.True(g.IsGamePath(@"d:\steamlibrary\STEAMAPPS\common\Forza\forza.exe"));
    t.True(g.IsGamePath(@"C:\XboxGames\Halo\Content\halo.exe"));
    t.False(g.IsGamePath(@"D:\SteamLibrary\steamapps\commonX\x.exe"));
    t.False(g.IsGamePath(@"C:\Program Files (x86)\Steam\steam.exe"));
    t.False(g.IsGamePath(null));
});
t.Test("each process path is looked up once; closed games drop off", () =>
{
    var g = new GameTracker([@"C:\Games"]);
    var lookups = 0;
    string? PathOf(uint id) { lookups++; return id == 7 ? @"C:\Games\x\x.exe" : @"C:\Windows\a.exe"; }
    t.Equal(1, g.Update(new HashSet<uint> { 1, 7 }, PathOf).Count);
    t.Equal(1, g.Update(new HashSet<uint> { 1, 7 }, PathOf).Count);
    t.Equal(2, lookups);
    t.Equal(0, g.Update(new HashSet<uint> { 1 }, PathOf).Count);
    t.Equal(1, g.Update(new HashSet<uint> { 1, 7 }, PathOf).Count); // id reused later: looked up again
    t.Equal(3, lookups);
});
t.Test("Steam libraryfolders.vdf gives every library's common folder", () =>
{
    const string vdf = """
    "libraryfolders"
    {
        "0"
        {
            "path"		"C:\\Program Files (x86)\\Steam"
            "label"		""
        }
        "1"
        {
            "path"		"D:\\SteamLibrary"
        }
    }
    """;
    var folders = GameTracker.SteamGameFolders(vdf);
    t.Equal(2, folders.Count);
    t.Equal(@"C:\Program Files (x86)\Steam\steamapps\common", folders[0]);
    t.Equal(@"D:\SteamLibrary\steamapps\common", folders[1]);
});

// ---------- Config ----------
t.Test("shipped config/jarvis.json is valid", () =>
{
    var file = Path.Combine(AppPaths.Find(AppContext.BaseDirectory).Root, "config", "jarvis.json");
    t.True(File.Exists(file), file);
    var config = JarvisConfig.Parse(File.ReadAllText(file));
    t.Equal(0, config.Validate().Count, string.Join("; ", config.Validate()));
    t.Equal("XButton2", config.PushToTalk.Key);
    t.Equal("qwen3:8b", config.Model.Name);
});
t.Test("config: comments, defaults and snake_case", () =>
{
    var c = JarvisConfig.Parse("""
    {
      // comment
      "push_to_talk": { "key": "F13", "mode": "hold" },
      "audio": { "microphone_name": "Arctis" },
    }
    """);
    t.Equal("F13", c.PushToTalk.Key);
    t.Equal("hold", c.PushToTalk.Mode);
    t.Equal("Arctis", c.Audio.MicrophoneName);
    t.Equal(1.5, c.PushToTalk.SilenceStopSeconds);
    t.Equal(0, c.Validate().Count);
});
t.Test("config: problems are explained, cloud model URLs refused", () =>
{
    var c = new JarvisConfig();
    c.PushToTalk.Key = "left click";
    c.PushToTalk.Mode = "sometimes";
    c.Model.OllamaUrl = "https://api.example.com";
    var problems = c.Validate();
    t.Equal(3, problems.Count, string.Join("; ", problems));
    t.Contains("local first", string.Join(" ", problems));
});
t.Test("config: broken file falls back to defaults with the line number", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"jarvis-bad-{Guid.NewGuid():N}.json");
    File.WriteAllText(file, "{\n \"push_to_talk\": { \"key\": }\n}");
    var c = JarvisConfig.LoadOrDefault(file, out var problem);
    File.Delete(file);
    t.Equal("XButton2", c.PushToTalk.Key);
    t.Contains("line 2", problem!);
});

// ---------- Model ----------
t.Test("gaming unloads the model only if it is loaded", async () =>
{
    var server = new FakeModelServer { Loaded = true };
    var coordinator = new ModelCoordinator(server, "qwen3:8b", 10);
    var result = await coordinator.ApplyAsync(PerformanceModes.Policy(PerformanceMode.Gaming));
    t.True(result.Ok);
    t.Equal(1, server.Unloads);
    server.Loaded = false;
    await coordinator.ApplyAsync(PerformanceModes.Policy(PerformanceMode.Gaming));
    t.Equal(1, server.Unloads);
});
t.Test("unreachable Ollama is reported, not hidden", async () =>
{
    var coordinator = new ModelCoordinator(new FakeModelServer { Loaded = null }, "qwen3:8b", 10);
    var result = await coordinator.ApplyAsync(PerformanceModes.Policy(PerformanceMode.Standby));
    t.False(result.Ok);
    t.Contains("Couldn't reach Ollama", result.Message);
});
t.Test("maximum AI preloads and keeps the model; normal only keeps it warm", async () =>
{
    var server = new FakeModelServer();
    var coordinator = new ModelCoordinator(server, "qwen3:8b", 10);
    await coordinator.ApplyAsync(PerformanceModes.Policy(PerformanceMode.MaximumAI));
    t.Equal("-1", server.LastKeepAlive);
    await coordinator.ApplyAsync(PerformanceModes.Policy(PerformanceMode.Normal));
    t.Equal(1, server.Loads);
    t.Equal("\"10m\"", coordinator.KeepAliveFor(PerformanceModes.Policy(PerformanceMode.Normal)).ToJsonString());
    t.Equal("0", coordinator.KeepAliveFor(PerformanceModes.Policy(PerformanceMode.Gaming)).ToJsonString());
});
t.Test("Ollama client: reads /api/ps and sends keep_alive 0 to unload", async () =>
{
    var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath switch
    {
        "/api/ps" => """{"models":[{"name":"qwen3:8b","model":"qwen3:8b"}]}""",
        _ => """{"done":true,"done_reason":"unload"}""",
    });
    var server = new OllamaServer(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:11434/") });
    t.Equal(true, await server.IsLoadedAsync("qwen3:8b"));
    t.Equal(false, await server.IsLoadedAsync("llama3"));
    var result = await server.UnloadAsync("qwen3:8b");
    t.True(result.Ok);
    var sent = JsonNode.Parse(handler.LastBody!)!;
    t.Equal("qwen3:8b", sent["model"]!.GetValue<string>());
    t.Equal(0, sent["keep_alive"]!.GetValue<int>());
});
t.Test("Ollama client: not running gives a plain answer", async () =>
{
    var server = new OllamaServer(new HttpClient(new FakeHandler(_ => throw new HttpRequestException("refused")))
        { BaseAddress = new Uri("http://127.0.0.1:11434/") });
    t.Null(await server.IsLoadedAsync("qwen3:8b"));
    var result = await server.UnloadAsync("qwen3:8b");
    t.False(result.Ok);
    t.Contains("isn't running", result.Message);
});
t.Test("model names without a tag mean :latest", () =>
{
    t.Equal("llama3:latest", OllamaServer.WithTag("llama3"));
    t.Equal("qwen3:8b", OllamaServer.WithTag("qwen3:8b"));
});

// ---------- Speech-to-text ----------
t.Test("transcript cleaning drops Whisper's non-speech tags", () =>
{
    t.Equal("Open Steam.", Transcript.Clean("  [BLANK_AUDIO] Open   Steam. (keyboard clicking) "));
    t.Equal("", Transcript.Clean("[BLANK_AUDIO]"));
    t.Equal("", Transcript.Clean(" ... "));
    t.Equal("", Transcript.Clean("*sigh*"));
    t.Equal("What time is it?", Transcript.Clean("What time is it?"));
});
t.Test("whisper client sends the clip and reads the text", async () =>
{
    var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/inference"
        ? """{"text":" Hey Jarvis, what's the time?\n"}"""
        : """{"status":"ok"}""");
    var client = new WhisperClient(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8178/") });
    t.True(await client.IsReadyAsync());
    var result = await client.TranscribeAsync(WavFile.Build(new byte[3200], 16000), "Jarvis, Salem");
    t.True(result.Ok);
    t.Equal("Hey Jarvis, what's the time?", result.Text);
    t.Contains("name=file", handler.LastBody!.Replace("\"", ""));
    t.Contains("Jarvis, Salem", handler.LastBody!);
    t.Contains("json", handler.LastBody!);
});
t.Test("whisper client: loading, errors and a stopped server", async () =>
{
    var loading = new WhisperClient(new HttpClient(new FakeHandler(_ => """{"status":"loading model"}""", HttpStatusCode.ServiceUnavailable))
        { BaseAddress = new Uri("http://127.0.0.1:8178/") });
    t.False(await loading.IsReadyAsync());
    var failing = new WhisperClient(new HttpClient(new FakeHandler(_ => """{"error":"failed to read audio"}"""))
        { BaseAddress = new Uri("http://127.0.0.1:8178/") });
    var bad = await failing.TranscribeAsync([1, 2, 3], null);
    t.False(bad.Ok);
    t.Contains("failed to read audio", bad.Error!);
    var down = new WhisperClient(new HttpClient(new FakeHandler(_ => throw new HttpRequestException("refused")))
        { BaseAddress = new Uri("http://127.0.0.1:8178/") });
    t.False(await down.IsReadyAsync());
    t.Contains("isn't running", (await down.TranscribeAsync([1], null)).Error!);
});
t.Test("speech server: stopped right away in gaming, after a while in normal, never in maximum AI", () =>
{
    var warm = S(600);
    t.True(SidecarPolicy.ShouldStop(ModelResidency.OnDemand, t0, t0, warm, busy: false));
    t.False(SidecarPolicy.ShouldStop(ModelResidency.OnDemand, t0, t0, warm, busy: true));
    t.False(SidecarPolicy.ShouldStop(ModelResidency.KeepWarm, t0, t0 + S(599), warm, busy: false));
    t.True(SidecarPolicy.ShouldStop(ModelResidency.KeepWarm, t0, t0 + S(600), warm, busy: false));
    t.False(SidecarPolicy.ShouldStop(ModelResidency.Preload, t0, t0 + S(9999), warm, busy: false));
    t.True(SidecarPolicy.ShouldPreload(ModelResidency.Preload));
    t.False(SidecarPolicy.ShouldPreload(ModelResidency.KeepWarm));
});

// ---------- Model reply ----------
t.Test("chat: sends history, think off and the mode's keep_alive; reads the reply", async () =>
{
    var handler = new FakeHandler(_ => """{"message":{"role":"assistant","content":"<think>\n</think>\n\nIt's **half past three**."},"done":true}""");
    var chat = new OllamaChat(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:11434/") }, "qwen3:8b");
    var result = await chat.AskAsync([new ChatMessage("system", "be brief"), new ChatMessage("user", "time?")], JsonValue.Create(0), 300);
    t.True(result.Ok);
    t.Equal("It's half past three.", result.Text);
    var sent = JsonNode.Parse(handler.LastBody!)!;
    t.Equal("qwen3:8b", sent["model"]!.GetValue<string>());
    t.False(sent["think"]!.GetValue<bool>());
    t.False(sent["stream"]!.GetValue<bool>());
    t.Equal(0, sent["keep_alive"]!.GetValue<int>());
    t.Equal(300, sent["options"]!["num_predict"]!.GetValue<int>());
    t.Equal(2, sent["messages"]!.AsArray().Count);
    t.Equal("user", sent["messages"]![1]!["role"]!.GetValue<string>());
});
t.Test("chat: missing model, Ollama down, empty reply", async () =>
{
    var missing = new OllamaChat(new HttpClient(new FakeHandler(_ => """{"error":"model not found"}""", HttpStatusCode.NotFound))
        { BaseAddress = new Uri("http://127.0.0.1:11434/") }, "qwen3:8b");
    t.Contains("isn't installed", (await missing.AskAsync([], JsonValue.Create(0), 10)).Error!);
    var down = new OllamaChat(new HttpClient(new FakeHandler(_ => throw new HttpRequestException("refused")))
        { BaseAddress = new Uri("http://127.0.0.1:11434/") }, "qwen3:8b");
    t.Contains("isn't running", (await down.AskAsync([], JsonValue.Create(0), 10)).Error!);
    var empty = new OllamaChat(new HttpClient(new FakeHandler(_ => """{"message":{"content":"<think>hmm</think>"}}"""))
        { BaseAddress = new Uri("http://127.0.0.1:11434/") }, "qwen3:8b");
    t.False((await empty.AskAsync([], JsonValue.Create(0), 10)).Ok);
});
t.Test("replies are cleaned for speaking: no markdown or lists", () =>
{
    t.Equal("Two things: Steam is open. Brave is closed.", OllamaChat.CleanReply("Two things:\n- **Steam** is open.\n- `Brave` is closed."));
    t.Equal("Done.", OllamaChat.CleanReply("<think>unfinished thought"  + "</think>Done."));
});
t.Test("conversation: persona and real clock in the system prompt, follow-ups kept", () =>
{
    var c = new Conversation("You are JARVIS.", maxTurns: 2, forgetAfter: TimeSpan.FromMinutes(5));
    var noon = new DateTime(2026, 11, 25, 15, 30, 0);
    var first = c.Build("What time is it?", noon, "Mode: Normal.");
    t.Equal(2, first.Count);
    t.Equal("system", first[0].Role);
    t.Contains("You are JARVIS.", first[0].Content);
    t.Contains("Wednesday 25 November 2026, 3:30 PM", first[0].Content);
    t.Contains("Mode: Normal.", first[0].Content);
    c.Record("What time is it?", "Half past three.", noon);
    var second = c.Build("And the date?", noon.AddMinutes(1), "");
    t.Equal(4, second.Count);
    t.Equal("Half past three.", second[2].Content);
});
t.Test("conversation: keeps only the last turns, forgets after a quiet spell", () =>
{
    var c = new Conversation("p", maxTurns: 2, forgetAfter: TimeSpan.FromMinutes(5));
    var at = new DateTime(2026, 11, 25, 9, 0, 0);
    for (var i = 1; i <= 3; i++) c.Record($"q{i}", $"a{i}", at);
    t.Equal(2, c.Turns);
    var kept = c.Build("next", at.AddMinutes(1), "");
    t.Equal("q2", kept[1].Content);
    var fresh = c.Build("new topic", at.AddMinutes(6), "");
    t.Equal(2, fresh.Count);
});
t.Test("shipped persona.md exists and states the honest limits", () =>
{
    var file = AppPaths.Find(AppContext.BaseDirectory).PersonaFile;
    t.True(File.Exists(file), file);
    var persona = File.ReadAllText(file);
    t.Contains("cannot control the PC yet", persona);
    t.Contains("Never pretend you did it", persona);
    t.Contains("Never guess it", persona);
});
t.Test("config paths resolve inside the Jarvis folder", () =>
{
    var paths = new AppPaths("/jarvis");
    t.Equal(Path.Combine("/jarvis", "tools", "whisper", "whisper-server.exe"), paths.Resolve(@"tools\whisper\whisper-server.exe"));
    t.Equal(@"D:\models\x.bin", paths.Resolve(@"D:\models\x.bin"));
});
t.Test("config: speech and reply settings are validated", () =>
{
    var c = new JarvisConfig();
    t.Equal(0, c.Validate().Count);
    c.Speech.Port = 80;
    c.Model.MaxReplyTokens = 5;
    t.Equal(2, c.Validate().Count);
});

// ---------- Voice ----------
t.Test("spoken text: one line, links not read out, long replies cut at a sentence", () =>
{
    t.Equal("Done. It's open.", SpokenText.Prepare("Done.\n\nIt's   open."));
    t.Equal("See the link for more.", SpokenText.Prepare("See https://example.com/a?b=c for more."));
    var longReply = string.Concat(Enumerable.Repeat("This is a sentence that goes on. ", 40));
    var cut = SpokenText.Prepare(longReply);
    t.True(cut.Length <= SpokenText.MaxCharacters, $"{cut.Length}");
    t.True(cut.EndsWith('.'), cut[^5..]);
});
t.Test("piper arguments: model, output, speed as length scale, quiet", () =>
{
    var args = SpokenText.PiperArguments(@"C:\v\alan.onnx", @"C:\o\r.wav", 1.25);
    t.Equal("--model", args[0]);
    t.Equal(@"C:\v\alan.onnx", args[1]);
    t.Equal(@"C:\o\r.wav", args[3]);
    t.Equal("0.8", args[5]);
    t.True(args.Contains("--quiet"));
    t.Equal("1", SpokenText.PiperArguments("m", "o", 1.0)[5]);
});
t.Test("config: voice list and speed are checked; shipped voices are British Piper voices", () =>
{
    var c = new JarvisConfig();
    c.Voice.Speed = 3;
    c.Voice.Voices.Clear();
    t.Equal(2, c.Validate().Count);
    var shipped = JarvisConfig.Parse(File.ReadAllText(AppPaths.Find(AppContext.BaseDirectory).ConfigFile));
    t.Equal(@"models\piper\en_GB-jarvis-high.onnx", shipped.Voice.Voices[0]);
    t.Equal(@"models\piper\en_GB-alan-medium.onnx", shipped.Voice.Voices[1]);
    t.True(shipped.Voice.Enabled);
});

// ---------- Paths and log ----------
t.Test("event log writes one line per message", () =>
{
    var folder = Path.Combine(Path.GetTempPath(), $"jarvis-log-{Guid.NewGuid():N}");
    var log = new EventLog(folder);
    log.Write("hello");
    log.Write("world");
    var lines = File.ReadAllLines(log.FileFor(DateTime.Now));
    Directory.Delete(folder, true);
    t.Equal(2, lines.Length);
    t.True(lines[1].EndsWith("  world", StringComparison.Ordinal));
});

return await t.Finish();

namespace Jarvis.Tests
{
    internal sealed class FakeModelServer : IModelServer
    {
        public bool? Loaded { get; set; } = false;
        public int Unloads { get; private set; }
        public int Loads { get; private set; }
        public string? LastKeepAlive { get; private set; }

        public Task<bool?> IsLoadedAsync(string model, CancellationToken ct = default) => Task.FromResult(Loaded);

        public Task<ModelResult> UnloadAsync(string model, CancellationToken ct = default)
        {
            Unloads++;
            Loaded = false;
            return Task.FromResult(new ModelResult(true, "unloaded"));
        }

        public Task<ModelResult> LoadAsync(string model, JsonNode keepAlive, CancellationToken ct = default)
        {
            Loads++;
            LastKeepAlive = keepAlive.ToJsonString();
            Loaded = true;
            return Task.FromResult(new ModelResult(true, "loaded"));
        }
    }

    internal sealed class FakeHandler(Func<HttpRequestMessage, string> respond, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null) LastBody = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>A tiny test runner so the suite needs no NuGet packages.</summary>
    internal sealed class TestRunner
    {
        private readonly List<(string Name, Func<Task> Body)> _tests = [];

        public void Test(string name, Action body) => _tests.Add((name, () => { body(); return Task.CompletedTask; }));
        public void Test(string name, Func<Task> body) => _tests.Add((name, body));

        public async Task<int> Finish()
        {
            var failed = 0;
            foreach (var (name, body) in _tests)
            {
                try
                {
                    await body();
                    Console.WriteLine($"PASS  {name}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"FAIL  {name}\n      {ex.Message}");
                }
            }
            Console.WriteLine($"\n{_tests.Count - failed} passed, {failed} failed, {_tests.Count} total.");
            return failed == 0 ? 0 : 1;
        }

        public void True(bool value, string? why = null) { if (!value) throw new Exception($"expected true{Why(why)}"); }
        public void False(bool value, string? why = null) { if (value) throw new Exception($"expected false{Why(why)}"); }
        public void Null(object? value) { if (value is not null) throw new Exception($"expected null, got {value}"); }
        public void NotNull(object? value) { if (value is null) throw new Exception("expected a value, got null"); }

        public void Equal<T>(T expected, T actual, string? why = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"expected {expected}, got {actual}{Why(why)}");
        }

        public void Contains(string expected, string actual)
        {
            if (!actual.Contains(expected, StringComparison.Ordinal))
                throw new Exception($"expected text containing \"{expected}\", got \"{actual}\"");
        }

        private static string Why(string? why) => why is null ? "" : $" ({why})";
    }
}
