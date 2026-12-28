using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.App.Speech;
using Jarvis.Core.Home;
using Jarvis.Core.Assistant;
using Jarvis.Core.Automations;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Hud;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// JARVIS on the home server, put together: the door (LinkServer), the brain, the room mic and speaker, whisper,
/// the Kokoro voice and the link to the PC. Runs until systemd stops it.
/// </summary>
internal sealed class ServerApp : IDisposable
{
    public const string ControlHeader = "X-Jarvis-Control";
    private readonly ServerConfig _config;
    private readonly AppPaths _paths;
    private readonly DeviceStore _devices;
    private readonly PhonePairing _pairing = new();
    private readonly PhoneAuth _auth = new();
    private readonly HttpClient _ollama;
    private readonly WhisperProcess _whisper;
    private readonly RoomSpeaker _speaker;
    private readonly SoundLink _sound;
    private readonly RoomSettings _room;
    private readonly string _roomFile;
    private readonly RoomVoice _voice;
    private readonly SpeakerCheck _voiceOnly;
    private readonly PcLink _pc;
    private readonly DesktopLink _desktop;
    private readonly ComputerHub _hub;
    private readonly PhonePairing _agentPairing = new(); // a code for a computer lets nothing else in
    private readonly LongTermMemory _memory;
    private readonly ServerBrain _brain;
    private readonly string _controlKey;
    private VoiceLoop? _loop;
    private LinkServer? _link;
    private readonly DeviceRegistry _registry;
    private readonly DeviceMonitor _monitor;
    private readonly Incidents _incidents;
    private readonly PushSender _push;
    private readonly Watcher _watcher;
    private readonly AlertsDoor _alerts;
    private readonly AutomationRegistry _automations;
    private readonly N8nClient _n8n;
    private readonly Assistant _assistant;
    private readonly Accounts _accounts;
    private readonly Jarvis.Core.Vision.RemoteCameras _far = new(() => DateTime.UtcNow);
    private readonly V4l2Cameras _near;
    private readonly VisionProcess _eyes;
    private readonly Sight _sight;
    private readonly Pictures _pictures;
    private readonly LiveVision _live;
    private readonly LiveVideo _video;
    private readonly PhoneApi _phone;
    private readonly TvPlaces _tvs;
    private Jarvis.Core.Tv.TvTalk _tv => _tvs.Now;
    private readonly ApnsSender _apns;

    public ServerApp(ServerConfig config, AppPaths paths)
    {
        _config = config;
        _paths = paths;
        Directory.CreateDirectory(paths.Data);
        var prefs = new PrefsBook(Path.Combine(paths.Data, "preferences.json"));
        if (prefs.Now.TimeZone.Length > 0 && !SetZone(prefs.Now.TimeZone)) Log.Write($"The time zone {prefs.Now.TimeZone} isn't known here; the server's own is used.");
        _devices = new DeviceStore(Path.Combine(paths.Data, "devices.json"));
        _devices.Load();
        _ollama = new HttpClient { BaseAddress = new Uri(config.Model.OllamaUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(config.Model.TimeoutSeconds) };
        _whisper = new WhisperProcess(config.Speech, paths.Resolve(config.Speech.ServerExe), paths.Resolve(config.Speech.Model));
        _roomFile = Path.Combine(paths.Data, "room.json");
        _room = Stored.Read<RoomSettings>(_roomFile) ?? new RoomSettings();
        _room.ApplyTo(config.Listen);
        _sound = new SoundLink(config.Desktop, ServerPaths.DesktopKeyFile(paths));
        _speaker = new RoomSpeaker(config.Listen.Speaker, _sound);
        _voice = new RoomVoice(config.Voice, paths, _speaker);
        _voiceOnly = new SpeakerCheck(config.VoiceOnly, paths, paths.Resolve(config.Voice.NativeFolder), Log.Write);
        _pc = new PcLink(config.Pc, Path.Combine(paths.Data, "pc-link.json"));
        var persona = ServerPersona.Build(ReadOr(ServerPaths.PersonaFile(paths), "You are JARVIS, Salem's assistant. Short, natural spoken English."),
            ReadOr(ServerPaths.ServerNotesFile(paths), ""));
        var conversation = new Conversation(Jarvis.Core.Config.Owner.Fill(persona), config.Model.MemoryTurns, TimeSpan.FromMinutes(config.Model.ForgetAfterMinutes));
        var model = new OllamaChat(_ollama, config.Model.Name, defaultThink: false, contextTokens: config.Model.ContextTokens);
        _desktop = new DesktopLink(config.Desktop, ServerPaths.DesktopKeyFile(paths));
        _memory = new LongTermMemory(Path.Combine(paths.Data, "memory.json"));
        _registry = DeviceRegistry.Load(Path.Combine(paths.Root, "config", "devices.json"), out var badDevices);
        if (badDevices is not null) Log.Write($"config/devices.json isn't used: {badDevices}.");
        _monitor = new DeviceMonitor(Path.Combine(paths.Data, "monitor"));
        var watch = WatchSettings.Load(Path.Combine(paths.Root, "config", "watch.json"), out var badWatch);
        if (badWatch is not null) Log.Write($"config/watch.json isn't used, only the defaults: {badWatch}.");
        void KeepQuiet() { if (prefs.Now.QuietChosen) (watch.QuietFrom, watch.QuietTo) = (prefs.Now.QuietFrom, prefs.Now.QuietTo); }
        KeepQuiet();
        prefs.Changed += KeepQuiet;
        _incidents = new Incidents(Path.Combine(paths.Data, "incidents.json"));
        _push = new PushSender(Path.Combine(paths.Data, "push"));
        var trend = new Trend();
        _apns = new ApnsSender(Path.Combine(paths.Data, "push"));
        // Limits he set in the app; config/watch.json stays as he wrote it.
        var limitsFile = Path.Combine(paths.Data, "limits.json");
        foreach (var (device, mine) in Stored.Read<Dictionary<string, Dictionary<string, Jarvis.Core.Watch.Limit>>>(limitsFile) ?? []) foreach (var (kind, limit) in mine) (watch.DeviceLimits.TryGetValue(device, out var had) ? had : watch.DeviceLimits[device] = [])[kind] = limit;
        var readings = new Jarvis.Core.Phone.Readings(Path.Combine(paths.Data, "readings.json"));
        _watcher = new Watcher(_registry, _monitor, watch, _incidents, trend, _push, _apns, readings) { InAppOnly = group => prefs.Now.InAppOnly.Contains(group) };
        var devices = new DeviceDialog(_registry, _monitor);
        // One context for each computer: "it" and "undo that" on one never mean something on another. Shared by the room mic, the phone and typed requests.
        var cards = new Jarvis.Core.Devices.DeviceCards(Path.Combine(paths.Data, "registry.json"));
        if (cards.Unreadable) Log.Write("data/registry.json can't be read: rooms, icons and what you turned off for a device aren't known. Set them again in the app.");
        _hub = new ComputerHub(new Jarvis.Core.Devices.ComputerBook(Path.Combine(paths.Data, "computers.json")), _devices, (id, link) =>
        {
            var its = id == Jarvis.Core.Devices.ComputerBook.Home ? "" : "-" + id;
            var done = new ActionMemory(Path.Combine(paths.Data, $"actions{its}.json"));
            return new(id, link, done, new DesktopDialog(link, done, (system, user, schema, ct) => ServerBrain.AskJsonAsync(config, model, system, user, schema, ct), layouts: new LayoutBook(Path.Combine(paths.Data, $"layouts{its}.json"))), new FileTalk(link, done));
        }, WatchedAtAsync, cards) { Packages = Path.Combine(paths.Root, "agents") };
        _hub.Here(_desktop);
        _desktop.Rights = _hub;
        Jarvis.Core.Tv.TvTalk.Computers = id => _hub.Book.Find(id)?.Name;
        var actions = _hub.SeatOf(Jarvis.Core.Devices.ComputerBook.Home).Actions;
        var incidentTalk = new WatchTalk(_registry, _incidents, trend, watch, devices.Talk)
        {
            Delivery = _watcher.Delivery,
            Test = () =>
            {
                if (_push.Targets.Count == 0) return "No phone is signed up for notifications yet. Run jarvis alerts pair on the server.";
                _ = Task.Run(() => _watcher.TestAsync(CancellationToken.None));
                return "Sent, sir. It should be on your phone in a moment.";
            },
        };
        devices.Why = incidentTalk.Why;
        devices.Told = incidentTalk.Noted;
        // His own stops and starts aren't news to the watch.
        var control = new Jarvis.Core.Control.ControlDialog(_registry, devices.Talk, new RemoteHands(Path.Combine(paths.Data, "control")), actions)
        {
            Changed = (d, t, verb) => { if (t.Kind == "container" && verb == Jarvis.Core.Control.ControlVerb.Stop) _incidents.Edit(() => _incidents.Memory(d.Id).Running.Remove(t.Name)); },
        };
        _automations = AutomationRegistry.Load(Path.Combine(paths.Root, "config", "automations.json"), out var badAutomations);
        if (badAutomations is not null) Log.Write($"config/automations.json isn't used: {badAutomations}.");
        // Turned off on his phone; the list itself (automations.json) stays as he wrote it.
        var workflowsOff = Path.Combine(paths.Data, "workflows-off.json");
        foreach (var off in Stored.Read<List<string>>(workflowsOff) ?? []) if (_automations.Workflows.FirstOrDefault(w => w.Id == off) is { } w) w.Enabled = false;
        _n8n = new N8nClient(_automations.N8nUrl, () => ServerPaths.N8nKey(paths));
        var automations = new AutomationDialog(_automations, _n8n.RunAsync, Log.Write);
        var agenda = new Agenda(Path.Combine(paths.Data, "agenda.json"));
        automations.City = () => agenda.City;
        bool Runnable(string said) => _brain!.Runnable(said);
        var agendaTalk = new AgendaTalk(agenda, Runnable);
        var routines = new RoutineBook(Path.Combine(paths.Data, "routines.json"), Runnable);
        var history = new ConversationHistory(Path.Combine(paths.Data, "history.jsonl"));
        // A restart doesn't end a conversation: what was just said is still there for "and why is that?".
        foreach (var t in history.Search("", null, DateTime.Now, config.Model.MemoryTurns).Where(t => t.Talk && DateTime.Now - t.At < TimeSpan.FromMinutes(config.Model.ForgetAfterMinutes))) conversation.Record(t.Said, t.Reply, t.At, chat: true);
        var recall = new RecallTalk(history);
        // One line for each brand; nothing else in JARVIS knows them.
        var homeFile = Path.Combine(paths.Data, "home.json");
        var keys = new HomeKeys(Path.Combine(paths.Data, "home-keys.json"), ServerPaths.WritePrivate);
        List<Brand> brands = [new HueBrand(keys), new ShellyBrand(keys), new KasaBrand(), new WizBrand(), new LifxBrand(), new WledBrand(), new HomeAssistantBrand(keys), new MqttBrand(keys), new CastBrand(), new SonosBrand(), new NetworkCameraBrand(keys)];
        string? badHome = null;
        var things = new HomeDevices(File.Exists(homeFile) ? HomeDevices.Read(homeFile) : HomeDevices.Load(Path.Combine(paths.Root, "config", "home.json"), out badHome), brands, homeFile)
        {
            Refused = d => cards.Allowed(HomeSetup.IdOf(d), "control") ? null : $"You turned off control of {d.Name} in the app, so I leave it alone.",
        };
        var netCameras = new HomeCameras(things);
        if (badHome is not null) Log.Write($"config/home.json isn't used: {badHome}.");
        var tasks = new TaskBook(Path.Combine(paths.Data, "tasks.json"));
        var taskTalk = new TaskTalk(tasks, agendaTalk.On);
        var runs = new RunLog(Path.Combine(paths.Data, "automation-log.json"));
        var managed = new AutomationTalk(agenda, agendaTalk, runs, _registry, devices.Talk, prefs)
        {
            RunNow = item => _assistant!.RunNow(item), LastIncidentAt = () => LastTold()?.At,
            LastIncident = now => LastTold() is { } l && now - l.At < TimeSpan.FromHours(24) ? (l.Key, l.Title) : null,
        };
        var research = new ResearchTalk(Path.Combine(paths.Data, "research.json"), (topic, arabic, ct) => automations.BodyAsync("research", new() { ["topic"] = topic }, arabic, ct));
        _accounts = new Accounts(paths.Data);
        var accountsTalk = new AccountsTalk(_accounts);
        var mailTalk = new Jarvis.Core.Mail.MailTalk(_accounts) { Ask = (system, text, most, ct) => _brain!.ReadingAsync(system, text, most, ct) };
        _accounts.Moved += (item, was) => _assistant!.DeadlineMoved(item, was);
        var prefsTalk = new PrefsTalk(prefs, zone =>
        {
            var before = DateTime.Now;
            if (!SetZone(zone)) return false;
            agenda.Shift(DateTime.Now - before);
            Log.Write($"Time zone: {zone}.");
            return true;
        });
        _assistant = new Assistant(agenda, agendaTalk, automations, _watcher, _incidents, _registry, recall, _voice, Jarvis.Core.Config.Owner.Name, prefs, tasks, taskTalk, runs, managed, research, _accounts, accountsTalk, _memory, history, new Usual(Path.Combine(paths.Data, "usual.json"))) { Runnable = Runnable };
        var management = new Management(agenda, tasks, runs, prefs, _memory, _accounts, _push, _assistant);
        _alerts = new AlertsDoor(config.Link.AlertsPort, _pairing, _push, _watcher, management);
        _near = new V4l2Cameras(config.Vision.Enabled ? config.Vision.Cameras : []);
        _eyes = new VisionProcess(config.Vision, paths.Resolve(config.Vision.Folder),
            Path.Combine(Environment.GetEnvironmentVariable("CACHE_DIRECTORY") ?? paths.Resolve("data"), "gpu"));
        _sight = new Sight(config.Vision, _eyes, new Jarvis.Core.Vision.CameraBook(_near, _far, netCameras)
        {
            // His own name for it, and his no: before any picture is taken, whoever asks.
            Dress = c => cards.Of($"camera:{c.Id}") is var card && card.Name.Length == 0 && card.Denied.Count == 0 ? c : c with { Name = card.Name.Length > 0 ? card.Name : c.Name, Problem = card.Denied.Contains("look") ? "you turned it off in the app" : c.Problem },
        }, new Jarvis.Core.Vision.VisualMemory(Path.Combine(paths.Data, "seen.jsonl")));
        history.Forgotten += _sight.Forget;
        _pictures = new Pictures(config.Vision, _sight, _desktop);
        _live = new LiveVision(config.Vision, _sight, _eyes, () => _brain!.Busy || _voice.Speaking);
        _video = new LiveVideo(config.Vision, _sight, _hub);
        history.Forgotten += _ => _pictures.Shelf.Clear();
        _tvs = new TvPlaces(paths.Data, paths.Resolve("tools/androidtv"));
        _tvs.Guard(id => cards.Allowed(id, "control") ? null : "You turned off control of that TV in the app, so I leave it alone.");
        brands.AddRange([new TvBrand(_tvs, false), new TvBrand(_tvs, true), new ComputerBrand(_hub, _agentPairing, config.Link.Port, false), new ComputerBrand(_hub, _agentPairing, config.Link.Port, true)]);
        _tvs.Changed += () => _ = Task.Run(SoundFollowsTvAsync);
        _brain = new ServerBrain(config, paths, model, conversation, _pc, _voice, _hub, _memory, devices, incidentTalk, control, automations, agenda, agendaTalk, routines, recall, history, _assistant, things, new Skills(taskTalk, managed, prefsTalk, research, accountsTalk, _accounts, mailTalk, new CalendarTalk(_accounts)), _sight, _pictures, _live, _video, _tvs);
        _assistant.Do = (said, speak, ct) => _brain.HandleAsync(said, From.Schedule, speak, ct, owner: true);
        _phone = new PhoneApi(new(config, Version, agenda, tasks, runs, prefs, _memory, history, routines, _accounts, management, _assistant, _automations, automations, _registry, _monitor,
            _incidents, _watcher, _push, _sight, _pictures, _live, _video, _eyes, _brain, _voice, _pc, things, Runnable, workflowsOff, RoomAsync, ChangeRoomAsync, TvAsync),
            new(new Jarvis.Core.Phone.SessionBook(Path.Combine(paths.Data, "conversations.json")), readings, watch, limitsFile, _apns, _hub, _agentPairing, _tvs, mailTalk, cards, new HomeSetup(things, keys, brands, Log.Write), netCameras));
        history.Forgotten += day => { if (day is null) _phone.Names.Forget(null); };
        _brain.UseTones(_speaker.PlayWavAsync);
        _controlKey = LoadControlKey();
    }

    /// <summary>The last incident his phone was told about; after a restart, from the history.</summary>
    private (string Key, string Title, DateTime At)? LastTold() => _watcher.LastTold ?? (_incidents.All.Where(i => i.Told is not null).MaxBy(i => i.Told) is { } i ? (i.Key, Jarvis.Core.Watch.Telling.Title(i, _registry.Find(i.Device)?.Name ?? i.Device), i.Told!.Value) : null);

    /// <summary>His clock from now on, for the whole service. False when this machine doesn't know the zone.</summary>
    private static bool SetZone(string id)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out _)) return false;
        Environment.SetEnvironmentVariable("TZ", id);
        TimeZoneInfo.ClearCachedData();
        TimeWords.Weekend = TimeWords.WeekendIn(id);
        return true;
    }

    private static string ReadOr(string file, string fallback)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : fallback; }
        catch (IOException) { return fallback; }
    }

    private string LoadControlKey()
    {
        var file = ServerPaths.ControlKeyFile(_paths);
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: >= 32 } existing) return existing;
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        ServerPaths.WritePrivate(file, key);
        return key;
    }

    public async Task<int> RunAsync()
    {
        Log.Write($"JARVIS server {Version} starting in {_paths.Root}.");
        _link = new LinkServer(_config.Link.Port, _config.Link.AllowTailscale, HandleAsync, allowHome: _config.Link.AllowHomeNetwork);
        if (_link.Start() is { } problem)
        {
            Log.Write($"Link: {problem} JARVIS can't run without it.");
            return 1;
        }
        Log.Write($"Link on port {_config.Link.Port}: {string.Join(", ", Doors())}. {_devices.All.Count} device(s) paired.");
        Log.Write(_whisper.MissingFiles() is { } noEars ? $"Speech-to-text not ready: {noEars}" : "Speech-to-text ready (whisper.cpp on the CPU).");
        Log.Write(_voice.MissingFiles() is { } noVoice ? $"Voice not ready: {noVoice}" : $"Voice ready (Kokoro {_config.Voice.KokoroVoice}).");
        Log.Write(_voiceOnly.Active ? $"Your voice only: on ({_voiceOnly.Print.Samples} recordings)." :
            _voiceOnly.MissingFiles() is { } noPrint ? $"Your voice only: off ({noPrint})." : "Your voice only: not recorded yet. Run: jarvis enroll");
        Log.Write(_pc.Paired ? $"PC link: paired with {_pc.PcName}." : "PC link: not paired yet. Run: jarvis pair-pc");
        if (!_pc.CanWake) Log.Write("Wake-on-LAN: off until pc.mac is set in config/server.json.");
        Log.Write($"Memory: {_memory.All().Count} fact(s) kept in data/memory.json.");
        _ = Task.Run(async () => { await CheckModelAsync().ConfigureAwait(false); await _brain.PrimeAsync(CancellationToken.None).ConfigureAwait(false); });
        Log.Write($"Automations: {_automations.Workflows.Count(w => w.Enabled)} approved workflow(s) in n8n.");
        _alerts.Start();
        _watcher.Start();
        _tvs.Start();
        _assistant.Start();
        _ = Task.Run(async () => Log.Write(!_config.Desktop.Enabled ? "Desktop control: off (desktop.enabled)."
            : await _desktop.ReadyAsync(CancellationToken.None) ? "Desktop control: ready (the Ubuntu desktop on the TV)."
            : "Desktop control: not reachable yet. Log out of Ubuntu and back in once, so the helper and the GNOME extension start."));
        _ = Task.Run(_voice.WarmAsync);
        if (_config.Vision.Enabled) _eyes.Prepare();
        if (_config.Listen.Mode != "off") StartMic();
        else Log.Write("Room mic: off (listen.mode is off).");

        var stopped = new TaskCompletionSource();
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; stopped.TrySetResult(); });
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; stopped.TrySetResult(); });
        await stopped.Task.ConfigureAwait(false);
        Log.Write("JARVIS server stopping.");
        return 0;
    }

    private void StartMic()
    {
        if (_loop is not null) return;
        _ = Task.Run(() => _whisper.EnsureReadyAsync(CancellationToken.None));
        _loop = new VoiceLoop(_config, _brain, _voice, _speaker, _sound, _whisper, _voiceOnly, _paths.Resolve(_config.Listen.VadModel), _paths.Resolve(_config.Listen.WakeFolder), _paths.Resolve(_config.Voice.NativeFolder));
        _loop.Start();
        Log.Write(_config.Listen.Mode == "wake" ? $"Listening in the room for \"Hey Jarvis\"; then a conversation until {_config.Listen.ConversationSeconds} seconds of quiet."
            : _config.Listen.Mode == "addressed"
            ? "Listening in the room: no wake word; requests said to JARVIS and follow-ups are answered, other talk is ignored."
            : "Listening in the room: only sentences with \"Jarvis\" in them (and follow-ups).");
    }

    private void StopMic()
    {
        _loop?.Dispose();
        _loop = null;
    }

    private readonly Lock _roomLock = new();

    /// <summary>The room's microphone and speaker, and what can be chosen: for his app, the dashboard and "jarvis mic".</summary>
    private async Task<JsonObject> RoomAsync(CancellationToken ct)
    {
        var devices = await _sound.TellAsync(new JsonObject { ["do"] = "devices" }, ct).ConfigureAwait(false);
        var room = RoomNow();
        room["desktop"] = devices is not null;
        room["microphone_id"] = _config.Listen.RoomMicrophone;
        room["microphones"] = devices?["mics"]?.DeepClone() ?? new JsonArray();
        room["outputs"] = devices?["outputs"]?.DeepClone() ?? new JsonArray();
        room["volume"] = devices?["volume"]?.DeepClone();
        room["sensitivity"] = _config.Listen.WakeSensitivity;
        room["conversation_seconds"] = _config.Listen.ConversationSeconds;
        room["interrupt"] = _config.Listen.Interrupt;
        room["voice_only"] = _voiceOnly.Active;
        room["voice_samples"] = _voiceOnly.Print.Samples;
        return room;
    }

    /// <summary>What's true right now, without asking the desktop.</summary>
    private JsonObject RoomNow() => new()
    {
        ["mode"] = _brain.ListenMode, ["microphone"] = _config.Listen.RoomMicrophoneName, ["hearing"] = _loop?.MicRunning ?? false, ["problem"] = _loop?.MicProblem,
        ["echo_cancelled"] = _loop?.EchoCancelled ?? false, ["wake_ready"] = _loop?.WakeReady ?? false, ["wake_problem"] = _loop?.WakeProblem, ["level"] = Math.Round(_loop?.Level ?? 0, 4),
        ["conversation"] = _loop is not null && _brain.ListenMode != "off" && _brain.Open, ["last_wake"] = _loop?.LastWake?.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>One setting changed; then how everything is, with "problem_change" when it couldn't be done.</summary>
    private async Task<JsonObject> ChangeRoomAsync(string what, string value, CancellationToken ct)
    {
        string? problem = null;
        if (what == "enroll")
        {
            // His voice, as the room's microphone hears it: said while the app counts down.
            if (_voiceOnly.MissingFiles() is { } missing) problem = missing;
            else if (_brain.ListenMode == "off") problem = "The room's microphone is off.";
            else
            {
                StartMic();
                var audio = await _loop!.CaptureAsync(TimeSpan.FromSeconds(6)).WaitAsync(TimeSpan.FromSeconds(16), ct).ConfigureAwait(false);
                (_, problem) = await _voiceOnly.EnrollAsync(audio, MicStream.SampleRate).ConfigureAwait(false);
            }
            var after = await RoomAsync(ct).ConfigureAwait(false);
            after["problem_change"] = problem;
            return after;
        }
        if (what is "output" or "volume")
        {
            var set = await _sound.TellAsync(new JsonObject { ["do"] = what, ["to"] = value }, ct).ConfigureAwait(false);
            problem = set is null ? "The desktop on the server isn't there: nobody is signed in to Ubuntu." : set["ok"]?.GetValue<bool>() == true ? null : set["problem"]?.ToString();
        }
        else if (what == "microphone")
        {
            var devices = await _sound.TellAsync(new JsonObject { ["do"] = "devices" }, ct).ConfigureAwait(false);
            var mics = (devices?["mics"] as JsonArray ?? []).Select(m => new RoomMic(m!["id"]!.ToString(), "", m["name"]!.ToString(), m["webcam"]!.GetValue<bool>())).ToList();
            if (devices is null) problem = "The desktop on the server isn't there: nobody is signed in to Ubuntu.";
            else if (RoomAudio.Find(value, mics) is not { } mic || !RoomAudio.ValidId(mic.Id)) problem = $"I can't tell which microphone that is. There is: {string.Join(", ", mics.Select(m => m.Name))}.";
            else (_room.Microphone, _room.MicrophoneName) = (mic.Id, mic.Name);
        }
        else problem = _room.Change(what, value);
        if (problem is null)
        {
            Log.Write($"Room: {what} is now {value}.");
            if (what is not ("output" or "volume")) lock (_roomLock)
            {
                Stored.Write(_roomFile, _room);
                _room.ApplyTo(_config.Listen);
                if (what is "mode" or "conversation") _brain.ListenMode = _config.Listen.Mode;
                StopMic();
                if (_brain.ListenMode != "off") StartMic();
            }
            await Task.Delay(what is "output" or "volume" ? 0 : 2500, ct).ConfigureAwait(false); // the microphone needs a moment, and the answer should say how it went
        }
        var room = await RoomAsync(ct).ConfigureAwait(false);
        room["problem_change"] = problem;
        return room;
    }

    /// <summary>The TV, for his app and "jarvis tv": one thing done, then how it is, with "say" and "ok" about what was asked.</summary>
    private async Task<JsonObject> TvAsync(string what, string value, CancellationToken ct)
    {
        using var acting = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // begun is finished, also when the app goes away
        async Task<Jarvis.Core.Tv.TvReply> Words(string words) => Jarvis.Core.Tv.TvTalk.Parse(words, true, false) is not { } order ? new("That isn't something the TV can do.", false)
            : !_tv.Paired ? new("I'm not paired with the TV yet. Run jarvis tv pair on the server.", false) : await _tv.DoAsync(order, DateTime.Now, acting.Token).ConfigureAwait(false);
        static Jarvis.Core.Tv.TvReply Done(string? problem, string say) => problem is null ? new(say) : new($"That didn't work: {problem}.", false);
        value = value.Trim().ToLowerInvariant();
        Jarvis.Core.Tv.TvReply? r = null;
        try
        {
            r = what switch
            {
                "" => null,
                "input" => await Words($"switch to {(value is "1" or "2" or "3" or "4" ? "hdmi " + value : value is "server1" or "server2" ? $"server {value[^1]}" : value)}").ConfigureAwait(false),
                "power" => await Words($"turn {value} the tv").ConfigureAwait(false),
                "volume" => await Words($"tv volume {value}").ConfigureAwait(false),
                "mute" => await Words(value == "off" ? "unmute the tv" : "mute the tv").ConfigureAwait(false),
                "app" => await Words($"open {value} on the tv").ConfigureAwait(false),
                "key" => await Words($"press {value} on the tv").ConfigureAwait(false),
                "seen" => _tv.Answer(value == "yes"),
                "learn" when value.Length == 0 => await Words("learn the tv inputs").ConfigureAwait(false),
                "learn" => !_tv.Learning ? new("Nothing is being learned now.", false) : await _tv.LearnedAsync(value is "1" or "2" or "3" or "4" ? value[0] - '0' : 0, acting.Token).ConfigureAwait(false),
                "plugged" => value.Split(' ') is [var computer, var on] ? await Words($"{computer.Replace("server", "server ")} is on hdmi {on}").ConfigureAwait(false) : new("Give the computer and the number: server1 2.", false),
                "sound" => await AwaySoundAsync(value, acting.Token).ConfigureAwait(false),
                "forget" => _tvs.Forget(value) is { } no ? new(no, false) : new("The TV is removed."),
                "pair" => Done(await _tvs.Android.PairAsync(value, acting.Token).ConfigureAwait(false), "The TV is showing a code."),
                "code" => Done(await _tvs.Android.CodeAsync(value, acting.Token).ConfigureAwait(false), "Paired with the TV."),
                "pair_vizio" => Done(await _tvs.Vizio.PairAsync(value, acting.Token).ConfigureAwait(false), "The TV is showing a code."),
                "code_vizio" => Done(await _tvs.Vizio.CodeAsync(value, acting.Token).ConfigureAwait(false), "Paired with the TV."),
                _ => new("That isn't something the TV can do.", false),
            };
        }
        catch (OperationCanceledException) { r = new("The TV took too long.", false); }
        if (r is not null) { Log.Write($"TV: {what} {(what.StartsWith("code", StringComparison.Ordinal) ? "" : value)}: {(r.Ok ? "ok" : "not done")}, \"{r.Say}\""); _ = Task.Run(SoundFollowsTvAsync, CancellationToken.None); }
        var s = _tv.State;
        return new()
        {
            ["say"] = r?.Say, ["ok"] = r?.Ok, ["paired"] = _tv.Paired, ["name"] = _tv.Settings.Name, ["connected"] = s.Connected, ["problem"] = s.Problem, ["on"] = s.On, ["front"] = s is { Connected: true, On: true } && s.App.Length > 0 ? _tv.Front : null,
            ["volume"] = s.Volume, ["volume_max"] = s.VolumeMax, ["muted"] = s.Muted, ["active"] = _tv.Settings.Active, ["active_name"] = _tv.ActiveName, ["confirmed"] = _tv.Confirmed, ["controls_active"] = _tv.Here,
            ["heard"] = _tv.Settings.AwaySound.Length > 0 ? true : _tv.ShowsMe, ["away_sound"] = _tv.Settings.AwaySound, ["learning"] = _tv.Learning,
            ["inputs"] = new JsonArray([.. _tv.Settings.Inputs.Select(i => (JsonNode)new JsonObject { ["port"] = i.Port, ["computer"] = i.Computer, ["name"] = i.Name, ["seen"] = i.Seen, ["known"] = i.Link.Length > 0 })]),
            ["apps"] = _tvs.IsVizio ? new JsonArray("YouTube", "Netflix") : new JsonArray("YouTube", "Netflix", "Prime Video"),
            ["kind"] = _tvs.IsVizio ? "vizio" : "android", ["reports_input"] = _tvs.IsVizio, ["input"] = _tvs.IsVizio ? s.Input : null,
            ["sets"] = new JsonArray(new JsonObject { ["id"] = "android", ["name"] = "Android TV", ["paired"] = _tvs.Android.Settings.Address.Length > 0, ["connected"] = _tvs.Android.State.Connected },
                new JsonObject { ["id"] = "vizio", ["name"] = "VIZIO TV", ["paired"] = _tvs.Vizio.Settings.Address.Length > 0, ["connected"] = _tvs.Vizio.State.Connected }),
        };
    }

    private async Task<Jarvis.Core.Tv.TvReply> AwaySoundAsync(string name, CancellationToken ct)
    {
        if (name is "" or "none" or "off") { _tv.Settings.AwaySound = ""; _tvs.Save(); return new("His voice stays on the TV's input now, so it isn't heard while the TV shows something else."); }
        var outputs = (await _sound.TellAsync(new JsonObject { ["do"] = "devices" }, ct).ConfigureAwait(false))?["outputs"] as JsonArray ?? [];
        if (outputs.Select(o => o!["name"]!.ToString()).FirstOrDefault(o => o != "the TV" && o.Contains(name, StringComparison.OrdinalIgnoreCase)) is not { } found) return new($"There's no such speaker. There is: {string.Join(", ", outputs.Select(o => o!["name"]!.ToString()))}.", false);
        _tv.Settings.AwaySound = found;
        _tvs.Save();
        return new($"While the TV shows something else, his voice comes out of {found}.");
    }

    private readonly SemaphoreSlim _following = new(1, 1);
    private bool _soundAway;

    /// <summary>His voice goes to the other speaker while the TV doesn't show this computer, and back when it does. Only if he chose one ("jarvis tv sound NAME").</summary>
    private async Task SoundFollowsTvAsync()
    {
        await _following.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_tv.ShowsMe is not { } here || (_tv.Settings.AwaySound.Length == 0 && !_soundAway)) return;
            var away = !here && _tv.Settings.AwaySound.Length > 0;
            if (away == _soundAway) return;
            var set = await _sound.TellAsync(new JsonObject { ["do"] = "output", ["to"] = away ? _tv.Settings.AwaySound : "the TV" }, CancellationToken.None).ConfigureAwait(false);
            if (set?["ok"]?.GetValue<bool>() == true) _soundAway = away;
            Log.Write($"Sound: {(set?["ok"]?.GetValue<bool>() == true ? "moved" : "couldn't be moved")} to {(away ? _tv.Settings.AwaySound : "the TV")}.");
        }
        finally { _following.Release(); }
    }

    private async Task CheckModelAsync()
    {
        try
        {
            var tags = JsonNode.Parse(await _ollama.GetStringAsync("api/tags").ConfigureAwait(false));
            var names = (tags?["models"] as JsonArray)?.Select(m => m?["name"]?.GetValue<string>()).OfType<string>().ToList() ?? [];
            Log.Write(names.Any(n => n == _config.Model.Name || n == _config.Model.Name + ":latest")
                ? $"Model ready: {_config.Model.Name} in Ollama."
                : $"Model: {_config.Model.Name} isn't in Ollama yet. JARVIS never downloads models by himself; to add it: ollama pull {_config.Model.Name}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Write($"Model: Ollama isn't answering at {_config.Model.OllamaUrl}. Conversation needs it; waking the PC and passing requests to it don't.");
        }
    }

    /// <summary>The machine in config/devices.json that has this address on Tailscale: how an agent and a watched machine are known to be the same one.</summary>
    private async Task<(string Id, string[] Names)?> WatchedAtAsync(IPAddress from)
    {
        foreach (var d in _registry.All.Where(d => !d.IsSelf && Uri.TryCreate(d.Url, UriKind.Absolute, out _)))
            try
            {
                var at = await Dns.GetHostAddressesAsync(new Uri(d.Url).Host).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (at.Any(a => a.MapToIPv6().Equals(from.MapToIPv6()))) return (d.Id, [d.Name, .. d.Aka]);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException) { }
        return null;
    }

    /// <summary>The dashboard page (GET /): built into the program, reads only /status.</summary>
    private static readonly Lazy<byte[]> DashboardPage = new(() =>
    {
        using var page = typeof(ServerApp).Assembly.GetManifestResourceStream("dashboard.html")!;
        using var copy = new MemoryStream();
        page.CopyTo(copy);
        return copy.ToArray();
    });

    /// <summary>Whether Ollama answers and has the model. Quick: the dashboard asks every few seconds.</summary>
    private async Task<bool> ModelReadyAsync(CancellationToken ct)
    {
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quick.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var tags = JsonNode.Parse(await _ollama.GetStringAsync("api/tags", quick.Token).ConfigureAwait(false));
            return (tags?["models"] as JsonArray)?.Any(m => m?["name"]?.GetValue<string>() is { } n && (n == _config.Model.Name || n == _config.Model.Name + ":latest")) == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static string Version => typeof(ServerApp).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// <summary>The addresses it answers at: what the iPhone app and the PC are given.</summary>
    private IEnumerable<string> Doors() => Addresses().Where(a => HomeNetwork.MayEnter(IPAddress.Parse(a), _config.Link.AllowTailscale, _config.Link.AllowHomeNetwork));

    /// <summary>All of this server's addresses, on the home network and on Tailscale.</summary>
    public static List<string> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && HomeNetwork.IsHome(a, allowTailscale: true)
                        && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal) && !a.ToString().StartsWith("172.17.", StringComparison.Ordinal))
            .Select(a => a.ToString()).Distinct().ToList();

    // ------------------------------------------------------------ requests

    private async Task<Reply> HandleAsync(HttpRequestHead request, byte[] body, IPAddress remote, CancellationToken ct)
    {
        if (request is { Method: "GET", Path: "/status" }) return Reply.Json(200, await PublicStatusAsync(ct).ConfigureAwait(false));
        if (request.Method == "GET" && request.Path.StartsWith("/agent/get/", StringComparison.Ordinal)) return Package(request.Path["/agent/get/".Length..], remote);
        if (request is { Method: "GET", Path: "/" or "/dashboard" }) return new Reply(200, "text/html; charset=utf-8", DashboardPage.Value);
        JsonObject? json = null;
        var isJson = !request.Path.StartsWith(BrainRoutes.ModelPrefix, StringComparison.Ordinal) && !request.Path.StartsWith(BrainRoutes.SpeechPrefix, StringComparison.Ordinal) && !request.Path.StartsWith(Jarvis.Core.Vision.CameraNetwork.FramePrefix, StringComparison.Ordinal);
        if (isJson && body.Length > 0)
        {
            try { json = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
            catch (System.Text.Json.JsonException) { }
            if (json is null) return Reply.Error(400, "body must be a JSON object");
        }
        string? S(string name) => json?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        if (request.Path.StartsWith("/local/", StringComparison.Ordinal)) return await LocalAsync(request, remote, json, S, ct).ConfigureAwait(false);

        if (request is { Method: "POST", Path: "/room" })
            return ViewerRefused(request, remote) ?? Reply.Json(200, S("what") is { Length: > 0 } what ? await ChangeRoomAsync(what, S("value") ?? "", ct).ConfigureAwait(false) : await RoomAsync(ct).ConfigureAwait(false));

        if (request is { Method: "POST", Path: Jarvis.Core.Vision.CameraNetwork.PreviewPath }) return await PreviewAsync(request, remote, S("camera"), ct).ConfigureAwait(false);

        if (request is { Method: "POST", Path: "/phone/pair" })
        {
            // What carries pictures is paired where they'll travel: through Tailscale, or on this machine.
            if (S("kind") is "camera" or "dashboard" or AgentWire.Kind && !Jarvis.Core.Vision.CameraNetwork.Private(remote)) return Reply.Error(403, "That is paired through Tailscale only.");
            var agent = S("kind") == AgentWire.Kind;
            var outcome = (agent ? _agentPairing : _pairing).Try(S("code"), DateTime.UtcNow);
            if (outcome != PairOutcome.Paired)
            {
                Log.Write($"Pairing refused from {remote}: {outcome}.");
                _watcher.Stranger(remote, DateTime.Now);
                return Reply.Error(403, outcome switch
                {
                    PairOutcome.NoCode => $"No pairing code is open. On the server, run: jarvis pair{(agent ? "-agent" : "")}",
                    PairOutcome.TooManyTries => "Too many wrong codes. Make a new one on the server.",
                    _ => "That code isn't right. Check the code on the server.",
                });
            }
            if (agent)
            {
                var (paired, no) = await _hub.PairAsync(S("name") ?? "", S("platform") ?? "", json?["production"]?.GetValue<bool>() == true, json?["system"]?.GetValue<bool>() == true, remote).ConfigureAwait(false);
                return paired is null ? Reply.Error(400, no!) : Reply.Json(200, paired);
            }
            var kind = S("kind") is "pc" or "camera" or "dashboard" ? S("kind")! : "phone";
            var device = _devices.Add(S("name") ?? (kind switch { "phone" => "iPhone", "dashboard" => "Dashboard", _ => "PC" }), kind);
            Log.Write($"Paired: {device.Name} ({device.Kind}, {device.Id}) from {remote}.");
            return Reply.Json(200, new JsonObject
            {
                ["id"] = device.Id, ["token"] = device.Token, ["pc"] = "Home server", ["owner"] = _config.OwnerName, ["server"] = true,
            });
        }

        var who = _devices.Find(request.Headers.GetValueOrDefault(PhoneAuth.IdHeader));
        var refused = _auth.Check(who?.AsPhone(), request.Method, request.Path, request.Headers.GetValueOrDefault(PhoneAuth.TimeHeader),
            request.Headers.GetValueOrDefault(PhoneAuth.NonceHeader), request.Headers.GetValueOrDefault(PhoneAuth.SignHeader), body, DateTime.UtcNow);
        if (refused is not null)
        {
            Log.Write($"Refused {request.Method} {request.Path} from {remote}: {refused}.");
            // A browser asking for the page's icon isn't trying anything; one that signs, wrongly, may be.
            if (request.Headers.ContainsKey(PhoneAuth.SignHeader)) _watcher.Stranger(remote, DateTime.Now);
            return Reply.Error(401, refused);
        }

        if (request.Path.StartsWith("/camera/", StringComparison.Ordinal)) return who!.Kind == "camera" ? await FarCameraAsync(request, remote, body, json, who, S, ct).ConfigureAwait(false) : Reply.Error(403, "not a paired camera computer");
        // A computer's agent has its own door and no other: it can't ask, listen or see anything here.
        if (who!.Kind == AgentWire.Kind) return !Jarvis.Core.Vision.CameraNetwork.Private(remote) ? Reply.Error(403, "agents work through Tailscale only")
            : request.Method == "POST" ? _hub.Connect(who, request.Headers.GetValueOrDefault(PhoneAuth.NonceHeader, ""), request.Path, remote) : Reply.Error(404, "not found");
        if (who.Kind is "camera" or "dashboard") return Reply.Error(403, "that pairing is for cameras only");

        if (request.Path.StartsWith("/brain/", StringComparison.Ordinal))
        {
            if (who!.Kind != "pc") return Reply.Error(403, "only a paired PC can use the server as its brain");
            return BrainRoutes.Route(request.Method, request.Path) switch
            {
                ("model", var path) => await ProxyAsync(_ollama, request, path, body, "Ollama", ct).ConfigureAwait(false),
                ("speech", var path) => await _whisper.EnsureReadyAsync(ct).ConfigureAwait(false) is { } noEars
                    ? Reply.Error(503, noEars)
                    : await ProxyAsync(_whisper.Http, request, path, body, "speech-to-text", ct).ConfigureAwait(false),
                ("voice", _) => await VoiceAsync(S("text"), S("voice"), json?["speed"]?.GetValue<double>(), ct).ConfigureAwait(false),
                _ => Reply.Error(404, "not a brain call the server makes"),
            };
        }

        // The app says in each request what it can show. Cameras go through Tailscale only.
        if (request.Headers.GetValueOrDefault("X-Jarvis-Can", "").Contains("video", StringComparison.Ordinal) && Jarvis.Core.Vision.CameraNetwork.Private(remote)) _video.Seen(who!.Id);
        switch (request.Method, request.Path)
        {
            case ("GET", "/phone/state"):
                _ = Task.Run(() => _brain.PrimeAsync(CancellationToken.None), CancellationToken.None); // his app is open: be ready
                return Reply.Json(200, PhoneState(who!.Id));
            case ("POST", "/phone/ask"):
                var text = S("text")?.Trim();
                if (string.IsNullOrEmpty(text) || text.Length > 2000) return Reply.Error(400, "Say or type something first.");
                var quiet = json?["pc_quiet"] is JsonValue q && q.TryGetValue<bool>(out var b) && b;
                var shows = json?["pictures"] is JsonValue v && v.TryGetValue<bool>(out var can) && can && Jarvis.Core.Vision.CameraNetwork.Private(remote);
                Log.Write($"Phone ({who!.Name}): \"{ServerBrain.Loggable(text)}\"");
                var (turn, fresh) = _turns.Ask(who.Id, text);
                if (fresh) _ = Task.Run(() => AnswerPhoneAsync(who.Id, turn, text, !quiet, shows), CancellationToken.None);
                else Log.Write("That's the request already being worked on; it isn't done twice.");
                return Reply.Json(200, new JsonObject { ["after"] = turn - 1 });
            case ("POST", "/phone/stop"):
                _brain.Halt();
                _voice.Stop();
                return Reply.Json(200, new JsonObject { ["ok"] = true });
            default:
                return await _phone.HandleAsync(request.Method, request.Path, json, remote, ct, who!.Id).ConfigureAwait(false) ?? Reply.Error(404, "not found");
        }
    }

    /// <summary>The agent's installers. There's nothing secret in them (the key comes with pairing), but they go through Tailscale only, like everything about agents.</summary>
    private Reply Package(string which, IPAddress remote)
    {
        if (!Jarvis.Core.Vision.CameraNetwork.Private(remote)) return Reply.Error(403, "through Tailscale only");
        var name = which switch { "ubuntu" => "jarvis-agent-ubuntu.tar.gz", "windows" => "jarvis-agent-windows.zip", _ => null };
        var file = name is null ? "" : Path.Combine(_paths.Root, "agents", name);
        if (!File.Exists(file)) return Reply.Error(404, "that package isn't here; sudo ~/jarvis/deploy makes it");
        return new Reply(200, $"application/octet-stream\r\nContent-Disposition: attachment; filename=\"{name}\"\r\nContent-Length: {new FileInfo(file).Length}", [])
        {
            Goes = async (to, ct) => { await using var from = File.OpenRead(file); await from.CopyToAsync(to, ct).ConfigureAwait(false); },
        };
    }

    /// <summary>A computer with cameras: reports in and waits, or brings the picture that was asked for.</summary>
    private async Task<Reply> FarCameraAsync(HttpRequestHead request, IPAddress remote, byte[] body, JsonObject? json, Device who, Func<string, string?> s, CancellationToken ct)
    {
        if (!Jarvis.Core.Vision.CameraNetwork.Private(remote)) return Reply.Error(403, "cameras work through Tailscale only");
        if (!_config.Vision.Enabled) return Reply.Error(403, "cameras are turned off here");
        if (request.Method != "POST") return Reply.Error(405, "POST only");
        if (request.Path == Jarvis.Core.Vision.CameraNetwork.PollPath) return Reply.Json(200, await _far.PollAsync(who.Id, who.Name, json?["cameras"] as JsonArray, ct).ConfigureAwait(false));
        if (request.Path == Jarvis.Core.Vision.CameraNetwork.ProblemPath)
        {
            var why = s("problem") is { Length: > 0 and <= 200 } p ? p : "it gave no picture";
            return Reply.Json(200, new JsonObject { ["ok"] = _far.Answer(who.Id, s("order") ?? "", Jarvis.Core.Vision.CameraShot.Failed($"on your PC, {why}")) });
        }
        if (request.Path.StartsWith(Jarvis.Core.Vision.CameraNetwork.FramePrefix, StringComparison.Ordinal))
            return Reply.Json(200, new JsonObject { ["ok"] = _far.Answer(who.Id, request.Path[Jarvis.Core.Vision.CameraNetwork.FramePrefix.Length..], new(body, null)) });
        return Reply.Error(404, "not found");
    }

    /// <summary>What may only be done from a browser he paired with a code, and never over the open home network. Null: go ahead.</summary>
    private Reply? ViewerRefused(HttpRequestHead request, IPAddress remote)
    {
        if (!Jarvis.Core.Vision.CameraNetwork.Private(remote)) return Reply.Error(403, "This works through Tailscale only, or on the server itself.");
        var given = request.Headers.GetValueOrDefault("X-Jarvis-View", "").Split('.');
        return given.Length != 2 || _devices.Find(given[0]) is not { Kind: "dashboard" } viewer || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given[1]), Encoding.UTF8.GetBytes(viewer.Token))
            ? Reply.Error(401, "This browser isn't paired yet.") : null;
    }

    /// <summary>One picture for the dashboard's preview. Only for a browser he paired with a code, and never over the open home network.</summary>
    private async Task<Reply> PreviewAsync(HttpRequestHead request, IPAddress remote, string? camera, CancellationToken ct)
    {
        if (ViewerRefused(request, remote) is { } refused) return refused;
        if (_sight.Book.All().FirstOrDefault(c => c.Id == camera) is not { } chosen) return Reply.Error(404, "No such camera.");
        var shot = await _sight.Book.TakeAsync(chosen, false, ct).ConfigureAwait(false);
        return shot.Jpeg is { } jpeg ? new Reply(200, "image/jpeg", jpeg) : Reply.Error(503, Jarvis.Core.Vision.VisionTalk.Capital(shot.Problem ?? "no picture") + ".");
    }

    /// <summary>Muted by "jarvis mute". A server with no room mic (listen.mode off) isn't paused: the phone works as usual.</summary>
    private bool Muted => _brain.ListenMode == "off" && _config.Listen.Mode != "off";

    private readonly PhoneTurns _turns = new();

    private async Task AnswerPhoneAsync(string phone, int turn, string text, bool speak, bool shows)
    {
        var answered = false;
        void Answer(TurnResult r)
        {
            answered = true;
            _turns.Done(phone, new(turn, ServerBrain.Loggable(text), r.Reply, r.Problem, DateTime.Now, r.Pictures, r.Steps ?? [new(ServerBrain.Loggable(text), r.Problem is null ? r.Reply.TrimEnd().EndsWith('?') ? "asked" : "done" : "failed", r.Reply)]));
        }
        try
        {
            await _brain.HandleAsync(text, From.Phone, speak, CancellationToken.None, answered: Answer, superseded: _turns.Superseded(phone, turn), showsPictures: shows, phone: phone).ConfigureAwait(false);
        }
        catch (Exception ex) when (!answered)
        {
            // Without an answer of its own the app would wait a minute for nothing.
            Log.Write($"A request failed ({ex.GetType().Name}: {ex.Message}).");
            Answer(new TurnResult(ServerAct.Chat, "Something went wrong with that one, sir. The server's log says what.", "failed"));
        }
    }

    /// <summary>What a phone sees: its own requests' answers. Without a phone: the last turn of anyone.</summary>
    private JsonObject PhoneState(string? phone = null)
    {
        var state = SharedState();
        if (phone is null) return state;
        var last = _turns.Last(phone);
        state["turn"] = last?.Turn ?? 0;
        if (!Muted && _turns.Waiting(phone)) state["state"] = "thinking";
        state["last"] = new JsonObject
        {
            ["heard"] = last?.Heard ?? "", ["reply"] = last?.Reply ?? "",
            ["problem"] = last?.Problem is null ? null : last.Reply.Length > 0 ? last.Reply : last.Problem,
            ["at"] = last?.At.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
            ["pictures"] = new JsonArray([.. (last?.Pictures ?? []).Select(p => (JsonNode)PhoneApi.Picture(p, false))]),
            ["steps"] = new JsonArray([.. (last?.Steps ?? []).Select(s => (JsonNode)new JsonObject { ["asked"] = s.Asked, ["status"] = s.Status, ["say"] = s.Say })]),
        };
        // Open this camera's live picture now: once for each n.
        state["video"] = _video.For(phone) is { } offer ? new JsonObject { ["n"] = offer.N, ["camera"] = offer.Camera.Id, ["role"] = offer.Camera.Role, ["name"] = offer.Camera.Name } : null;
        // While he works on this phone's own request: "2 of 4, go to YouTube".
        state["doing"] = _turns.Waiting(phone) && _brain.Doing is { } doing ? new JsonObject { ["step"] = doing.Step, ["of"] = doing.Of, ["what"] = doing.What } : null;
        return state;
    }

    private JsonObject SharedState() => new()
    {
        ["state"] = Muted ? "paused" : _brain.Busy ? "thinking" : _voice.Speaking ? "speaking" : "ready",
        ["turn"] = _brain.Turns,
        ["owner"] = _config.OwnerName,
        ["pc"] = "Home server",
        ["notices"] = _watcher.Unread, ["mode"] = Muted ? "Muted" : "Home server",
        ["gaming"] = false,
        ["looking"] = _sight.Looking || _live.On || _pictures.LiveRoles.Count > 0 || _video.Watching, ["live"] = new JsonArray([.. _live.Roles.Union(_pictures.LiveRoles).Union(_video.Roles).Select(r => (JsonNode)r)]), ["live_until"] = _live.Until?.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture), ["speaking"] = _voice.Speaking, ["voice_problem"] = _brain.LastVoiceProblem,
        ["last"] = new JsonObject
        {
            // The app shows "problem" in place of the reply, so it gets his full sentence, never an internal code.
            ["heard"] = _brain.LastHeard, ["reply"] = _brain.LastReply,
            ["problem"] = _brain.LastProblem is null ? null : _brain.LastReply.Length > 0 ? _brain.LastReply : _brain.LastProblem,
            ["at"] = _brain.LastAt == DateTime.MinValue ? null : _brain.LastAt.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
        },
    };

    /// <summary>For the TV dashboard: how the server and JARVIS are doing. Nothing private (no words heard or said).</summary>
    private async Task<JsonObject> PublicStatusAsync(CancellationToken ct) => new()
    {
        ["jarvis"] = "server",
        ["version"] = Version,
        ["state"] = PhoneState()["state"]!.GetValue<string>(),
        ["listen_mode"] = _brain.ListenMode,
        ["mic"] = _loop?.MicRunning ?? false,
        ["room"] = RoomNow(),
        ["voice_ready"] = _voice.MissingFiles() is null,
        ["speech_ready"] = _whisper.MissingFiles() is null,
        ["model"] = _config.Model.Name,
        ["model_ready"] = await ModelReadyAsync(ct).ConfigureAwait(false),
        ["vision"] = new JsonObject
        {
            ["enabled"] = _config.Vision.Enabled, ["model"] = _config.Vision.Model, ["model_ready"] = _eyes.Ready, ["problem"] = _eyes.Problem, ["looking"] = _sight.Looking,
            ["cameras"] = new JsonArray([.. _sight.Book.All().Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["role"] = c.Role, ["name"] = c.Name, ["place"] = c.Place, ["connected"] = c.Connected })]),
        },
        ["tv"] = new JsonObject { ["paired"] = _tv.Paired, ["connected"] = _tv.State.Connected, ["on"] = _tv.State.On, ["active"] = _tv.Settings.Active, ["confirmed"] = _tv.Confirmed },
        ["memory_facts"] = _memory.All().Count,
        ["automations"] = _assistant.Counts(),
        ["pc"] = new JsonObject { ["linked"] = _pc.Paired, ["online"] = _pc.Paired && await _pc.OnlineAsync(ct).ConfigureAwait(false), ["can_wake"] = _pc.CanWake },
        ["desktop"] = _config.Desktop.Enabled && await _desktop.ReadyAsync(ct).ConfigureAwait(false),
        ["health"] = (await HealthReader.ReadAsync(ct).ConfigureAwait(false)).ToJson(),
    };

    private static async Task<Reply> ProxyAsync(HttpClient http, HttpRequestHead request, string path, byte[] body, string what, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), path);
        if (request.Method == "POST")
        {
            message.Content = new ByteArrayContent(body);
            if (request.Headers.GetValueOrDefault("Content-Type") is { } type) message.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        }
        try
        {
            using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return new Reply((int)response.StatusCode, response.Content.Headers.ContentType?.ToString() ?? "application/json", bytes);
        }
        catch (HttpRequestException)
        {
            return Reply.Error(502, $"{what} isn't running on the server.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Reply.Error(504, $"{what} on the server took too long.");
        }
    }

    private async Task<Reply> VoiceAsync(string? text, string? voice, double? speed, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4000) return Reply.Error(400, "no text to say");
        var (wav, problem) = await _voice.RenderAsync(text, voice, speed, ct).ConfigureAwait(false);
        return wav is null ? Reply.Error(503, problem ?? "the voice made no sound") : new Reply(200, "audio/wav", wav);
    }

    // ------------------------------------------------------------ the server's own command line (jarvis …)

    private async Task<Reply> LocalAsync(HttpRequestHead request, IPAddress remote, JsonObject? json, Func<string, string?> s, CancellationToken ct)
    {
        var given = request.Headers.GetValueOrDefault(ControlHeader, "");
        if (!IPAddress.IsLoopback(remote) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_controlKey)))
            return Reply.Error(403, "only the server's own command line can do that");
        switch (request.Method, request.Path)
        {
            case ("GET", "/local/status"):
                var status = await PublicStatusAsync(ct).ConfigureAwait(false);
                status["addresses"] = new JsonArray(Doors().Select(a => (JsonNode)a).ToArray());
                status["port"] = _config.Link.Port;
                status["devices"] = new JsonArray(_devices.All.Select(d => (JsonNode)new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["kind"] = d.Kind }).ToArray());
                status["computers"] = new JsonArray([new JsonObject { ["name"] = "Server 2", ["state"] = "JARVIS runs here", ["device"] = "" }, .. _hub.Book.All.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["state"] = _hub.Away(c.Id) is { } why ? why : "connected", ["device"] = c.Desk })]);
                status["voice_only"] = _voiceOnly.Active ? $"on ({_voiceOnly.Print.Samples} recordings)" : "not recorded";
                status["last"] = PhoneState()["last"]!.DeepClone();
                return Reply.Json(200, status);
            case ("GET", "/local/servers"):
                var read = await Task.WhenAll(_registry.All.Select(d => _monitor.ReadAsync(d, ct))).ConfigureAwait(false);
                return Reply.Json(200, new JsonObject
                {
                    ["devices"] = new JsonArray(read.Select(a => (JsonNode)new JsonObject
                    {
                        ["id"] = a.Device.Id, ["name"] = a.Device.Name, ["problem"] = a.Problem, ["reading"] = System.Text.Json.JsonSerializer.SerializeToNode(a.Reading),
                    }).ToArray()),
                });
            case ("GET", "/local/automations"):
                return Reply.Json(200, new JsonObject
                {
                    ["n8n"] = _automations.N8nUrl, ["key"] = ServerPaths.N8nKey(_paths) is not null,
                    ["workflows"] = new JsonArray(_automations.Workflows.Select(w => (JsonNode)new JsonObject
                    {
                        ["id"] = w.Id, ["description"] = w.Description, ["permission"] = w.Permission, ["enabled"] = w.Enabled,
                        ["parameters"] = string.Join(", ", w.Parameters.Select(p => $"{p.Name} ({p.Type}{(p.Required ? "" : ", optional")})")),
                        ["phrases"] = string.Join(" | ", w.Id == AutomationRegistry.CheckId ? w.Phrases.Prepend("check your automation system") : w.Phrases),
                    }).ToArray()),
                });
            case ("GET", "/local/alerts"):
                var at = DateTime.Now;
                return Reply.Json(200, new JsonObject
                {
                    ["last_round"] = _watcher.LastRound?.ToString("H:mm:ss", System.Globalization.CultureInfo.InvariantCulture), ["delivery"] = _watcher.Delivery(at),
                    ["phones"] = new JsonArray(_push.Targets.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["name"] = t.Name, ["since"] = t.Added.ToString("d MMM H:mm", System.Globalization.CultureInfo.InvariantCulture) }).ToArray()),
                    ["incidents"] = new JsonArray(_incidents.All.OrderByDescending(i => i.Open).ThenByDescending(i => i.Started).Take(20).Select(i => (JsonNode)$"{(i.Open ? "OPEN" : "over"),-4} {i.Started:dd/MM HH:mm} {i.Level,-8} {Telling.Title(i, _registry.Find(i.Device)?.Name ?? i.Device)}. {i.Why}").ToArray()),
                    ["notices"] = new JsonArray(_incidents.Notices.TakeLast(10).Select(n => (JsonNode)$"{n.Made:dd/MM HH:mm} {(n.Arrived is not null ? "arrived" : n.Sent is not null ? "sent" : $"not sent ({n.Problem})")}: {n.Title}").ToArray()),
                });
            case ("POST", "/local/alerts/test"):
                var test = await _watcher.TestAsync(ct).ConfigureAwait(false);
                for (var i = 0; i < 20 && test is { Sent: not null, Arrived: null }; i++) await Task.Delay(500, ct).ConfigureAwait(false);
                return Reply.Json(200, new JsonObject { ["sent"] = test.Sent is not null, ["arrived"] = test.Arrived is not null, ["problem"] = test.Problem });
            case ("POST", "/local/alerts/forget"):
                return Reply.Json(200, new JsonObject { ["forgotten"] = s("id") is { Length: > 0 } phone && _push.Remove(t => t.Id == phone) });
            case ("POST", "/local/connect"):
                var refused = s("kind") switch
                {
                    "google" => await _accounts.ConnectGoogleAsync(s("id") ?? "", s("secret") ?? "", s("refresh") ?? "", ct).ConfigureAwait(false),
                    "canvas" => await _accounts.ConnectCanvasAsync(s("link") ?? "", ct).ConfigureAwait(false),
                    _ => "google or canvas?",
                };
                return Reply.Json(refused is null ? 200 : 400, new JsonObject { ["problem"] = refused });
            case ("POST", "/local/disconnect"):
                if (s("kind") is not ("google" or "canvas")) return Reply.Error(400, "google or canvas?");
                await _accounts.DisconnectAsync(s("kind")!).ConfigureAwait(false);
                return Reply.Json(200, new JsonObject());
            case ("POST", "/local/pair" or "/local/pair-agent"):
                var code = (request.Path == "/local/pair" ? _pairing : _agentPairing).NewCode(DateTime.UtcNow);
                Log.Write("Pairing code made (good for 3 minutes, one device).");
                return Reply.Json(200, new JsonObject
                {
                    ["code"] = code, ["seconds"] = (int)PhonePairing.Lifetime.TotalSeconds, ["port"] = _config.Link.Port,
                    ["addresses"] = new JsonArray(Doors().Select(a => (JsonNode)a).ToArray()),
                });
            case ("POST", "/local/ask"):
                var text = s("text")?.Trim();
                if (string.IsNullOrEmpty(text)) return Reply.Error(400, "nothing to ask");
                var speak = json?["speak"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) && sb;
                var result = await _brain.HandleAsync(text, json?["check"]?.GetValue<bool>() == true ? From.Check : From.Console, speak, ct).ConfigureAwait(false);
                return Reply.Json(200, new JsonObject { ["act"] = result.Act.ToString(), ["reply"] = result.Reply, ["problem"] = result.Problem });
            case ("POST", "/local/say"):
                var say = s("text");
                if (string.IsNullOrWhiteSpace(say)) return Reply.Error(400, "nothing to say");
                var voiceProblem = await _voice.SayAsync(say, ct).ConfigureAwait(false);
                return Reply.Json(voiceProblem is null ? 200 : 503, new JsonObject { ["ok"] = voiceProblem is null, ["problem"] = voiceProblem });
            case ("POST", "/local/pair-pc"):
                var address = s("address")?.Trim() ?? "";
                var port = json?["port"] is JsonValue pv && pv.TryGetValue<int>(out var p) ? p : _config.Pc.PhonePort;
                var pairProblem = await _pc.PairAsync(address, port, s("code") ?? "", ct).ConfigureAwait(false);
                if (pairProblem is null) Log.Write($"PC link: paired with {_pc.PcName} at {address}.");
                return Reply.Json(pairProblem is null ? 200 : 400, new JsonObject { ["ok"] = pairProblem is null, ["problem"] = pairProblem, ["pc"] = _pc.PcName });
            case ("POST", "/local/listen"):
                var mode = s("mode");
                if (mode == "") mode = _config.Listen.Mode == "off" ? "addressed" : _config.Listen.Mode; // unmute: as it was
                if (mode is not ("wake" or "addressed" or "name" or "off")) return Reply.Error(400, "mode must be wake, addressed, name or off");
                _brain.ListenMode = mode;
                if (mode != "off") StartMic();
                else StopMic(); // muted means the mic is closed, not just ignored
                Log.Write(mode == "off" ? "Muted: the room mic is ignored until unmuted." : $"Listening again ({mode}).");
                return Reply.Json(200, new JsonObject { ["mode"] = mode });
            case ("POST", "/local/tv"):
                return Reply.Json(200, await TvAsync(s("what") ?? "", s("value") ?? "", ct).ConfigureAwait(false));
            case ("POST", "/local/room"):
                return Reply.Json(200, s("what") is { Length: > 0 } what ? await ChangeRoomAsync(what, s("value") ?? "", ct).ConfigureAwait(false) : await RoomAsync(ct).ConfigureAwait(false));
            case ("POST", "/local/enroll"):
                if (_voiceOnly.MissingFiles() is { } missing) return Reply.Json(503, new JsonObject { ["problem"] = missing });
                StartMic();
                var seconds = Math.Clamp(json?["seconds"] is JsonValue secs && secs.TryGetValue<int>(out var n) ? n : 6, 3, 15);
                var audio = await _loop!.CaptureAsync(TimeSpan.FromSeconds(seconds)).WaitAsync(TimeSpan.FromSeconds(seconds + 10), ct).ConfigureAwait(false);
                var (samples, enrollProblem) = await _voiceOnly.EnrollAsync(audio, MicStream.SampleRate).ConfigureAwait(false);
                return Reply.Json(enrollProblem is null ? 200 : 400, new JsonObject { ["samples"] = samples, ["ready"] = _voiceOnly.Print.Ready, ["problem"] = enrollProblem });
            case ("POST", "/local/forget"):
                var id = s("id") ?? "";
                _far.Forget(id);
                var known = _devices.Find(id) is not null;
                _hub.Forgotten(id);
                _devices.Forget(id);
                return Reply.Json(200, new JsonObject { ["forgotten"] = known });
            default:
                return Reply.Error(404, "not found");
        }
    }

    public void Dispose()
    {
        _link?.Dispose();
        _tvs.Dispose();
        _apns.Dispose();
        _alerts.Dispose();
        _assistant.Dispose();
        _watcher.Dispose();
        _push.Dispose();
        _loop?.Dispose();
        _voice.Dispose();
        _voiceOnly.Dispose();
        _whisper.Dispose();
        _live.Dispose();
        _video.Dispose();
        _pictures.Dispose();
        _sight.Dispose();
        _eyes.Dispose();
        _near.Dispose();
        _ollama.Dispose();
        _n8n.Dispose();
        _accounts.Dispose();
    }
}
