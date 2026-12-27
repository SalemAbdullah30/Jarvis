using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The room's sound, for the JARVIS service. The microphone and the speakers belong to the signed-in person's PipeWire, which the service's account can't
/// reach; so the desktop helper passes the sound on, on 127.0.0.1 only and only to who knows the key. One line of JSON in, one line back, then plain sound:
/// "listen" gives the microphone (16 kHz, 16-bit, mono; a tenth of a second without echo and noise, then the same tenth as it came in, and so on) until it's unplugged or the caller goes; "play" takes sound and plays it on
/// the output in use; "devices", "output" and "volume" show and choose. Nothing is written to disk.
/// </summary>
internal sealed class SoundDoor(int port, string key, bool limited = false) : IDisposable
{
    private const string Pipes = "pipewire";
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _mic = new(1, 1);
    private TcpListener? _listener;
    private CancellationTokenSource? _listening;

    public string? Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
        }
        catch (SocketException ex) { return $"port {port} is in use or blocked ({ex.SocketErrorCode})."; }
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => ServeAsync(client));
                }
                catch (OperationCanceledException) { return; }
                catch (SocketException) { await Task.Delay(200); }
            }
        });
        return null;
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            hello.CancelAfter(TimeSpan.FromSeconds(5));
            if (await SoundLink.LineAsync(stream, hello.Token) is not { } line || JsonNode.Parse(line) is not JsonObject ask) return;
            string S(string name) => ask[name]?.ToString() ?? "";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(S("key")), Encoding.UTF8.GetBytes(key))) { await SoundLink.SendAsync(stream, new() { ["ok"] = false, ["problem"] = "refused" }, _stop.Token); return; }
            if (limited && !AgentLimits.Sound(S("do"))) { await SoundLink.SendAsync(stream, new() { ["ok"] = false, ["problem"] = "not allowed on this computer" }, _stop.Token); return; }
            switch (S("do"))
            {
                case "listen": await ListenAsync(client, stream, S("mic")); break;
                case "play": await PlayAsync(stream, int.TryParse(S("rate"), out var rate) ? Math.Clamp(rate, 8000, 48000) : 24000); break;
                case "devices": await SoundLink.SendAsync(stream, await DevicesAsync(_stop.Token), _stop.Token); break;
                case "output":
                    var (ok, say) = await Speakers.SetAsync(S("to"), _stop.Token);
                    await SoundLink.SendAsync(stream, new() { ["ok"] = ok, ["problem"] = ok ? null : say }, _stop.Token);
                    break;
                case "volume":
                    var set = int.TryParse(S("to"), out var percent) && percent is >= 0 and <= 100 && (await Tool.RunAsync("wpctl", ["set-volume", "@DEFAULT_AUDIO_SINK@", $"{percent}%"], TimeSpan.FromSeconds(5), _stop.Token)).Exit == 0;
                    await SoundLink.SendAsync(stream, new() { ["ok"] = set, ["problem"] = set ? null : "The volume goes from 0 to 100." }, _stop.Token);
                    break;
                default: await SoundLink.SendAsync(stream, new() { ["ok"] = false, ["problem"] = "unknown" }, _stop.Token); break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Text.Json.JsonException or SocketException or ObjectDisposedException) { }
        catch (Exception ex) { Log.Write($"Room sound: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static async Task<IReadOnlyList<RoomMic>> MicsAsync(CancellationToken ct) => RoomAudio.Mics((await Tool.RunAsync("pw-dump", [], TimeSpan.FromSeconds(5), ct, 8 * 1024 * 1024, errors: false)).Output);

    private static async Task<JsonObject> DevicesAsync(CancellationToken ct) => new()
    {
        ["ok"] = true,
        ["mics"] = new JsonArray([.. (await MicsAsync(ct)).Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Name, ["webcam"] = m.Webcam })]),
        ["outputs"] = new JsonArray([.. (await Speakers.AllAsync(ct)).Select(o => (JsonNode)new JsonObject { ["name"] = o.Said, ["current"] = o.Current })]),
        ["volume"] = await Speakers.VolumeAsync(ct),
    };

    // ------------------------------------------------------------ the microphone

    private async Task ListenAsync(TcpClient client, NetworkStream stream, string wanted)
    {
        // One listener at a time. A new one means the service restarted or he chose another microphone: the old one goes.
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var before = Interlocked.Exchange(ref _listening, mine);
        try { before?.Cancel(); } catch (ObjectDisposedException) { }
        await _mic.WaitAsync(mine.Token);
        Process? echo = null, record = null, plain = null;
        try
        {
            var mics = await MicsAsync(mine.Token);
            if (mics.FirstOrDefault(m => m.Id == wanted) is not { } mic)
            {
                await SoundLink.SendAsync(stream, new() { ["ok"] = false, ["problem"] = mics.Count == 0 ? "PipeWire shows no microphone" : "it isn't plugged in" }, mine.Token);
                return;
            }
            var folder = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : Path.GetTempPath();
            var config = Path.Combine(folder, "jarvis-echo.conf");
            await File.WriteAllTextAsync(config, RoomAudio.EchoConfig(mic.Node), mine.Token);
            echo = Run(Pipes, ["-c", config], input: false);
            var clean = await AppearsAsync(RoomAudio.CleanMic, echo, mine.Token);
            if (!clean) { Kill(echo); echo = null; }
            // Without the canceller he still hears; the service then doesn't listen while he talks.
            static Process? Record(string node) => Run("pw-record", ["--target", node, "--raw", "--rate", "16000", "--channels", "1", "--format", "s16", "--latency", "40ms",
                "-P", "{ node.name = jarvis.listening node.description = \"JARVIS listening\" node.dont-fallback = true node.dont-reconnect = true }", "-"], input: false);
            plain = Record(mic.Node);
            record = clean ? Record(RoomAudio.CleanMic) : null;
            if (plain is null) { await SoundLink.SendAsync(stream, new() { ["ok"] = false, ["problem"] = "pw-record isn't installed (sudo apt install pipewire-bin)" }, mine.Token); return; }
            await SoundLink.SendAsync(stream, new() { ["ok"] = true, ["name"] = mic.Name, ["echo"] = clean }, mine.Token);
            Log.Write($"Room mic: {mic.Name}{(clean ? ", echo and noise removed" : ", without the echo canceller")}.");
            var watch = WatchAsync(client, mic, echo, mine);
            try
            {
                var buffer = new byte[2 * MicStream.ChunkBytes];
                while (true)
                {
                    await plain.StandardOutput.BaseStream.ReadExactlyAsync(buffer.AsMemory(MicStream.ChunkBytes), mine.Token);
                    if (record is null) buffer.AsSpan(MicStream.ChunkBytes).CopyTo(buffer);
                    else await record.StandardOutput.BaseStream.ReadExactlyAsync(buffer.AsMemory(0, MicStream.ChunkBytes), mine.Token);
                    await stream.WriteAsync(buffer, mine.Token);
                }
            }
            finally
            {
                await mine.CancelAsync();
                await watch;
            }
        }
        finally
        {
            Kill(record);
            Kill(plain);
            Kill(echo);
            Interlocked.CompareExchange(ref _listening, null, mine);
            _mic.Release();
        }
    }

    /// <summary>Ends the listening when the microphone is unplugged, the canceller stops or the service has gone: the sound itself would only go silent.</summary>
    private static async Task WatchAsync(TcpClient client, RoomMic mic, Process? echo, CancellationTokenSource mine)
    {
        var card = "/dev/snd/by-id/" + mic.Id;
        var byId = File.Exists(card);
        try
        {
            for (var i = 1; ; i++)
            {
                await Task.Delay(1000, mine.Token);
                var why = byId && !File.Exists(card) ? "unplugged" : echo is { HasExited: true } ? "the echo canceller stopped" : client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0 ? "the service closed it"
                    : i % 20 == 0 && (await MicsAsync(mine.Token)).All(m => m.Node != mic.Node) ? "gone from PipeWire" : null;
                if (why is null) continue;
                Log.Write($"Room mic: {mic.Name}: {why}.");
                await mine.CancelAsync();
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private static async Task<bool> AppearsAsync(string node, Process? maker, CancellationToken ct)
    {
        for (var i = 0; i < 20 && maker is { HasExited: false }; i++)
        {
            await Task.Delay(150, ct);
            if ((await Tool.RunAsync("pw-dump", [], TimeSpan.FromSeconds(5), ct, 8 * 1024 * 1024, errors: false)).Output.Contains($"\"node.name\": \"{node}\"", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ the speaker

    private async Task PlayAsync(NetworkStream stream, int rate)
    {
        var player = Run("pw-cat", ["--playback", "--raw", "--rate", rate.ToString(), "--channels", "1", "--format", "s16", "--latency", "50ms", "-P", "{ node.name = jarvis.voice node.description = JARVIS }", "-"], input: true);
        await SoundLink.SendAsync(stream, new() { ["ok"] = player is not null, ["problem"] = player is null ? "pw-cat isn't installed" : null }, _stop.Token);
        if (player is null) return;
        try
        {
            var buffer = new byte[4096];
            var to = player.StandardInput.BaseStream;
            while (await stream.ReadAsync(buffer, _stop.Token) is > 0 and var n)
            {
                await to.WriteAsync(buffer.AsMemory(0, n), _stop.Token);
                await to.FlushAsync(_stop.Token);
            }
            player.StandardInput.Close(); // the rest is played, then it ends by itself
            using var cut = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var gone = Task.Run(async () => { try { _ = await stream.ReadAsync(buffer, cut.Token) > 0; } catch (Exception ex) when (ex is IOException) { return true; } catch (OperationCanceledException) { } return false; });
            var done = player.WaitForExitAsync(_stop.Token);
            // After his last word the caller only waits; a broken line in that time means "be quiet now".
            while (!done.IsCompleted) if (await Task.WhenAny(done, gone) == gone) { if (await gone) return; await done; }
            await cut.CancelAsync();
        }
        finally { Kill(player); }
    }

    private static Process? Run(string program, string[] args, bool input)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input };
        foreach (var a in args) info.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(info);
            if (p is null) return null;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            return p;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    private static void Kill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(); } catch (InvalidOperationException) { }
        p?.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Dispose();
    }
}

/// <summary>What sound comes out of on this desktop: one choice for his voice and everything else, kept by PipeWire over restarts and unplugging.</summary>
internal static class Speakers
{
    public static async Task<IReadOnlyList<SoundOutput>> AllAsync(CancellationToken ct) => SoundOutputs.Read((await Tool.RunAsync("wpctl", ["status"], TimeSpan.FromSeconds(5), ct, 64 * 1024)).Output);

    /// <summary>Of the output in use, in percent; null when it can't be read.</summary>
    public static async Task<int?> VolumeAsync(CancellationToken ct) =>
        (await Tool.RunAsync("wpctl", ["get-volume", "@DEFAULT_AUDIO_SINK@"], TimeSpan.FromSeconds(5), ct)).Output.Split(' ') is [_, var v, ..] && double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var x) ? (int)Math.Round(100 * x) : null;

    public static async Task<(bool Ok, string Say)> SetAsync(string to, CancellationToken ct)
    {
        var outputs = await AllAsync(ct);
        if ((outputs.FirstOrDefault(o => o.Said == to) ?? SoundOutputs.Find(to, outputs)) is not { } output) return (false, $"I can't tell which one that is. {SoundOutputs.List(outputs)}");
        await Tool.RunAsync("wpctl", ["set-default", output.Id], TimeSpan.FromSeconds(5), ct);
        await Task.Delay(300, ct);
        return (await AllAsync(ct)).Any(o => o.Id == output.Id && o.Current) ? (true, $"Sound comes out of {output.Said} now.") : (false, $"The sound didn't move to {output.Said}.");
    }
}

/// <summary>The service's side of the sound door.</summary>
internal sealed class SoundLink(ServerDesktopSettings settings, string keyFile)
{
    /// <summary>Asks; gives the open line and the answer, or null when the desktop isn't there (nobody signed in yet).</summary>
    public async Task<(TcpClient Line, JsonObject Answer)?> AskAsync(JsonObject ask, CancellationToken ct)
    {
        if (!settings.Enabled) return null;
        var line = new TcpClient { NoDelay = true };
        try
        {
            ask["key"] = (await File.ReadAllTextAsync(keyFile, ct).ConfigureAwait(false)).Trim();
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(TimeSpan.FromSeconds(12));
            await line.ConnectAsync(IPAddress.Loopback, settings.SoundPort, soon.Token).ConfigureAwait(false);
            await SendAsync(line.GetStream(), ask, soon.Token).ConfigureAwait(false);
            if (await LineAsync(line.GetStream(), soon.Token).ConfigureAwait(false) is { } said && JsonNode.Parse(said) is JsonObject answer) return (line, answer);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch { line.Dispose(); throw; }
        line.Dispose();
        return null;
    }

    /// <summary>For the questions with only an answer.</summary>
    public async Task<JsonObject?> TellAsync(JsonObject ask, CancellationToken ct)
    {
        if (await AskAsync(ask, ct).ConfigureAwait(false) is not { } got) return null;
        got.Line.Dispose();
        return got.Answer;
    }

    public static async Task SendAsync(NetworkStream to, JsonObject what, CancellationToken ct) => await to.WriteAsync(Encoding.UTF8.GetBytes(what.ToJsonString() + "\n"), ct).ConfigureAwait(false);

    /// <summary>One line, byte by byte: what follows it is sound and must stay in the stream.</summary>
    public static async Task<string?> LineAsync(NetworkStream from, CancellationToken ct)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (line.Count < 64 * 1024)
        {
            if (await from.ReadAsync(one, ct).ConfigureAwait(false) == 0) return null;
            if (one[0] == '\n') return Encoding.UTF8.GetString([.. line]);
            line.Add(one[0]);
        }
        return null;
    }
}
