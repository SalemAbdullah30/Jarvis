using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Jarvis.Core.Phone;

namespace Jarvis.Core.Server;

/// <summary>
/// The Windows JARVIS's pairing with the home server (data\brain.json, written by scripts\pair-server.ps1). The
/// token is sealed for this Windows account by the app; this record holds it opened.
/// </summary>
public sealed record BrainLink(string Server, int Port, string Id, string Token)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The pairing file as written (token still sealed), or null.</summary>
    public static BrainLink? Parse(string json)
    {
        try
        {
            var link = JsonSerializer.Deserialize<BrainLink>(json, Options);
            return link is null || string.IsNullOrWhiteSpace(link.Server) || string.IsNullOrWhiteSpace(link.Id) || string.IsNullOrWhiteSpace(link.Token) ? null : link;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Local first still holds: the brain must be on the home network or the owner's Tailscale. An address is
    /// checked as written; a name must be a home-network name (.local, .lan, .home.arpa) or a Tailscale name
    /// (.ts.net), and what it resolves to is checked again on every connection.
    /// </summary>
    public static bool AllowedServer(string server)
    {
        if (IPAddress.TryParse(server, out var ip)) return HomeNetwork.IsHome(ip, allowTailscale: true);
        var host = server.Trim().TrimEnd('.').ToLowerInvariant();
        return Uri.CheckHostName(host) == UriHostNameType.Dns
               && (host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal)
                   || host.EndsWith(".home.arpa", StringComparison.Ordinal) || host.EndsWith(".ts.net", StringComparison.Ordinal));
    }

    /// <summary>An HttpClient for one part of the brain ("model" or "speech"): signed requests, home addresses only.</summary>
    public HttpClient Client(string part, TimeSpan timeout) =>
        new(new BrainSigner(this, HomeOnlyHandler()))
        {
            BaseAddress = new Uri($"http://{(Server.Contains(':') ? $"[{Server}]" : Server)}:{Port}/brain/{part}/"),
            Timeout = timeout,
        };

    /// <summary>Connects only to home-network or Tailscale addresses, whatever a name resolves to.</summary>
    public static SocketsHttpHandler HomeOnlyHandler() => new()
    {
        UseProxy = false,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
            var home = addresses.Where(a => HomeNetwork.IsHome(a, allowTailscale: true)).ToList();
            if (home.Count == 0)
                throw new HttpRequestException($"{context.DnsEndPoint.Host} isn't on your home network or Tailscale, so JARVIS won't send it anything.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(home.ToArray(), context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}

/// <summary>
/// Signs every request to the brain the way the phone link checks them: id, time, a one-off nonce, and an
/// HMAC-SHA256 of method, path, time, nonce and the body's hash. The body is sent with a length (not chunked).
/// </summary>
public sealed class BrainSigner(BrainLink link, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (request.Content is not null)
        {
            var headers = request.Content.Headers.ToList();
            request.Content = new ByteArrayContent(body);
            foreach (var (name, values) in headers)
                if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) request.Content.Headers.TryAddWithoutValidation(name, values);
        }
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var path = request.RequestUri!.AbsolutePath;
        request.Headers.Remove(PhoneAuth.SignHeader);
        request.Headers.Add(PhoneAuth.IdHeader, link.Id);
        request.Headers.Add(PhoneAuth.TimeHeader, time);
        request.Headers.Add(PhoneAuth.NonceHeader, nonce);
        request.Headers.Add(PhoneAuth.SignHeader, PhoneAuth.Sign(link.Token, request.Method.Method, path, time, nonce, PhoneAuth.BodyHash(body)));
        request.Headers.ConnectionClose = true; // the server answers one request per connection
        return await base.SendAsync(request, ct).ConfigureAwait(false);
    }
}

/// <summary>Brain settings in config/jarvis.json. The pairing itself is data\brain.json (scripts\pair-server.ps1).</summary>
public sealed class BrainSettings
{
    /// <summary>Use the home server once it's paired. False: everything stays on this PC as before.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>The model (Ollama) runs on the server.</summary>
    public bool Model { get; set; } = true;
    /// <summary>Speech-to-text (whisper) runs on the server.</summary>
    public bool Speech { get; set; } = true;
}
