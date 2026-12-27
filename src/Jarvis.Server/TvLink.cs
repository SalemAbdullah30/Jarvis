using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Core.Tv;

namespace Jarvis.Server;

/// <summary>
/// The Android TV on the home network, through tv-remote.py (androidtvremote2). The script runs as long as the service, reconnects by itself and finds the TV
/// again when its address changes; if the script stops, it's started again. Pairing, the certificate and tv.json are in data/tv, readable by this account only.
/// </summary>
internal sealed class TvLink : ITv, IDisposable
{
    private readonly string _folder, _library, _file;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _waiting = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Lock _lock = new();
    private Process? _script;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private JsonObject? _pairing;
    private int _n;

    public TvLink(string folder, string library)
    {
        (_folder, _library, _file) = (folder, library, Path.Combine(folder, "tv.json"));
        Settings = TvSettings.Load(_file);
        State = new(false, Address: Settings.Address, Problem: Settings.Address.Length == 0 ? "not paired" : "connecting");
    }

    public TvSettings Settings { get; }
    public TvState State { get; private set; }
    /// <summary>After every report of the TV.</summary>
    public event Action? Changed;

    public void Save()
    {
        try { ServerPaths.WritePrivate(_file, JsonSerializer.Serialize(Settings, Jarvis.Core.Config.JarvisConfig.JsonOptions)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"TV: tv.json couldn't be saved ({ex.GetType().Name})."); }
    }

    public void Start()
    {
        if (Settings.Address.Length > 0 && Interlocked.Exchange(ref _runs, 1) == 0) _ = Task.Run(async () => { try { await RunAsync().ConfigureAwait(false); } finally { _runs = 0; } });
    }

    private int _runs;

    /// <summary>Not his any more: the address, what it showed, and the certificate the TV knew us by are gone; a new one is made when a TV is paired.</summary>
    public void Forget()
    {
        (Settings.Address, Settings.Id, Settings.Seen, _pairing) = ("", "", "", null);
        Save();
        try { if (Alive) _script!.Kill(); } catch (InvalidOperationException) { }
        foreach (var f in new[] { "cert.pem", "key.pem" }) try { File.Delete(Path.Combine(_folder, f)); } catch (IOException) { }
        Set(new(false, Problem: "not paired"));
    }

    private bool Alive => _script is { HasExited: false };

    /// <summary>Null when the script runs.</summary>
    private string? Launch()
    {
        lock (_lock)
        {
            if (Alive) return null;
            if (!Directory.Exists(Path.Combine(_library, "androidtvremote2"))) return "its library isn't installed (scripts/linux/tv-library.sh)";
            Directory.CreateDirectory(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var info = new ProcessStartInfo("/usr/bin/python3") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "-I", "-B", Path.Combine(AppContext.BaseDirectory, "tv-remote.py"), _library, _folder }) info.ArgumentList.Add(a);
            try { _script = Process.Start(info)!; }
            catch (System.ComponentModel.Win32Exception ex) { return ex.Message; }
            var script = _script;
            string last = "";
            script.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } d) last = d; };
            script.BeginErrorReadLine();
            _ = Task.Run(async () =>
            {
                try { while (await script.StandardOutput.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line) Take(line); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                foreach (var w in _waiting.Values) w.TrySetResult(new() { ["ok"] = false, ["problem"] = "the connection stopped" });
                if (_stop.IsCancellationRequested) return;
                Log.Write($"TV: the remote control stopped{(last.Length > 0 ? $" ({last})" : "")}.");
                Set(State with { Connected = false, Problem = "the remote control stopped" });
            });
            return null;
        }
    }

    private async Task RunAsync()
    {
        for (var wait = 5; !_stop.IsCancellationRequested; wait = Math.Min(wait * 2, 300))
        {
            if (Launch() is { } cant) { Log.Write($"TV: {cant}."); Set(State with { Connected = false, Problem = cant }); }
            else
            {
                await AskAsync(new() { ["do"] = "start", ["address"] = Settings.Address, ["id"] = Settings.Id, ["seen"] = Settings.Seen }, 5, _stop.Token).ConfigureAwait(false);
                try { await _script!.WaitForExitAsync(_stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
            if (Settings.Address.Length == 0) return;
            try { await Task.Delay(TimeSpan.FromSeconds(wait), _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    private void Take(string line)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { return; }
        if (o?["n"] is JsonValue n && _waiting.TryRemove(n.GetValue<int>(), out var waiting)) { waiting.TrySetResult(o); return; }
        if (o?["state"] is not JsonObject s) return;
        var now = new TvState(s["connected"]?.GetValue<bool>() == true, s["on"]?.GetValue<bool>(), s["app"]?.ToString() ?? "", s["volume"]?.GetValue<int>(), s["volume_max"]?.GetValue<int>() ?? 100, s["muted"]?.GetValue<bool>() == true, s["address"]?.ToString() ?? "", s["problem"]?.ToString());
        if (now.Connected != State.Connected || now.Problem != State.Problem) Log.Write(now.Connected ? "TV: connected." : $"TV: not connected, {now.Problem}.");
        if (now.Connected && now.Address != Settings.Address) { Log.Write("TV: it has another address now."); Settings.Address = now.Address; Save(); }
        Set(now);
    }

    private void Set(TvState now)
    {
        TaskCompletionSource before;
        lock (_lock) { State = now; before = _changed; _changed = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        before.TrySetResult();
        Changed?.Invoke();
    }

    private async Task<JsonObject> AskAsync(JsonObject ask, int seconds, CancellationToken ct)
    {
        static JsonObject No(string why) => new() { ["ok"] = false, ["problem"] = why };
        if (!Alive) return No("the remote control isn't running");
        var n = Interlocked.Increment(ref _n);
        ask["n"] = n;
        var answer = _waiting[n] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _write.WaitAsync(ct).ConfigureAwait(false);
            try { await _script!.StandardInput.WriteLineAsync(ask.ToJsonString()).ConfigureAwait(false); await _script.StandardInput.FlushAsync(ct).ConfigureAwait(false); }
            finally { _write.Release(); }
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { return No("it doesn't answer"); }
        finally { _waiting.TryRemove(n, out _); }
    }

    private static string? Problem(JsonObject r) => r["ok"]?.GetValue<bool>() == true ? null : r["problem"]?.ToString() ?? "it doesn't answer";

    public async Task<string?> KeyAsync(string key, CancellationToken ct) => Problem(await AskAsync(new() { ["do"] = "key", ["name"] = key }, 5, ct).ConfigureAwait(false));
    public async Task<string?> LinkAsync(string url, CancellationToken ct) => Problem(await AskAsync(new() { ["do"] = "link", ["url"] = url }, 5, ct).ConfigureAwait(false));

    public async Task<bool> UntilAsync(Func<TvState, bool> there, TimeSpan patience, CancellationToken ct)
    {
        var end = DateTime.UtcNow + patience;
        while (true)
        {
            Task changed;
            lock (_lock) { if (there(State)) return true; changed = _changed.Task; }
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            await Task.WhenAny(changed, Task.Delay(left, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }

    public async Task WakeAsync(CancellationToken ct)
    {
        // Its network card answers to its Bluetooth address or the one before it, as they were given out together.
        if (WakeOnLan.TryParseMac(Settings.Id, out var mac))
        {
            try
            {
                using var udp = new UdpClient { EnableBroadcast = true };
                var before = (byte[])mac.Clone();
                before[5]--;
                foreach (var m in new[] { mac, before }) await udp.SendAsync(WakeOnLan.MagicPacket(m), new IPEndPoint(IPAddress.Broadcast, WakeOnLan.Port), ct).ConfigureAwait(false);
            }
            catch (SocketException) { }
        }
        await AskAsync(new() { ["do"] = "again" }, 3, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ pairing: a code on the TV's screen, typed by him

    /// <summary>Shows the code on the TV. Without an address: the one Android TV on the network.</summary>
    public async Task<string?> PairAsync(string address, CancellationToken ct)
    {
        if (Launch() is { } cant) return cant;
        if (address.Length == 0)
        {
            var found = (await AskAsync(new() { ["do"] = "find" }, 10, ct).ConfigureAwait(false))["found"] as JsonArray ?? [];
            if (found.Count != 1) return found.Count == 0 ? "I don't see an Android TV on the network. Give its address: jarvis tv pair 192.168.1.20" : $"there are several: {string.Join(", ", found.Select(f => $"{f!["name"]} ({f["address"]})"))}. Give the address of the right one";
            (address, Settings.Name) = (found[0]!["address"]!.ToString(), found[0]!["name"]!.ToString());
        }
        if (!IPAddress.TryParse(address, out var ip) || !HomeNetwork.IsHome(ip, false)) return "that isn't an address on your home network";
        var started = await AskAsync(new() { ["do"] = "pair", ["address"] = address }, 30, ct).ConfigureAwait(false);
        if (Problem(started) is { } problem) return problem;
        started["address"] = address;
        _pairing = started;
        return null;
    }

    public async Task<string?> CodeAsync(string code, CancellationToken ct)
    {
        if (_pairing is not { } p) return "no pairing is under way";
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[0-9A-Fa-f]{6}$")) return "the code has six characters, 0-9 and A-F";
        if (Problem(await AskAsync(new() { ["do"] = "code", ["code"] = code }, 15, ct).ConfigureAwait(false)) is { } problem) return problem;
        _pairing = null;
        var first = _runs == 0;
        (Settings.Address, Settings.Id, Settings.Seen) = (p["address"]!.ToString(), p["id"]!.ToString(), p["seen"]!.ToString());
        Save();
        if (first) Start();
        else await AskAsync(new() { ["do"] = "start", ["address"] = Settings.Address, ["id"] = Settings.Id, ["seen"] = Settings.Seen }, 5, ct).ConfigureAwait(false);
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { if (Alive) _script!.Kill(); } catch (InvalidOperationException) { }
        _script?.Dispose();
    }
}
