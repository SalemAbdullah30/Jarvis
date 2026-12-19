using System.Text.Json;
using Jarvis.Core.Input;
using Jarvis.Core.Modes;

namespace Jarvis.Core.Config;

/// <summary>Everything the owner can change without touching code. Lives in config/jarvis.json.</summary>
public sealed class JarvisConfig
{
    /// <summary>The name JARVIS uses for you ("Sir" until you set it).</summary>
    public string OwnerName { get; set; } = Owner.DefaultName;
    /// <summary>The first-run welcome (name, microphone, voice, push-to-talk). Shown until it is finished or skipped.</summary>
    public OnboardingSettings Onboarding { get; set; } = new();
    /// <summary>Checking GitHub for a newer release. Off until you turn it on: JARVIS never phones home by default.</summary>
    public UpdateSettings Updates { get; set; } = new();
    public string StartMode { get; set; } = "normal";
    public PushToTalkSettings PushToTalk { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public ModelSettings Model { get; set; } = new();
    public SpeechSettings Speech { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    public DesktopSettings Desktop { get; set; } = new();
    public BrowserSettings Browser { get; set; } = new();
    public GamingSettings Gaming { get; set; } = new();
    public AlertSettings Alerts { get; set; } = new();
    public MiniHudSettings MiniHud { get; set; } = new();
    public WakeWordSettings WakeWord { get; set; } = new();
    public CallSettings Calls { get; set; } = new();
    public VoiceOnlySettings VoiceOnly { get; set; } = new();
    public BriefingSettings Briefing { get; set; } = new();
    public GoogleSettings Google { get; set; } = new();
    public LearningSettings Learning { get; set; } = new();
    public NotesSettings Notes { get; set; } = new();
    public CommandSettings Commands { get; set; } = new();
    public PhoneSettings Phone { get; set; } = new();
    /// <summary>The home server as JARVIS's brain (model and speech-to-text there), once paired with scripts\pair-server.ps1.</summary>
    public Jarvis.Core.Server.BrainSettings Brain { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static JarvisConfig Parse(string json) =>
        JsonSerializer.Deserialize<JarvisConfig>(json, JsonOptions) ?? new JarvisConfig();

    /// <summary>Reads the file. A missing or broken file gives the defaults plus a plain reason.</summary>
    public static JarvisConfig LoadOrDefault(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
        {
            problem = $"No config at {path}; using defaults.";
            return new JarvisConfig();
        }
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            problem = $"config/jarvis.json could not be read (line {ex.LineNumber + 1}): {ex.Message}. Using defaults.";
            return new JarvisConfig();
        }
    }

    /// <summary>Plain-language problems. Empty means the config is usable as written.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!Jarvis.Core.Update.Releases.ValidRepo(Updates.Repo))
            problems.Add("updates.repo must be owner/name, e.g. \"SalemAbdullah30/Jarvis\".");
        if (!Owner.Valid(OwnerName))
            problems.Add("owner_name must be a name of letters (up to 40), e.g. \"Sir\" or \"Alex\".");
        if (!PerformanceModes.TryParse(StartMode, out _))
            problems.Add($"start_mode \"{StartMode}\" is not standby, normal, maximum_ai or gaming.");
        if (!InputKey.TryParse(PushToTalk.Key, out _, out var keyError))
            problems.Add($"push_to_talk.key: {keyError}");
        if (!PushToTalkModes.TryParse(PushToTalk.Mode, out _))
            problems.Add($"push_to_talk.mode \"{PushToTalk.Mode}\" must be \"toggle\" or \"hold\".");
        if (PushToTalk.SilenceStopSeconds is < 0.3 or > 10)
            problems.Add("push_to_talk.silence_stop_seconds must be between 0.3 and 10.");
        if (PushToTalk.MaxSeconds is < 3 or > 300)
            problems.Add("push_to_talk.max_seconds must be between 3 and 300.");
        if (PushToTalk.NoSpeechSeconds is < 1 or > 60)
            problems.Add("push_to_talk.no_speech_seconds must be between 1 and 60.");
        if (Audio.SampleRate is not (16000 or 22050 or 44100 or 48000))
            problems.Add("audio.sample_rate must be 16000, 22050, 44100 or 48000.");
        if (Audio.SpeechThreshold is < 0.001f or > 0.5f)
            problems.Add("audio.speech_threshold must be between 0.001 and 0.5.");
        if (Audio.ToneVolume is < 0f or > 1f)
            problems.Add("audio.tone_volume must be between 0 and 1.");
        if (!Uri.TryCreate(Model.OllamaUrl, UriKind.Absolute, out var url) || (url.Scheme != "http" && url.Scheme != "https"))
            problems.Add($"model.ollama_url \"{Model.OllamaUrl}\" is not a valid http address.");
        else if (!url.IsLoopback)
            problems.Add($"model.ollama_url must point at this PC (local first); \"{url.Host}\" is not local.");
        if (string.IsNullOrWhiteSpace(Model.Name))
            problems.Add("model.name is empty.");
        if (Model.KeepWarmMinutes is < 1 or > 240)
            problems.Add("model.keep_warm_minutes must be between 1 and 240.");
        if (Model.MaxReplyTokens is < 32 or > 4096)
            problems.Add("model.max_reply_tokens must be between 32 and 4096.");
        if (Model.ContextTokens is < 4096 or > 65536)
            problems.Add("model.context_tokens must be between 4096 and 65536.");
        if (Model.TimeoutSeconds is < 5 or > 300)
            problems.Add("model.timeout_seconds must be between 5 and 300.");
        if (Model.MemoryTurns is < 0 or > 20)
            problems.Add("model.memory_turns must be between 0 and 20.");
        if (Speech.Port is < 1024 or > 65535)
            problems.Add("speech.port must be between 1024 and 65535.");
        if (Speech.Threads is < 0 or > 32)
            problems.Add("speech.threads must be between 0 and 32 (0 = automatic, from this PC's processor count).");
        if (string.IsNullOrWhiteSpace(Speech.ServerExe) || string.IsNullOrWhiteSpace(Speech.Model))
            problems.Add("speech.server_exe and speech.model must both be set.");
        if (Voice.Speed is < 0.5 or > 2.0)
            problems.Add("voice.speed must be between 0.5 and 2.0.");
        if (Voice.Enabled && Voice.Voices.Count == 0)
            problems.Add("voice.voices is empty; add at least one Piper .onnx voice.");
        if (Voice.Engine is not ("kokoro" or "piper"))
            problems.Add($"voice.engine \"{Voice.Engine}\" must be kokoro or piper.");
        if (!Jarvis.Core.Speech.KokoroVoices.TryGetId(Voice.KokoroVoice, out _))
            problems.Add($"voice.kokoro_voice \"{Voice.KokoroVoice}\" isn't a Kokoro voice (try bm_fable, bm_george, bm_lewis or bm_daniel).");
        if (VoiceOnly.Threshold is < 0.2 or > 0.8)
            problems.Add("voice_only.threshold must be between 0.2 and 0.8.");
        if (Gaming.Routine.VolumePercent is < 0 or > 100 || Gaming.Routine.PerGame.Any(g => g.VolumePercent is < 0 or > 100))
            problems.Add("gaming.routine volume_percent must be 0-100.");
        if (WakeWord.Threshold is < 0.05 or > 0.6)
            problems.Add("wake_word.threshold must be between 0.05 and 0.6.");
        if (Gaming.DefaultLauncher is not ("steam" or "epic" or "any"))
            problems.Add($"gaming.default_launcher \"{Gaming.DefaultLauncher}\" must be steam, epic or any.");
        if (WakeWord.ConversationQuietSeconds is < 0 or > 3600)
            problems.Add("wake_word.conversation_quiet_seconds must be between 0 (only \"stand by\" ends it) and 3600.");
        if (Phone.Port is < 1024 or > 65535)
            problems.Add("phone.port must be between 1024 and 65535 (47830 is the default).");
        if (MiniHud.Size is < Jarvis.Core.Hud.BubbleShape.MinSize or > Jarvis.Core.Hud.BubbleShape.MaxSize)
            problems.Add($"mini_hud.size must be between {Jarvis.Core.Hud.BubbleShape.MinSize} and {Jarvis.Core.Hud.BubbleShape.MaxSize} (pixels at 100% scaling; 40 is the default).");
        if (!Jarvis.Core.Desktop.Monitors.IsValidOrder(Desktop.MonitorOrder))
            problems.Add($"desktop.monitor_order \"{Desktop.MonitorOrder}\" must be main_first, windows, left_to_right or right_to_left.");
        if (Browser.Port is < 1024 or > 65535)
            problems.Add("browser.port must be between 1024 and 65535.");
        if (Alerts.RamPercent is < 50 or > 99)
            problems.Add("alerts.ram_percent must be between 50 and 99.");
        if (Gaming.CheckSeconds is < 2 or > 60)
            problems.Add("gaming.check_seconds must be between 2 and 60.");
        return problems;
    }
}

public sealed class PushToTalkSettings
{
    /// <summary>Any key or mouse button name, e.g. "XButton2", "Mouse 4", "F13", "Right Ctrl".</summary>
    public string Key { get; set; } = "XButton2";
    /// <summary>"toggle": tap to start, tap again (or go quiet) to stop. "hold": talk while held.</summary>
    public string Mode { get; set; } = "toggle";
    public bool Enabled { get; set; } = true;
    public double SilenceStopSeconds { get; set; } = 1.0;
    public double NoSpeechSeconds { get; set; } = 8;
    public double MaxSeconds { get; set; } = 30;
    public double MinSpeechSeconds { get; set; } = 0.3;
    /// <summary>When the live words already make a plain command ("minimize Steam") and you've stopped
    /// for half a second, act on them at once instead of waiting for the full silence and a second pass.</summary>
    public bool FinishEarly { get; set; } = true;
    /// <summary>Use the live words as the final words when they already heard everything (skips a second Whisper pass).</summary>
    public bool ReuseLiveWords { get; set; } = true;
}

public sealed class AudioSettings
{
    /// <summary>Part of the microphone's name, e.g. "Headset". Empty uses the Windows default mic.</summary>
    public string MicrophoneName { get; set; } = "";
    public int SampleRate { get; set; } = 16000;
    /// <summary>Loudness (RMS, 0..1) that counts as speech. Raise it if background noise keeps it listening.</summary>
    public float SpeechThreshold { get; set; } = 0.01f;
    /// <summary>Tell speech from noise with the Silero voice detector (when models\vad\silero_vad.onnx is there).</summary>
    public bool Vad { get; set; } = true;
    public string VadModel { get; set; } = @"models\vad\silero_vad.onnx";
    public bool Tones { get; set; } = true;
    public float ToneVolume { get; set; } = 0.2f;
    /// <summary>Keep the last clip as data/recordings/last.wav (overwritten each time) for checking the mic. Off by default, for privacy.</summary>
    public bool SaveLastClip { get; set; } = false;
}

public sealed class ModelSettings
{
    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";
    public string Name { get; set; } = "qwen3:8b";
    public int KeepWarmMinutes { get; set; } = 60;

    /// <summary>Start the installed Ollama app when it isn't running and JARVIS needs to think.</summary>
    public bool StartOllama { get; set; } = true;
    public int MaxReplyTokens { get; set; } = 300;
    /// <summary>The model's context window. Ollama's default (about 4,000) is too small for JARVIS's tools and instructions.</summary>
    public int ContextTokens { get; set; } = 12288;
    /// <summary>For "what's on my screen" and pointing where accessibility can't. Must already be in Ollama.</summary>
    public string VisionModel { get; set; } = "qwen3-vl:8b";
    /// <summary>For memory by meaning (facts and past conversations). Optional: word matching is used without it.</summary>
    public string EmbedModel { get; set; } = "nomic-embed-text";
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>How many back-and-forth turns JARVIS remembers for follow-ups.</summary>
    public int MemoryTurns { get; set; } = 6;
    /// <summary>Forget the conversation after this many quiet minutes.</summary>
    public int ForgetAfterMinutes { get; set; } = 5;
    /// <summary>Let the model think first on questions, troubleshooting and long plans (plain commands never wait for it).</summary>
    public bool ThinkWhenNeeded { get; set; } = true;
    /// <summary>Token budget for a request that thinks first (the thinking counts).</summary>
    public int ThinkingTokens { get; set; } = 2048;
    /// <summary>Said at once when a request needs thinking, so the wait isn't silent.</summary>
    public string ThinkingLine { get; set; } = "One moment, sir.";
}

/// <summary>Speech-to-text with whisper.cpp's server, on the CPU so games keep the whole GPU.</summary>
/// <summary>
/// The JARVIS iPhone app on your home Wi-Fi. Off until you turn it on: then JARVIS also listens on your local network
/// (Windows asks once to allow it), only for phones paired with a code shown on this PC.
/// </summary>
public sealed class PhoneSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 47830;
}

/// <summary>First-run welcome. New installs start with Done = false; finishing or skipping it sets Done.</summary>
public sealed class OnboardingSettings
{
    public bool Done { get; set; }
}

public sealed class SpeechSettings
{
    /// <summary>Paths are relative to the Jarvis folder unless absolute.</summary>
    public string ServerExe { get; set; } = @"tools\whisper\whisper-server.exe";
    public string Model { get; set; } = @"models\ggml-small.en.bin";
    public int Port { get; set; } = 8178;
    /// <summary>CPU threads for the speech server. 0 = automatic (see <see cref="ThreadsFor"/>).</summary>
    public int Threads { get; set; } = 0;

    /// <summary>
    /// The thread count the speech server uses: the configured number, or with 0, this PC's processor count
    /// minus two (so a 16-thread PC gets 8, the old fixed value), between 2 and 8.
    /// </summary>
    public int ThreadsFor(int processorCount) =>
        Threads > 0 ? Threads : Math.Clamp(processorCount - 2, 2, 8);
    public string Language { get; set; } = "en";
    /// <summary>Words Whisper should expect, so names come out spelled right.</summary>
    public string Vocabulary { get; set; } = "Jarvis, ChatGPT, Claude, Steam, Brave, File Explorer, MobaXterm, Notepad, SteelSeries GG.";
    /// <summary>Fixes for words speech-to-text keeps getting wrong: heard → meant (whole words, any case).</summary>
    public Dictionary<string, string> Corrections { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["screw shot"] = "screenshot", ["screen shot"] = "screenshot", ["chatgbt"] = "ChatGPT", ["chirgbt"] = "ChatGPT", ["button field"] = "Battlefield",
        ["venomize"] = "minimize", ["minimise"] = "minimize", ["base it"] = "paste it", ["based it"] = "paste it",
        ["your gpt"] = "ChatGPT", ["jarvisgbt"] = "ChatGPT", ["jarvis gbt"] = "ChatGPT", ["jarvis gpt"] = "ChatGPT", ["chair gbt"] = "ChatGPT", ["chirgpt"] = "ChatGPT", ["chat gbt"] = "ChatGPT", ["chat gpt"] = "ChatGPT",
        ["jgpt"] = "ChatGPT", ["j gpt"] = "ChatGPT", ["chatgpc"] = "ChatGPT", ["chat gpc"] = "ChatGPT", ["chagivity"] = "ChatGPT", ["chagpt"] = "ChatGPT",
        ["moba extern"] = "MobaXterm", ["moba xterm"] = "MobaXterm", ["moba x term"] = "MobaXterm", ["moba exterm"] = "MobaXterm", ["moba term"] = "MobaXterm",
        ["mobilex term"] = "MobaXterm", ["mobile x term"] = "MobaXterm", ["mobile xterm"] = "MobaXterm", ["mobile extern"] = "MobaXterm", ["mobaxterm"] = "MobaXterm", ["opengg"] = "open GG",
        ["logitech github"] = "Logitech G HUB", ["logitech g hub"] = "Logitech G HUB", ["unbrave"] = "in Brave", ["call of duty hq"] = "Call of Duty",
        ["what term is it"] = "what time is it", ["discoveral"] = "Discord", ["discovered group"] = "Discord group",
    };
}

/// <summary>JARVIS's spoken voice: Piper, on the CPU. The first voice file that exists is used.</summary>
public sealed class VoiceSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>kokoro (the Fable voice, kept loaded for quick replies) or piper. Piper is the fallback.</summary>
    public string Engine { get; set; } = "kokoro";
    /// <summary>A Kokoro voice name, e.g. bm_fable, bm_george, bm_lewis, bm_daniel, bf_emma.</summary>
    public string KokoroVoice { get; set; } = "bm_fable";
    public string KokoroFolder { get; set; } = @"models\kokoro";
    /// <summary>sherpa-onnx's DLLs (Kokoro voice and wake word), from scripts\setup-kokoro-wake.ps1.</summary>
    public string NativeFolder { get; set; } = @"tools\sherpa";
    public string EngineExe { get; set; } = @"tools\piper\piper.exe";
    public List<string> Voices { get; set; } =
    [
        @"models\piper\en_GB-jarvis-high.onnx",
        @"models\piper\en_GB-alan-medium.onnx",
    ];
    /// <summary>1.0 = normal; 1.1 = a little faster.</summary>
    public double Speed { get; set; } = 1.0;
    public bool ShowNotification { get; set; } = true;
    /// <summary>Natural pauses, breaths and clean joins between phrases (Kokoro only).</summary>
    public HumanSpeechSettings Human { get; set; } = new();
}

/// <summary>How human the spoken reply sounds: short varied pauses between phrases and soft breaths on longer replies.</summary>
public sealed class HumanSpeechSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>A soft breath every so many words on a longer reply.</summary>
    public bool Breaths { get; set; } = true;
    public int PauseMinMs { get; set; } = 180;
    public int PauseMaxMs { get; set; } = 320;
    public int BreathEveryWords { get; set; } = 14;
    /// <summary>A short recording of a real breath, 16-bit WAV. Without it, breaths are skipped and only the pauses remain.</summary>
    public string BreathFile { get; set; } = @"data\breath.wav";
}

/// <summary>Say "Jarvis" to start listening. Heard on this PC only; off while gaming.</summary>
public sealed class WakeWordSettings
{
    public bool Enabled { get; set; } = true;
    public string ModelFolder { get; set; } = @"models\kws";
    public string KeywordsFile { get; set; } = @"config\wake-words.txt";
    /// <summary>0.05–0.6. Lower hears "Jarvis" more easily (and wakes by mistake more often).</summary>
    public double Threshold { get; set; } = 0.25;
    /// <summary>In a conversation, he keeps listening while he talks, and talking over him stops him.
    /// Best with a headset: with speakers he could hear himself.</summary>
    public bool Interrupt { get; set; } = true;
    /// <summary>Say "Yes, sir?" (or similar) when "Jarvis" starts a conversation.</summary>
    public bool Acknowledge { get; set; } = true;

    /// <summary>
    /// A conversation ends by itself after this many seconds with nobody saying anything (9 Dec: after "thank you" the
    /// mic opened 40 times in a row over six minutes). 0 = only "stand by" ends it.
    /// </summary>
    public int ConversationQuietSeconds { get; set; } = 60;
}

public sealed class DesktopSettings
{
    /// <summary>main_first (main display = monitor 1), windows, left_to_right or right_to_left.</summary>
    public string MonitorOrder { get; set; } = "main_first";
}

/// <summary>Brave tab control through the JARVIS Tab Control extension (local only, token-checked).</summary>
public sealed class BrowserSettings
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 47801;
    /// <summary>The secret shared with the extension; the extension folder's config.js holds the same value.</summary>
    public string TokenFile { get; set; } = @"%LOCALAPPDATA%\JARVIS\browser\tokens\brave";
}

/// <summary>The small corner panel. It hides itself during games and full-screen video.</summary>
public sealed class MiniHudSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Show your words while you're still speaking (a quick extra Whisper pass every second or so).</summary>
    public bool LiveWords { get; set; } = true;
    /// <summary>The island moves to the monitor you're working on (it keeps the spot you dragged it to, on each screen).</summary>
    public bool FollowActiveMonitor { get; set; } = true;

    /// <summary>Hangs from the very top edge of the screen like a notch (flat top, curved shoulders). False: a floating pill.</summary>
    public bool Docked { get; set; } = true;

    /// <summary>
    /// Show the words (what you're saying, "Thinking", his reply) in a card that grows out of the island. Off (the
    /// default since 7 Dec): he stays the small dot the whole time and changes colour instead: green while he listens,
    /// violet while he thinks, bright while he talks, red when something failed. Lists and guide cards still open.
    /// </summary>
    public bool ShowWords { get; set; }

    /// <summary>
    /// The resting bubble's size: its radius in pixels at 100% display scaling (80 x 40 on the top edge at 40), scaled
    /// for each monitor. 24-72. "Make yourself bigger" and "smaller" change it in steps.
    /// </summary>
    public int Size { get; set; } = Jarvis.Core.Hud.BubbleShape.Radius;

    /// <summary>
    /// He looks at the screen's edges (about once a second, while he's idle) and sits where he covers nothing: no text,
    /// icons, buttons or a window's close button under him, and away from where you're clicking. False: he stays where
    /// you put him (and only slides aside along the top edge for the window in front, as before).
    /// </summary>
    public bool Smart { get; set; } = true;

    /// <summary>
    /// When nowhere on the edge is clear, he tucks into it as a thin line that clicks go through. Push the pointer into
    /// the edge at his line, look around the screen for him, talk to him, or ask "where are you?" and he pops out.
    /// </summary>
    public bool Undercover { get; set; } = true;
}

/// <summary>The morning briefing: said once a day when the owner is at the PC, or when he asks ("brief me").</summary>
public sealed class BriefingSettings
{
    public bool Auto { get; set; } = true;
    public string After { get; set; } = "06:00";
    public string Until { get; set; } = "12:00";
    /// <summary>For the weather (Open-Meteo, no account). Leave empty for no weather.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string TemperatureUnit { get; set; } = "fahrenheit";
}

/// <summary>Read-only Gmail and Calendar. Nothing is used until the owner says "connect Google".</summary>
public sealed class GoogleSettings
{
    public string ClientFile { get; set; } = @"config\google-client.json";
    public string TokenFile { get; set; } = @"data\google-token.bin";
}

/// <summary>Learning from the logs: what to look at, and nothing is applied without a yes.</summary>
/// <summary>Everyday tools: notes, clipboard history, shortcut keys.</summary>
public sealed class NotesSettings
{
    /// <summary>Where notes and voice memos go. Empty: Documents\JARVIS Notes.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Remember what's copied (in memory only; private copies and secrets are skipped).</summary>
    public bool ClipboardHistory { get; set; } = true;
    /// <summary>Turn the everyday keyboard shortcuts on or off.</summary>
    public bool Shortcuts { get; set; } = true;
    /// <summary>The letter or number each shortcut uses (text, awake, memo, clips, notes, color, markup). See ShortcutCatalog.</summary>
    public Dictionary<string, string> ShortcutKeys { get; set; } = Jarvis.Core.Everyday.ShortcutCatalog.DefaultKeys();
    /// <summary>The modifier keys in front of every shortcut: ctrl_alt, ctrl_shift, ctrl_alt_shift or win_shift.</summary>
    public string ShortcutModifiers { get; set; } = "ctrl_alt";
    /// <summary>A voice memo stops by itself after this long.</summary>
    public int MemoMaxMinutes { get; set; } = 30;
}

public sealed class LearningSettings
{
    public bool Enabled { get; set; } = true;
    public int Days { get; set; } = 3;
}

/// <summary>JARVIS speaks up on his own only for these, only when idle, never while gaming.</summary>
public sealed class AlertSettings
{
    public bool Enabled { get; set; } = true;
    public int RamPercent { get; set; } = 90;
    public bool FrozenApps { get; set; } = true;
}

public sealed class GamingSettings
{
    public bool Detect { get; set; } = true;

    /// <summary>
    /// Where a game he names is started when he doesn't say a launcher: "steam" (the owner plays Steam games), "epic", or
    /// "any" (every launcher). "From Epic", "on Battle.net", "from another launcher" still go there.
    /// </summary>
    public string DefaultLauncher { get; set; } = "steam";
    public bool AutoFindSteamLibraries { get; set; } = true;
    public int CheckSeconds { get; set; } = 5;
    public List<string> GameFolders { get; set; } =
    [
        @"C:\Program Files\Epic Games",
        @"C:\XboxGames",
        @"C:\Program Files\EA Games",
        @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games",
    ];
    public GameRoutine Routine { get; set; } = new();
    /// <summary>
    /// Games with a kernel anti-cheat (Call of Duty and the like): JARVIS lets go of the mouse button, keyboard,
    /// shortcuts, clipboard and mic, and reads no windows, until the game closes. Push-to-talk is off in those games.
    /// </summary>
    public bool HandsOff { get; set; } = true;
    /// <summary>Words in the game's folder or exe that mean hands off. Games with an Easy Anti-Cheat or BattlEye folder count too.</summary>
    public List<string> HandsOffGames { get; set; } = [.. Jarvis.Core.Gaming.HandsOff.DefaultGames];
}

/// <summary>What JARVIS does when a game starts, undone when it closes. Apps are closed politely (like their X), never killed.</summary>
public sealed class GameRoutine
{
    public bool Enabled { get; set; } = true;
    /// <summary>Pause YouTube in Brave and whatever else is playing.</summary>
    public bool PauseMedia { get; set; } = true;
    /// <summary>Speaker volume during games (null = leave it). Put back when the game closes.</summary>
    public int? VolumePercent { get; set; }
    /// <summary>Apps to close while gaming, e.g. "Brave", "Claude". Reopened when the game closes if reopen_apps is on.</summary>
    public List<string> CloseApps { get; set; } = [];
    public bool ReopenApps { get; set; } = true;
    /// <summary>Rules for one game (matched by words in its exe or folder name), on top of the ones above.</summary>
    public List<GameRule> PerGame { get; set; } = [];
}

public sealed class GameRule
{
    public string Match { get; set; } = "";
    public int? VolumePercent { get; set; }
    public List<string> CloseApps { get; set; } = [];
}

/// <summary>In a call or recording (another app using the mic), JARVIS goes quiet and stops listening for "Jarvis".</summary>
public sealed class CallSettings
{
    public bool AutoQuiet { get; set; } = true;
    public bool PauseWakeWord { get; set; } = true;
    public List<string> Apps { get; set; } = [.. Jarvis.Core.Modes.CallDetector.DefaultCallApps];
}

/// <summary>"Your voice only": after the voice check records a voiceprint, "Jarvis" and conversation turns from other voices are ignored.</summary>
public sealed class VoiceOnlySettings
{
    public bool Enabled { get; set; } = true;
    public string Model { get; set; } = @"models\speaker\wespeaker_en_voxceleb_resnet34_LM.onnx";
    /// <summary>0.2–0.8. Higher = stricter about it being you.</summary>
    public double Threshold { get; set; } = 0.45;
}

/// <summary>Commands you've taught JARVIS: when you say the first words, it does what the second words say.</summary>
public sealed class CommandSettings
{
    public List<PhraseAlias> Phrases { get; set; } = [];
}

/// <summary>One phrase of your own. <see cref="Say"/> is what you say; <see cref="Does"/> is a command JARVIS already knows.</summary>
public sealed record PhraseAlias(string Say, string Does);

/// <summary>Release checks: whether to look for a newer JARVIS on GitHub, and which repository to look at.</summary>
public sealed class UpdateSettings
{
    /// <summary>
    /// On by default, so people using JARVIS hear about new releases. One request to GitHub about every ten minutes
    /// (GitHub answers "no change" cheaply). Set to false to turn it off.
    /// </summary>
    public bool Check { get; set; } = true;
    public string Repo { get; set; } = "SalemAbdullah30/Jarvis";
}
