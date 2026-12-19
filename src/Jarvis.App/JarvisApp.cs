using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Jarvis.Core.Audio;
using Jarvis.Core.Chat;
using Jarvis.Core.Config;
using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Input;
using Jarvis.Core.Model;
using Jarvis.Core.Modes;
using Jarvis.Core.Speech;
using Jarvis.Core.Tools;
using Jarvis.App.Tools;
using Jarvis.App.Guide;
using Jarvis.App.Speech;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// The background app: a hidden window that receives Raw Input (read-only) for the push-to-talk
/// key, microphone buffers and timers, plus the tray orb. It never takes focus on its own.
/// </summary>
internal sealed partial class JarvisApp : IDisposable
{
    private static readonly UIntPtr PttTimer = 1;
    private static readonly UIntPtr GameTimer = 2;
    private static readonly UIntPtr TimerTick = 3;
    private static readonly UIntPtr TalkTimer = 4;
    private const uint TurnDoneMessage = WM_APP + 2;
    private const uint WakeMessage = WM_APP + 3;

    private sealed record TurnOutcome(string? Heard, string? Reply, string? Problem, bool Quick = false, bool Failed = false);

    private enum MenuId : uint { Standby = 10, Normal, MaximumAI, Pause = 20, MuteVoice = 21, QuietMode = 22, OpenHud = 25, MiniHud = 26, OpenConfig = 30, OpenLogs, HealthCheck = 35, Restart = 98, Quit = 99 }

    private readonly JarvisConfig _config;
    private readonly AppPaths _paths;
    private readonly EventLog _log;
    private readonly InputKey _key;
    private readonly PushToTalkController _ptt;
    private readonly WndProc _wndProc; // must stay referenced while the window exists
    private readonly int _rawHeaderSize = Marshal.SizeOf<RAWINPUTHEADER>();
    private readonly IntPtr _rawBuffer = Marshal.AllocHGlobal(256);
    private readonly byte[] _rawBytes = new byte[256];
    private readonly HttpClient _http;
    private readonly ModelCoordinator _models;
    private readonly OllamaChat _chat;
    private readonly Conversation _conversation;
    private readonly WhisperSidecar _whisper;
    private readonly VoiceOut _voice;
    private readonly WakeListener _wake;
    private volatile string? _liveText;
    private volatile int _liveGeneration;
    private volatile bool _livePending;
    private DateTime _liveNextAt;
    private DateTime _holdUntil;
    private DateTime _lastLoud;
    private bool _lastQuick;
    private DateTime _liveSnapshotAt;
    private DateTime _liveTextAt;
    /// <summary>The live-words pass under way, and when its audio was taken.</summary>
    private (Task<string?> Task, DateTime At)? _livePass;
    private volatile bool _deepThinking;
    private bool _lastFailed;
    private volatile bool _talkMode;      // after "Jarvis": keep listening after each answer until "stand by"
    private DateTime _rearmAfter, _heldLogAt;
    private bool _quietStart;
    // Listening while he works (in a conversation): nothing is taken from it until Salem actually talks; then the work
    // stops and what he says becomes the next request (StopWork). Before, a slow turn left him stuck on "working".
    private bool _workListen;
    private DateTime _workListenLogged = DateTime.MinValue;
    private bool _noChime;
    private DateTime _ackUntil;

    /// <summary>When JARVIS's own voice was last heard playing (to spot speech-to-text "hearing" him).</summary>
    private DateTime _lastVoiceAt = DateTime.MinValue;

    /// <summary>
    /// Whisper's well-known habit: on near-silence, or on JARVIS's own voice in the headset, it writes "Thank you."
    /// A bare thank-you heard while he's still talking (or a moment after) is that echo, not the owner.
    /// </summary>
    private bool EchoThanks(string words) =>
        QuickCommands.IsThanks(words) && !QuickCommands.IsThanksAndDone(words)
        && words.Trim().TrimEnd('.', '!', '?').Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 3
        && (_voice.IsSpeaking || DateTime.UtcNow - _lastVoiceAt < TimeSpan.FromMilliseconds(600));
    private WakeWords.Interruption? _interruption;
    private DateTime _wakeQuietUntil = DateTime.MinValue;
    private string? _wakeProblem;
    private DateTime _wakeTriedAt;
    /// <summary>The mic is open without the wake word (it can't run here), so the meter and the pre-roll still work.</summary>
    private bool _meterOnly;
    private readonly TimerBook _timers;
    private readonly ActionLog _actions;
    private PcTools? _pc;
    private BrowserBridge? _browser;
    private readonly ConcurrentQueue<TurnOutcome> _outcomes = new();
    private CancellationTokenSource? _turnCancel;
    private bool _busy;
    private DateTime _speechLastUsed = DateTime.MinValue;

    private IntPtr _window;
    private uint _taskbarCreated;
    private TrayIcon? _tray;
    private Microphone? _mic;
    private Sounds? _sounds;
    private GameWatcher? _games;
    private PerformanceMode _chosenMode;
    private PerformanceMode _mode;
    private IReadOnlyList<string> _runningGames = [];

    public JarvisApp(JarvisConfig config, AppPaths paths, EventLog log, IReadOnlyList<string> configProblems)
    {
        _config = config;
        _paths = paths;
        _log = log;
        _wndProc = WindowProc;

        if (!InputKey.TryParse(config.PushToTalk.Key, out _key, out _))
            _key = InputKey.Default; // the reason was already logged by Validate()
        PushToTalkModes.TryParse(config.PushToTalk.Mode, out var pttMode);
        _ptt = new PushToTalkController(new PushToTalkOptions(
            pttMode,
            TimeSpan.FromSeconds(config.PushToTalk.SilenceStopSeconds),
            TimeSpan.FromSeconds(config.PushToTalk.NoSpeechSeconds),
            TimeSpan.FromSeconds(config.PushToTalk.MaxSeconds),
            config.Audio.SpeechThreshold,
            TimeSpan.FromMilliseconds(250)))
        {
            Enabled = config.PushToTalk.Enabled,
        };

        PerformanceModes.TryParse(config.StartMode, out _chosenMode);
        _mode = _chosenMode;

        // The home server as the brain (paired with scripts\pair-server.ps1): the model and speech-to-text run there,
        // so nothing loads on this PC. Without a pairing, or with brain.enabled off, everything stays local as before.
        var brain = config.Brain.Enabled ? LoadBrainLink(paths, log) : null;
        _http = brain is not null && config.Brain.Model
            ? brain.Client("model", TimeSpan.FromSeconds(config.Model.TimeoutSeconds))
            : new HttpClient
            {
                BaseAddress = new Uri(config.Model.OllamaUrl.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromSeconds(config.Model.TimeoutSeconds),
            };
        _models = new ModelCoordinator(new OllamaServer(_http, config.Model.ContextTokens), config.Model.Name, config.Model.KeepWarmMinutes)
        {
            OnServer = brain is not null && config.Brain.Model,
        };
        _chat = new OllamaChat(_http, config.Model.Name, defaultThink: false, contextTokens: config.Model.ContextTokens);
        _conversation = new Conversation(LoadPersona(), config.Model.MemoryTurns, TimeSpan.FromMinutes(config.Model.ForgetAfterMinutes));
        _whisper = new WhisperSidecar(config.Speech, paths.Resolve(config.Speech.ServerExe), paths.Resolve(config.Speech.Model), _log.Write,
            brain is not null && config.Brain.Speech ? brain.Client("speech", TimeSpan.FromSeconds(60)) : null);
        _voice = new VoiceOut(config.Voice, paths, _log.Write);
        _wake = new WakeListener(config.WakeWord, paths, paths.Resolve(config.Voice.NativeFolder), _log.Write,
            keyword => PostMessageW(_window, WakeMessage, IntPtr.Zero, IntPtr.Zero));
        _timers = new TimerBook(Path.Combine(paths.Data, "timers.json"));
        _timers.Load();
        _actions = new ActionLog(paths.Logs);
        InitHelper();

        _mic = new Microphone(config.Audio.SampleRate, config.Audio.MicrophoneName);
        _sounds = new Sounds(config.Audio.Tones, config.Audio.ToneVolume, _log.Write);

        _configProblems = configProblems;
        foreach (var problem in configProblems) _log.Write($"Config: {problem}");
        _log.Write($"Microphones: {string.Join(" | ", Microphone.DeviceNames())}");
        var (deviceId, deviceName) = _mic.ChooseDevice();
        if (!string.IsNullOrWhiteSpace(config.Audio.MicrophoneName) && deviceId == WAVE_MAPPER)
            _log.Write($"No microphone name contains \"{config.Audio.MicrophoneName}\"; using the Windows default.");
        _log.Write($"Using microphone: {deviceName}");
        _log.Write(_whisper.MissingFiles() is { } missing
            ? $"Speech-to-text not ready: {missing}"
            : "Speech-to-text ready (whisper.cpp, starts on first use).");
        _log.Write(_voice.StartupReport());
    }

    public int Run()
    {
        CreateWindow();
        RegisterRawInput();
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _tray = new TrayIcon(_window);
        _tray.Show();
        var protectedFile = Path.Combine(_paths.Root, "config", "protected_processes.json");
        if (_config.MiniHud.Enabled)
            _companion = new Island(Path.Combine(_paths.Data, "island.json"),
                micLevel: () => _ptt.State == PttState.Listening && !_workListen ? _micLevel : 0,
                voiceLevel: () => _voice.Level,
                talk: IslandClick,
                hud: OpenHud)
            {
                FollowActiveMonitor = _config.MiniHud.FollowActiveMonitor, Docked = _config.MiniHud.Docked, Found = OnHideAndSeek,
                Smart = _config.MiniHud.Smart, UndercoverAllowed = _config.MiniHud.Undercover, Size = _config.MiniHud.Size,
                Reached = OnIslandReached, ChipClicked = OnIslandChip, Log = _log.Write,
            };
        _log.Write(_companion is null ? "Mini HUD off (mini_hud.enabled is false in the settings)."
            : "Mini HUD on: the small dot on the top edge of the screen (rest the pointer on it; click = talk, double-click = HUD; right-click hides it, tray menu > Mini HUD brings it back).");
        // He looks at the windows on his screen and keeps off them (he's not drawn over what Salem is reading).
        _companion?.WindowRects = () => _pc is null ? [] : _pc.Desktop.Windows()
            .Where(w => w.Title != "JARVIS" && w.State != WindowState.Minimized)
            .Select(w => Jarvis.App.Tools.DesktopControl.RectOf(w.Handle)).ToList();
        _browser = StartBrowserBridge();
        _pc = new PcTools(_window, _paths, ProtectedProcesses.Load(protectedFile), _timers, _config.Desktop.MonitorOrder, _browser, _log.Write)
        {
            CurrentRequest = () => _currentRequest,
            IslandWindow = IslandWindowAsync,
        };
        // What's under the bubble when he's told he covers something: the window (front first) and whether it's its title bar.
        _companion?.WindowAt = (x, y) =>
        {
            if (_pc is null) return null;
            foreach (var w in _pc.Desktop.Windows())
            {
                if (w.State == WindowState.Minimized || w.Title == "JARVIS") continue;
                var r = Jarvis.App.Tools.DesktopControl.RectOf(w.Handle);
                if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) continue;
                var part = y - r.Top < 48 ? "its title bar" : x - r.Left < 64 ? "its left edge" : r.Right - x < 64 ? "its right edge" : "its middle";
                return $"{w.App} ({(w.State == WindowState.Maximized ? "maximized, " : "")}{part})";
            }
            return null;
        };
        StartNotch();
        _pc.Registry.Add(new ToolSpec("open_hud", "Open (or bring forward) the JARVIS HUD: the full-screen dashboard with every control and setting.", [], Risk.Change,
            async (_, _) =>
            {
                var ok = await OnUi(() => { OpenHud(); return _hud?.IsOpen == true; }).ConfigureAwait(false);
                return ok ? ToolResult.Done("The HUD is open.", "Here's the HUD.") : ToolResult.Fail("The HUD couldn't open; see the log.");
            }, QuickAction: true));
        RegisterBatchATools(_pc.Registry);
        RegisterBatchBTools(_pc.Registry);
        RegisterHelperTools(_pc.Registry);
        RegisterScreenshotTools(_pc.Registry);
        RegisterEverydayTools(_pc.Registry);
        RegisterUpdateTools(_pc.Registry);
        RegisterCodingTools(_pc.Registry);
        InitEveryday();
        StartUpdateWatch();
        StartMcp(_pc.Registry);
        _log.Write($"PC tools ready: {_pc.Registry.All.Count} tools. Timers waiting: {_timers.List().Count}.");
        CheckLessons();
        var monitors = _pc.ListMonitors();
        _log.Write($"Monitors ({_config.Desktop.MonitorOrder}): " + string.Join("; ", monitors.Select(m => $"{m.Describe(monitors)} [{m.Device}]")));
        SetTimer(_window, TimerTick, 1000, IntPtr.Zero);
        var pc = _pc;
        _ = Task.Run(pc.WarmUp);
        StartHud();
        StartPhoneLink();

        _log.Write(ProcessNames.SelfCheck());
        _pc.GameLaunched = OnGameLaunched;
        _pc.DefaultGameStore = _config.Gaming.DefaultLauncher;
        _pc.LaunchNote = words => IsHandsOffGame(words) ? Jarvis.Core.Gaming.HandsOff.LaunchNote(GameName(words), _key.DisplayName) : null;
        if (_config.Gaming.Detect)
        {
            _games = new GameWatcher(_config.Gaming, _log.Write);
            CheckGames();
        }
        // Also the housekeeping tick: stops the speech server once it's no longer needed.
        SetTimer(_window, GameTimer, (uint)(_config.Gaming.CheckSeconds * 1000), IntPtr.Zero);
        ApplyMode(force: true);
        WarmUpForTurn(); // ready before the first request, not during it

        MaintainWakeWord();
        _log.Write($"JARVIS V3 ready. Push-to-talk: {_key.DisplayName}, {Describe(_ptt.Options.Mode)}{(_wake.Running ? ", or say \"Jarvis\"" : "")}.");
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        _log.Write("JARVIS V3 stopped.");
        return 0;
    }

    private void CreateWindow()
    {
        const string className = "JarvisV3HiddenWindow";
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = instance,
            lpszClassName = className,
        };
        if (RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException($"RegisterClassEx failed ({Marshal.GetLastPInvokeError()}).");
        // A hidden tool window: never shown, never in Alt+Tab, never takes focus.
        _window = CreateWindowExW(WS_EX_TOOLWINDOW, className, "JARVIS V3", WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_window == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>
    /// Registers only the device the binding needs. INPUTSINK means JARVIS also hears the key while a
    /// game has focus. Raw Input is read-only: the key still reaches the game, and nothing is injected.
    /// </summary>
    private void RegisterRawInput()
    {
        var device = new RAWINPUTDEVICE
        {
            usUsagePage = 0x01,
            usUsage = _key.Device == InputDevice.Mouse ? (ushort)0x02 : (ushort)0x06,
            dwFlags = RIDEV_INPUTSINK,
            hwndTarget = _window,
        };
        if (!RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            _log.Write($"Couldn't listen for {_key.DisplayName} (error {Marshal.GetLastPInvokeError()}). Push-to-talk won't work.");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_INPUT:
                    OnRawInput(lParam);
                    break; // DefWindowProc still runs for cleanup
                case MM_WIM_DATA:
                    OnMicData(wParam, lParam);
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)PttTimer:
                    if (_voice.IsSpeaking) _lastVoiceAt = DateTime.UtcNow;
                    Handle(_ptt.Tick(DateTime.UtcNow));
                    if (_ptt.State == PttState.Listening) { TryFinishEarly(); UpdateLiveWords(); }
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)GameTimer:
                    CheckGames();
                    MaintainSpeechServer();
                    CheckCalls();
                    MaintainWakeWord();
                    CheckAlerts();
                    CheckWatches();
                    CheckExtensionVersion();
                    CheckStuckTurn();
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)CaptureTimer:
                    FinishCapture();
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)TalkTimer:
                    ContinueTalking();
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)TimerTick:
                    CheckTimers();
                    MemoTick();
                    AssistantTick();
                    RefreshCompanion();
                    return IntPtr.Zero;
                case WakeMessage:
                    OnWakeWord();
                    return IntPtr.Zero;
                case WM_HOTKEY:
                    OnHotkey((int)wParam);
                    return IntPtr.Zero;
                case WM_CLIPBOARDUPDATE:
                    OnClipboardUpdate();
                    return IntPtr.Zero;
                case UiWorkMessage:
                    while (_uiWork.TryDequeue(out var work)) work();
                    return IntPtr.Zero;
                case TurnDoneMessage:
                    if (!_outcomes.IsEmpty) EndWorkListen();
                    while (_outcomes.TryDequeue(out var outcome)) OnTurnDone(outcome);
                    return IntPtr.Zero;
                case TrayIcon.CallbackMessage:
                    var trayEvent = (uint)LowWord(lParam);
                    if (trayEvent is NIN_SELECT or NIN_KEYSELECT) OpenHud();
                    else if (trayEvent == WM_CONTEXTMENU) ShowMenu();
                    else if (trayEvent == NIN_BALLOONUSERCLICK) _tray?.Clicked();      // "click here to install it"
                    return IntPtr.Zero;
                case WM_QUERYENDSESSION:
                    return 1;
                case WM_DESTROY:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
                default:
                    if (msg == _taskbarCreated && _taskbarCreated != 0)
                    {
                        _tray?.Recreate();
                        RefreshTray();
                        return IntPtr.Zero;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Write($"Error handling message 0x{msg:X}: {ex}");
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void OnRawInput(IntPtr handle)
    {
        uint size = 256;
        var read = GetRawInputData(handle, RID_INPUT, _rawBuffer, ref size, (uint)_rawHeaderSize);
        if (read == uint.MaxValue || read == 0) return;
        Marshal.Copy(_rawBuffer, _rawBytes, 0, (int)read);
        var data = _rawBytes.AsSpan(0, (int)read);
        var now = DateTime.UtcNow;

        if (_key.Device == InputDevice.Keyboard)
        {
            if (!RawInputParser.TryParseKeyboard(data, _rawHeaderSize, out var key) || key.VirtualKey != _key.Code) return;
            Handle(key.IsDown ? _ptt.KeyDown(now) : _ptt.KeyUp(now));
            return;
        }

        var flags = RawInputParser.ReadMouseButtonFlags(data, _rawHeaderSize);
        if (flags == 0) return; // plain mouse movement: the common case, ignored at once
        switch (RawInputParser.GetChange(flags, _key.Button))
        {
            case ButtonChange.Down: Handle(_ptt.KeyDown(now)); break;
            case ButtonChange.Up: Handle(_ptt.KeyUp(now)); break;
            case ButtonChange.DownUp: Handle(_ptt.KeyDown(now)); Handle(_ptt.KeyUp(now)); break;
        }
    }

    private void OnMicData(IntPtr device, IntPtr header)
    {
        if (_memoMic?.OnData(device, header) is not null) return; // a voice memo's own stream
        var raw = _mic?.OnData(device, header);
        if (raw is not null)
        {
            var level = VoiceGate.Level(raw.Value, VoiceDetected(raw.Value), _config.Audio.SpeechThreshold);
            _micLevel = level;
            if (level >= _config.Audio.SpeechThreshold) _lastLoud = DateTime.UtcNow;
            _ptt.AudioLevel(level, DateTime.UtcNow);
            // Talking over him (in a conversation he listens while he speaks): stop his voice, keep recording.
            if (_ptt.State == PttState.Listening && _workListen && !_voice.IsSpeaking && _interruption is not null && _interruption.Hear(raw.Value))
            {
                // He talked while JARVIS was working: drop the work, keep recording what he says.
                _workListen = false;
                _interruption = null;
                StopWork("you started talking while he was working");
                _sounds!.Start();
            }
            else if (_ptt.State == PttState.Listening && _interruption is not null && _voice.IsSpeaking && _interruption.Hear(raw.Value))
            {
                _voice.Stop();
                _holdUntil = DateTime.MinValue;
                _log.Write("Interrupted: you talked over JARVIS, so he stopped.");
            }
        }
    }

    private void Handle(PttEvent? e)
    {
        switch (e)
        {
            case ListeningStarted when _handsOffFor is not null:
                // A click on him, or Talk in the HUD, while an anti-cheat game runs: the mic stays closed.
                _ptt.Cancel(DateTime.UtcNow);
                _log.Write($"Hands off while {_handsOffFor} runs: not listening.");
                return;
            case ListeningStarted:
                // Tapping the key or saying "Jarvis" cuts him off at once. In a conversation he starts
                // listening while still talking, and stops only when the owner actually talks over him.
                if (_workListen) _interruption = new WakeWords.Interruption(_config.Audio.SpeechThreshold);
                else if (_quietStart && _voice.IsSpeaking) _interruption = new WakeWords.Interruption(_config.Audio.SpeechThreshold);
                else { _voice.Stop(); _interruption = null; }
                // The key, or his name, while he's working: that's a new request, so the old one stops now.
                if (!_workListen && _busy) StopWork("you started a new request");
                var problem = _mic!.Start(_window);
                if (problem is not null)
                {
                    _ptt.Cancel(DateTime.UtcNow);
                    _sounds!.Error();
                    _log.Write($"Push-to-talk: {problem}");
                    RefreshTray($"Microphone problem: see logs");
                    return;
                }
                _turnSource = _nextSource;
                _nextSource = ListenSource.Key;
                if (!_workListen) _stepLine = null; // listening while he works: his step stays on the island
                // Calling his name needs no beep: the island shows he's listening. Keys and conversations still chime.
                if (!_quietStart && !_noChime && _turnSource != ListenSource.Wake) _sounds!.Start();
                _quietStart = false;
                _liveGeneration++;
                _liveText = null;
                _liveNextAt = DateTime.UtcNow.AddMilliseconds(700);
                if (!_workListen) _lastProblem = null;
                SetTimer(_window, PttTimer, 100, IntPtr.Zero);
                if (!_workListen) _log.Write("Listening…");
                else if (DateTime.UtcNow - _workListenLogged > TimeSpan.FromSeconds(30))
                {
                    _workListenLogged = DateTime.UtcNow;
                    _log.Write("Listening while he works: talk and he stops to hear you.");
                }
                if (!_workListen)
                {
                    _lane = null;
                    _understood = null;
                    WarmUpForTurn(); // a cold model, speech server and voice load while he talks
                }
                RefreshTray();
                break;

            case ListeningStopped when _workListen:
                // He never talked while JARVIS worked: nothing to hear, nothing to start.
                KillTimer(_window, PttTimer);
                _workListen = false;
                _interruption = null;
                _liveGeneration++;
                _liveText = null;
                _micLevel = 0;
                _mic!.Stop();
                RefreshTray();
                break;

            case ListeningStopped stopped:
                KillTimer(_window, PttTimer);
                _interruption = null;
                _wakeQuietUntil = DateTime.UtcNow.AddSeconds(1.5);
                var live = ReusableLiveWords();
                _liveGeneration++;
                _lastHeard = _liveText; // shown while he thinks; replaced by the final words
                _liveText = null;
                _micLevel = 0;
                var pcm = _mic!.Stop();
                // Silence after his name is not a turn, so it gets no beep at all.
                if (stopped.HeardSpeech) _sounds!.Stop();
                RefreshTray();
                OnUtterance(stopped, pcm, live);
                break;
        }
    }

    /// <summary>
    /// One finished push-to-talk turn. Milestone 1 saves and logs it honestly; speech-to-text and the
    /// model reply are milestone 2 (they need the owner's approval to download the Whisper model).
    /// </summary>
    private void OnUtterance(ListeningStopped stopped, byte[] pcm, Task<string?>? live = null)
    {
        var mic = _mic!;
        var seconds = pcm.Length / 2.0 / _config.Audio.SampleRate;
        var why = stopped.Reason switch
        {
            StopReason.Key => "key pressed",
            StopReason.Silence => "you went quiet",
            StopReason.MaxLength => $"reached {_config.PushToTalk.MaxSeconds:0} s limit",
            StopReason.NoSpeech => "no speech heard",
            _ => "cancelled",
        };
        var levels = $"mic \"{mic.DeviceName}\", {mic.Buffers} buffers, peak level {mic.Peak:0.0000}, speech threshold {_config.Audio.SpeechThreshold:0.000}";
        var saved = SaveClip(pcm);

        var micProblem = MicDiagnosis.Problem(mic.Buffers, mic.Peak, mic.DeviceName);
        if (micProblem is not null)
        {
            _log.Write($"Stopped ({why}) after {seconds:0.0} s. MICROPHONE PROBLEM: {micProblem} ({levels}){saved}");
            _sounds!.Error();
            return;
        }
        if (!stopped.HeardSpeech || stopped.Duration.TotalSeconds < _config.PushToTalk.MinSpeechSeconds)
        {
            _log.Write($"Stopped ({why}) after {seconds:0.0} s; nothing loud enough to count as speech ({levels}).{saved}");
            NoteSilentTurn(stopped, mic.Peak, mic.DeviceName);
            EndQuietConversation(stopped);
            return;
        }
        _silentTurns = 0;
        _talkHeardAt = DateTime.UtcNow;
        _log.Write($"Heard {seconds:0.0} s ({why}; {levels}).{saved}");
        StartTurnIfSalem(pcm, live);
    }

    private int _silentTurns;
    private DateTime _silentToldAt = DateTime.MinValue;
    private DateTime _talkHeardAt = DateTime.MinValue; // in a conversation: when he last said something

    /// <summary>
    /// A conversation where nobody has said anything for a while (wake_word.conversation_quiet_seconds) ends by itself,
    /// quietly (9 Dec: after "thank you" the mic opened 40 times in a row over six minutes).
    /// </summary>
    private void EndQuietConversation(ListeningStopped stopped)
    {
        var quiet = _config.WakeWord.ConversationQuietSeconds;
        if (!_talkMode || quiet <= 0 || stopped.Reason != StopReason.NoSpeech) return;
        if (DateTime.UtcNow - _talkHeardAt < TimeSpan.FromSeconds(quiet)) return;
        EndTalkMode($"nobody said anything for {quiet} s");
    }

    /// <summary>
    /// Turns he started himself (the key, not talk mode waiting for him) that brought in practically nothing. Two in a
    /// row and he's told, once in ten minutes, which mic is silent and what to pick, instead of a quiet error sound.
    /// </summary>
    private void NoteSilentTurn(ListeningStopped stopped, float peak, string micName)
    {
        var his = stopped.Reason == StopReason.Key || !_talkMode;
        if (!his || !MicDiagnosis.NearSilent(peak)) { if (his) _silentTurns = 0; return; }
        if (!MicDiagnosis.RealTry(stopped.Reason == StopReason.Key, stopped.Duration.TotalSeconds)) return; // a tap by mistake, not a try
        if (++_silentTurns < MicDiagnosis.SilentTurnsBeforeNotice || DateTime.UtcNow - _silentToldAt < TimeSpan.FromMinutes(10)) return;
        _silentToldAt = DateTime.UtcNow;
        _silentTurns = 0;
        var notice = MicDiagnosis.SilentNotice(micName, Microphone.DeviceNames());
        _log.Write($"Mic check: {MicDiagnosis.SilentTurnsBeforeNotice} turns in a row from {_key.DisplayName} and \"{micName}\" sent practically nothing. Told him: {notice}");
        _lastProblem = notice;
        _lastFailed = true;
        SpeakAside(notice, chime: false);
    }

    /// <summary>
    /// The live words already cover everything the owner said when their audio was taken after his last word
    /// (plus a quarter second for its tail). Then the turn uses them, or waits for that pass to finish,
    /// instead of running Whisper over the whole clip a second time: about a second saved on every request.
    /// </summary>
    private Task<string?>? ReusableLiveWords()
    {
        if (!_config.PushToTalk.ReuseLiveWords) return null;
        var heardAll = _lastLoud.AddMilliseconds(250);
        if (_liveText is { Length: > 0 } ready && _liveTextAt > heardAll) return Task.FromResult<string?>(ready);
        return _livePass is { } pass && pass.At > heardAll ? pass.Task : null;
    }

    /// <summary>Speech to text, then the model's reply, off the UI thread. A newer turn cancels an older one.</summary>
    private void StartTurn(byte[]? wav, string? typed, bool early = false, Task<string?>? live = null)
    {
        if (_handsOffFor is { } handsOffGame)
        {
            // Nothing is read or pressed while an anti-cheat game runs, not even for a typed request from the HUD.
            // He gets an answer on screen (nothing spoken in a game), never a request left "thinking".
            var why = $"I'm hands off while {handsOffGame} runs: its anti-cheat blocks the online connection if I touch anything. I'm back when you close it.";
            _log.Write($"Hands off while {handsOffGame} runs: request not started{(typed is null ? "" : $" (\"{typed}\")")}.");
            _busy = false;
            _lastHeard = typed;
            _lastReply = why;
            _lastProblem = null;
            _lastFailed = true;
            _holdUntil = DateTime.UtcNow.AddSeconds(8);
            _phoneQuietTurn = false;
            Interlocked.Increment(ref _turnCount);
            RefreshTray(why);
            return;
        }
        _turnStartedAt = DateTime.UtcNow;
        _turnCancel?.Cancel();
        var cancel = _turnCancel = new CancellationTokenSource();
        var policy = PerformanceModes.Policy(_mode);
        var keepAlive = _models.KeepAliveFor(policy);
        var situation = _mode == PerformanceMode.Gaming
            ? "Salem is in a game right now: keep the reply to one short sentence."
            : $"JARVIS mode: {policy.Label}.";
        _busy = true;
        _busySince = DateTime.UtcNow;
        RefreshTray();

        _ = Task.Run(async () =>
        {
            TurnOutcome outcome;
            try
            {
                outcome = await RunTurnAsync(wav, typed, keepAlive, situation, cancel.Token, early, live).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                EndCancelledTurn(cancel); // a newer turn replaced this one, or it was stopped
                return;
            }
            catch (Exception ex)
            {
                outcome = new TurnOutcome(null, null, $"something went wrong ({ex.GetType().Name}: {ex.Message}).");
            }
            if (cancel.IsCancellationRequested)
            {
                EndCancelledTurn(cancel);
                return;
            }
            _outcomes.Enqueue(outcome);
            PostMessageW(_window, TurnDoneMessage, IntPtr.Zero, IntPtr.Zero);
        });
    }

    private DateTime _busySince = DateTime.MaxValue;

    /// <summary>Stops the request he's working on and leaves him ready (listening, when he was).</summary>
    private void StopWork(string why)
    {
        if (!_busy) return;
        _log.Write($"Stopped working ({why}); listening.");
        _turnCancel?.Cancel();
        _busy = false;
        _stepLine = null;
        _voice.Stop();
        while (_outcomes.TryDequeue(out _)) { } // a reply that just arrived is for the request he's replacing
        RefreshTray();
    }

    /// <summary>The work finished while he was only listening in case Salem talked: stop listening so the reply is given.</summary>
    private void EndWorkListen()
    {
        if (!_workListen) return;
        _workListen = false;
        if (_ptt.State != PttState.Listening) return;
        KillTimer(_window, PttTimer);
        _ptt.Cancel(DateTime.UtcNow);
        _interruption = null;
        _liveGeneration++;
        _liveText = null;
        _micLevel = 0;
        _mic!.Stop();
    }

    /// <summary>
    /// The safety net: no turn takes three minutes (the model's own limit is shorter). If he's still "thinking",
    /// the turn is stopped and he's ready again, with a log line saying so.
    /// </summary>
    private void CheckStuckTurn()
    {
        if (!_busy || DateTime.UtcNow - _busySince < TimeSpan.FromMinutes(3)) return;
        _log.Write($"A turn has been running since {_busySince.ToLocalTime():HH:mm:ss}: stopped it so he's ready again.");
        _turnCancel?.Cancel();
        _busy = false;
        _stepLine = null;
        RefreshTray();
    }

    /// <summary>
    /// A stopped turn that no newer turn replaced: he's not thinking any more. Before this, a turn stopped with
    /// nothing after it (a game going hands off as "play Battlefield 6" finished) left him "thinking" for good.
    /// </summary>
    private void EndCancelledTurn(CancellationTokenSource cancel) => _ = OnUi(() =>
    {
        if (!ReferenceEquals(_turnCancel, cancel) || !_busy) return true; // a newer turn is running: it owns "busy"
        _busy = false;
        _stepLine = null;
        _log.Write("Turn stopped; nothing else running, so he's ready again.");
        RefreshTray();
        return true;
    });

    private async Task<TurnOutcome> RunTurnAsync(byte[]? wav, string? typed, System.Text.Json.Nodes.JsonNode keepAlive, string situation, CancellationToken ct, bool early = false,
        Task<string?>? live = null)
    {
        var started = DateTime.UtcNow;
        SpeechResult speech;
        string? reused = null;
        if (typed is null && live is not null)
        {
            try
            {
                reused = await live.WaitAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }
        if (typed is not null)
        {
            speech = new SpeechResult(true, typed.Trim());
        }
        else if (reused is { Length: > 0 })
        {
            speech = new SpeechResult(true, reused.Trim());
            early = true;
        }
        else
        {
            var problem = await _whisper.EnsureReadyAsync(ct).ConfigureAwait(false);
            if (problem is not null) return new TurnOutcome(null, null, $"Speech-to-text: {problem}");
            speech = await _whisper.Client.TranscribeAsync(wav!, _config.Speech.Vocabulary, ct).ConfigureAwait(false);
        }
        var sttMs = (DateTime.UtcNow - started).TotalMilliseconds;
        if (!speech.Ok) return new TurnOutcome(null, null, $"Speech-to-text: {speech.Error}");
        if (typed is null) speech = speech with { Text = Corrections.Apply(Corrections.Unglue(WakeWords.StripLeading(speech.Text)), Fixes) }; // "Jarvis, open Steam" → "Open Steam"
        speech = speech with { Text = QuickCommands.SelfCorrected(speech.Text) }; // "Open YouTube. I mean, open WhatsApp." → "Open WhatsApp."
        if (typed is null && DateTime.UtcNow - _lastVoiceAt < TimeSpan.FromSeconds(10) && OwnWords.Strip(speech.Text, _lastReply) is var own && own != speech.Text)
        {
            _log.Write($"Heard my own words at the start (\"{speech.Text}\"); acting on \"{own}\".");
            speech = speech with { Text = own };
        }
        if (speech.Text.Length == 0)
        {
            _log.Write($"Speech-to-text found no words ({sttMs:0} ms).");
            return new TurnOutcome("", null, null);
        }
        _log.Write(early ? $"You: \"{speech.Text}\" (live words, {sttMs:0} ms)" : typed is null ? $"You: \"{speech.Text}\" ({sttMs:0} ms)" : $"You (typed): \"{speech.Text}\"");
        _lastHeard = speech.Text;
        _ = OnUi(() => { RefreshCompanion(); return true; });

        var now = DateTime.Now;

        // A long stretch about someone else, heard while the conversation was open: not for him (7 Dec).
        if (typed is null && _talkMode && Jarvis.Core.Chat.Overheard.Likely(speech.Text))
        {
            _log.Write("That sounded like talk to someone else (long, about someone, asks me nothing); not answering.");
            return new TurnOutcome("", null, null);
        }

        // A yes or no to a plugged-in tool that's waiting: also decided in code.
        if (await AnswerMcpPendingAsync(speech.Text, ct).ConfigureAwait(false) is { } mcpAnswer)
        {
            _conversation.Record(speech.Text, mcpAnswer, now);
            _log.Write($"JARVIS: \"{mcpAnswer}\"");
            return new TurnOutcome(speech.Text, mcpAnswer, null);
        }

        // An answer to the small bubble's question ("the bigger HUD, or the small me?") is decided here, in code.
        if (await AnswerIslandQuestionAsync(speech.Text).ConfigureAwait(false) is { } islandAnswer)
        {
            _conversation.Record(speech.Text, islandAnswer, now);
            _log.Write($"JARVIS: \"{islandAnswer}\"");
            return new TurnOutcome(speech.Text, islandAnswer, null);
        }

        StartTurnActions(); // a correction this turn can only point at what this turn did
        // A yes or no to a file action that's waiting is decided here in code, never by the model.
        if (AnswerPending(speech.Text) is { } answered)
        {
            _conversation.Record(speech.Text, answered.Reply, now);
            _log.Write($"JARVIS: \"{answered.Reply}\"");
            return new TurnOutcome(speech.Text, answered.Reply, null);
        }

        // "Yes" to an offer he just heard ("Would you like me to check which folders…?"): do what was offered.
        if (DateTime.Now - _lastAt < TimeSpan.FromSeconds(90) && Jarvis.Core.Chat.Offers.Accept(_lastReply, speech.Text) is { } acceptedOffer)
        {
            _log.Write($"\"{speech.Text}\" says yes to the offer: {acceptedOffer}");
            speech = speech with { Text = acceptedOffer };
        }
        // "Then do it" after he only said he would ("I'll move to the right top, sir."): the request itself, with tools
        // (9 Dec: "Then do it." went to the model alone and came back as resize_window with app "it").
        var forceTools = false;
        if (Promises.IsDoIt(speech.Text) && _promise is { } promised && DateTime.UtcNow - promised.At < TimeSpan.FromMinutes(3))
        {
            _log.Write($"\"{speech.Text}\": I only said I would, so doing \"{promised.Text}\" now.");
            speech = speech with { Text = promised.Text };
            forceTools = true;
        }
        _promise = null;
        _currentRequest = speech.Text; // what he actually said: tools check it (e.g. "send" only when he said send)
        // A box he talks about ("the box near Grades posting"), even in words that go to the conversation: "show it to me"
        // next means it. A box said by its words isn't replaced by a later "the small box".
        if (Jarvis.Core.Screen.RelativeThing.Find(speech.Text) is { } boxSaid
            && (Jarvis.Core.Screen.RelativeThing.Parse(boxSaid) is { NoAnchor: false } || _lastBoxAsk is not { } priorBox
                || DateTime.UtcNow - priorBox.At > TimeSpan.FromMinutes(3) || Jarvis.Core.Screen.RelativeThing.Parse(priorBox.Thing) is not { NoAnchor: false }))
            _lastBoxAsk = (boxSaid, DateTime.UtcNow);
        // "Show it to me", "where is it?" right after asking about a box: that box (9 Dec: the model pointed at "box" in
        // Claude, then at Search settings). Otherwise "it" stays the model's to work out from the talk.
        else if (_lastBoxAsk is { } recentBox && DateTime.UtcNow - recentBox.At < TimeSpan.FromMinutes(3)
                 && System.Text.RegularExpressions.Regex.IsMatch(speech.Text.Trim().TrimEnd('.', '!', '?'),
                     @"^(?:(?:okay|ok|so|now|then|and|well|jarvis)[, ]+)*(?:show (?:it|that) to me|show me (?:it|that|where it is)|show it|show me|where is it|where's it|point (?:at|to) it|can you show (?:it to )?me|do you see it|can you see it)(?:[, ]+(?:then|now|please|jarvis))*$",
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            _log.Write($"\"{speech.Text}\": the box he just asked about, \"{recentBox.Thing}\".");
            speech = speech with { Text = $"Show me {recentBox.Thing}." };
            _currentRequest = speech.Text;
            _lastBoxAsk = (recentBox.Thing, DateTime.UtcNow);
        }
        _personality.Heard(speech.Text, now); // notices "still not working" (no jokes for a while) and repeats
        if (await TryQuickAsync(speech.Text, now, started, ct).ConfigureAwait(false) is { } quickOutcome) return quickOutcome;
        // In a game, words that ask for nothing are him talking to his team, not to JARVIS (9 Dec, Call of Duty).
        if (typed is null && _mode == PerformanceMode.Gaming && Jarvis.Core.Chat.Overheard.GameChat(speech.Text))
        {
            _log.Write("In a game, and that asked me for nothing: game chat, not answered.");
            return new TurnOutcome("", null, null);
        }
        _lane = "thinking"; // the model has it: the island's edge turns purple
        _understood = null;

        // The brain has to be running: if Ollama isn't, start it and wait (instead of failing the turn).
        await EnsureOllamaAsync(ct).ConfigureAwait(false);

        // Conversation ("how are you", "we have so much work to do"): the model talks, with no tools to misfire.
        if (!forceTools && TalkKind.IsChat(speech.Text) && await ChatAsync(speech.Text, now, started, keepAlive, situation, ct).ConfigureAwait(false) is { } talked)
            return talked;

        // Plain actions go fast; questions, troubleshooting and long plans get "one moment" and time to think.
        var effort = _config.Model.ThinkWhenNeeded ? EffortGuess.For(speech.Text) : Effort.Normal;
        if (effort == Effort.Deep)
        {
            _deepThinking = true;
            _ = OnUi(() =>
            {
                RefreshCompanion();
                if (!_phoneQuietTurn && !_modes.Muted && !_modes.EffectivelyQuiet && _mode != PerformanceMode.Gaming && _voice.VoiceName is not null && _ptt.State == PttState.Idle)
                    _voice.Speak(_config.Model.ThinkingLine);
                return true;
            });
        }
        var screen = await _pc!.ContextAsync(ct).ConfigureAwait(false);
        await PrepareTurnVectorAsync(speech.Text, ct).ConfigureAwait(false);
        var extra = HelperSituation(speech.Text);
        if (effort == Effort.Deep)
            extra += (extra.Length > 0 ? "\n" : "") + "This needs care: work out every step Salem asked for, use tools to get real facts, check each result, then answer briefly.";
        var offered = ToolSelector.For(speech.Text, RecentTools(), _pc.Registry.All.Select(t => t.Name), extra: _mcpGroups);
        var lessons = LessonsFor(speech.Text);
        if (lessons.Length > 0) extra += (extra.Length > 0 ? "\n" : "") + lessons;
        var messages = _conversation.Build(speech.Text, now, $"{situation}\n{screen}{(extra.Length > 0 ? "\n" + extra : "")}").ToList();
        var stepNumber = 0;
        var agent = new Agent(_chat, _pc.Registry, maxRounds: effort switch { Effort.Quick => 4, Effort.Deep => 10, _ => 6 }, onStep: step =>
        {
            _actions.Write(step.Tool, step.Arguments, step.Result.Ok, step.Result.Message);
            _log.Write($"Tool {step.Tool} {JsonText.Compact(step.Arguments)} → {(step.Result.Ok ? "OK" : "FAILED")}: {Short(step.Result.Message)}");
            RecordStep(step.Tool, step.Arguments, step.Result, ++stepNumber, 0);
        });
        var tokens = effort switch
        {
            Effort.Quick => Math.Min(ReplyTokens(speech.Text), 200),
            Effort.Deep => Math.Max(ReplyTokens(speech.Text), _config.Model.ThinkingTokens), // thinking uses tokens too
            _ => ReplyTokens(speech.Text),
        };
        AgentReply reply;
        try
        {
            reply = await agent.RunAsync(messages, keepAlive, tokens, ct, offered, think: effort == Effort.Deep ? true : null).ConfigureAwait(false);
        }
        finally
        {
            _deepThinking = false;
        }
        // "I'll call the right tool now." with no tool called (9 Dec): once more, told to call it this time.
        if (reply.Ok && reply.Steps.Count == 0 && Promises.Promised(reply.Text) && TalkKind.AsksToDo(speech.Text))
        {
            _log.Write($"The model only said it would (\"{Short(reply.Text)}\"): asking again, to call the tool this time.");
            var nudged = messages.Append(new ChatMessage("assistant", reply.Text))
                .Append(new ChatMessage("user", "You only said you would. Call the tool now, then say in a few words what happened.")).ToList();
            var again = await agent.RunAsync(nudged, keepAlive, tokens, ct, offered).ConfigureAwait(false);
            if (again.Ok && again.Steps.Count > 0) reply = again;
        }
        NoteTools(reply.Steps.Select(st => st.Tool));
        // One thing done by the model ("make yourself tiny"): "again" and "smaller" mean that, not an older plain command.
        if (reply.Steps is [{ Result.Ok: true } only] && Repeatable(new QuickCommand(only.Tool, only.Arguments)))
            _lastCommand = [new QuickCommand(only.Tool, (System.Text.Json.Nodes.JsonObject)only.Arguments.DeepClone())];
        if (_chat.LastPromptTokens > _chat.ContextTokens * 0.9)
            _log.Write($"Warning: the prompt used {_chat.LastPromptTokens} of {_chat.ContextTokens} context tokens; older parts may be cut off.");
        var totalMs = (DateTime.UtcNow - started).TotalMilliseconds;
        if (!reply.Ok) return new TurnOutcome(speech.Text, null, $"Model: {reply.Error}");
        ct.ThrowIfCancellationRequested();
        _conversation.Record(speech.Text, reply.Text, now, reply.Trace);
        if (reply.Steps.Count == 0 && reply.Text == Agent.NotDone && TalkKind.IsQuestion(speech.Text)
            && await ChatAsync(speech.Text, now, started, keepAlive, situation, ct).ConfigureAwait(false) is { } answeredInWords)
        {
            // "What should I play on Steam?" is a question: answered in words (7 Dec: "Sorry, I didn't actually do that").
            _log.Write("The tools path kept claiming actions for a question; answered it as conversation instead.");
            return answeredInWords;
        }
        if (reply.Steps.Count == 0 && reply.Text == Agent.NotDone) _log.Write("The model claimed an action without calling a tool twice; told Salem it wasn't done.");
        if (reply.Steps.Count == 0 && (reply.Text == Agent.NotDone || Promises.Promised(reply.Text))) _promise = (speech.Text, DateTime.UtcNow);
        _log.Write($"JARVIS: \"{reply.Text}\" ({totalMs - sttMs:0} ms model and tools, {reply.Steps.Count} tool call(s), {effort.ToString().ToLowerInvariant()}, {totalMs:0} ms so far)");

        var quickOnly = reply.Steps.Count > 0 && reply.Steps.All(st => st.Result.Ok && _pc.Registry.Get(st.Tool)?.QuickAction == true);
        var failedStep = reply.Steps.LastOrDefault(st => !st.Result.Ok);
        return new TurnOutcome(speech.Text, reply.Text, null, Quick: quickOnly,
            Failed: failedStep is not null && reply.Text.Contains(failedStep.Result.Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// A conversational turn: persona, the conversation so far and the time, no tools, a livelier temperature.
    /// Null when the model says it was really a request to do something (it replies ACTION): then the request
    /// goes the usual way, with tools.
    /// </summary>
    private async Task<TurnOutcome?> ChatAsync(string text, DateTime now, DateTime started, System.Text.Json.Nodes.JsonNode keepAlive, string situation, CancellationToken ct)
    {
        await PrepareTurnVectorAsync(text, ct).ConfigureAwait(false);
        var extra = HelperSituation(text);
        var talk = "This is conversation, not a command. You have no tools in this reply, so don't say you did anything on the PC. " +
                   "Talk with him the way the films' JARVIS talks with Tony: react to what he actually said, have a view of your own, " +
                   "and when it fits, ask one natural follow-up question. Two or three spoken sentences at most. " +
                   "You can't see the screen in this reply: never say what's on it, what you see or don't see, or read anything off it. " +
                   $"If he is really asking you to do something on the PC or to look something up, reply with exactly {TalkKind.ActionMarker} and nothing else.";
        var lessons = LessonsFor(text);
        if (lessons.Length > 0) extra += (extra.Length > 0 ? "\n" : "") + lessons;
        var messages = _conversation.Build(text, now, $"{situation}\n{talk}{(extra.Length > 0 ? "\n" + extra : "")}").ToList();
        var answer = await _chat.AskAsync(messages, keepAlive, ReplyTokens(text), ct, tools: null, think: false, temperature: 0.7).ConfigureAwait(false);
        if (!answer.Ok && answer.Error?.Contains("empty reply", StringComparison.OrdinalIgnoreCase) == true)
            answer = await _chat.AskAsync(messages, keepAlive, ReplyTokens(text), ct, tools: null, think: false, temperature: 0.7).ConfigureAwait(false);
        if (!answer.Ok && answer.Error?.Contains("empty reply", StringComparison.OrdinalIgnoreCase) == true)
        {
            _log.Write("Conversation came back empty twice: handing it to the tools.");
            return null; // the tools path gets its own try instead of failing the turn
        }
        if (!answer.Ok) return new TurnOutcome(text, null, $"Model: {answer.Error}");
        // A tool call written out as plain text ("<tool_call> {...}", or the JSON with only "</tool_call>" after it, 9 Dec)
        // is a request too: never speak it.
        if (TalkKind.SaysAction(answer.Text) || answer.Text.Trim().Length == 0 || ToolCallText.Looks(answer.Text))
        {
            _log.Write("Conversation turned out to be a request: handing it to the tools.");
            return null;
        }
        var reply = OllamaChat.CleanReply(answer.Text);
        // A conversation reply has no tools, so "Opening Brave.", "Clicking the first profile." or "I'll move to the right
        // top, sir." can't be true (9 Dec): the request goes to the tools instead of a claim being spoken.
        if (Promises.ClaimsDone(reply) || Promises.Promised(reply) && TalkKind.AsksToDo(text))
        {
            _log.Write($"Conversation reply claimed an action (\"{Short(reply)}\"): handing it to the tools.");
            return null;
        }
        if (Promises.Promised(reply)) _promise = (text, DateTime.UtcNow);
        if (Jarvis.Core.Chat.Repeats.Same(reply, _lastReply))
        {
            // The same words as his last answer, to something new (9 Dec: "what a camper you are" got the answer to the
            // turn before): one more try, warmer; then he says he didn't catch it rather than repeat himself.
            var again = await _chat.AskAsync(messages, keepAlive, ReplyTokens(text), ct, tools: null, think: false, temperature: 0.95).ConfigureAwait(false);
            var second = again.Ok ? OllamaChat.CleanReply(again.Text) : "";
            if (second.Length == 0 || ToolCallText.Looks(second) || Jarvis.Core.Chat.Repeats.Same(second, _lastReply))
            {
                _log.Write("The conversation reply repeated my last answer word for word; said I didn't catch it.");
                const string notCaught = "Sorry, I didn't catch that. Say it again?";
                _conversation.Record(text, notCaught, now, chat: true);
                return new TurnOutcome(text, notCaught, null);
            }
            reply = second;
        }
        if (ClaimCheck.LooksLikeClaim(reply) && !TalkKind.AsksToDo(text))
        {
            // "Like, he's not." (half a sentence from the room) answered "Done, sir. Brave is open.": nothing was asked
            // for, so nothing is handed to the tools (7 Dec: it tried to close tabs twice).
            _log.Write($"Conversation reply claimed an action (\"{reply}\") for words that ask for nothing; said I didn't catch it.");
            const string missed = "Sorry, I didn't catch that. Say it again?";
            _conversation.Record(text, missed, now, chat: true);
            return new TurnOutcome(text, missed, null);
        }
        if (ClaimCheck.LooksLikeClaim(reply))
        {
            // "Opening Brave. Opening Claude." with no tools: it was a request after all
            _log.Write($"Conversation reply claimed an action (\"{reply}\"): handing it to the tools.");
            return null;
        }
        _conversation.Record(text, reply, now, chat: true);
        _log.Write($"JARVIS: \"{reply}\" ({(DateTime.UtcNow - started).TotalMilliseconds:0} ms, conversation, no tools)");
        return new TurnOutcome(text, reply, null);
    }

    private void OnTurnDone(TurnOutcome outcome)
    {
        _busy = false;
        ClearStaleIslandExtras();
        _holdUntil = DateTime.UtcNow.AddSeconds(8);
        _lastQuick = outcome.Quick;
        _lastFailed = outcome.Failed;
        _personality.NoteResult(!outcome.Failed && outcome.Problem is null);
        _speechLastUsed = DateTime.UtcNow;
        _lastAt = DateTime.Now;
        _lastHeard = outcome.Heard;
        _lastReply = outcome.Reply;
        _lastProblem = outcome.Problem;
        var phoneQuiet = _phoneQuietTurn;
        _phoneQuietTurn = false;
        Interlocked.Increment(ref _turnCount);
        if (outcome.Problem is not null)
        {
            _log.Write($"Turn failed: {outcome.Problem}");
            if (outcome.Problem.Contains("empty reply", StringComparison.OrdinalIgnoreCase)
                && !_modes.Muted && !_modes.EffectivelyQuiet && _voice.VoiceName is not null && _ptt.State == PttState.Idle)
            {
                _voice.Speak(Say(Moment.NotUnderstood)); // the model had nothing: say so, out loud, instead of a bare error sound
                RefreshTray(outcome.Heard is { Length: > 0 } h ? $"You: {h}" : null);
                MaintainSpeechServer();
                return;
            }
            _sounds!.Error();
            _tray?.ShowMessage("JARVIS", outcome.Problem);
        }
        else if (outcome.Reply is { Length: > 0 })
        {
            // Muted: no voice. Quiet (or in a call): a done-action gets a chime; answers to questions are still spoken.
            var chimeOnly = !_modes.Muted && _modes.EffectivelyQuiet && outcome.Quick;
            var spoke = !phoneQuiet && !_modes.Muted && !chimeOnly && _voice.VoiceName is not null && _ptt.State == PttState.Idle;
            if (spoke) _voice.Speak(outcome.Failed ? Friendly.Problem(outcome.Reply) : SpokenReply(outcome.Reply, outcome.Heard));
            if (chimeOnly) _sounds!.Stop();
            if (!spoke) _holdUntil = DateTime.UtcNow.AddSeconds(10); // keep it readable in the island
            if ((_config.Voice.ShowNotification || !spoke) && _tray?.ShowMessage($"You: {outcome.Heard}", outcome.Reply) == false)
                _log.Write("Windows didn't accept the notification.");
        }
        RefreshTray(outcome.Heard is { Length: > 0 } heard ? $"You: {heard}" : null);
        MaintainSpeechServer();
    }

    /// <summary>Stops or preloads the speech server to match the mode (stopped right away while gaming).</summary>
    private void MaintainSpeechServer()
    {
        var policy = PerformanceModes.Policy(_mode);
        _voice.Maintain(policy.Model == ModelResidency.OnDemand, TimeSpan.FromMinutes(_config.Model.KeepWarmMinutes));
        if (policy.Model == ModelResidency.OnDemand) _speaker?.Unload();
        // Never stop speech-to-text while the owner is talking (live words use it) or a turn is under way.
        var inUse = _busy || _ptt.State == PttState.Listening || _livePending || _capture is not null;
        if (SidecarPolicy.ShouldStop(policy.Model, _speechLastUsed, DateTime.UtcNow,
                TimeSpan.FromMinutes(_config.Model.KeepWarmMinutes), inUse))
        {
            if (_whisper.IsRunning) _whisper.Stop(policy.Model == ModelResidency.OnDemand ? $"{policy.Label} mode" : "not used for a while");
        }
        else if (SidecarPolicy.ShouldPreload(policy.Model) && !_whisper.IsRunning && _whisper.MissingFiles() is null)
        {
            _ = Task.Run(async () =>
            {
                var problem = await _whisper.EnsureReadyAsync(CancellationToken.None).ConfigureAwait(false);
                if (problem is not null) _log.Write($"Speech-to-text preload: {problem}");
            });
        }
    }

    /// <summary>Opens the local link for the Brave extension, using the token the extension was set up with.</summary>
    private BrowserBridge? StartBrowserBridge()
    {
        if (!_config.Browser.Enabled) return null;
        var tokenFile = Jarvis.Core.Infrastructure.LocalFolders.Current(Environment.ExpandEnvironmentVariables(_config.Browser.TokenFile));
        string token;
        try
        {
            token = File.Exists(tokenFile) ? File.ReadAllText(tokenFile).Trim() : "";
        }
        catch (IOException ex)
        {
            _log.Write($"Brave tab control: couldn't read the token ({ex.Message}).");
            return null;
        }
        if (token.Length < 32)
        {
            _log.Write("Brave tab control: no extension token yet. Run scripts\\setup-browser.ps1 once.");
            return null;
        }
        var bridge = new BrowserBridge(_config.Browser.Port, token, _log.Write);
        _log.Write(bridge.Start()
            ? $"Brave tab control: waiting for the extension on 127.0.0.1:{_config.Browser.Port}."
            : $"Brave tab control off: {bridge.Problem}");
        return bridge;
    }

    /// <summary>Clicking the island: talk, or stop him if he's talking or listening.</summary>
    private void IslandClick()
    {
        if (_voice.IsSpeaking || _busy)
        {
            _voice.Stop();
            EndGuide();
            _holdUntil = DateTime.MinValue;
            RefreshTray();
            return;
        }
        Handle(_ptt.Toggle(DateTime.UtcNow));
    }

    /// <summary>
    /// Live words: while the owner talks, the audio so far is run through Whisper about once a second
    /// and the island shows the words. One pass at a time; the final pass after he stops is what counts.
    /// </summary>
    private void UpdateLiveWords()
    {
        var now = DateTime.UtcNow;
        if (!_config.MiniHud.LiveWords || _mode == PerformanceMode.Gaming || _livePending) return;
        // The moment he goes quiet, transcribe straight away (not on the next one-second beat): that pass
        // is what lets a plain command run before the silence timer ends the turn.
        var justWentQuiet = _micLevel < _config.Audio.SpeechThreshold && now - _lastLoud > TimeSpan.FromMilliseconds(200) && _liveSnapshotAt <= _lastLoud;
        if (now < _liveNextAt && !justWentQuiet) return;
        if (_workListen) return; // nothing to read until he actually talks over the work
        if (_whisper.MissingFiles() is not null) return;
        // Skip a pass when the owner has gone quiet: he's probably about to stop, and the final pass
        // shouldn't have to wait behind a live one.
        // (One more pass is still worth it if the last one didn't hear the end: it can finish early.)
        if (_micLevel < _config.Audio.SpeechThreshold && now - _lastLoud > TimeSpan.FromMilliseconds(400) && _liveSnapshotAt > _lastLoud) return;
        var pcm = _mic!.Snapshot();
        var seconds = pcm.Length / 2.0 / _config.Audio.SampleRate;
        if (seconds < 0.7 || seconds > 20) return;
        _livePending = true;
        _speechLastUsed = now;
        _liveSnapshotAt = now;
        var quietPass = now - _lastLoud > TimeSpan.FromMilliseconds(250);
        _liveNextAt = now.AddMilliseconds(quietPass ? 300 : 1100);
        var generation = _liveGeneration;
        var rate = _config.Audio.SampleRate;
        var pass = Task.Run<string?>(async () =>
        {
            try
            {
                if (await _whisper.EnsureReadyAsync(CancellationToken.None).ConfigureAwait(false) is not null) return null;
                var result = await _whisper.Client.TranscribeAsync(WavFile.Build(pcm, rate), _config.Speech.Vocabulary, CancellationToken.None).ConfigureAwait(false);
                if (!result.Ok) return null;
                var words = QuickCommands.SelfCorrected(Corrections.Apply(WakeWords.StripLeading(result.Text), Fixes));
                if (generation == _liveGeneration)
                {
                    if (words.Length > 0)
                    {
                        _liveText = words;
                        _liveTextAt = now;
                    }
                    _ = OnUi(() => { RefreshCompanion(); TryFinishEarly(); return true; });
                }
                return words;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                return (string?)null;
            }
            finally
            {
                _livePending = false;
            }
        });
        _livePass = (pass, now);
    }

    /// <summary>
    /// Finish early: the live words already make a plain command, they were heard after the owner's last
    /// word, and he's been quiet for half a second. Act now instead of waiting out the full silence and
    /// a second speech-to-text pass (saves about a second and a half on "minimize Steam").
    /// </summary>
    /// <summary>
    /// Loads whatever has gone cold (the model, the speech server, the Kokoro voice), all at once, in the
    /// background. Called at startup and the moment he starts talking, so none of it waits in line after his last word.
    /// </summary>
    private void WarmUpForTurn()
    {
        var policy = PerformanceModes.Policy(_mode);
        if (policy.Model == ModelResidency.OnDemand) return; // gaming or standby: keep the PC free
        _models.Warm(policy, DateTime.UtcNow);
        _voice.Warm();
        if (!_whisper.IsRunning && _whisper.MissingFiles() is null)
        {
            _speechLastUsed = DateTime.UtcNow;
            _ = Task.Run(async () => await _whisper.EnsureReadyAsync(CancellationToken.None).ConfigureAwait(false));
        }
    }

    private void TryFinishEarly()
    {
        if (!_config.PushToTalk.FinishEarly || _ptt.State != PttState.Listening || _ptt.Options.Mode != PushToTalkMode.Toggle) return;
        var now = DateTime.UtcNow;
        if (_liveText is not { Length: > 0 } words || _liveTextAt <= _lastLoud || now - _lastLoud < TimeSpan.FromMilliseconds(300)) return;
        if (_micLevel >= _config.Audio.SpeechThreshold) return;
        if (_turnSource == ListenSource.Conversation && _speaker is { Active: true }) return; // needs the voice check on the full audio
        var explorer = _pc?.ForegroundApp() is "File Explorer" or "Explorer";
        // While dictating, only "stop typing" / "thank you" end a turn early: a pause mid-sentence mustn't cut his words.
        var plain = _dictation is not null
            ? QuickCommands.IsStopDictation(words) || QuickCommands.IsThanks(words)
            : QuickCommands.IsStop(words) || QuickCommands.IsStandBy(words) || QuickCommands.IsThanks(words) || QuickCommands.IsUndo(words)
              || QuickCommands.Steps(words, explorer) is not null || QuickCommands.Match(words, explorer) is not null;
        if (!plain) return;
        if (EchoThanks(words))
        {
            _log.Write($"Heard \"{words}\" while I was talking: that's my own voice (or silence) misheard, so I'm ignoring it.");
            _liveText = null;
            return;
        }

        KillTimer(_window, PttTimer);
        _ptt.Cancel(now);
        _interruption = null;
        _workListen = false;
        _wakeQuietUntil = now.AddSeconds(1.5);
        _liveGeneration++;
        _liveText = null;
        _micLevel = 0;
        _mic!.Stop();
        _sounds!.Stop();
        _lastHeard = words;
        _log.Write($"Heard \"{words}\" and acted on it as soon as you stopped (live words).");
        RefreshTray();
        StartTurn(null, words, early: true);
    }

    /// <summary>Speaks finished timers, but only when JARVIS isn't listening or answering.</summary>
    private void CheckTimers()
    {
        if (_busy || _ptt.State != PttState.Idle) return;
        var due = _timers.TakeDue(DateTime.UtcNow);
        if (due.Count == 0) return;
        var text = due.Count == 1
            ? $"Salem, your {due[0].Label} timer is done."
            : $"Salem, these timers are done: {string.Join(", ", due.Select(t => t.Label))}.";
        _log.Write($"Timer done: {string.Join(", ", due.Select(t => t.Label))}.");
        SpeakAside(text, chime: true, new Jarvis.Core.Hud.IslandCard("Timer done", string.Join(", ", due.Select(t => t.Label)), []));
    }

    private static string Short(string text)
    {
        var line = text.Replace('\n', ' ');
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    /// <summary>
    /// data\brain.json from scripts\pair-server.ps1: the home server's address and this PC's pairing, its secret sealed
    /// for this Windows account. Null (everything local) when it's missing, unreadable, or not on the home network.
    /// </summary>
    private static Jarvis.Core.Server.BrainLink? LoadBrainLink(AppPaths paths, EventLog log)
    {
        var file = Path.Combine(paths.Data, "brain.json");
        if (!File.Exists(file)) return null;
        var link = Jarvis.Core.Server.BrainLink.Parse(File.ReadAllText(file));
        if (link is null)
        {
            log.Write("Brain: data\\brain.json couldn't be read; using this PC for the model and speech.");
            return null;
        }
        if (!Jarvis.Core.Server.BrainLink.AllowedServer(link.Server))
        {
            log.Write($"Brain: {link.Server} isn't on your home network or Tailscale; using this PC (local first).");
            return null;
        }
        try
        {
            if (Dpapi.Unprotect(Convert.FromBase64String(link.Token)) is { } plain)
            {
                log.Write($"Brain: the home server at {link.Server}:{link.Port} (model and speech-to-text run there).");
                return link with { Token = System.Text.Encoding.UTF8.GetString(plain) };
            }
        }
        catch (FormatException)
        {
        }
        log.Write("Brain: the pairing in data\\brain.json was made by another Windows account or is damaged; pair again with scripts\\pair-server.ps1.");
        return null;
    }

    private string LoadPersona()
    {
        try
        {
            if (File.Exists(_paths.PersonaFile)) return Jarvis.Core.Config.Owner.Fill(File.ReadAllText(_paths.PersonaFile));
        }
        catch (IOException ex)
        {
            _log.Write($"Couldn't read persona.md: {ex.Message}");
        }
        _log.Write("config/persona.md not found; using a short built-in persona.");
        return Jarvis.Core.Config.Owner.Fill("You are JARVIS, Salem's calm, warm, slightly dry voice assistant. Answer in one to three short spoken sentences. Never make things up.");
    }

    /// <summary>Keeps the last turn as data/recordings/last.wav (overwritten each time) so the mic can be checked by ear.</summary>
    private string SaveClip(byte[] pcm)
    {
        if (!_config.Audio.SaveLastClip || pcm.Length == 0) return "";
        try
        {
            Directory.CreateDirectory(_paths.Recordings);
            var file = Path.Combine(_paths.Recordings, "last.wav");
            File.WriteAllBytes(file, WavFile.Build(pcm, _config.Audio.SampleRate));
            return $" Saved to {file}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $" Couldn't save the clip: {ex.Message}";
        }
    }

    private void CheckGames()
    {
        if (_games is null) return;
        var games = _games.RunningGames();
        var was = _runningGames.Count > 0;
        _runningGames = games;
        CheckHandsOff(games);
        if (was == games.Count > 0) return;
        var main = Jarvis.Core.Gaming.GameTracker.MainGame(games);
        _log.Write(games.Count > 0 ? $"Game detected: {Path.GetFileName(main)}" : "Game closed.");
        ApplyMode();
        if (games.Count > 0) StartGameRoutine(main);
        else EndGameRoutine();
    }

    private void ApplyMode(bool force = false)
    {
        var mode = PerformanceModes.Effective(_chosenMode, _runningGames.Count > 0);
        if (mode == _mode && !force)
        {
            RefreshTray();
            return;
        }
        _mode = mode;
        var policy = PerformanceModes.Policy(mode);
        _log.Write($"Mode: {policy.Label}.");
        if (mode == PerformanceMode.Gaming && !policy.Hud) _hud?.Close("a game started");
        RefreshTray();
        MaintainSpeechServer();
        MaintainWakeWord();
        _ = Task.Run(async () =>
        {
            if (mode != PerformanceMode.Gaming) await EnsureOllamaAsync(CancellationToken.None).ConfigureAwait(false); // the brain ready before he asks
            var result = await _models.ApplyAsync(policy).ConfigureAwait(false);
            _log.Write($"Model ({policy.Label}): {result.Message}");
        });
    }

    private void RefreshTray(string? extra = null)
    {
        if (_tray is null) return;
        var policy = PerformanceModes.Policy(_mode);
        var state = !_ptt.Enabled ? OrbState.Paused
            : _ptt.State == PttState.Listening && !_workListen ? OrbState.Listening
            : _busy ? OrbState.Thinking
            : _mode == PerformanceMode.Gaming ? OrbState.Gaming
            : OrbState.Ready;
        var status = state switch
        {
            OrbState.Listening => "Listening",
            OrbState.Thinking => "Thinking",
            OrbState.Paused => "Push-to-talk paused",
            _ => $"Ready ({_key.DisplayName})",
        };
        _tray.Update(state, $"JARVIS · {policy.Label}\n{extra ?? status}");
        RefreshCompanion();
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        var modes = CreatePopupMenu();
        try
        {
            var policy = PerformanceModes.Policy(_mode);
            AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, $"JARVIS · {policy.Label} · {_key.DisplayName} ({Describe(_ptt.Options.Mode)})");
            if (_runningGames.Count > 0)
                AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, $"Game running: {Path.GetFileNameWithoutExtension(_runningGames[0])}");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, (uint)MenuId.OpenHud, "Open HUD");
            if (_companion is not null)
                AppendMenuW(menu, MF_STRING | (_companion.Wanted ? MF_CHECKED : 0), (uint)MenuId.MiniHud, "Mini HUD");

            AddMode(modes, MenuId.Standby, PerformanceMode.Standby);
            AddMode(modes, MenuId.Normal, PerformanceMode.Normal);
            AddMode(modes, MenuId.MaximumAI, PerformanceMode.MaximumAI);
            AppendMenuW(menu, MF_POPUP, (UIntPtr)(ulong)modes, "Mode");
            AppendMenuW(menu, MF_STRING | (_ptt.Enabled ? 0 : MF_CHECKED), (uint)MenuId.Pause, "Pause push-to-talk");
            AppendMenuW(menu, MF_STRING | (_modes.Quiet ? MF_CHECKED : 0), (uint)MenuId.QuietMode, "Quiet mode (chimes for done actions)");
            AppendMenuW(menu, MF_STRING | (_modes.Muted ? MF_CHECKED : 0), (uint)MenuId.MuteVoice, "Mute JARVIS's voice");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, (uint)MenuId.OpenConfig, "Open settings (jarvis.json)");
            AppendMenuW(menu, MF_STRING, (uint)MenuId.OpenLogs, "Open logs folder");
            AppendMenuW(menu, MF_STRING, (uint)MenuId.HealthCheck, "Run health check");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, (uint)MenuId.Restart, "Restart JARVIS");
            AppendMenuW(menu, MF_STRING, (uint)MenuId.Quit, "Quit JARVIS");

            GetCursorPos(out var at);
            SetForegroundWindow(_window); // needed so the menu closes when Salem clicks elsewhere
            var choice = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, at.X, at.Y, _window, IntPtr.Zero);
            PostMessageW(_window, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            OnMenu((MenuId)choice);
        }
        finally
        {
            DestroyMenu(menu); // also destroys the submenu
        }
    }

    private void AddMode(IntPtr menu, MenuId id, PerformanceMode mode)
    {
        var flags = MF_STRING | (_chosenMode == mode ? MF_CHECKED | MF_RADIOCHECK : 0);
        AppendMenuW(menu, flags, (uint)id, PerformanceModes.Policy(mode).Label);
    }

    private void OnMenu(MenuId id)
    {
        switch (id)
        {
            case MenuId.HealthCheck: RequestDoctorReport(); break;
            case MenuId.Standby: _chosenMode = PerformanceMode.Standby; ApplyMode(); break;
            case MenuId.Normal: _chosenMode = PerformanceMode.Normal; ApplyMode(); break;
            case MenuId.MaximumAI: _chosenMode = PerformanceMode.MaximumAI; ApplyMode(); break;
            case MenuId.Pause:
                _ptt.Enabled = !_ptt.Enabled;
                if (!_ptt.Enabled) Handle(_ptt.Cancel(DateTime.UtcNow));
                _log.Write(_ptt.Enabled ? "Push-to-talk resumed." : "Push-to-talk paused.");
                MaintainWakeWord();
                RefreshTray();
                break;
            case MenuId.MuteVoice:
                ApplyMode(_modes.Muted ? "talk" : "mute");
                if (_modes.Muted) _voice.Stop();
                break;
            case MenuId.QuietMode:
                if (_modes.Quiet) { _modes.Quiet = false; _modes.Save(ModesFile); } else ApplyMode("quiet");
                break;
            case MenuId.OpenConfig:
                ShellExecuteW(IntPtr.Zero, "open", "notepad.exe", $"\"{_paths.ConfigFile}\"", null, 1);
                break;
            case MenuId.OpenLogs:
                Directory.CreateDirectory(_paths.Logs);
                ShellExecuteW(IntPtr.Zero, "open", _paths.Logs, null, null, 1);
                break;
            case MenuId.OpenHud:
                OpenHud();
                break;
            case MenuId.MiniHud when _companion is not null:
                _companion.Wanted = !_companion.Wanted;
                RefreshCompanion();
                break;
            case MenuId.Restart:
                Restart("restart from the tray");
                break;
            case MenuId.Quit:
                DestroyWindow(_window);
                break;
        }
    }

    /// <summary>
    /// Keeps the "Jarvis" listener on when it's wanted (setting on, push-to-talk not paused, no game)
    /// and off otherwise, so a game gets the CPU and the mic is closed while gaming.
    /// </summary>
    private void MaintainWakeWord()
    {
        if (_mic is null || _window == IntPtr.Zero) return;
        var inCall = _modes.CallApp is not null && _config.Calls.PauseWakeWord;
        var wanted = _config.WakeWord.Enabled && _ptt.Enabled && _mode != PerformanceMode.Gaming && !inCall && _handsOffFor is null;
        if (!wanted)
        {
            if (!_wake.Running && !_meterOnly) return;
            _mic.StopWake();
            _wake.Stop();
            _meterOnly = false;
            _log.Write(_handsOffFor is not null ? $"Wake word off (hands off while {_handsOffFor} runs)." : _mode == PerformanceMode.Gaming ? "Wake word off while gaming." : inCall ? $"Wake word paused while {_modes.CallApp} uses the mic." : "Wake word off.");
            return;
        }
        if (_wake.Running) return;
        // The wake word failed a moment ago: tried again every few minutes, not on every timer tick.
        var now = DateTime.UtcNow;
        if (_wakeProblem is not null && now - _wakeTriedAt < TimeSpan.FromMinutes(3)) return;
        _wakeTriedAt = now;
        var problem = _wake.Start(_config.Audio.SampleRate);
        if (problem is null)
        {
            if (_meterOnly) { _mic.StopWake(); _meterOnly = false; }
            problem = _mic.StartWake(_window, data => _wake.Feed(data));
            if (problem is null)
            {
                _wakeProblem = null;
                _log.Write($"Wake word on: say \"Jarvis\" (heard on this PC only, mic {_mic.DeviceName}).");
                return;
            }
            _wake.Stop();
        }
        else if (!_meterOnly && _mic.StartWake(_window, static _ => { }) is null)
        {
            // The wake word can't run (its model or sherpa-onnx), but the mic can: it stays open so the HUD's mic meter
            // still moves and push-to-talk keeps the half second before the key (11 Dec: friends saw a dead meter and
            // thought the mic was broken).
            _meterOnly = true;
            _log.Write($"Mic open for the meter only (mic {_mic.DeviceName}); push-to-talk works, \"Jarvis\" doesn't until this is fixed.");
        }
        if (problem != _wakeProblem) _log.Write($"Wake word not available: {problem}");
        _wakeProblem = problem;
    }

    private void OnWakeWord()
    {
        if (WakeTestCatches()) return; // the HUD's voice check is waiting for "Jarvis"
        if (_capture is not null) return;
        var now = DateTime.UtcNow;
        var idle = _ptt.State == PttState.Idle;
        // "Jarvis" while he's working stops the work and listens (ListeningStarted stops it), after his first second on it.
        var workingLong = _busy && now - _busySince > TimeSpan.FromSeconds(1);
        if (!WakeWords.MayWake(_wake.Running, _ptt.Enabled, _mode == PerformanceMode.Gaming, idle, _busy && !workingLong, now, _wakeQuietUntil))
        {
            if (idle) _log.Write("Heard \"Jarvis\" while busy; ignored.");
            return;
        }
        WakeWithVoiceCheck(() =>
        {
            if (_ptt.State != PttState.Idle) return;
            var fresh = !_talkMode;
            _log.Write(fresh ? "Heard \"Jarvis\": listening after every answer until you say \"stand by\"." : "Heard \"Jarvis\".");
            StartTalkMode();
            var acknowledge = fresh && _config.WakeWord.Acknowledge && !_modes.Muted && !_modes.EffectivelyQuiet && _voice.VoiceName is not null;
            _nextSource = ListenSource.Wake;
            _noChime = acknowledge;
            Handle(_ptt.Toggle(DateTime.UtcNow));
            _noChime = false;
            if (acknowledge && _ptt.State == PttState.Listening)
            {
                _ackUntil = DateTime.UtcNow.AddSeconds(1.5);
                _voice.Speak(Say(Moment.Wake));
            }
        });
    }

    private void StartTalkMode()
    {
        if (_talkMode) return;
        _talkMode = true;
        _talkHeardAt = DateTime.UtcNow;
        _rearmAfter = DateTime.UtcNow.AddSeconds(1);
        SetTimer(_window, TalkTimer, 200, IntPtr.Zero);
    }

    private void EndTalkMode(string why)
    {
        _dictation = null; // a dictation never outlives the conversation it started in
        if (!_talkMode) return;
        _talkMode = false;
        KillTimer(_window, TalkTimer);
        _log.Write($"Conversation over ({why}). Say \"Jarvis\" or tap {_key.DisplayName} to talk again.");
        RefreshTray();
    }

    /// <summary>In a "Jarvis" conversation: once he has finished answering, listen again (no chime).</summary>
    private void ContinueTalking()
    {
        if (!_talkMode) return;
        var now = DateTime.UtcNow;
        if (!_ptt.Enabled || _mode == PerformanceMode.Gaming)
        {
            EndTalkMode(_ptt.Enabled ? "a game started" : "push-to-talk paused");
            return;
        }
        var waitForVoice = _voice.IsSpeaking && !_config.WakeWord.Interrupt;
        // Working on something (a second in): listen anyway, so talking stops the work instead of waiting it out.
        if (_busy && _config.WakeWord.Interrupt && _ptt.State == PttState.Idle && !_voice.IsSpeaking && _outcomes.IsEmpty && _capture is null
            && _dictation is null && now - _busySince > TimeSpan.FromSeconds(1) && now >= _rearmAfter)
        {
            _workListen = true;
            _quietStart = true;
            _nextSource = ListenSource.Conversation;
            Handle(_ptt.Toggle(now));
            _quietStart = false;
            if (_ptt.State != PttState.Listening) _workListen = false;
            return;
        }
        if (_ptt.State != PttState.Idle || _busy || waitForVoice || !_outcomes.IsEmpty || _capture is not null)
        {
            // Diagnosis: while he talks, say why the mic isn't open yet (so "I talked and he didn't stop" can be traced).
            if (_voice.IsSpeaking && now - _heldLogAt > TimeSpan.FromSeconds(3))
            {
                _heldLogAt = now;
                _log.Write($"Talk mode: not listening yet while he speaks (ptt {_ptt.State}, busy {_busy}, reply queued {!_outcomes.IsEmpty}, capture {_capture is not null}, wait for voice {waitForVoice}).");
            }
            _rearmAfter = now.AddMilliseconds(400); // a short breath after he stops talking
            return;
        }
        if (now < _rearmAfter) return;
        _quietStart = true;
        _nextSource = ListenSource.Conversation;
        Handle(_ptt.Toggle(now));
        _quietStart = false;
    }

    private static string Describe(PushToTalkMode mode) => mode == PushToTalkMode.Toggle ? "tap to talk" : "hold to talk";

    public void Dispose()
    {
        _mic?.StopWake();
        _wake.Dispose();
        if (_mic is { IsOpen: true }) _mic.Stop();
        _mic?.Dispose();
        _turnCancel?.Cancel();
        _talkMode = false;
        _guideWatch?.Cancel();
        _overlay?.Dispose();
        _companion?.Dispose();
        _media?.Dispose();
        _mcp?.Dispose();
        DisposeEveryday();
        _memoMic?.Dispose();
        _vad?.Dispose();
        _hud?.Close("JARVIS closing");
        _hudServer?.Dispose();
        _phoneServer?.Dispose();
        _browser?.Dispose();
        _whisper.Dispose();
        _voice.Dispose();
        _speaker?.Dispose();
        _sounds?.Dispose();
        _tray?.Dispose();
        _http.Dispose();
        _web.Dispose();
        _googleLock.Dispose();
        Marshal.FreeHGlobal(_rawBuffer);
    }
}
