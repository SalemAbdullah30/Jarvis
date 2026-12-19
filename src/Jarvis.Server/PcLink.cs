using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The JARVIS on the gaming PC, seen from the server. The server pairs with the PC's Phone link like the iPhone app
/// does (a 6-digit code from the PC's HUD), then passes it PC requests as signed requests and reads back what the PC
/// did and said. The PC's own safety rules and confirmations apply there; the server can't get round them.
/// Waking the PC is Wake-on-LAN, which needs nothing on the PC but its network card set to allow it.
/// </summary>
internal sealed class PcLink(ServerPcSettings settings, string credentialsFile)
{
    private sealed record Credentials(string Address, int Port, string Id, string Token, string Pc);

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private Credentials? _credentials = Load(credentialsFile);

    public bool Paired => _credentials is not null;
    public string PcName => _credentials?.Pc is { Length: > 0 } name ? name : settings.Name;
    private string? Address => string.IsNullOrWhiteSpace(settings.Address) ? _credentials?.Address : settings.Address;
    private int Port => _credentials?.Port ?? settings.PhonePort;
    public bool CanWake => WakeOnLan.TryParseMac(settings.Mac, out _);

    private static Credentials? Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Credentials>(File.ReadAllText(file), Options) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Is JARVIS on the PC answering? (A quick connection to its Phone link; under a second when the PC is off.)</summary>
    public async Task<bool> OnlineAsync(CancellationToken ct = default)
    {
        if (Address is not { } address || !IPAddress.TryParse(address, out var ip)) return false;
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
        try
        {
            await client.ConnectAsync(ip, Port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Sends the magic packet three times to the broadcast address (ports 9 and 7). Null, or why not.</summary>
    public async Task<string?> WakeAsync()
    {
        if (!WakeOnLan.TryParseMac(settings.Mac, out var mac))
            return "I don't know your PC's network card address yet. Put it in pc.mac in /opt/jarvis/config/server.json.";
        var packet = WakeOnLan.MagicPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        var broadcast = IPAddress.Parse(settings.Broadcast);
        for (var i = 0; i < 3; i++)
        {
            await udp.SendAsync(packet, new IPEndPoint(broadcast, WakeOnLan.Port)).ConfigureAwait(false);
            await udp.SendAsync(packet, new IPEndPoint(broadcast, 7)).ConfigureAwait(false);
            await Task.Delay(100).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Pairs with the PC's Phone link using the code from the PC's HUD (Voice &amp; mic > Phone > Pair a phone).</summary>
    public async Task<string?> PairAsync(string address, int port, string code, CancellationToken ct)
    {
        if (!IPAddress.TryParse(address, out var ip) || !HomeNetwork.IsHome(ip, allowTailscale: true))
            return $"\"{address}\" isn't an address on your home network.";
        var body = new JsonObject { ["code"] = code.Trim(), ["name"] = "Home server" };
        try
        {
            using var response = await _http.PostAsync($"http://{address}:{port}/phone/pair",
                new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!response.IsSuccessStatusCode) return json?["error"]?.GetValue<string>() ?? $"the PC answered {(int)response.StatusCode}.";
            var id = json?["id"]?.GetValue<string>();
            var token = json?["token"]?.GetValue<string>();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(token)) return "the PC's answer had no pairing in it.";
            _credentials = new Credentials(address, port, id, token, json?["pc"]?.GetValue<string>() ?? "");
            ServerPaths.WritePrivate(credentialsFile, JsonSerializer.Serialize(_credentials, Options));
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return $"couldn't reach JARVIS on the PC at {address}:{port} ({ex.Message}). Is the Phone link turned on there?";
        }
    }

    /// <summary>
    /// Passes a request to JARVIS on the PC (it answers quietly: the server says the reply in the room) and waits
    /// for his turn to finish. Returns what he said, or a problem.
    /// </summary>
    public async Task<(string? Reply, string? Problem)> AskAsync(string text, CancellationToken ct)
    {
        if (_credentials is null) return (null, "I'm not linked to JARVIS on your PC yet. On the server, run: jarvis pair-pc");
        var asked = await SignedAsync(HttpMethod.Post, "/phone/ask", new JsonObject { ["text"] = text, ["pc_quiet"] = true }, ct).ConfigureAwait(false);
        if (asked.Problem is not null) return (null, asked.Problem);
        var after = asked.Json?["after"]?.GetValue<int>() ?? 0;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var state = await SignedAsync(HttpMethod.Get, "/phone/state", null, ct).ConfigureAwait(false);
            if (state.Problem is not null) return (null, state.Problem);
            if ((state.Json?["turn"]?.GetValue<int>() ?? 0) <= after) continue;
            var last = state.Json?["last"];
            var reply = last?["reply"]?.GetValue<string>();
            var problem = last?["problem"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(reply) ? (null, string.IsNullOrWhiteSpace(problem) ? "JARVIS on the PC didn't say anything." : problem) : (reply, null);
        }
        return (null, "JARVIS on the PC didn't finish within a minute and a half.");
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (_credentials is not null) await SignedAsync(HttpMethod.Post, "/phone/stop", new JsonObject(), ct).ConfigureAwait(false);
    }

    private async Task<(JsonNode? Json, string? Problem)> SignedAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        var c = _credentials!;
        var address = Address ?? c.Address;
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body.ToJsonString());
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        using var request = new HttpRequestMessage(method, $"http://{address}:{c.Port}{path}");
        request.Headers.Add(PhoneAuth.IdHeader, c.Id);
        request.Headers.Add(PhoneAuth.TimeHeader, time);
        request.Headers.Add(PhoneAuth.NonceHeader, nonce);
        request.Headers.Add(PhoneAuth.SignHeader, PhoneAuth.Sign(c.Token, method.Method, path, time, nonce, PhoneAuth.BodyHash(bytes)));
        if (body is not null) request.Content = new ByteArrayContent(bytes) { Headers = { { "Content-Type", "application/json" } } };
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return (null, $"JARVIS on the PC refused the server ({json?["error"]?.GetValue<string>()}). Pair again: jarvis pair-pc");
            return response.IsSuccessStatusCode ? (json, null) : (null, json?["error"]?.GetValue<string>() ?? $"the PC answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return (null, "JARVIS on the PC isn't answering.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "JARVIS on the PC took too long to answer.");
        }
    }
}
