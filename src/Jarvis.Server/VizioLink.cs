using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Core.Tv;

namespace Jarvis.Server;

/// <summary>
/// A TV with VIZIO OS (SmartCast) on the home network, through its own HTTPS interface: the one in the USA. It reports which HDMI input is showing, so that's shown as
/// a fact, never asked. Its certificate is its own; the one it had when it was paired is the only one that gets a command. Pairing and tv.json are in data/tv-vizio.
/// </summary>
internal sealed class VizioLink : ITv, IDisposable
{
    public const string Viewer = "vizio.input";
    private const string DeviceId = "jarvis-server", Menu = "/menu_native/dynamic/tv_settings/";
    private readonly string _file;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously), _soon = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (string Address, long Token, int Challenge)? _pairing;
    private string? _seen;
    private Task? _loop;

    public VizioLink(string folder)
    {
        _file = Path.Combine(folder, "tv.json");
        var fresh = !File.Exists(_file);
        Settings = TvSettings.Load(_file);
        if (fresh) (Settings.Name, Settings.Inputs) = ("the TV in the USA", [.. TvSettings.Default()]);
        // Its inputs have the sockets' own names, so there's nothing to learn.
        (Settings.Viewer, Settings.Learned) = (Viewer, true);
        foreach (var i in Settings.Inputs) i.Link = $"vizio:HDMI-{i.Port}";
        State = new(false, Address: Settings.Address, Problem: Settings.Address.Length == 0 ? "not paired" : "connecting");
        _http = new(new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3),
            SslOptions = new()
            {
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    var shown = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();
                    if (_pairing is not null || Settings.Seen.Length == 0) { _seen = shown; return true; }
                    return shown == Settings.Seen;
                },
            },
        }) { Timeout = TimeSpan.FromSeconds(6) };
    }

    public TvSettings Settings { get; }
    public TvState State { get; private set; }
    public bool ReportsInput => true;
    public event Action? Changed;

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            ServerPaths.WritePrivate(_file, JsonSerializer.Serialize(Settings, Jarvis.Core.Config.JarvisConfig.JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"TV (VIZIO): tv.json couldn't be saved ({ex.GetType().Name})."); }
    }

    public void Start() { if (Settings.Address.Length > 0) _loop ??= Task.Run(LoopAsync); }

    private async Task LoopAsync()
    {
        for (var failed = 0; !_stop.IsCancellationRequested;)
        {
            if (Settings.Address.Length > 0) failed = await LookAsync().ConfigureAwait(false) ? 0 : failed + 1;
            Task soon;
            lock (_lock) soon = _soon.Task;
            // On: every few seconds. Not there, for example because this server is in the other country: ever less, at most every 5 minutes.
            try { await Task.WhenAny(soon, Task.Delay(TimeSpan.FromSeconds(failed == 0 ? State.On == true ? 5 : 20 : Math.Min(300, 10 << Math.Min(failed, 5))), _stop.Token)).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            lock (_lock) if (_soon.Task.IsCompleted) _soon = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Not his any more: its address, certificate and our sign-in are gone.</summary>
    public void Forget()
    {
        (Settings.Address, Settings.Token, Settings.Seen, _pairing) = ("", "", "", null);
        Save();
        Set(new(false, Problem: "not paired"));
    }

    private void Soon() { lock (_lock) _soon.TrySetResult(); }

    private async Task<(JsonObject? Json, string? Problem)> SendAsync(HttpMethod method, string address, string path, JsonObject? body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, $"https://{address}:7345{path}");
            if (Settings.Token.Length > 0) request.Headers.TryAddWithoutValidation("AUTH", Settings.Token);
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var r = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var json = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) as JsonObject;
            var result = json?["STATUS"]?["RESULT"]?.ToString() ?? "";
            return result.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase) ? (json, null) : (null, result.ToUpperInvariant() switch { "REQUIRES_PAIRING" => "not paired", "PAIRING_DENIED" => "the code isn't right", "" => $"it answered {(int)r.StatusCode}", _ => $"it said {result.ToLowerInvariant()}" });
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException) { return (null, "another device answers at the TV's address"); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return (null, "it doesn't answer"); }
    }

    private static JsonNode? First(JsonObject? json) => (json?["ITEMS"] as JsonArray)?.FirstOrDefault();

    private async Task<bool> LookAsync()
    {
        var at = Settings.Address;
        var (power, problem) = await SendAsync(HttpMethod.Get, at, "/state/device/power_mode", null, _stop.Token).ConfigureAwait(false);
        if (power is null) { Set(new(false, Address: at, Problem: problem)); return false; }
        if (First(power)?["VALUE"]?.ToString() != "1") { Set(new(true, false, Address: at)); return true; }
        var input = await SendAsync(HttpMethod.Get, at, Menu + "devices/current_input", null, _stop.Token).ConfigureAwait(false);
        var volume = await SendAsync(HttpMethod.Get, at, Menu + "audio/volume", null, _stop.Token).ConfigureAwait(false);
        var mute = await SendAsync(HttpMethod.Get, at, Menu + "audio/mute", null, _stop.Token).ConfigureAwait(false);
        var on = First(input.Json)?["VALUE"]?.ToString() ?? "";
        int? port = on.StartsWith("HDMI-", StringComparison.OrdinalIgnoreCase) && int.TryParse(on[5..6], out var n) ? n : null;
        var app = port is not null ? Viewer : "";
        if (port is null && on.Length > 0)
        {
            var now = (await SendAsync(HttpMethod.Get, at, "/app/current", null, _stop.Token).ConfigureAwait(false)).Json?["ITEM"]?["VALUE"];
            app = (now?["APP_ID"]?.ToString(), now?["NAME_SPACE"]?.ToString()) switch { ("1", "3") => "com.netflix.ninja", ("1", "5") => "com.google.android.youtube.tv", _ => "vizio.launcher" };
        }
        Set(new(true, true, app, int.TryParse(First(volume.Json)?["VALUE"]?.ToString(), out var v) ? v : null, 100, First(mute.Json)?["VALUE"]?.ToString().Equals("On", StringComparison.OrdinalIgnoreCase) == true, at, null, port));
        return true;
    }

    private void Set(TvState now)
    {
        TaskCompletionSource before;
        var same = now == State;
        if (now.Connected != State.Connected) Log.Write(now.Connected ? "TV (VIZIO): connected." : $"TV (VIZIO): not connected, {now.Problem}.");
        lock (_lock) { State = now; before = _changed; _changed = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        before.TrySetResult();
        if (!same) Changed?.Invoke();
    }

    /// <summary>The SmartCast remote's own numbers (code set, code), as pyvizio and Home Assistant use them.</summary>
    private static readonly Dictionary<string, (int Set, int Code)> Keys = new()
    {
        ["HOME"] = (4, 15), ["BACK"] = (4, 0), ["SETTINGS"] = (4, 8), ["DPAD_UP"] = (3, 8), ["DPAD_DOWN"] = (3, 0), ["DPAD_LEFT"] = (3, 1), ["DPAD_RIGHT"] = (3, 7), ["DPAD_CENTER"] = (3, 2),
        ["VOLUME_UP"] = (5, 1), ["VOLUME_DOWN"] = (5, 0), ["MEDIA_PLAY"] = (2, 3), ["MEDIA_PAUSE"] = (2, 2), ["MEDIA_FAST_FORWARD"] = (2, 0), ["MEDIA_REWIND"] = (2, 1), ["TV_INPUT"] = (7, 1),
    };

    public async Task<string?> KeyAsync(string key, CancellationToken ct)
    {
        var (set, code) = key switch { "POWER" => State.On == true ? (11, 0) : (11, 1), "VOLUME_MUTE" => State.Muted ? (5, 2) : (5, 3), _ => Keys.GetValueOrDefault(key, (-1, 0)) };
        if (set < 0) return "this TV has no such key";
        var (_, problem) = await SendAsync(HttpMethod.Put, Settings.Address, "/key_command/", new JsonObject { ["KEYLIST"] = new JsonArray(new JsonObject { ["CODESET"] = set, ["CODE"] = code, ["ACTION"] = "KEYPRESS" }) }, ct).ConfigureAwait(false);
        Soon();
        return problem;
    }

    public async Task<string?> LinkAsync(string url, CancellationToken ct)
    {
        if (url.StartsWith("vizio:HDMI-", StringComparison.Ordinal))
        {
            var (now, lost) = await SendAsync(HttpMethod.Get, Settings.Address, Menu + "devices/current_input", null, ct).ConfigureAwait(false);
            if (First(now) is not { } item) return lost ?? "it doesn't say which input is on";
            if (item["VALUE"]?.ToString() == url[6..]) { Soon(); return null; }
            var (_, no) = await SendAsync(HttpMethod.Put, Settings.Address, Menu + "devices/current_input", new JsonObject { ["REQUEST"] = "MODIFY", ["VALUE"] = url[6..], ["HASHVAL"] = item["HASHVAL"]?.DeepClone() }, ct).ConfigureAwait(false);
            Soon();
            return no;
        }
        JsonObject? app = url.Contains("youtube.com", StringComparison.Ordinal) ? new() { ["APP_ID"] = "1", ["NAME_SPACE"] = 5, ["MESSAGE"] = null } : url.Contains("netflix.com", StringComparison.Ordinal) ? new() { ["APP_ID"] = "1", ["NAME_SPACE"] = 3, ["MESSAGE"] = null } : null;
        if (app is null) return "I can only open YouTube and Netflix on this TV";
        var (_, problem) = await SendAsync(HttpMethod.Put, Settings.Address, "/app/launch", new JsonObject { ["VALUE"] = app }, ct).ConfigureAwait(false);
        Soon();
        return problem;
    }

    public async Task<bool> UntilAsync(Func<TvState, bool> there, TimeSpan patience, CancellationToken ct)
    {
        var end = DateTime.UtcNow + patience;
        while (true)
        {
            Task changed;
            lock (_lock) { if (there(State)) return true; changed = _changed.Task; }
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            Soon();
            await Task.WhenAny(changed, Task.Delay(left < TimeSpan.FromMilliseconds(700) ? left : TimeSpan.FromMilliseconds(700), ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }

    public Task WakeAsync(CancellationToken ct) { Soon(); return Task.CompletedTask; }

    // ------------------------------------------------------------ pairing: a code on the TV's screen, typed by him

    public async Task<string?> PairAsync(string address, CancellationToken ct)
    {
        if (!IPAddress.TryParse(address, out var ip) || !HomeNetwork.IsHome(ip, false)) return "give the TV's address on your home network: on the TV, Settings, Network, for example 192.168.1.20";
        _pairing = (address, 0, 1);
        var (json, problem) = await SendAsync(HttpMethod.Put, address, "/pairing/start", new JsonObject { ["DEVICE_ID"] = DeviceId, ["DEVICE_NAME"] = "JARVIS" }, ct).ConfigureAwait(false);
        if (json?["ITEM"] is not JsonObject item) { _pairing = null; return problem ?? "it didn't start the pairing"; }
        _pairing = (address, long.Parse(item["PAIRING_REQ_TOKEN"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture), int.Parse(item["CHALLENGE_TYPE"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
        return null;
    }

    public async Task<string?> CodeAsync(string code, CancellationToken ct)
    {
        if (_pairing is not { } p) return "no pairing is under way";
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[0-9]{4,6}$")) return "the code is the four numbers on the TV";
        var (json, problem) = await SendAsync(HttpMethod.Put, p.Address, "/pairing/pair", new JsonObject { ["DEVICE_ID"] = DeviceId, ["CHALLENGE_TYPE"] = p.Challenge, ["RESPONSE_VALUE"] = code, ["PAIRING_REQ_TOKEN"] = p.Token }, ct).ConfigureAwait(false);
        if (json?["ITEM"]?["AUTH_TOKEN"]?.ToString() is not { Length: > 0 } token) return problem ?? "it gave no sign-in";
        (Settings.Address, Settings.Token, Settings.Seen, _pairing) = (p.Address, token, _seen ?? "", null);
        Save();
        Start();
        Soon();
        return null;
    }

    public void Dispose() { _stop.Cancel(); _http.Dispose(); }
}

/// <summary>His TVs, one in each country. The one that answers on this network is the one that's meant; nobody has to choose.</summary>
internal sealed class TvPlaces : IDisposable
{
    public TvLink Android { get; }
    public VizioLink Vizio { get; }
    private readonly TvTalk _android, _vizio;

    public TvPlaces(string data, string library)
    {
        (Android, Vizio) = (new TvLink(Path.Combine(data, "tv"), library), new VizioLink(Path.Combine(data, "tv-vizio")));
        (_android, _vizio) = (new TvTalk(Android.Settings, Android, Android.Save), new TvTalk(Vizio.Settings, Vizio, Vizio.Save));
        Android.Changed += () => Changed?.Invoke();
        Vizio.Changed += () => Changed?.Invoke();
    }

    /// <summary>Whether he may be asked: "tv:android" or "tv:vizio", and why not.</summary>
    public void Guard(Func<string, string?> refused) => (_android.Refused, _vizio.Refused) = (() => refused("tv:android"), () => refused("tv:vizio"));

    /// <summary>The TV taken out: null, or why not.</summary>
    public string? Forget(string which)
    {
        if (which == "android" && _android.Paired) Android.Forget();
        else if (which == "vizio" && _vizio.Paired) Vizio.Forget();
        else return "That TV isn't paired.";
        return null;
    }

    public event Action? Changed;
    public bool IsVizio => Vizio.State.Connected && !Android.State.Connected || !_android.Paired && _vizio.Paired;
    public TvTalk Now => IsVizio ? _vizio : _android;
    public void Start() { Android.Start(); Vizio.Start(); }
    public void Save() { if (IsVizio) Vizio.Save(); else Android.Save(); }
    public void Dispose() { Android.Dispose(); Vizio.Dispose(); }
}
