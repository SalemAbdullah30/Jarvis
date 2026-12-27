using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Core.Home;

/// <summary>
/// Cameras on the home network that give single pictures: by ONVIF (most brands, once it's turned on in the camera), or at an address he knows. Their H.264 stream (RTSP) isn't
/// used; live is one picture after the other. Nothing is kept.
/// </summary>
public sealed class NetworkCameraBrand(HomeKeys keys) : Brand
{
    public override string Name => "camera";
    public override string Title => "Network camera (ONVIF)";
    public override string Category => "camera";
    public override string Detail => "ONVIF, or a picture address you know";
    public override IReadOnlyList<string> Steps => ["In the camera's own app or page turn on ONVIF, and make a user for it if it asks for one."];
    public override IReadOnlyList<HomeField> Fields => [Where, new("name", "Name", Hint: "For example Front door"), new("user", "User name"), new("password", "Password", "secret"), new("path", "Picture address", Hint: "Only without ONVIF: what comes after the address, for example /snapshot.jpg")];

    private const string Ask = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\"><e:Header><w:MessageID>uuid:{0}</w:MessageID><w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To><w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header><e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>";
    public override IReadOnlyList<(int Port, byte[] Packet)> Probes => [(3702, Encoding.UTF8.GetBytes(Ask.Replace("{0}", Guid.NewGuid().ToString(), StringComparison.Ordinal)))];

    public override Found? Recognize(Sighting s)
    {
        var said = s.Way == "udp" && s.Service == "3702" ? Encoding.UTF8.GetString(s.Raw) : "";
        if (!said.Contains("NetworkVideoTransmitter", StringComparison.Ordinal)) return null;
        string Scope(string what) => Regex.Match(said, $@"onvif://www\.onvif\.org/{what}/([^\s<]+)") is { Success: true } m ? Uri.UnescapeDataString(m.Groups[1].Value) : "";
        return new(Name, HomeTalk.Clean(Scope("name") is { Length: > 0 } n ? n : "Camera", "camera"), Category, HomeTalk.Clean(Scope("hardware"), " ").Trim(), s.Address, Regex.Match(said, @"uuid:([0-9A-Fa-f-]{36})").Groups[1].Value.ToLowerInvariant());
    }

    private static (string, string)? Who(string key) => key.Split('\n') is [var u, var p] && p.Length > 0 ? (u, p) : null;

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var (at, path) = (fields["address"], fields.GetValueOrDefault("path", ""));
        var port = Regex.Match(fields.GetValueOrDefault("typed", ""), @":(\d{1,5})(?:/|$)") is { Success: true } m ? m.Groups[1].Value : "80";
        var key = fields.GetValueOrDefault("user", "") + "\n" + fields.GetValueOrDefault("password", "");
        string url;
        if (path.Length > 0) url = $"http://{at}:{port}/{path.TrimStart('/')}";
        else
        {
            var (snapshot, problem) = await OnvifAsync($"http://{at}:{port}/onvif/device_service", Who(key), ct).ConfigureAwait(false);
            if (snapshot is null) return PairStep.No(problem!);
            // Whatever address it gives for itself: only this camera is ever asked, or gets the password.
            var u = new Uri(snapshot);
            url = $"http://{at}:{u.Port}{u.PathAndQuery}";
        }
        var first = await OneAsync(url, key, ct).ConfigureAwait(false);
        if (first.Problem is { } no) return PairStep.No(no);
        var camera = New(fields.GetValueOrDefault("name", "") is { Length: > 0 } n ? n : found?.Name ?? "Camera", "camera", Name, at, found?.Serial ?? "", url[(url.IndexOf(at, StringComparison.Ordinal) + at.Length)..], "live");
        return PairStep.Done(key == "\n" ? "" : key, camera);
    }

    /// <summary>Where it gives a picture, asked by ONVIF: its services, its first profile, that profile's address.</summary>
    private static async Task<(string? Url, string? Problem)> OnvifAsync(string service, (string User, string Password)? who, CancellationToken ct)
    {
        async Task<System.Xml.Linq.XDocument> Call(string url, string body, string security)
        {
            var text = $"<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Header>{security}</s:Header><s:Body>{body}</s:Body></s:Envelope>";
            var (status, data, _) = await HomeHttp.SendAsync(HttpMethod.Post, url, new StringContent(text, Encoding.UTF8, "application/soap+xml"), ct, who: who).ConfigureAwait(false);
            if (status is 401 or 403 || status >= 400 && Encoding.UTF8.GetString(data).Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase)) throw new NotAllowedException();
            return status == 200 ? SonosBrand.Xml(data) : throw new HttpRequestException($"status {status}");
        }
        try
        {
            // The password goes as a digest with the camera's own time in it; its clock is often wrong.
            var at = DateTime.UtcNow;
            var clock = await Call(service, "<GetSystemDateAndTime xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/>", "").ConfigureAwait(false);
            if (clock.Descendants().FirstOrDefault(e => e.Name.LocalName == "UTCDateTime") is { } u && int.TryParse(SonosBrand.Value(u, "Year"), out var y) && y is > 2000 and < 2100)
                at = new DateTime(y, int.Parse(SonosBrand.Value(u, "Month"), CultureInfo.InvariantCulture), int.Parse(SonosBrand.Value(u, "Day"), CultureInfo.InvariantCulture), int.Parse(SonosBrand.Value(u, "Hour"), CultureInfo.InvariantCulture), int.Parse(SonosBrand.Value(u, "Minute"), CultureInfo.InvariantCulture), int.Parse(SonosBrand.Value(u, "Second"), CultureInfo.InvariantCulture), DateTimeKind.Utc);
            string Security() => who is var (user, password) ? Token(user, password, at, RandomNumberGenerator.GetBytes(16)) : "";
            var services = await Call(service, "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>Media</Category></GetCapabilities>", Security()).ConfigureAwait(false);
            var media = services.Descendants().FirstOrDefault(e => e.Name.LocalName == "Media") is { } x ? SonosBrand.Value(x, "XAddr") : "";
            if (!Uri.TryCreate(media, UriKind.Absolute, out var told)) return (null, "The camera speaks ONVIF but offers no pictures that way");
            var url = new UriBuilder(told) { Scheme = "http", Host = new Uri(service).Host }.Uri.ToString();
            var profiles = await Call(url, "<GetProfiles xmlns=\"http://www.onvif.org/ver10/media/wsdl\"/>", Security()).ConfigureAwait(false);
            if (profiles.Descendants().FirstOrDefault(e => e.Name.LocalName == "Profiles")?.Attribute("token")?.Value is not { } token) return (null, "The camera has no picture set up");
            var shot = await Call(url, $"<GetSnapshotUri xmlns=\"http://www.onvif.org/ver10/media/wsdl\"><ProfileToken>{WebUtility.HtmlEncode(token)}</ProfileToken></GetSnapshotUri>", Security()).ConfigureAwait(false);
            return SonosBrand.Value(shot, "Uri").Trim() is { Length: > 0 } uri && Uri.TryCreate(uri, UriKind.Absolute, out _) ? (uri, null) : (null, "This camera gives no single pictures by ONVIF. If you know its picture address, fill that in");
        }
        catch (NotAllowedException) { return (null, who is null ? "The camera asks for a user name and password" : "The camera refuses that user name and password"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { return (null, "It doesn't answer to ONVIF there. Turn ONVIF on in the camera, or fill in its picture address"); }
    }

    public static string Token(string user, string password, DateTime at, byte[] nonce)
    {
        var created = at.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var digest = Convert.ToBase64String(SHA1.HashData([.. nonce, .. Encoding.UTF8.GetBytes(created + password)])); // what ONVIF prescribes
        const string wss = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-";
        return $"<Security s:mustUnderstand=\"1\" xmlns=\"{wss}wssecurity-secext-1.0.xsd\"><UsernameToken><Username>{WebUtility.HtmlEncode(user)}</Username><Password Type=\"{wss}username-token-profile-1.0#PasswordDigest\">{digest}</Password><Nonce EncodingType=\"{wss}soap-message-security-1.0#Base64Binary\">{Convert.ToBase64String(nonce)}</Nonce><Created xmlns=\"{wss}wssecurity-utility-1.0.xsd\">{created}</Created></UsernameToken></Security>";
    }

    private static string Url(HomeDevice d) => $"http://{d.Address}{d.Part}";

    private static async Task<CameraShot> OneAsync(string url, string key, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(8));
        var (client, r) = await HomeHttp.OpenAsync(url, Who(key), within.Token).ConfigureAwait(false);
        using (client) using (r)
        {
            if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return CameraShot.Failed("the camera refuses that user name and password");
            if (!r.IsSuccessStatusCode) return CameraShot.Failed("the camera has no picture at that address");
            await using var s = await r.Content.ReadAsStreamAsync(within.Token).ConfigureAwait(false);
            await foreach (var jpeg in JpegStream.ReadAsync(s, within.Token).ConfigureAwait(false)) return new(jpeg, null) { Taken = DateTime.UtcNow };
            return CameraShot.Failed("what the camera sends isn't a picture");
        }
    }

    public Task<CameraShot> TakeAsync(HomeDevice d, CancellationToken ct) => OneAsync(Url(d), keys.Of(d), ct);

    /// <summary>Live: its own running pictures (MJPEG) if that's what the address gives, else one after the other, at most five a second.</summary>
    public async Task<string?> WatchAsync(HomeDevice d, Action<CameraShot> frame, CancellationToken ct)
    {
        while (true)
        {
            var (client, r) = await HomeHttp.OpenAsync(Url(d), Who(keys.Of(d)), ct).ConfigureAwait(false);
            using (client) using (r)
            {
                if (!r.IsSuccessStatusCode) return "the camera gives no picture now";
                await using var s = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var many = 0;
                await foreach (var jpeg in JpegStream.ReadAsync(s, ct).ConfigureAwait(false)) { frame(new(jpeg, null) { Taken = DateTime.UtcNow }); many++; }
                if (many == 0) return "the camera gives no picture now";
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct) => (await TakeAsync(d, ct).ConfigureAwait(false)).Problem is { } p ? new(null, Problem: p) : new(null);
}

/// <summary>Whole JPEG pictures out of a stream: one, or many with a boundary between them.</summary>
public static class JpegStream
{
    public static async IAsyncEnumerable<byte[]> ReadAsync(Stream from, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var (have, block) = (new MemoryStream(), new byte[65536]);

        while (true)
        {
            var n = await from.ReadAsync(block, ct).ConfigureAwait(false);
            if (n > 0) have.Write(block, 0, n);
            while (Cut(have) is { } picture) yield return picture;
            if (n == 0 || have.Length > 12 * 1024 * 1024) yield break;
        }
    }

    private static byte[]? Cut(MemoryStream have)
    {
        var d = have.GetBuffer().AsSpan(0, (int)have.Length);
        var start = d.IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
        if (start < 0) { var keep = d[Math.Max(0, d.Length - 2)..].ToArray(); have.SetLength(0); have.Write(keep); return null; }
        // A small picture may sit inside the big one (Exif): its end doesn't count.
        var depth = 0;
        for (var i = start; i + 1 < d.Length; i++)
        {
            if (d[i] != 0xFF) continue;
            if (d[i + 1] == 0xD8 && i + 2 < d.Length && d[i + 2] == 0xFF) depth++;
            else if (d[i + 1] == 0xD9 && --depth == 0)
            {
                var (picture, rest) = (d[start..(i + 2)].ToArray(), d[(i + 2)..].ToArray());
                have.SetLength(0); have.Write(rest);
                return picture;
            }
        }

        return null;
    }
}

/// <summary>The cameras among his devices, for the rest of JARVIS the same as one on a cable. Ids are "net:ID".</summary>
public sealed class HomeCameras(HomeDevices home) : ICameraSource
{
    public const string Prefix = "net:", Role = "room";
    private readonly global::System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, string? Problem)> _last = new();
    private readonly global::System.Collections.Concurrent.ConcurrentDictionary<string, byte> _asking = new();

    private IEnumerable<HomeDevice> Mine => home.All.Where(d => d.Enabled && d.Kind == "camera");
    private HomeDevice? Of(string id) => Mine.FirstOrDefault(d => Prefix + d.Id == id);

    /// <summary>How each one was when it was last asked; asked again in the background when that's a minute ago.</summary>
    public IReadOnlyList<CameraInfo> Cameras() =>
    [
        .. Mine.Select(d =>
        {
            var known = _last.TryGetValue(d.Id, out var last);
            if ((!known || DateTime.UtcNow - last.At > TimeSpan.FromMinutes(1)) && _asking.TryAdd(d.Id, 0)) _ = Task.Run(async () => { try { await CheckAsync(d, CancellationToken.None).ConfigureAwait(false); } finally { _asking.TryRemove(d.Id, out _); } });
            return new CameraInfo(Prefix + d.Id, Role, d.Name, "", known ? last.Problem : "I haven't heard from it yet");
        }),
    ];

    public async Task<string?> CheckAsync(HomeDevice d, CancellationToken ct)
    {
        var shot = await ShotAsync(d, ct).ConfigureAwait(false);
        _last[d.Id] = (DateTime.UtcNow, shot.Problem);
        return shot.Problem;
    }

    private async Task<CameraShot> ShotAsync(HomeDevice d, CancellationToken ct)
    {
        try
        {
            return home.Drivers.FirstOrDefault(x => x.Name == d.Driver) switch
            {
                NetworkCameraBrand net => await net.TakeAsync(d, ct).ConfigureAwait(false),
                HomeAssistantBrand ha => await ha.PictureAsync(d, ct).ConfigureAwait(false) is var (jpeg, problem) ? new CameraShot(jpeg, problem) { Taken = DateTime.UtcNow } : CameraShot.Failed(""),
                _ => CameraShot.Failed("I don't know how to talk to it"),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return CameraShot.Failed("it doesn't answer"); }
    }

    public Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct) => Of(id) is { } d ? ShotAsync(d, ct) : Task.FromResult(CameraShot.Failed("it isn't registered any more"));

    public async Task<string?> WatchAsync(string id, Action<CameraShot> frame, CancellationToken ct)
    {
        if (Of(id) is not { } d) return "it isn't registered any more";
        try
        {
            if (home.Drivers.FirstOrDefault(x => x.Name == d.Driver) is NetworkCameraBrand net) return await net.WatchAsync(d, frame, ct).ConfigureAwait(false);
            while (true)
            {
                var shot = await ShotAsync(d, ct).ConfigureAwait(false);
                if (shot.Problem is { } p) return p;
                frame(shot);
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { return "it doesn't answer"; }
    }
}
