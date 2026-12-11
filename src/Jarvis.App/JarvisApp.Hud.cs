using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.App.Hud;
using Jarvis.Core.Browser;
using Jarvis.Core.Config;
using Jarvis.Core.Desktop;
using Jarvis.Core.Everyday;
using Jarvis.Core.Hud;
using Jarvis.Core.Input;
using Jarvis.Core.Model;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// The HUD's side of JARVIS: a local, key-protected API for live state and every control and
/// setting. Anything that touches push-to-talk, the mode or the tray runs on the UI thread.
/// </summary>
internal sealed partial class JarvisApp
{
    private const uint UiWorkMessage = WM_APP + 4;
    private const int HudPort = 47820;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "SalemJarvisV3";

    private readonly ConcurrentQueue<Action> _uiWork = new();
    private HudServer? _hudServer;
    private HudWindow? _hud;
    private volatile string? _lastHeard;
    private volatile string? _lastReply;
    private volatile string? _lastProblem;
    private DateTime _lastAt = DateTime.MinValue;
    private float _micLevel;
    private long _cpuIdle, _cpuTotal;
    private double _cpuPercent;
    private (DateTime At, JsonObject Data)? _slowSystem;
    private readonly Lock _systemLock = new();

    private void StartHud()
    {
        if (!Directory.Exists(_paths.HudFolder))
        {
            _log.Write($"HUD files not found in {_paths.HudFolder}; HUD off.");
            return;
        }
        var server = new HudServer(HudPort, _paths.HudFolder, HudSecurity.NewKey(), HandleHudAsync, _log.Write);
        var problem = server.Start();
        if (problem is not null)
        {
            _log.Write($"HUD off: {problem}");
            return;
        }
        _hudServer = server;
        WriteHudKey(server.Key);
        _hud = new HudWindow(Path.Combine(_paths.Data, "hud-profile"), _log.Write);
        _log.Write($"HUD ready on 127.0.0.1:{HudPort} (click the orb in the tray to open it).");
        // Opened by hand (Start JARVIS.cmd, setup) or the first time ever: the HUD comes up with the welcome, instead of
        // JARVIS sitting unseen in the tray (11 Dec: friends thought he'd minimized himself and had to find the ^ arrow).
        // Started with Windows: the tray only, as before.
        if (Environment.GetCommandLineArgs().Contains("--hud") || !_config.Onboarding.Done)
        {
            _log.Write(_config.Onboarding.Done ? "HUD opened (JARVIS was started by hand)." : "HUD opened for the welcome (first start).");
            OpenHud();
        }
    }

    /// <summary>
    /// This start's HUD key in data\hud.key, so a tool on this PC (a test script, a shortcut) can open the HUD or type
    /// to JARVIS the way the HUD's ask box does. The key is new each start and only works from this PC (127.0.0.1).
    /// </summary>
    private void WriteHudKey(string key)
    {
        try
        {
            Directory.CreateDirectory(_paths.Data);
            File.WriteAllText(Path.Combine(_paths.Data, "hud.key"), key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write($"HUD: couldn't write data\\hud.key ({ex.Message}).");
        }
    }

    private void OpenHud()
    {
        if (_hudServer is null || _hud is null)
        {
            _tray?.ShowMessage("JARVIS", "The HUD isn't available; see the log.");
            return;
        }
        var problem = _hud.Open(_hudServer.Address);
        if (problem is not null)
        {
            _log.Write($"HUD: {problem}");
            _tray?.ShowMessage("JARVIS", problem);
        }
    }

    private Task<T> OnUi<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiWork.Enqueue(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        PostMessageW(_window, UiWorkMessage, IntPtr.Zero, IntPtr.Zero);
        return done.Task;
    }

    /// <summary>Starts a new copy of JARVIS that waits for this one to close, then closes this one.</summary>
    private void Restart(string why)
    {
        _log.Write($"Restarting ({why}).");
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = _paths.Root };
        info.ArgumentList.Add("--after-restart");
        if (_hud?.IsOpen == true) info.ArgumentList.Add("--hud");
        Process.Start(info);
        DestroyWindow(_window);
    }

    private static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    private static bool SetStartWithWindows(bool on)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return false;
        if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
        return StartsWithWindows() == on;
    }

    // ---------------------------------------------------------------- API

    private async Task<(int Status, JsonNode Body)> HandleHudAsync(HttpRequestHead request, JsonObject? body, CancellationToken ct)
    {
        var b = body ?? [];
        string? S(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : b[k]?.ToJsonString();
        double? N(string k) => b[k] is JsonValue v && v.TryGetValue<double>(out var x) ? x : null;
        (int, JsonNode) Ok(JsonNode? data = null) => (200, data ?? new JsonObject { ["ok"] = true });
        (int, JsonNode) Result(bool ok, string message) => (ok ? 200 : 400, new JsonObject { ["ok"] = ok, ["message"] = message });

        switch (request.Method, request.Path)
        {
            case ("GET", "/api/state"): return Ok(State());
            case ("GET", "/api/box"): return Ok(BoxState());
            case ("POST", "/api/box/action"): return await BoxActionAsync(b);
            case ("GET", "/api/system"): return Ok(await SystemAsync(ct));
            case ("GET", "/api/desktop"): return Ok(DesktopState());
            case ("GET", "/api/tabs"): return Ok(await TabsAsync(ct));
            case ("GET", "/api/settings"): return Ok(await SettingsAsync(ct));
            case ("GET", "/api/apps"):
                return Ok(new JsonObject
                {
                    ["apps"] = new JsonArray(_pc!.AppNamesList().Select(n => (JsonNode)n).ToArray()),
                    ["games"] = new JsonArray(_pc.Games().Select(g => (JsonNode)new JsonObject { ["name"] = g.Name, ["store"] = g.Store }).ToArray()),
                });
            case ("GET", "/api/volume"):
                var (vOk, vMsg) = _pc!.Sound.Volume("get", null);
                return Result(vOk, vMsg);

            case ("POST", "/api/talk"):
                return Ok(await OnUi(() =>
                {
                    Handle(_ptt.Toggle(DateTime.UtcNow));
                    return (JsonNode)new JsonObject { ["listening"] = _ptt.State == PttState.Listening };
                }));
            case ("POST", "/api/ask"):
                var text = S("text")?.Trim();
                if (string.IsNullOrEmpty(text) || text.Length > 2000) return Result(false, "Type something first.");
                await OnUi(() => { StartTurn(null, text); return true; });
                return Ok();
            case ("POST", "/api/stop-speaking"):
                _voice.Stop();
                return Ok();
            case ("POST", "/api/bluetooth"):
                await OnUi(() => { ToggleBluetooth(); return true; });
                return Ok();
            case ("POST", "/api/mode"):
                if (!PerformanceModes.TryParse(S("mode"), out var mode) || mode == PerformanceMode.Gaming)
                    return Result(false, "Mode must be standby, normal or maximum_ai.");
                await OnUi(() => { _chosenMode = mode; ApplyMode(); return true; });
                return Ok();
            case ("POST", "/api/pause"):
                return Ok(await OnUi(() =>
                {
                    _ptt.Enabled = b["paused"]?.GetValue<bool>() != true;
                    if (!_ptt.Enabled) Handle(_ptt.Cancel(DateTime.UtcNow));
                    _log.Write(_ptt.Enabled ? "Push-to-talk resumed (HUD)." : "Push-to-talk paused (HUD).");
                    RefreshTray();
                    return (JsonNode)new JsonObject { ["paused"] = !_ptt.Enabled };
                }));

            case ("POST", "/api/window"):
                return WindowAction(b);
            case ("POST", "/api/tab"):
                return await TabAction(b, ct);
            case ("POST", "/api/media"):
                var (mOk, mMsg) = _pc!.Sound.Media(S("action") ?? "");
                return Result(mOk, mMsg);
            case ("POST", "/api/volume"):
                var (sOk, sMsg) = _pc!.Sound.Volume(S("action") ?? "", N("percent"));
                return Result(sOk, sMsg);
            case ("POST", "/api/launch"):
                var name = S("name");
                if (string.IsNullOrWhiteSpace(name)) return Result(false, "Which app or game?");
                var (lOk, lMsg, _) = b["game"]?.GetValue<bool>() == true ? _pc!.LaunchGame(name, "any") : _pc!.OpenAppOrGame(name);
                Audit("hud_launch", b, lOk, lMsg);
                return Result(lOk, lMsg);
            case ("POST", "/api/timer"):
                if (S("cancel") is { } which)
                {
                    var gone = _pc!.Timers.Cancel(which);
                    return Result(gone.Count > 0, gone.Count > 0 ? $"Cancelled {string.Join(", ", gone.Select(t => t.Label))}." : "No timer matches.");
                }
                var seconds = (int)Math.Round(N("seconds") ?? 0);
                if (seconds is < 1 or > 7 * 24 * 3600) return Result(false, "A timer must be between 1 second and 7 days.");
                var timer = _pc!.Timers.Add(seconds, S("label"), DateTime.UtcNow);
                return Result(true, $"Timer \"{timer.Label}\" set.");

            case ("GET", "/api/phone"):
                return Ok(PhoneHud());
            case ("POST", "/api/phone"):
                return await PhoneHudActionAsync(b);
            case ("POST", "/api/settings"):
                return await SaveSettings(b);
            case ("POST", "/api/voice-preview"):
                return await VoicePreview(S("voice"), ct);
            case ("POST", "/api/startup"):
                var on = b["enabled"]?.GetValue<bool>() == true;
                return Result(SetStartWithWindows(on), on ? "JARVIS will start when you sign in." : "JARVIS won't start by itself.");
            case ("POST", "/api/open-folder"):
                var folder = S("which") switch { "logs" => _paths.Logs, "config" => Path.Combine(_paths.Root, "config"), _ => _paths.Root };
                Directory.CreateDirectory(folder);
                ShellExecuteW(IntPtr.Zero, "open", folder, null, null, SW_SHOWNORMAL);
                return Ok();
            case ("POST", "/api/restart"):
                _ = Task.Delay(300).ContinueWith(_ => OnUi(() => { Restart("HUD"); return true; }));
                return Ok();
            case ("POST", "/api/quit"):
                _ = Task.Delay(300).ContinueWith(_ => OnUi(() => DestroyWindow(_window)));
                return Ok();
            default:
                return await HelperHudAsync(request.Method, request.Path, b, ct) ?? (404, new JsonObject { ["error"] = "unknown API" });
        }
    }

    private void Audit(string tool, JsonObject args, bool ok, string message)
    {
        _actions.Write(tool, args, ok, message);
        _log.Write($"HUD {tool} {Jarvis.Core.Tools.JsonText.Compact(args)} → {(ok ? "OK" : "FAILED")}: {message}");
    }

    private JsonObject State()
    {
        var now = DateTime.UtcNow;
        var state = !_ptt.Enabled ? "paused"
            : _ptt.State == PttState.Listening && !_workListen ? "listening"
            : _busy ? "thinking"
            : _voice.IsSpeaking ? "speaking"
            : "ready";
        return new JsonObject
        {
            ["state"] = state,
            ["mode"] = PerformanceModes.Policy(_mode).Label,
            ["chosen_mode"] = _chosenMode.ToString(),
            ["gaming"] = _mode == PerformanceMode.Gaming,
            ["game"] = _runningGames.Count > 0 ? Path.GetFileNameWithoutExtension(_runningGames[0]) : null,
            ["mic_level"] = Math.Round(_micLevel, 4),
            ["threshold"] = _config.Audio.SpeechThreshold,
            ["ptt"] = new JsonObject { ["key"] = _key.DisplayName, ["mode"] = _ptt.Options.Mode.ToString().ToLowerInvariant(), ["enabled"] = _ptt.Enabled },
            ["last"] = new JsonObject
            {
                ["heard"] = _lastHeard, ["reply"] = _lastReply, ["problem"] = _lastProblem,
                ["at"] = _lastAt == DateTime.MinValue ? null : _lastAt.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
            },
            ["voice"] = _voice.VoiceName,
            ["speech_running"] = _whisper.IsRunning,
            ["browser"] = _browser is { Connected: true },
            ["links"] = LinksJson(),
            ["timers"] = new JsonArray(_timers.List().Select(t => (JsonNode)new JsonObject
            {
                ["label"] = t.Label, ["left"] = Math.Max(0, (int)(t.DueUtc - now).TotalSeconds), ["total"] = t.Seconds,
            }).ToArray()),
        };
    }

    /// <summary>Network and Bluetooth for the HUD's Connections card (the same reading the island shows).</summary>
    private JsonObject LinksJson()
    {
        var links = _links;
        return new JsonObject
        {
            ["loaded"] = links.Loaded,
            ["network_title"] = links.NetworkTile.Title,
            ["network_detail"] = links.NetworkTile.Detail,
            ["network_kind"] = links.WifiName is { Length: > 0 } ? "wifi" : links.Wired is not null ? "ethernet" : links.WifiOn == true ? "wifi" : "offline",
            ["bluetooth_on"] = links.BluetoothOn,
            ["bluetooth_detail"] = links.BluetoothTile.Detail,
            ["devices"] = new JsonArray(links.BluetoothDevices.Select(d => (JsonNode)d).ToArray()),
        };
    }

    private async Task<JsonObject> SystemAsync(CancellationToken ct)
    {
        GetSystemTimes(out var idle, out var kernel, out var user);
        lock (_systemLock)
        {
            var total = kernel + user;
            if (_cpuTotal > 0 && total > _cpuTotal)
                _cpuPercent = 100.0 * (total - _cpuTotal - (idle - _cpuIdle)) / (total - _cpuTotal);
            (_cpuIdle, _cpuTotal) = (idle, total);
        }
        var (used, totalGb, load) = Jarvis.App.Tools.SystemTools.Memory();

        JsonObject slow;
        lock (_systemLock)
            slow = _slowSystem is { } cached && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(3) ? cached.Data : null!;
        if (slow is null)
        {
            var gpu = _pc!.System.GpuNow();
            var top = Jarvis.App.Tools.SystemTools.TopMemory(6);
            bool? loaded = await new OllamaServer(_http).IsLoadedAsync(_config.Model.Name, ct).ConfigureAwait(false);
            slow = new JsonObject
            {
                ["gpu"] = gpu is null ? null : new JsonObject
                {
                    ["name"] = gpu.Name, ["load"] = gpu.Load, ["vram_used"] = Math.Round(gpu.VramUsedGb, 1),
                    ["vram_total"] = Math.Round(gpu.VramTotalGb, 1), ["temp"] = gpu.TempC,
                },
                ["top"] = new JsonArray(top.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["mb"] = Math.Round(p.Mb) }).ToArray()),
                ["model"] = new JsonObject { ["name"] = _config.Model.Name, ["ollama"] = loaded is not null, ["loaded"] = loaded == true },
            };
            lock (_systemLock) _slowSystem = (DateTime.UtcNow, slow);
        }
        var result = (JsonObject)slow.DeepClone();
        result["cpu"] = Math.Round(_cpuPercent, 1);
        result["ram_used"] = Math.Round(used, 1);
        result["ram_total"] = Math.Round(totalGb, 1);
        result["ram_load"] = load;
        return result;
    }

    private JsonObject DesktopState()
    {
        var monitors = _pc!.ListMonitors();
        var hudPid = _hud?.ProcessId;
        var windows = _pc.Desktop.Windows();
        return new JsonObject
        {
            ["monitors"] = new JsonArray(monitors.Select(m => (JsonNode)new JsonObject
            {
                ["number"] = m.Number, ["left"] = m.Bounds.Left, ["top"] = m.Bounds.Top, ["width"] = m.Bounds.Width,
                ["height"] = m.Bounds.Height, ["primary"] = m.Primary, ["label"] = m.Describe(monitors),
            }).ToArray()),
            ["windows"] = new JsonArray(windows.Where(w => w.Title != "JARVIS").Take(30).Select(w => (JsonNode)new JsonObject
            {
                ["handle"] = w.Handle.ToString(), ["app"] = w.App, ["title"] = w.Title, ["monitor"] = w.Monitor,
                ["state"] = w.State.ToString().ToLowerInvariant(),
            }).ToArray()),
            ["hud_pid"] = hudPid,
        };
    }

    private (int, JsonNode) WindowAction(JsonObject b)
    {
        var handle = long.TryParse(b["handle"]?.GetValue<string>(), out var h) ? h : 0;
        var action = b["action"]?.GetValue<string>() ?? "";
        var window = _pc!.Desktop.Windows().FirstOrDefault(w => w.Handle == handle);
        if (window is null) return (400, new JsonObject { ["ok"] = false, ["message"] = "That window isn't open any more." });
        (bool Ok, string Message) result = action switch
        {
            "focus" => _pc.Desktop.Focus(window) ? (true, $"{window.App} is in front.") : (false, $"Windows didn't let me bring {window.App} forward."),
            "move" => Monitors.Resolve(b["monitor"]?.ToString() ?? "other", _pc.ListMonitors(), window.Monitor) is { } target
                ? _pc.Desktop.MoveToMonitor(window, target)
                : (false, "No such monitor."),
            _ => _pc.Desktop.SetState(window, action),
        };
        Audit("hud_window", b, result.Ok, result.Message);
        return (result.Ok ? 200 : 400, new JsonObject { ["ok"] = result.Ok, ["message"] = result.Message });
    }

    private async Task<JsonObject> TabsAsync(CancellationToken ct)
    {
        if (_browser is not { Connected: true }) return new JsonObject { ["connected"] = false, ["windows"] = new JsonArray() };
        try
        {
            var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct, 2500).ConfigureAwait(false));
            return new JsonObject
            {
                ["connected"] = true,
                ["windows"] = new JsonArray(windows.Select(w => (JsonNode)new JsonObject
                {
                    ["id"] = w.Id,
                    ["tabs"] = new JsonArray(w.Tabs.Select(t => (JsonNode)new JsonObject
                    {
                        ["id"] = t.Id, ["title"] = t.Title, ["site"] = t.Site, ["active"] = t.Active, ["index"] = t.Index + 1,
                    }).ToArray()),
                }).ToArray()),
            };
        }
        catch (InvalidOperationException ex)
        {
            return new JsonObject { ["connected"] = false, ["error"] = ex.Message, ["windows"] = new JsonArray() };
        }
    }

    private async Task<(int, JsonNode)> TabAction(JsonObject b, CancellationToken ct)
    {
        if (_browser is not { Connected: true }) return (400, new JsonObject { ["ok"] = false, ["message"] = "Brave tab control isn't connected." });
        var action = b["action"]?.GetValue<string>();
        try
        {
            switch (action)
            {
                case "activate" or "close" when b["tab_id"] is JsonValue id && id.TryGetValue<int>(out var tabId):
                    await _browser.SendAsync(action, new JsonObject { ["tabId"] = tabId }, ct);
                    break;
                case "new":
                    var address = Websites.Address(b["site"]?.GetValue<string>(), b["search"]?.GetValue<string>());
                    await _browser.SendAsync("create", address is null ? null : new JsonObject { ["url"] = address }, ct);
                    break;
                default:
                    return (400, new JsonObject { ["ok"] = false, ["message"] = "Unknown tab action." });
            }
            Audit("hud_tab", b, true, action!);
            return (200, new JsonObject { ["ok"] = true });
        }
        catch (InvalidOperationException ex)
        {
            return (400, new JsonObject { ["ok"] = false, ["message"] = ex.Message });
        }
    }

    private async Task<JsonObject> SettingsAsync(CancellationToken ct)
    {
        var values = JsonSerializer.SerializeToNode(_config, JarvisConfig.JsonOptions)!.AsObject();
        var installed = await new OllamaServer(_http).InstalledAsync(ct).ConfigureAwait(false);
        return new JsonObject
        {
            ["values"] = values,
            ["start_with_windows"] = StartsWithWindows(),
            ["ptt_key_display"] = _key.DisplayName,
            ["user_settings_file"] = _paths.UserSettingsFile,
            ["options"] = new JsonObject
            {
                ["microphones"] = new JsonArray(Microphone.DeviceNames().Select(n => (JsonNode)n).ToArray()),
                ["voices"] = new JsonArray(_voice.AvailableVoices().Select(n => (JsonNode)n).ToArray()),
                ["voice_current"] = _voice.CurrentListName,
                ["models"] = installed is null ? null : new JsonArray(installed.Select(n => (JsonNode)n).ToArray()),
                ["monitors"] = new JsonArray(_pc!.ListMonitors().Select(m => (JsonNode)m.Describe(_pc.ListMonitors())).ToArray()),
                ["shortcuts"] = new JsonArray(ShortcutCatalog.Actions.Select(a => (JsonNode)new JsonObject
                {
                    ["id"] = a.Id, ["label"] = a.Label, ["default"] = a.DefaultKey,
                }).ToArray()),
                ["shortcut_modifiers"] = new JsonArray(ShortcutCatalog.Modifiers.Select(m => (JsonNode)new JsonObject
                {
                    ["id"] = m.Id, ["label"] = m.Label,
                }).ToArray()),
                ["shortcut_keys"] = new JsonArray(ShortcutCatalog.Keys.Select(k => (JsonNode)k).ToArray()),
            },
        };
    }

    private async Task<(int, JsonNode)> SaveSettings(JsonObject changes)
    {
        // The model name must be one Ollama already has: JARVIS never downloads a model.
        if (changes["model"]?["name"] is JsonValue m && m.TryGetValue<string>(out var model) && model != _config.Model.Name)
        {
            var installed = await new OllamaServer(_http).InstalledAsync().ConfigureAwait(false);
            if (installed is null || !installed.Contains(model, StringComparer.OrdinalIgnoreCase))
                return (400, new JsonObject { ["ok"] = false, ["problems"] = new JsonArray($"{model} isn't installed in Ollama, and JARVIS doesn't download models.") });
        }
        var problems = ValidateEverydaySettings(changes);
        if (problems.Count == 0) problems = ConfigLayers.Preview(_paths.ConfigFile, _paths.UserSettingsFile, changes).ToList();
        if (problems.Count > 0)
            return (400, new JsonObject { ["ok"] = false, ["problems"] = new JsonArray(problems.Select(p => (JsonNode)p).ToArray()) });
        ConfigLayers.SaveOverlay(_paths.UserSettingsFile, changes);
        _log.Write($"Settings saved from the HUD: {changes.ToJsonString()}");
        _ = Task.Delay(400).ContinueWith(_ => OnUi(() => { Restart("settings saved"); return true; }));
        return (200, new JsonObject { ["ok"] = true, ["restarting"] = true });
    }

    /// <summary>Shortcut keys and taught phrases are checked against the values they'd have after saving, so a clash is named before anything is written.</summary>
    private List<string> ValidateEverydaySettings(JsonObject changes)
    {
        var problems = new List<string>();
        if (changes["notes"] is JsonObject notes)
        {
            var modifiers = notes["shortcut_modifiers"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : _config.Notes.ShortcutModifiers;
            var keys = new Dictionary<string, string>(_config.Notes.ShortcutKeys);
            if (notes["shortcut_keys"] is JsonObject given)
                foreach (var (action, node) in given)
                    if (node is JsonValue v && v.TryGetValue<string>(out var key)) keys[action] = key;
            problems.AddRange(ShortcutCatalog.Validate(keys, modifiers));
        }
        if (changes["commands"]?["phrases"] is JsonArray list)
        {
            var phrases = list.OfType<JsonObject>().Select(o => new PhraseAlias(TextOf(o["say"]), TextOf(o["does"]))).ToList();
            problems.AddRange(PhraseAliases.Validate(phrases));
        }
        return problems;
    }

    private static string TextOf(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private async Task<(int, JsonNode)> VoicePreview(string? voice, CancellationToken ct)
    {
        var name = voice ?? _voice.CurrentListName;
        if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') || name.Contains("..") || !_voice.AvailableVoices().Contains(name))
            return (400, new JsonObject { ["ok"] = false, ["message"] = "Pick a voice." });
        ct.ThrowIfCancellationRequested();
        await OnUi(() => { _voice.Speak("Good evening, Salem. This is how I sound.", name); return true; }).ConfigureAwait(false);
        return (200, new JsonObject { ["ok"] = true });
    }
}
