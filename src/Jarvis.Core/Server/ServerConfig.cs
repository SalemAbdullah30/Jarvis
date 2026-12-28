using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>
/// Settings for JARVIS on the home server (Linux): /etc/jarvis/server.json. The server is JARVIS's brain, ears and
/// voice: the model, speech-to-text and the Kokoro voice run there, around the clock, so they never load on the
/// gaming PC. The window and app control stays on the PC.
/// </summary>
public sealed partial class ServerConfig
{
    public string OwnerName { get; set; } = Jarvis.Core.Config.Owner.DefaultName;
    public ServerListenSettings Listen { get; set; } = new();
    public ServerModelSettings Model { get; set; } = new();
    public ServerSpeechSettings Speech { get; set; } = new();
    public ServerVoiceSettings Voice { get; set; } = new();
    public ServerLinkSettings Link { get; set; } = new();
    public ServerPcSettings Pc { get; set; } = new();
    /// <summary>The Ubuntu desktop on this machine (the TV): the helper that opens, closes and arranges apps for JARVIS.</summary>
    public ServerDesktopSettings Desktop { get; set; } = new();
    /// <summary>His cameras, and the model that looks at their pictures.</summary>
    public ServerVisionSettings Vision { get; set; } = new();
    /// <summary>"Your voice only": once he has recorded his voice (jarvis enroll), other voices and the TV can't give orders.</summary>
    public Jarvis.Core.Config.VoiceOnlySettings VoiceOnly { get; set; } = new() { Model = "models/speaker/wespeaker_en_voxceleb_resnet34_LM.onnx" };

    public static ServerConfig Parse(string json) =>
        JsonSerializer.Deserialize<ServerConfig>(json, Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? new ServerConfig();

    /// <summary>Reads the file. A missing or broken file gives the defaults plus a plain reason.</summary>
    public static ServerConfig LoadOrDefault(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
        {
            problem = $"No settings at {path}; using defaults.";
            return new ServerConfig();
        }
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            problem = $"{path} could not be read (line {ex.LineNumber + 1}): {ex.Message}. Using defaults.";
            return new ServerConfig();
        }
    }

    /// <summary>Plain-language problems. Empty means the settings are usable as written.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Jarvis.Core.Config.Owner.Valid(OwnerName))
            problems.Add("owner_name must be a name of letters (up to 40), e.g. \"Sir\" or \"Salem\".");
        if (Listen.Mode is not ("wake" or "addressed" or "name" or "off"))
            problems.Add($"listen.mode \"{Listen.Mode}\" must be wake (\"Hey Jarvis\"), addressed (no wake word), name or off.");
        if (VoiceOnly.Threshold is < 0.2 or > 0.8)
            problems.Add("voice_only.threshold must be between 0.2 and 0.8.");
        if (Listen.FollowUpSeconds is < 0 or > 120)
            problems.Add("listen.follow_up_seconds must be between 0 and 120.");
        if (Listen.ConversationSeconds is < 10 or > 180)
            problems.Add("listen.conversation_seconds must be between 10 and 180.");
        if (Listen.SilenceStopSeconds is < 0.3 or > 5)
            problems.Add("listen.silence_stop_seconds must be between 0.3 and 5.");
        if (Listen.MaxSeconds is < 3 or > 60)
            problems.Add("listen.max_seconds must be between 3 and 60.");
        if (Listen.SpeechThreshold is < 0.001f or > 0.5f)
            problems.Add("listen.speech_threshold must be between 0.001 and 0.5.");
        if (!DeviceName().IsMatch(Listen.Microphone) || !DeviceName().IsMatch(Listen.Speaker))
            problems.Add("listen.microphone and listen.speaker must be ALSA device names like \"default\", \"plughw:1,0\" or \"pulse\".");
        if (!Uri.TryCreate(Model.OllamaUrl, UriKind.Absolute, out var url) || (url.Scheme != "http" && url.Scheme != "https"))
            problems.Add($"model.ollama_url \"{Model.OllamaUrl}\" is not a valid http address.");
        else if (!url.IsLoopback)
            problems.Add($"model.ollama_url must point at this server (local first); \"{url.Host}\" is not local.");
        if (string.IsNullOrWhiteSpace(Model.Name))
            problems.Add("model.name is empty.");
        if (Model.KeepWarmMinutes is < 0 or > 1440)
            problems.Add("model.keep_warm_minutes must be between 0 and 1440 (0 = unload right after each reply).");
        if (Model.MaxReplyTokens is < 32 or > 4096)
            problems.Add("model.max_reply_tokens must be between 32 and 4096.");
        if (Model.ContextTokens is < 2048 or > 65536)
            problems.Add("model.context_tokens must be between 2048 and 65536.");
        if (Model.TimeoutSeconds is < 5 or > 300)
            problems.Add("model.timeout_seconds must be between 5 and 300.");
        if (Speech.Port is < 1024 or > 65535)
            problems.Add("speech.port must be between 1024 and 65535.");
        if (Speech.Threads is < 0 or > 32)
            problems.Add("speech.threads must be between 0 and 32 (0 = automatic).");
        if (!Jarvis.Core.Speech.KokoroVoices.TryGetId(Voice.KokoroVoice, out _))
            problems.Add($"voice.kokoro_voice \"{Voice.KokoroVoice}\" isn't a Kokoro voice (try bm_fable, bm_george, bm_lewis or bm_daniel).");
        if (Voice.Speed is < 0.5 or > 2.0)
            problems.Add("voice.speed must be between 0.5 and 2.0.");
        if (Link.Port is < 1024 or > 65535)
            problems.Add("link.port must be between 1024 and 65535 (47830 is the default).");
        if (Link.AlertsPort is < 1024 or > 65535 || Link.AlertsPort == Link.Port || Link.AlertsPort == Speech.Port || Link.AlertsPort == Desktop.Port)
            problems.Add("link.alerts_port must be a free port of its own (1024 to 65535).");
        if (Link.Port == Speech.Port)
            problems.Add("link.port and speech.port must be different.");
        if (!string.IsNullOrWhiteSpace(Pc.Mac) && !WakeOnLan.TryParseMac(Pc.Mac, out _))
            problems.Add($"pc.mac \"{Pc.Mac}\" isn't a network card address like \"A8:A1:59:12:34:56\".");
        if (!string.IsNullOrWhiteSpace(Pc.Address) && (!System.Net.IPAddress.TryParse(Pc.Address, out var pcIp) || !HomeNetwork.IsHome(pcIp, Link.AllowTailscale)))
            problems.Add($"pc.address \"{Pc.Address}\" must be the PC's address on your home network, like \"192.168.1.20\".");
        if (!System.Net.IPAddress.TryParse(Pc.Broadcast, out _))
            problems.Add($"pc.broadcast \"{Pc.Broadcast}\" must be an address like \"255.255.255.255\" or \"192.168.1.255\".");
        if (Pc.PhonePort is < 1024 or > 65535)
            problems.Add("pc.phone_port must be between 1024 and 65535 (the PC's Phone link port, 47830 by default).");
        if (Desktop.Port is < 1024 or > 65535 || Desktop.Port == Link.Port || Desktop.Port == Speech.Port)
            problems.Add("desktop.port must be between 1024 and 65535 and differ from link.port and speech.port.");
        if (Desktop.SoundPort is < 1024 or > 65535 || Desktop.SoundPort == Link.Port || Desktop.SoundPort == Link.AlertsPort || Desktop.SoundPort == Speech.Port || Desktop.SoundPort == Desktop.Port)
            problems.Add("desktop.sound_port must be a free port of its own (1024 to 65535).");
        if (Desktop.CommandSeconds is < 5 or > 3600)
            problems.Add("desktop.command_seconds must be between 5 and 3600.");
        if (Vision.ContextTokens is < 2048 or > 16384)
            problems.Add("vision.context_tokens must be between 2048 and 16384.");
        if (Vision.KeepSeconds is < 0 or > 600)
            problems.Add("vision.keep_seconds must be between 0 and 600.");
        if (Vision.Cameras.Any(c => !Jarvis.Core.Vision.CameraRole.Valid(c.Role)) || Vision.Cameras.DistinctBy(c => c.Role).Count() != Vision.Cameras.Count)
            problems.Add("vision.cameras: each needs its own role, \"user\" (looks at you) or \"desk\".");
        if (Vision.Cameras.Any(c => !Regex.IsMatch(c.Usb, "^[0-9a-fA-F]{4}:[0-9a-fA-F]{4}$")))
            problems.Add("vision.cameras: usb must look like \"046d:086b\" (jarvis cameras shows it).");
        if (Vision.Cameras.Any(c => c.Width is < 320 or > 4096 || c.Height is < 240 or > 2160 || c.WarmUpMs is < 0 or > 5000))
            problems.Add("vision.cameras: width, height or warm_up_ms is out of range.");
        if (Pc.BootWaitSeconds is < 10 or > 600)
            problems.Add("pc.boot_wait_seconds must be between 10 and 600.");
        return problems;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_:,.=\-]{1,64}$")]
    private static partial Regex DeviceName();
}

/// <summary>How the server listens in the room.</summary>
public sealed class ServerListenSettings
{
    /// <summary>
    /// "wake": openWakeWord waits for "Hey Jarvis" on the processor; then a conversation until conversation_seconds of quiet or "that's all".
    /// "addressed" (the default, no wake word): he acts on requests said to him ("can you open Steam on my second
    /// monitor?"), keeps a conversation going for follow_up_seconds, and stays silent for talk between people.
    /// Saying "Jarvis" always counts. "name": only sentences with "Jarvis" in them (and follow-ups). "off": muted, the
    /// room mic is closed (the phone and the PC still work).
    /// </summary>
    public string Mode { get; set; } = "addressed";
    // The next five are what his app, the dashboard and "jarvis mic" change (RoomSettings, data/room.json).
    /// <summary>The microphone's lasting name in PipeWire (RoomMic). Then the sound goes through the signed-in desktop, without echo and noise. Empty: ALSA, as below.</summary>
    public string RoomMicrophone { get; set; } = "";
    public string RoomMicrophoneName { get; set; } = "";
    public string WakeSensitivity { get; set; } = "normal";
    /// <summary>In "wake" mode: how long he goes on listening without the wake word.</summary>
    public int ConversationSeconds { get; set; } = 45;
    public bool Interrupt { get; set; } = true;
    /// <summary>openWakeWord's three models; scripts/linux/wake-model.sh puts them there.</summary>
    public string WakeFolder { get; set; } = "models/wake";
    public double FollowUpSeconds { get; set; } = 20;
    /// <summary>ALSA capture device: "default", "plughw:1,0" (card 1), "pulse" … `arecord -L` lists them.</summary>
    public string Microphone { get; set; } = "default";
    /// <summary>ALSA playback device: `aplay -L` lists them.</summary>
    public string Speaker { get; set; } = "default";
    public double SilenceStopSeconds { get; set; } = 0.8;
    public double MaxSeconds { get; set; } = 20;
    /// <summary>Loudness that counts as speech when the Silero voice detector isn't there (0..1).</summary>
    public float SpeechThreshold { get; set; } = 0.015f;
    public string VadModel { get; set; } = "models/vad/silero_vad.onnx";
    /// <summary>A short tone when he hears his name, so you know he's listening.</summary>
    public bool Tones { get; set; } = true;
    public float ToneVolume { get; set; } = 0.2f;
}

public sealed class ServerModelSettings
{
    /// <summary>Ollama on this server. Only local addresses are accepted.</summary>
    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string Name { get; set; } = "qwen3:8b";
    /// <summary>The server has no game to make room for, so the model stays loaded for an hour after use.</summary>
    public int KeepWarmMinutes { get; set; } = 60;
    public int MaxReplyTokens { get; set; } = 300;
    public int ContextTokens { get; set; } = 8192;
    public int TimeoutSeconds { get; set; } = 90;
    public int MemoryTurns { get; set; } = 6;
    public double ForgetAfterMinutes { get; set; } = 5;
}

public sealed class ServerSpeechSettings
{
    public string ServerExe { get; set; } = "tools/whisper/whisper-server";
    public string Model { get; set; } = "models/ggml-small.en.bin";
    public int Port { get; set; } = 8178;
    public int Threads { get; set; }
    public string Language { get; set; } = "en";
    public Dictionary<string, string> Corrections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Vocabulary { get; set; } = "Jarvis, Salem, PC, Steam, Brave, ChatGPT, Claude, KuwaitGates, Resumes Flow, WhatsApp, monitor.";

    /// <summary>0 = automatic: the server's processor count minus two, from 2 to 8.</summary>
    public int ThreadsFor(int processors) => Threads > 0 ? Threads : Math.Clamp(processors - 2, 2, 8);
}

public sealed class ServerVoiceSettings
{
    public bool Enabled { get; set; } = true;
    public string KokoroVoice { get; set; } = "bm_fable";
    public string KokoroFolder { get; set; } = "models/kokoro";
    public string NativeFolder { get; set; } = "tools/sherpa";
    public double Speed { get; set; } = 1.0;
}

/// <summary>The door other devices use: the iPhone app and the Windows JARVIS.</summary>
public sealed class ServerLinkSettings
{
    /// <summary>Same port as the PC's phone link, so the iPhone app needs only the server's address.</summary>
    public int Port { get; set; } = 47830;
    /// <summary>Also accept Tailscale addresses (100.64.0.0/10). Off: home network only.</summary>
    public bool AllowTailscale { get; set; }
    /// <summary>Also answer devices on the home network itself. Without Tailscale that's the only way in, so then it's always on.</summary>
    public bool AllowHomeNetwork { get; set; }
    /// <summary>The page where a phone signs up for notifications: this machine only, "tailscale serve" puts HTTPS in front of it.</summary>
    public int AlertsPort { get; set; } = 47833;
}

/// <summary>The desktop helper: runs as the desktop's user, listens on 127.0.0.1 only, and needs the key in desktop.key.</summary>
public sealed class ServerDesktopSettings
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 47832;
    /// <summary>127.0.0.1 only: the room's sound, in and out, through the signed-in desktop's PipeWire.</summary>
    public int SoundPort { get; set; } = 47834;
    /// <summary>The longest a command he runs for you may take, in seconds.</summary>
    public int CommandSeconds { get; set; } = 120;
    /// <summary>For an agent on a machine with production on it: only what AgentLimits lists.</summary>
    public bool Limited { get; set; }
    /// <summary>For an agent on a machine with production on it that may do everything: AgentGuard asks first, and keeps keys out of terminals and hands off project folders.</summary>
    public bool Production { get; set; }
    /// <summary>Whether that computer's cameras may be watched live. This server's own are under vision.</summary>
    public bool Cameras { get; set; }
}

/// <summary>Looking through cameras: only when he asks, on this server only, and no picture is kept.</summary>
public sealed class ServerVisionSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>What it's called in Ollama's library, where the deploy script gets it from.</summary>
    public string Model { get; set; } = "qwen3-vl:2b-instruct";
    /// <summary>Its two files, model.gguf and eyes.gguf.</summary>
    public string Folder { get; set; } = "models/vision";
    /// <summary>Where Ollama keeps llama-server and its graphics card libraries.</summary>
    public string Runtime { get; set; } = "/usr/local/lib/ollama";
    public int Port { get; set; } = 47836;
    /// <summary>The most detail a picture gets. Time goes with it: 1024 is about 8 s on a GTX 1660, for reading; other questions use a smaller picture.</summary>
    public int PictureTokens { get; set; } = 1024;
    public int ContextTokens { get; set; } = 4096;
    /// <summary>How long it stays in the graphics card's memory after an answer, for a follow-up question.</summary>
    public int KeepSeconds { get; set; } = 45;
    /// <summary>Live vision ends by itself this long after he last asked about it.</summary>
    public int LiveMinutes { get; set; } = 10;
    /// <summary>The least time between two looks by the model while watching; movement in between is still noticed.</summary>
    public int LiveLookSeconds { get; set; } = 12;
    /// <summary>The cameras on this server, by USB maker and model (and serial number, for two of the same kind), never by /dev/video number.</summary>
    public List<ServerCameraSettings> Cameras { get; set; } =
    [
        new() { Role = "user", Name = "Logitech", Usb = "046d:086b" },
        new() { Role = "desk", Name = "Microsoft", Usb = "045e:0811" },
    ];
}

public sealed class ServerCameraSettings
{
    /// <summary>"user": looks at him. "desk": looks at his desk, for things and text.</summary>
    public string Role { get; set; } = "";
    public string Name { get; set; } = "";
    public string Usb { get; set; } = "";
    public string Serial { get; set; } = "";
    /// <summary>For reading text; other questions use 800x448.</summary>
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int WarmUpMs { get; set; } = 1000;
}

/// <summary>The gaming PC: how to wake it and how to reach the JARVIS running on it.</summary>
public sealed class ServerPcSettings
{
    public string Name { get; set; } = "PC";
    /// <summary>The PC's wired network card address, for Wake-on-LAN ("Jarvis, turn on my PC").</summary>
    public string Mac { get; set; } = "";
    public string Broadcast { get; set; } = "255.255.255.255";
    /// <summary>The PC's address on the home network (its Phone link), e.g. 192.168.1.20.</summary>
    public string Address { get; set; } = "";
    public int PhonePort { get; set; } = 47830;
    /// <summary>How long to wait for JARVIS on the PC to answer after waking it.</summary>
    public int BootWaitSeconds { get; set; } = 150;
}
