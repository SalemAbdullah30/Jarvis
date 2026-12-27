using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Home;

/// <summary>
/// HTTP to devices at home, and nowhere else: every connection is checked, no proxy, no following to another place, nothing longer than 8 MB. Most devices sign their own
/// certificate: the one shown when it was added is remembered, and later only that one gets the key.
/// </summary>
public static class HomeHttp
{
    private const int Most = 8 * 1024 * 1024;
    private static readonly HttpClient Plain = Make(null, "", null);
    private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<string, HttpClient> Pinned = new();

    private static HttpClient Make(NetworkCredential? who, string print, Action<string>? shown) => new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20), Credentials = who,
        ConnectCallback = async (to, ct) =>
        {
            if (!IPAddress.TryParse(to.DnsEndPoint.Host, out var ip) || !HomeAddress.Allowed(ip)) throw new HttpRequestException("not on the home network");
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await s.ConnectAsync(ip.MapToIPv4(), to.DnsEndPoint.Port, ct).ConfigureAwait(false); return new NetworkStream(s, true); }
            catch { s.Dispose(); throw; }
        },
        SslOptions = new()
        {
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                var its = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();
                shown?.Invoke(its);
                return print.Length > 0 ? print == its : shown is not null;
            },
        },
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = Most };

    /// <param name="print">The certificate's SHA-256 from when it was added; empty while it's being added.</param>
    /// <param name="shown">Told the certificate's SHA-256.</param>
    /// <param name="who">For devices that ask for a name and password (Digest or Basic).</param>
    public static async Task<(int Status, byte[] Body, string Type)> SendAsync(HttpMethod method, string url, HttpContent? body, CancellationToken ct, string print = "", Action<string>? shown = null, string bearer = "", (string User, string Password)? who = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body };
        if (bearer.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        var own = who is { Password.Length: > 0 } w ? Make(new NetworkCredential(w.User, w.Password), print, shown) : shown is not null ? Make(null, print, shown) : null;
        try
        {
            using var r = await (own ?? (print.Length > 0 ? Pinned.GetOrAdd(print, p => Make(null, p, null)) : Plain)).SendAsync(request, ct).ConfigureAwait(false);
            return ((int)r.StatusCode, await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), r.Content.Headers.ContentType?.MediaType ?? "");
        }
        finally { own?.Dispose(); }
    }

    /// <summary>What it answered as JSON. No answer, or one that isn't, is an exception the caller of the driver turns into "it doesn't answer".</summary>
    public static async Task<JsonNode?> JsonAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct, string print = "", Action<string>? shown = null, string bearer = "", (string User, string Password)? who = null)
    {
        var (status, data, _) = await SendAsync(method, url, body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct, print, shown, bearer, who).ConfigureAwait(false);
        if (status is 401 or 403) throw new NotAllowedException();
        if (status is < 200 or > 299) throw new HttpRequestException($"status {status}", null, (HttpStatusCode)status);
        return data.Length == 0 ? null : JsonNode.Parse(data);
    }

    /// <summary>A stream that stays open (MJPEG). The caller lets go of both.</summary>
    public static async Task<(HttpClient Client, HttpResponseMessage Response)> OpenAsync(string url, (string User, string Password)? who, CancellationToken ct)
    {
        var client = Make(who is { Password.Length: > 0 } w ? new(w.User, w.Password) : null, "", null);
        client.Timeout = Timeout.InfiniteTimeSpan;
        try { return (client, await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false)); }
        catch { client.Dispose(); throw; }
    }
}

/// <summary>It's there, but the key or password isn't right any more.</summary>
public sealed class NotAllowedException() : HttpRequestException("not allowed");

/// <summary>Reading JSON from devices, which leave things out as they like.</summary>
public static class Loose
{
    public static double? Num(this JsonNode? n) => n is JsonValue v ? v.GetValueKind() switch { JsonValueKind.Number => double.Parse(v.ToJsonString(), global::System.Globalization.CultureInfo.InvariantCulture), JsonValueKind.String when double.TryParse(v.ToString(), global::System.Globalization.CultureInfo.InvariantCulture, out var d) => d, _ => null } : null;
    public static bool? Bool(this JsonNode? n) => n is JsonValue v ? v.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Number => n.Num() != 0, _ => null } : null;
    public static string Str(this JsonNode? n) => n is JsonValue v ? v.ToString() : "";

    /// <summary>"rrggbb" to hue (0-360) and saturation (0-1), and back at full brightness.</summary>
    public static (double Hue, double Saturation) HueOf(string hex)
    {
        var n = Convert.ToInt32(hex, 16);
        var (r, g, b) = ((n >> 16 & 255) / 255.0, (n >> 8 & 255) / 255.0, (n & 255) / 255.0);
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        var d = max - min;
        var h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h < 0 ? h + 360 : h, max == 0 ? 0 : d / max);
    }

    public static string Hex(double hue, double saturation)
    {
        double F(double n) { var k = (n + hue / 60) % 6; return 1 - saturation * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k))); }
        return $"{(int)Math.Round(F(5) * 255):x2}{(int)Math.Round(F(3) * 255):x2}{(int)Math.Round(F(1) * 255):x2}";
    }

    public static (int R, int G, int B) Rgb(string hex) { var n = Convert.ToInt32(hex, 16); return (n >> 16 & 255, n >> 8 & 255, n & 255); }
}
