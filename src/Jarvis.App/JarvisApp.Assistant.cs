using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Model;
using Jarvis.Core.Modes;
using Jarvis.Core.Schedule;
using Jarvis.Core.Speech;
using Jarvis.Core.Tools;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// The daily-helper layer: daily reminders, watches, the morning briefing, the health check, and learning
/// from the logs. None of it acts on an app or file; it only speaks, and it asks before learning anything.
/// </summary>
internal sealed partial class JarvisApp
{
    private Routines? _routines;
    private Learned? _learned;
    private IReadOnlyDictionary<string, string>? _fixes;
    private IReadOnlyList<string> _configProblems = [];
    private readonly HttpClient _web = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private bool _startupChecked;
    private DateTime _nextBriefingCheck;
    private int _briefingBusy, _watchBusy, _doctorBusy;
    private readonly AlertGate _watchAlerts = new(2, TimeSpan.FromMinutes(15));
    private readonly AlertGate _diskAlerts = new(2, TimeSpan.FromHours(6));
    private IReadOnlyList<HealthCheck> _lastHealth = [];

    private static readonly string[] SiteNames =
        ["ChatGPT", "YouTube", "GitHub", "Gmail", "Google", "Claude", "Netflix", "Reddit", "Amazon", "WhatsApp", "Outlook", "Twitch", "Instagram", "Facebook", "Canvas", "Discord", "Spotify", "Steam"];

    /// <summary>Speech corrections: the config's plus the ones the owner said yes to.</summary>
    private IReadOnlyDictionary<string, string> Fixes => _fixes ??= _learned?.MergedWith(_config.Speech.Corrections) ?? _config.Speech.Corrections;

    private void InitAssistant()
    {
        _routines = new Routines(Path.Combine(_paths.Data, "routines.json"));
        _routines.Load();
        _learned = new Learned(Path.Combine(_paths.Data, "learned.json"));
        _learned.Load();
        _lessons = new Jarvis.Core.Learning.Lessons(Path.Combine(_paths.Data, "lessons.json"));
        _lessons.Load();
        _log.Write($"Lessons: {_lessons.Count} taught by correction.");
        if (Environment.GetCommandLineArgs().Contains("--doctor")) RequestDoctorReport();
        _log.Write($"Routines: {_routines.Reminders.Count} daily reminder(s), {_routines.Watches.Count} watch(es). " +
                   $"Learned: {_learned.Corrections.Count} correction(s), {_learned.ShortcutCount} phrase(s); {_learned.Pending.Count} suggestion(s) waiting.");
    }

    private string DoctorRequestFile => Path.Combine(_paths.Data, "run-doctor");

    /// <summary>"JARVIS.exe --doctor", or the tray item: run the check and open the report.</summary>
    private void RequestDoctorReport()
    {
        try
        {
            Directory.CreateDirectory(_paths.Data);
            File.WriteAllText(DoctorRequestFile, DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
        }
    }

    // ------------------------------------------------------------ tools

    private void RegisterAssistantTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("briefing", "Salem's briefing: date and time, weather, today's calendar, new email, reminders, and anything wrong with the PC.",
            [], Risk.Read, async (_, ct) =>
            {
                var (text, card) = await ComposeBriefingAsync(ct).ConfigureAwait(false);
                _routines!.MarkBriefed(DateTime.Now);
                ShowCard(card, 20);
                return ToolResult.Done(text, text);
            }, QuickAction: true));

        r.Add(new ToolSpec("doctor", "Check that every part of JARVIS works (mic, speech, voice, Ollama and models, Brave extension, folders, disk) and say how to fix what doesn't.",
            [], Risk.Read, async (_, ct) =>
            {
                var checks = await RunHealthChecksAsync(ct).ConfigureAwait(false);
                var report = WriteDoctorReport(checks);
                return ToolResult.Done(Doctor.Report(checks, DateTime.Now) + (report is null ? "" : $"\nSaved to {report}."), Doctor.Spoken(checks));
            }, QuickAction: true));

        r.Add(new ToolSpec("daily_reminder", "A reminder that repeats: every day, on weekdays or at weekends, at a clock time (\"every weekday at 8 am remind me to stretch\").",
            [
                new ToolParam("time", "string", "The time as said, e.g. \"8 am\", \"21:30\"."),
                new ToolParam("label", "string", "What to remind him about, in his words."),
                new ToolParam("days", "string", "Which days.", Choices: ["every", "weekdays", "weekends"], Required: false),
            ], Risk.Change, (a, _) =>
            {
                var at = ClockTime.Next(a.Text("time") ?? "", DateTime.Now);
                if (at is null) return Task.FromResult(ToolResult.Fail($"I couldn't read \"{a.Text("time")}\" as a time."));
                var days = a.Text("days") is "weekdays" or "weekends" ? a.Text("days")! : "every";
                var r = _routines!.AddReminder(a.Text("label") ?? "your reminder", at.Value.Hour, at.Value.Minute, days, DateTime.Now);
                var say = $"{Capital(r.When)}, I'll remind you to {Yours(r.Label)}.";
                return Task.FromResult(ToolResult.Done($"Daily reminder \"{r.Label}\" {r.When}.", say));
            }, QuickAction: true));

        r.Add(new ToolSpec("watch", "Keep an eye on something and speak up when it crosses a limit: an app's memory (GB), total memory (percent), or a drive's free space (GB).",
            [
                new ToolParam("kind", "string", "What to watch.", Choices: ["app", "ram", "disk"]),
                new ToolParam("target", "string", "The app name (kind app) or drive letter (kind disk).", Required: false),
                new ToolParam("limit", "number", "GB for app and disk, percent for ram."),
            ], Risk.Change, (a, _) =>
            {
                var kind = a.Text("kind") ?? "";
                var target = a.Text("target")?.Trim();
                var limit = a.Number("limit") ?? 0;
                if (limit <= 0) return Task.FromResult(ToolResult.Fail("Tell me the limit, like 3 gigabytes or 85 percent."));
                if (kind is "app" or "disk" && string.IsNullOrWhiteSpace(target)) return Task.FromResult(ToolResult.Fail($"Which {(kind == "app" ? "app" : "drive")}?"));
                if (kind == "disk") target = target![..1].ToUpperInvariant();
                if (kind == "ram" && limit > 100) return Task.FromResult(ToolResult.Fail("Memory is a percentage; say a number up to 100."));
                if (kind is not ("app" or "ram" or "disk")) return Task.FromResult(ToolResult.Fail("I can watch an app's memory, total memory, or a drive's free space."));
                var w = _routines!.AddWatch(new Watch(kind, kind == "ram" ? null : target, limit, kind == "ram" ? "memory" : kind == "disk" ? $"{target} drive" : target!));
                return Task.FromResult(ToolResult.Done($"Watching: {w.Describe()}.", $"I'll tell you if {Watching(w)}."));
            }, QuickAction: true));

        r.Add(new ToolSpec("routines", "List the daily reminders and the things JARVIS is watching.", [], Risk.Read, (_, _) =>
        {
            var reminders = _routines!.Reminders;
            var watches = _routines.Watches;
            if (reminders.Count + watches.Count == 0)
                return Task.FromResult(ToolResult.Done("No daily reminders or watches.", "Nothing yet. Try \"remind me every day at 9 pm to…\" or \"warn me if Brave goes over 3 gigabytes\"."));
            var parts = reminders.Select(x => $"{x.Label}, {x.When}").Concat(watches.Select(w => $"watching {w.Describe()}")).ToList();
            ShowList("Routines · say \"stop watching Brave\"", parts);
            return Task.FromResult(ToolResult.Done(string.Join("\n", parts), string.Join(". ", parts.Take(6)) + "."));
        }));

        r.Add(new ToolSpec("remove_routine", "Stop a daily reminder or a watch, by its words (\"medicine\", \"Brave\"), or \"all\".",
            [new ToolParam("which", "string", "Words from it, or \"all\".")], Risk.Change, (a, _) =>
            {
                var (reminders, watches) = _routines!.Remove(a.Text("which") ?? "");
                var gone = reminders.Select(x => x.Label).Concat(watches.Select(w => w.Describe())).ToList();
                return Task.FromResult(gone.Count == 0
                    ? ToolResult.Fail($"I don't have a daily reminder or watch about \"{a.Text("which")}\".")
                    : ToolResult.Done($"Removed: {string.Join("; ", gone)}.", gone.Count == 1 ? "Done, that's off." : $"Done, {gone.Count} removed."));
            }, QuickAction: true));

        r.Add(new ToolSpec("learning_review", "Go through what JARVIS noticed in his logs and could learn (misheard names, phrases that needed the slow model).",
            [], Risk.Read, async (_, ct) =>
            {
                if (_learned!.Pending.Count == 0) await LearnFromLogsAsync(ct).ConfigureAwait(false);
                var pending = _learned.Pending;
                if (pending.Count == 0) return ToolResult.Done("Nothing new to learn.", "Nothing new to learn right now. Everything I tried lately worked the first time, or I've already learned it.");
                var lines = pending.Select((s, i) => $"{i + 1}. {s.Describe()}").ToList();
                ShowList("I could learn · say \"learn number 2\"", pending.Select(s => s.Short()), 60);
                var say = $"I noticed {(pending.Count == 1 ? "one thing" : $"{pending.Count} things")}. " + string.Join(" ", lines.Take(4)) +
                          (pending.Count > 4 ? $" And {pending.Count - 4} more in the HUD log." : "") +
                          " Say \"learn them\", \"learn number one\", or \"don't learn them\".";
                return ToolResult.Done(string.Join("\n", lines), say);
            }));

        r.Add(new ToolSpec("learning_accept", "Learn the suggestions Salem agreed to: \"all\" or their numbers.",
            [new ToolParam("which", "string", "\"all\" or numbers, e.g. \"1 and 3\".")], Risk.Change, (a, _) =>
            {
                var learned = _learned!.Accept(a.Text("which") ?? "all");
                _fixes = null;
                if (learned.Count == 0) return Task.FromResult(ToolResult.Fail("There's nothing waiting with that number. Say \"what have you learned\" to hear the list."));
                _log.Write($"Learned (Salem said yes): {string.Join("; ", learned.Select(s => s.Describe()))}");
                return Task.FromResult(ToolResult.Done($"Learned {learned.Count}.", learned.Count == 1 ? "Learned. It'll work straight away from now on." : $"Learned all {learned.Count}."));
            }, QuickAction: true));

        r.Add(new ToolSpec("learning_reject", "Turn down suggestions (they won't be suggested again): \"all\" or their numbers.",
            [new ToolParam("which", "string", "\"all\" or numbers.")], Risk.Change, (a, _) =>
            {
                var turned = _learned!.Reject(a.Text("which") ?? "all");
                return Task.FromResult(turned.Count == 0 ? ToolResult.Fail("There's nothing waiting with that number.")
                    : ToolResult.Done($"Turned down {turned.Count}.", "Okay, I won't learn " + (turned.Count == 1 ? "that one." : "those.")));
            }, QuickAction: true));

        r.Add(new ToolSpec("learning_forget", "Forget a correction or phrase JARVIS learned earlier (\"forget chirgbt\").",
            [new ToolParam("heard", "string", "The word or phrase as he hears it.")], Risk.Change, (a, _) =>
            {
                var ok = _learned!.Forget(a.Text("heard") ?? "");
                _fixes = null;
                return Task.FromResult(ok ? ToolResult.Done("Forgotten.", "Forgotten.") : ToolResult.Fail($"I hadn't learned \"{a.Text("heard")}\"."));
            }, QuickAction: true));

        RegisterGoogleTools(r);
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"take my medicine" → "take your medicine", for saying it back.</summary>
    private static string Yours(string s) =>
        Regex.Replace(Regex.Replace(s, @"\bmy\b", "your", RegexOptions.IgnoreCase), @"\bme\b", "you", RegexOptions.IgnoreCase);

    private static string Watching(Watch w) => w.Kind switch
    {
        "app" => $"{w.Target} goes over {Routines.Number(w.Limit)} gigabytes",
        "ram" => $"memory goes over {Routines.Number(w.Limit)} percent",
        _ => $"your {w.Target} drive drops below {Routines.Number(w.Limit)} gigabytes free",
    };

    // ------------------------------------------------------------ the tick (every second)

    private void AssistantTick()
    {
        if (_routines is null) return;
        if (!_startupChecked && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(25))
        {
            _startupChecked = true;
            _ = Task.Run(StartupChecksAsync);
        }
        if (File.Exists(DoctorRequestFile) && Interlocked.CompareExchange(ref _doctorBusy, 0, 0) == 0)
        {
            try { File.Delete(DoctorRequestFile); } catch (IOException) { }
            _ = Task.Run(async () =>
            {
                var report = WriteDoctorReport(await RunHealthChecksAsync(CancellationToken.None).ConfigureAwait(false));
                if (report is not null) ShellExecuteW(IntPtr.Zero, "open", report, null, null, 1);
            });
        }
        if (_busy || _ptt.State != Jarvis.Core.Input.PttState.Idle) return;

        var due = _routines.TakeDue(DateTime.Now);
        if (due.Count > 0)
        {
            var say = due.Count == 1 ? $"Salem, it's time to {Yours(due[0].Label)}." : $"Salem, reminders: {string.Join(", and ", due.Select(d => Yours(d.Label)))}.";
            _log.Write($"Daily reminder: {string.Join(", ", due.Select(d => d.Label))}.");
            SpeakAside(say, chime: true, new Jarvis.Core.Hud.IslandCard("Reminder", string.Join(", ", due.Select(d => Capital(d.Label))), []));
            return;
        }
        MaybeBrief();
    }

    private void MaybeBrief()
    {
        if (!_config.Briefing.Auto || DateTime.UtcNow < _nextBriefingCheck) return;
        _nextBriefingCheck = DateTime.UtcNow.AddSeconds(20);
        if (!TimeSpan.TryParse(_config.Briefing.After, CultureInfo.InvariantCulture, out var after)) after = TimeSpan.FromHours(6);
        if (!TimeSpan.TryParse(_config.Briefing.Until, CultureInfo.InvariantCulture, out var until)) until = TimeSpan.FromHours(12);
        var blocked = _mode is PerformanceMode.Gaming or PerformanceMode.Standby || _modes.CallApp is not null || _voice.IsSpeaking
                      || DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(90);
        if (!Briefing.ShouldAutoRun(DateTime.Now, _routines!.BriefedToday(DateTime.Now), after, until, IdleTime(), blocked)) return;
        if (Interlocked.Exchange(ref _briefingBusy, 1) == 1) return;
        _routines.MarkBriefed(DateTime.Now);
        _ = Task.Run(async () =>
        {
            try
            {
                var (text, card) = await ComposeBriefingAsync(CancellationToken.None).ConfigureAwait(false);
                _log.Write($"Morning briefing: {text}");
                await OnUi(() =>
                {
                    if (!_busy && _ptt.State == Jarvis.Core.Input.PttState.Idle) { SpeakAside(text, chime: true); ShowCard(card, 20); }
                    return true;
                }).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _briefingBusy, 0);
            }
        });
    }

    /// <summary>How long since the last key press or mouse move (Windows' own counter; read-only).</summary>
    private static TimeSpan IdleTime()
    {
        var info = new AssistantNative.LastInput { Size = (uint)Marshal.SizeOf<AssistantNative.LastInput>() };
        if (!AssistantNative.GetLastInputInfo(ref info)) return TimeSpan.MaxValue;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }

    private async Task StartupChecksAsync()
    {
        try
        {
            var checks = await RunHealthChecksAsync(CancellationToken.None).ConfigureAwait(false);
            WriteDoctorReport(checks);
            _log.Write($"Health check at startup: {Doctor.Summary(checks)}");
            if (Doctor.StartupLine(checks) is { } line)
            {
                var problem = checks.First(c => c.Status == CheckStatus.Fail);
                var card = new Jarvis.Core.Hud.IslandCard("Heads up", problem.Detail, ["\"run a check\""], "warn");
                await OnUi(() => { if (_mode != PerformanceMode.Gaming) SpeakAside(line, chime: false, card); return true; }).ConfigureAwait(false);
            }
            if (_config.Learning.Enabled) await LearnFromLogsAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _log.Write($"Startup checks stopped: {ex.Message}");
        }
    }

    // ------------------------------------------------------------ the Brave extension is older than the one in the folder

    private string? _shippedExtension;
    private bool _extensionWarned;

    /// <summary>The version in browser-extension\manifest.json (what setup-browser installs).</summary>
    private string ShippedExtensionVersion()
    {
        if (_shippedExtension is not null) return _shippedExtension;
        try
        {
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_paths.Root, "browser-extension", "manifest.json")));
            _shippedExtension = manifest?["version"]?.GetValue<string>() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _shippedExtension = "";
        }
        return _shippedExtension;
    }

    private bool ExtensionOutdated() => _browser is { Connected: true } b && Doctor.OlderVersion(b.ExtensionVersion, ShippedExtensionVersion());

    /// <summary>Once per run, as soon as Brave connects with an old extension: a card that says how to update it.</summary>
    private void CheckExtensionVersion()
    {
        if (_extensionWarned || _busy || _mode == PerformanceMode.Gaming || !ExtensionOutdated()) return;
        _extensionWarned = true;
        var have = _browser!.ExtensionVersion.Length > 0 ? _browser.ExtensionVersion : "old";
        _log.Write($"Brave extension is {have}; {ShippedExtensionVersion()} is ready in the folder.");
        var card = new Jarvis.Core.Hud.IslandCard("Brave extension needs updating", $"Installed {have}, ready {ShippedExtensionVersion()}. Run setup-browser, then reload it in brave://extensions",
            ["scripts\\setup-browser.ps1"], "warn");
        ShowCard(card, 30);
    }

    // ------------------------------------------------------------ watches (every few seconds)

    private void CheckWatches()
    {
        if (_routines is null || _routines.Watches.Count == 0 || _handsOffFor is not null || Interlocked.Exchange(ref _watchBusy, 1) == 1) return;
        var quiet = _busy || _ptt.State != Jarvis.Core.Input.PttState.Idle || _mode == PerformanceMode.Gaming || _voice.IsSpeaking;
        var watches = _routines.Watches;
        _ = Task.Run(() =>
        {
            try
            {
                var now = DateTime.UtcNow;
                List<(string Name, double Mb)>? top = null;
                foreach (var w in watches)
                {
                    string? say = null;
                    string? cardLine = null;
                    switch (w.Kind)
                    {
                        case "app":
                            top ??= Jarvis.App.Tools.SystemTools.TopMemory(60);
                            var key = AppNames.Normalize(w.Target);
                            var gb = top.Where(p => AppNames.Normalize(p.Name) is var n && n.Length > 0 && (n.Contains(key, StringComparison.Ordinal) || key.Contains(n, StringComparison.Ordinal)))
                                .Sum(p => p.Mb) / 1024;
                            if (_watchAlerts.Check("watch:app:" + key, gb > w.Limit, now, quiet))
                            {
                                say = $"{w.Target} is using {gb:0.#} gigabytes, over your {Routines.Number(w.Limit)} gigabyte limit.";
                                cardLine = $"{w.Target} is using {gb:0.#} GB (limit {Routines.Number(w.Limit)} GB)";
                            }
                            break;
                        case "ram":
                            var (_, _, load) = Jarvis.App.Tools.SystemTools.Memory();
                            if (_watchAlerts.Check("watch:ram", load >= w.Limit, now, quiet))
                            {
                                say = $"Memory is at {load} percent.";
                                cardLine = $"Memory at {load}% (limit {Routines.Number(w.Limit)}%)";
                            }
                            break;
                        case "disk":
                            var drive = new DriveInfo(w.Target + ":\\");
                            if (!drive.IsReady) break;
                            var free = drive.AvailableFreeSpace / 1073741824.0;
                            if (_diskAlerts.Check("watch:disk:" + w.Target, free < w.Limit, now, quiet))
                            {
                                say = $"Your {w.Target} drive is down to {free:0} gigabytes free.";
                                cardLine = $"{w.Target} drive: {free:0} GB free (limit {Routines.Number(w.Limit)} GB)";
                            }
                            break;
                    }
                    if (say is null) continue;
                    _log.Write($"Watch: {say}");
                    var watchCard = new Jarvis.Core.Hud.IslandCard("Watch", cardLine ?? say, [], "warn");
                    _ = OnUi(() => { SpeakAside(say, chime: true, watchCard); return true; });
                    break; // one at a time
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                _log.Write($"Watch check: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _watchBusy, 0);
            }
        });
    }

    // ------------------------------------------------------------ briefing

    private async Task<(string Text, Jarvis.Core.Hud.IslandCard Card)> ComposeBriefingAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var now = DateTime.Now;

        var weather = WeatherAsync(limit.Token);
        var events = GoogleReady ? CalendarEventsAsync(now, limit.Token) : Task.FromResult<IReadOnlyList<CalendarEvent>?>(null);
        var mail = GoogleReady ? UnreadMailAsync(5, limit.Token) : Task.FromResult<(IReadOnlyList<MailItem> Items, int Count)?>(null);
        await Task.WhenAll(weather, events, mail).ConfigureAwait(false);

        var warnings = _lastHealth.Where(c => c.Status == CheckStatus.Fail).Select(c => c.Detail.TrimEnd('.') + ".").Take(2).ToList();
        try
        {
            var system = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            var freeGb = system.AvailableFreeSpace / 1073741824.0;
            if (freeGb < 15) warnings.Add($"Your {system.Name.TrimEnd('\\', ':')} drive is down to {freeGb:0} gigabytes free.");
        }
        catch (IOException)
        {
        }

        var unread = mail.Result;
        var facts = new BriefFacts(
            now,
            weather.Result.Sentence,
            events.Result,
            unread?.Items is { } items ? (unread.Value.Count > items.Count ? items.Concat(Enumerable.Repeat(new MailItem("", ""), unread.Value.Count - items.Count)).ToList() : items) : null,
            _routines!.LaterToday(now),
            _timers.List().Select(t => (t.DueUtc.ToLocalTime(), t.Label)).ToList(),
            warnings,
            _learned?.Pending.Count ?? 0);
        return (Briefing.Compose(facts), Briefing.Card(facts, weather.Result.Short));
    }

    private async Task<(string? Sentence, string? Short)> WeatherAsync(CancellationToken ct)
    {
        if (_config.Briefing.Latitude is not { } lat || _config.Briefing.Longitude is not { } lon) return (null, null);
        try
        {
            var json = await _web.GetStringAsync(Weather.Url(lat, lon, _config.Briefing.TemperatureUnit), ct).ConfigureAwait(false);
            return (Weather.Sentence(json), Weather.Short(json));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.Write($"Weather: {ex.Message}");
            return (null, null);
        }
    }

    // ------------------------------------------------------------ health check

    private async Task<IReadOnlyList<HealthCheck>> RunHealthChecksAsync(CancellationToken ct)
    {
        Interlocked.Exchange(ref _doctorBusy, 1);
        try
        {
            var checks = new List<HealthCheck>();
            HealthCheck File_(string name, string path, string missing, string fix, CheckStatus status = CheckStatus.Fail) =>
                File.Exists(_paths.Resolve(path)) ? new HealthCheck(name, CheckStatus.Ok, "found") : new HealthCheck(name, status, missing, fix);

            var mics = Microphone.DeviceNames();
            var wanted = _config.Audio.MicrophoneName;
            checks.Add(mics.Count == 0
                ? new HealthCheck("Microphone", CheckStatus.Fail, "No microphone is connected", "Plug in your headset, or pick it in Windows sound settings")
                : wanted.Length > 0 && !mics.Any(m => m.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                    ? new HealthCheck("Microphone", CheckStatus.Warn, $"The microphone \"{wanted}\" isn't connected, so the Windows default is used", "Plug in your headset")
                    : new HealthCheck("Microphone", CheckStatus.Ok, wanted.Length > 0 ? mics.First(m => m.Contains(wanted, StringComparison.OrdinalIgnoreCase)) : "Windows default"));

            checks.Add(File_("Speech to text program", _config.Speech.ServerExe, "Whisper's program is missing", "Run Setup JARVIS.cmd again"));
            checks.Add(File_("Speech to text model", _config.Speech.Model, "Whisper's model file is missing", "Run Setup JARVIS.cmd again"));

            var kokoro = _paths.Resolve(_config.Voice.KokoroFolder);
            var hasKokoro = File.Exists(Path.Combine(kokoro, "model.onnx")) || File.Exists(Path.Combine(kokoro, "model.int8.onnx"));
            var hasPiper = File.Exists(_paths.Resolve(_config.Voice.EngineExe)) && _config.Voice.Voices.Any(v => File.Exists(_paths.Resolve(v)));
            checks.Add(hasKokoro ? new HealthCheck("Voice", CheckStatus.Ok, "Kokoro")
                : hasPiper ? new HealthCheck("Voice", CheckStatus.Warn, "Kokoro's voice files are missing, so the Piper voice is used", "Run Setup JARVIS.cmd again")
                : new HealthCheck("Voice", CheckStatus.Fail, "No voice is installed, so I can't speak", "Run Setup JARVIS.cmd again"));

            if (_config.MiniHud.Enabled)
                checks.Add(_companion is { Wanted: false }
                    ? new HealthCheck("Mini HUD", CheckStatus.Warn, "The mini HUD is hidden (a right-click hides it)", "Tray menu > Mini HUD brings it back")
                    : new HealthCheck("Mini HUD", CheckStatus.Ok, "the small dot on the top edge of the screen"));

            // Installed but not working (11 Dec, friends' PCs: only push-to-talk worked and the HUD's mic meter stood
            // still, while the check said all was fine): a failure, so it's said out loud at startup with the reason.
            if (_config.WakeWord.Enabled && _wakeProblem is { } wakeProblem)
                checks.Add(new HealthCheck("Wake word", CheckStatus.Fail, $"\"Jarvis\" doesn't work on this PC, so only {_key.DisplayName} starts me: {wakeProblem}",
                    "Run Setup JARVIS.cmd again, then restart JARVIS"));
            else if (_config.WakeWord.Enabled)
                checks.Add(Directory.Exists(_paths.Resolve(_config.WakeWord.ModelFolder)) && Directory.EnumerateFiles(_paths.Resolve(_config.WakeWord.ModelFolder)).Any()
                    ? new HealthCheck("Wake word", CheckStatus.Ok, _wake.Running ? "listening for \"Jarvis\"" : "installed (paused right now)")
                    : new HealthCheck("Wake word", CheckStatus.Warn, "The wake word model is missing, so only Mouse 5 starts me", "Run Setup JARVIS.cmd again"));

            var installed = await new OllamaServer(_http).InstalledAsync(ct).ConfigureAwait(false);
            if (installed is null)
            {
                checks.Add(new HealthCheck("Ollama", CheckStatus.Fail, "Ollama isn't running, so I can only do quick commands", "Start Ollama from the Start menu"));
            }
            else
            {
                checks.Add(new HealthCheck("Ollama", CheckStatus.Ok, $"running, {installed.Count} model(s)"));
                checks.Add(installed.Contains(_config.Model.Name, StringComparer.OrdinalIgnoreCase)
                    ? new HealthCheck("Chat model", CheckStatus.Ok, _config.Model.Name)
                    : new HealthCheck("Chat model", CheckStatus.Fail, $"The chat model {_config.Model.Name} isn't installed", $"Run: ollama pull {_config.Model.Name}"));
                checks.Add(installed.Contains(_config.Model.VisionModel, StringComparer.OrdinalIgnoreCase)
                    ? new HealthCheck("Vision model", CheckStatus.Ok, _config.Model.VisionModel)
                    : new HealthCheck("Vision model", CheckStatus.Warn, $"The vision model {_config.Model.VisionModel} isn't installed, so I can't read the screen", $"Run: ollama pull {_config.Model.VisionModel}"));
            }

            checks.Add(_browser is { Connected: true } && ExtensionOutdated() ? new HealthCheck("Brave extension", CheckStatus.Warn,
                    $"The Brave extension in Brave is {(_browser.ExtensionVersion.Length > 0 ? _browser.ExtensionVersion : "an old version")}, but {ShippedExtensionVersion()} is ready, so newer page commands won't work",
                    "Run scripts\\setup-browser.ps1, then press reload on JARVIS Tab Control in brave://extensions")
                : _browser is { Connected: true, ExtensionProtocol: >= 14 } ? new HealthCheck("Brave extension", CheckStatus.Ok, $"connected (version {_browser.ExtensionVersion}, protocol {_browser.ExtensionProtocol})")
                : _browser is { Connected: true } ? new HealthCheck("Brave extension", CheckStatus.Warn, "The Brave extension is out of date, so reading or typing into pages may not work", "Run scripts\\setup-browser.ps1, then reload JARVIS Tab Control in brave://extensions")
                : new HealthCheck("Brave extension", CheckStatus.Warn, "Brave isn't connected, so tab and page commands won't work", "Open Brave; if it's open, run scripts\\setup-browser.ps1 and reload the extension"));

            var pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots", "JARVIS");
            checks.Add(CanWrite(pictures) ? new HealthCheck("Screenshot folder", CheckStatus.Ok, pictures)
                : new HealthCheck("Screenshot folder", CheckStatus.Warn, "Windows blocks Pictures, so screenshots are saved in data\\screenshots instead",
                    "In Windows Security, Ransomware protection, Allow an app through Controlled folder access, add JARVIS.exe"));
            checks.Add(CanWrite(_paths.Logs) ? new HealthCheck("Logs folder", CheckStatus.Ok, _paths.Logs)
                : new HealthCheck("Logs folder", CheckStatus.Fail, "I can't write my logs", "Check that the Jarvis folder isn't read-only"));

            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(_paths.Root) ?? "C:\\");
                var freeGb = drive.AvailableFreeSpace / 1073741824.0;
                checks.Add(freeGb >= 5 ? new HealthCheck("Disk space", CheckStatus.Ok, $"{freeGb:0} GB free on {drive.Name}")
                    : new HealthCheck("Disk space", CheckStatus.Fail, $"Only {freeGb:0.#} GB is free on {drive.Name}", "Free some space; say \"what are my biggest folders\""));
            }
            catch (IOException)
            {
            }

            var (_, _, load) = Jarvis.App.Tools.SystemTools.Memory();
            checks.Add(load < 90 ? new HealthCheck("Memory", CheckStatus.Ok, $"{load}% in use")
                : new HealthCheck("Memory", CheckStatus.Warn, $"Memory is at {load} percent", "Say \"what's eating my RAM\""));

            checks.Add(_configProblems.Count == 0 ? new HealthCheck("Settings", CheckStatus.Ok, "config\\jarvis.json reads cleanly")
                : new HealthCheck("Settings", CheckStatus.Warn, $"Settings problem: {_configProblems[0]}", "Fix it in config\\jarvis.json (the log has the details)"));

            checks.Add(_speaker is { Print.Ready: true } ? new HealthCheck("Your voice only", CheckStatus.Ok, "on")
                : new HealthCheck("Your voice only", CheckStatus.Ok, "not set up (optional: HUD, Settings, Voice check)"));

            checks.Add(!File.Exists(_paths.Resolve(_config.Google.ClientFile)) ? new HealthCheck("Google", CheckStatus.Ok, "not set up (optional: docs\\GOOGLE_SETUP.md)")
                : GoogleReady ? new HealthCheck("Google", CheckStatus.Ok, "connected (read-only)")
                : new HealthCheck("Google", CheckStatus.Warn, "Google is set up but not connected", "Say \"connect Google\""));

            _lastHealth = checks;
            return checks;
        }
        finally
        {
            Interlocked.Exchange(ref _doctorBusy, 0);
        }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".jarvis-write-check-{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe); // JARVIS's own probe file, never anything of Salem's
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string? WriteDoctorReport(IReadOnlyList<HealthCheck> checks)
    {
        try
        {
            Directory.CreateDirectory(_paths.Logs);
            var file = Path.Combine(_paths.Logs, "doctor.txt");
            File.WriteAllText(file, Doctor.Report(checks, DateTime.Now));
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ learning from the logs

    private async Task LearnFromLogsAsync(CancellationToken ct)
    {
        if (_learned is null || !_config.Learning.Enabled) return;
        var lines = new List<string>();
        for (var d = Math.Max(1, _config.Learning.Days) - 1; d >= 0; d--)
        {
            var file = _log.FileFor(DateTime.Today.AddDays(-d));
            if (!File.Exists(file)) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line) lines.Add(line);
            }
            catch (IOException)
            {
            }
        }
        var known = new List<string>(SiteNames);
        known.AddRange(_pc!.AppNamesList());
        known.AddRange(_pc.Games().Select(g => g.Name));
        known.AddRange(_pc.Desktop.Windows().Select(w => w.App));
        var found = LogLearner.Analyze(lines, known, Fixes, _learned.Rejected);
        _learned.SetPending(found);
        if (_learned.Pending.Count > 0)
            _log.Write($"Learning: {_learned.Pending.Count} suggestion(s) waiting: {string.Join("; ", _learned.Pending.Select(s => s.Describe()))}");
    }
}

internal static partial class AssistantNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct LastInput
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetLastInputInfo(ref LastInput info);
}
