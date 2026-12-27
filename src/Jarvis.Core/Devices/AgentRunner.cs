using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Phone;

namespace Jarvis.Core.Devices;

/// <summary>What pairing gave an agent. Kept in a file only it can read.</summary>
public sealed record AgentPairing(string Server, int Port, string Id, string Token, string Computer);

/// <summary>What an agent can do: one for Ubuntu, one for Windows. It answers for this computer only.</summary>
public interface IAgentWorker
{
    Task<JsonObject> HelloAsync(CancellationToken ct);
    /// <summary>200 and the answer, or another number with "error".</summary>
    Task<(int Status, JsonObject Body)> DoAsync(string method, string path, JsonObject body, CancellationToken ct);
    Task StreamAsync(JsonObject order, Stream to, CancellationToken ct);
}

/// <summary>
/// The agent's side of the link, the same on every system: it calls JARVIS and stays on the line, and calls again when the line is lost (after 1 second, then longer, at
/// most 30). Nothing listens on this computer. What's under way when the line drops is stopped.
/// </summary>
public sealed class AgentRunner(AgentPairing to, IAgentWorker worker, Action<string> log)
{
    public async Task RunAsync(CancellationToken ct)
    {
        for (var wait = 1; !ct.IsCancellationRequested;)
        {
            var began = DateTime.UtcNow;
            string why;
            try { why = await OnceAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or JsonException or ObjectDisposedException) { why = ex.Message; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { why = "it doesn't answer"; }
            catch (OperationCanceledException) { return; }
            if (DateTime.UtcNow - began > TimeSpan.FromMinutes(1)) wait = 1;
            if (wait is 1 or 30) log($"Not connected to JARVIS: {why}. Trying again.");
            // Not all at the same moment after JARVIS restarts.
            try { await Task.Delay(TimeSpan.FromSeconds(wait + Random.Shared.NextDouble()), ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            wait = Math.Min(30, wait * 2);
        }
    }

    /// <summary>A signed request that is answered with an open line instead of a page.</summary>
    private async Task<(TcpClient Line, string Nonce)> OpenAsync(string path, CancellationToken ct)
    {
        var line = new TcpClient { NoDelay = true };
        try
        {
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(TimeSpan.FromSeconds(12));
            await line.ConnectAsync(to.Server, to.Port, soon.Token).ConfigureAwait(false);
            if (line.Client.RemoteEndPoint is not System.Net.IPEndPoint at || !Vision.CameraNetwork.Private(at.Address)) throw new IOException("that isn't a Tailscale address");
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var head = $"POST {path} HTTP/1.1\r\nHost: jarvis\r\n{PhoneAuth.IdHeader}: {to.Id}\r\n{PhoneAuth.TimeHeader}: {time}\r\n{PhoneAuth.NonceHeader}: {nonce}\r\n{PhoneAuth.SignHeader}: {PhoneAuth.Sign(to.Token, "POST", path, time, nonce, PhoneAuth.BodyHash([]))}\r\nContent-Length: 0\r\n\r\n";
            var stream = line.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), soon.Token).ConfigureAwait(false);
            // The head byte by byte: what follows it is already the link.
            var (answer, one) = (new StringBuilder(), new byte[1]);
            while (!answer.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (answer.Length > 4000 || await stream.ReadAsync(one, soon.Token).ConfigureAwait(false) == 0) throw new IOException("it hung up");
                answer.Append((char)one[0]);
            }
            var status = answer.ToString().Split(' ') is [_, var s, ..] ? s : "";
            if (status != "200") throw new IOException(status == "401" ? "it doesn't know this computer any more (removed, or the clock here is wrong). Pair it again" : status == "403" ? "it only takes agents through Tailscale" : $"it answered {status}");
            return (line, nonce);
        }
        catch { line.Dispose(); throw; }
    }

    private async Task<string> OnceAsync(CancellationToken ct)
    {
        var (line, nonce) = await OpenAsync(AgentWire.LinkPath, ct).ConfigureAwait(false);
        using var open = line;
        using var wire = new AgentWire(line.GetStream(), to.Token, nonce, server: false);
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await wire.SendAsync(new() { ["hello"] = await worker.HelloAsync(ct).ConfigureAwait(false) }, ct).ConfigureAwait(false);
        log("Connected to JARVIS.");
        var running = new System.Collections.Concurrent.ConcurrentDictionary<long, CancellationTokenSource>();
        try
        {
            while (await wire.ReceiveAsync(ct).ConfigureAwait(false) is { } m)
            {
                if (m["ping"] is not null) { await wire.SendAsync(new() { ["pong"] = true }, ct).ConfigureAwait(false); continue; }
                if (m["cancel"]?.GetValue<long>() is { } stop) { if (running.TryGetValue(stop, out var it)) try { await it.CancelAsync().ConfigureAwait(false); } catch (ObjectDisposedException) { } continue; }
                if (m["id"]?.GetValue<long>() is not { } id) continue;
                var mine = running[id] = CancellationTokenSource.CreateLinkedTokenSource(over.Token);
                _ = Task.Run(async () =>
                {
                    try { await AnswerAsync(wire, id, m, mine.Token, over.Token).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException) { }
                    finally { running.TryRemove(id, out _); mine.Dispose(); }
                }, CancellationToken.None);
            }
            return "it hung up";
        }
        finally { await over.CancelAsync().ConfigureAwait(false); }
    }

    private async Task AnswerAsync(AgentWire wire, long id, JsonObject m, CancellationToken ct, CancellationToken over)
    {
        var (path, body) = (m["path"]?.ToString() ?? "", m["body"] as JsonObject ?? []);
        if (path == "/desktop/watch")
        {
            // Pictures go on a line of their own, so an order never waits behind them.
            var key = body["key"]?.ToString() ?? "";
            var line = (await OpenAsync(AgentWire.StreamPrefix + key, over).ConfigureAwait(false)).Line;
            await wire.SendAsync(new() { ["answer"] = id, ["status"] = 200, ["body"] = new JsonObject { ["ok"] = true } }, over).ConfigureAwait(false);
            using (line) await worker.StreamAsync(body, line.GetStream(), over).ConfigureAwait(false);
            return;
        }
        (int Status, JsonObject Body) done;
        try { done = await worker.DoAsync(m["method"]?.ToString() ?? "POST", path, body, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!over.IsCancellationRequested) { return; } // nobody waits for it any more
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"{path} failed: {ex.GetType().Name}: {ex.Message}");
            done = (500, new() { ["ok"] = false, ["say"] = "Something went wrong there; that computer's own log says what.", ["error"] = "failed" });
        }
        await wire.SendAsync(new() { ["answer"] = id, ["status"] = done.Status, ["body"] = done.Body }, over).ConfigureAwait(false);
    }

    /// <summary>Pairs this computer with the code JARVIS gave. The key is made there and never shown.</summary>
    public static async Task<(AgentPairing? Desk, AgentPairing? System, string? Problem)> PairAsync(string server, int port, string code, string name, string platform, bool production, bool system, CancellationToken ct)
    {
        using var http = Vision.CameraClient.TailscaleOnly(TimeSpan.FromSeconds(15)); // the key travels in the answer
        try
        {
            var ask = new JsonObject { ["code"] = code.Trim(), ["name"] = name, ["kind"] = AgentWire.Kind, ["platform"] = platform, ["production"] = production, ["system"] = system };
            using var response = await http.PostAsync($"http://{server}:{port}/phone/pair", new StringContent(ask.ToJsonString(), Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            var a = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!response.IsSuccessStatusCode) return (null, null, a?["error"]?.ToString() ?? $"JARVIS answered {(int)response.StatusCode}.");
            string S(string n) => a?[n]?.ToString() ?? "";
            if (S("token").Length == 0 || S("computer").Length == 0) return (null, null, "JARVIS on the server is too old for this agent. Update it first.");
            return (new(server, port, S("id"), S("token"), S("computer")), S("system_token").Length > 0 ? new(server, port, S("system_id"), S("system_token"), S("computer")) : null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return (null, null, $"I can't reach JARVIS at {server}:{port}. Is Tailscale on here and there?"); }
    }
}
