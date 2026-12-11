using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.App.Phone;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Phone;

namespace Jarvis.App;

/// <summary>
/// The JARVIS iPhone app, on the home Wi-Fi: pairing with a code shown on this PC, then signed requests to ask him
/// something and to read his state. Off until phone.enabled is turned on (HUD > Voice &amp; mic > Phone).
/// </summary>
internal sealed partial class JarvisApp
{
    private PhoneServer? _phoneServer;
    private readonly PhonePairing _pairing = new();
    private readonly PhoneAuth _phoneAuth = new();
    private List<PairedPhone> _phones = [];
    /// <summary>Turns finished since JARVIS started; the phone waits for this to pass the number it was given.</summary>
    private int _turnCount;
    /// <summary>The phone reads this turn's answer out itself, so the PC stays quiet for it.</summary>
    private volatile bool _phoneQuietTurn;

    private string PhonesFile => Path.Combine(_paths.Data, "phones.json");

    private void StartPhoneLink()
    {
        if (!_config.Phone.Enabled || _phoneServer is not null) return;
        LoadPhones();
        var server = new PhoneServer(_config.Phone.Port, HandlePhoneAsync, _log.Write);
        var problem = server.Start();
        if (problem is not null)
        {
            _log.Write($"Phone link off: {problem}");
            return;
        }
        _phoneServer = server;
        _log.Write($"Phone link on: port {server.Port} on {string.Join(", ", LocalAddresses())}; {_phones.Count} phone(s) paired.");
    }

    private void StopPhoneLink()
    {
        _phoneServer?.Dispose();
        _phoneServer = null;
        _pairing.Cancel();
        _log.Write("Phone link off.");
    }

    /// <summary>This PC's addresses on the home network (what the phone types in, or finds).</summary>
    private static List<string> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && PhoneServer.IsLocal(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            .Select(a => a.ToString())
            .Distinct()
            .ToList();

    private void LoadPhones()
    {
        _phones = [];
        if (!File.Exists(PhonesFile)) return;
        foreach (var p in PhoneStore.Parse(File.ReadAllText(PhonesFile)))
        {
            // The secret is sealed for this Windows account (DPAPI); one that can't be opened is dropped.
            try
            {
                if (Dpapi.Unprotect(Convert.FromBase64String(p.Token)) is { } plain)
                    _phones.Add(p with { Token = Encoding.UTF8.GetString(plain) });
            }
            catch (FormatException)
            {
            }
        }
    }

    private void SavePhones()
    {
        Directory.CreateDirectory(_paths.Data);
        var sealedPhones = _phones.Select(p => Dpapi.Protect(Encoding.UTF8.GetBytes(p.Token)) is { } box ? p with { Token = Convert.ToBase64String(box) } : null)
            .OfType<PairedPhone>().ToList();
        File.WriteAllText(PhonesFile, PhoneStore.Write(sealedPhones));
    }

    private async Task<(int, JsonNode)> HandlePhoneAsync(HttpRequestHead request, byte[] body, CancellationToken ct)
    {
        JsonObject? json = null;
        if (body.Length > 0)
        {
            try { json = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
            catch (System.Text.Json.JsonException) { }
            if (json is null) return (400, new JsonObject { ["error"] = "body must be a JSON object" });
        }
        string? S(string name) => json?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        if (request is { Method: "POST", Path: "/phone/pair" })
        {
            var outcome = _pairing.Try(S("code"), DateTime.UtcNow);
            if (outcome != PairOutcome.Paired)
            {
                _log.Write($"Phone pairing refused: {outcome}.");
                return (403, new JsonObject
                {
                    ["error"] = outcome switch
                    {
                        PairOutcome.NoCode => "No pairing code is open. On the PC: HUD > Voice & mic > Phone > Pair a phone.",
                        PairOutcome.TooManyTries => "Too many wrong codes. Make a new code on the PC.",
                        _ => "That code isn't right. Check the code on the PC.",
                    },
                });
            }
            var phone = new PairedPhone(PhoneAuth.NewId(), PhoneStore.CleanName(S("name")), PhoneAuth.NewToken(), DateTime.UtcNow);
            _phones.Add(phone);
            SavePhones();
            _log.Write($"Phone paired: {phone.Name} ({phone.Id}).");
            return (200, new JsonObject
            {
                ["id"] = phone.Id, ["token"] = phone.Token, ["pc"] = Environment.MachineName, ["owner"] = _config.OwnerName,
            });
        }

        var id = request.Headers.GetValueOrDefault(PhoneAuth.IdHeader);
        var who = _phones.FirstOrDefault(p => p.Id == id);
        var refused = _phoneAuth.Check(who, request.Method, request.Path, request.Headers.GetValueOrDefault(PhoneAuth.TimeHeader),
            request.Headers.GetValueOrDefault(PhoneAuth.NonceHeader), request.Headers.GetValueOrDefault(PhoneAuth.SignHeader), body, DateTime.UtcNow);
        if (refused is not null)
        {
            _log.Write($"Phone request refused ({request.Method} {request.Path}): {refused}.");
            return (401, new JsonObject { ["error"] = refused });
        }

        switch (request.Method, request.Path)
        {
            case ("GET", "/phone/state"):
                return (200, PhoneState());
            case ("POST", "/phone/ask"):
                var text = S("text")?.Trim();
                if (string.IsNullOrEmpty(text) || text.Length > 2000) return (400, new JsonObject { ["error"] = "Say or type something first." });
                var after = _turnCount;
                var quiet = json?["pc_quiet"] is JsonValue q && q.TryGetValue<bool>(out var b) && b;
                _log.Write($"Phone ({who!.Name}): \"{text}\"{(quiet ? " (answer on the phone only)" : "")}");
                await OnUi(() =>
                {
                    _phoneQuietTurn = quiet;
                    StartTurn(null, text);
                    return true;
                }).ConfigureAwait(false);
                return (200, new JsonObject { ["after"] = after });
            case ("POST", "/phone/stop"):
                _voice.Stop();
                return (200, new JsonObject { ["ok"] = true });
            default:
                return (404, new JsonObject { ["error"] = "not found" });
        }
    }

    private JsonObject PhoneState()
    {
        var state = !_ptt.Enabled ? "paused"
            : _ptt.State == Jarvis.Core.Input.PttState.Listening ? "listening"
            : _busy ? "thinking"
            : _voice.IsSpeaking ? "speaking"
            : "ready";
        return new JsonObject
        {
            ["state"] = state,
            ["turn"] = _turnCount,
            ["owner"] = _config.OwnerName,
            ["pc"] = Environment.MachineName,
            ["mode"] = PerformanceModes.Policy(_mode).Label,
            ["gaming"] = _mode == PerformanceMode.Gaming,
            ["last"] = new JsonObject
            {
                ["heard"] = _lastHeard, ["reply"] = _lastReply, ["problem"] = _lastProblem,
                ["at"] = _lastAt == DateTime.MinValue ? null : _lastAt.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
            },
        };
    }

    /// <summary>The HUD's Phone card: on or off, this PC's addresses, the paired phones and the open code.</summary>
    private JsonObject PhoneHud() => new()
    {
        ["enabled"] = _config.Phone.Enabled,
        ["running"] = _phoneServer is not null,
        ["port"] = _config.Phone.Port,
        ["addresses"] = new JsonArray(LocalAddresses().Select(a => (JsonNode)a).ToArray()),
        ["phones"] = new JsonArray(_phones.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id, ["name"] = p.Name, ["added"] = p.AddedUtc.ToLocalTime().ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture),
        }).ToArray()),
    };

    private async Task<(int, JsonNode)> PhoneHudActionAsync(JsonObject b)
    {
        var action = b["action"]?.GetValue<string>() ?? "";
        switch (action)
        {
            case "enable" or "disable":
                var on = action == "enable";
                ConfigLayers.SaveOverlay(_paths.UserSettingsFile, new JsonObject { ["phone"] = new JsonObject { ["enabled"] = on } });
                _config.Phone.Enabled = on;
                await OnUi(() => { if (on) StartPhoneLink(); else StopPhoneLink(); return true; }).ConfigureAwait(false);
                var result = PhoneHud();
                result["message"] = on
                    ? _phoneServer is null ? "The phone link couldn't start; the log says why." : "Phone link on. If Windows asks, allow JARVIS on private networks."
                    : "Phone link off.";
                return (200, result);
            case "pair":
                if (_phoneServer is null) return (400, new JsonObject { ["ok"] = false, ["message"] = "Turn the phone link on first." });
                var code = _pairing.NewCode(DateTime.UtcNow);
                _log.Write("Phone pairing code made (good for 3 minutes).");
                var pairing = PhoneHud();
                pairing["code"] = code;
                pairing["seconds"] = (int)PhonePairing.Lifetime.TotalSeconds;
                return (200, pairing);
            case "forget":
                var id = b["id"]?.GetValue<string>();
                var removed = _phones.RemoveAll(p => p.Id == id);
                if (removed > 0) SavePhones();
                _log.Write(removed > 0 ? $"Phone forgotten ({id})." : "Phone to forget not found.");
                return (200, PhoneHud());
            default:
                return (400, new JsonObject { ["ok"] = false, ["message"] = "unknown phone action" });
        }
    }
}
