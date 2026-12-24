using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Push;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// Sends notifications to the phones that asked for them (data/push/). The key and the phones' addresses are the service's alone. Apple
/// (or Mozilla, Google) carries each one encrypted for that phone; the text can't be read on the way.
/// </summary>
internal sealed class PushSender : IDisposable
{
    // Push services want a contact. A made-up one: his address is nobody's business there.
    private const string Contact = "mailto:jarvis@example.com";
    private readonly string _targetsFile;
    private readonly ECDsa _key;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1) })
    { Timeout = TimeSpan.FromSeconds(20), DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
    private readonly Lock _gate = new();
    private List<PushTarget> _targets = [];

    public PushSender(string folder)
    {
        Directory.CreateDirectory(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _targetsFile = Path.Combine(folder, "phones.json");
        var keyFile = Path.Combine(folder, "vapid.pem");
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(keyFile)) _key.ImportFromPem(File.ReadAllText(keyFile));
        else ServerPaths.WritePrivate(keyFile, _key.ExportPkcs8PrivateKeyPem());
        try { if (File.Exists(_targetsFile)) _targets = JsonSerializer.Deserialize<List<PushTarget>>(File.ReadAllText(_targetsFile)) ?? []; }
        catch (JsonException) { Log.Write("Notifications: the list of phones couldn't be read; they need to sign up again."); }
    }

    public string PublicKey => WebPush.PublicKey(_key);
    public IReadOnlyList<PushTarget> Targets { get { lock (_gate) return _targets.ToList(); } }

    public string? Add(PushTarget t)
    {
        if (t.Problem() is { } bad) return bad;
        lock (_gate)
        {
            _targets.RemoveAll(x => x.Endpoint == t.Endpoint);
            if (_targets.Count >= 5) return "five phones are signed up already; remove one first (jarvis alerts forget ID)";
            t.Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            t.Added = DateTime.Now;
            _targets.Add(t);
            Save();
        }
        return null;
    }

    public bool Remove(Predicate<PushTarget> which)
    {
        lock (_gate)
        {
            if (_targets.RemoveAll(which) == 0) return false;
            Save();
            return true;
        }
    }

    private void Save() => ServerPaths.WritePrivate(_targetsFile, JsonSerializer.Serialize(_targets));

    /// <summary>To every phone. Null when at least one push service took it; otherwise why not.</summary>
    public async Task<string?> SendAsync(Notice n, CancellationToken ct)
    {
        var targets = Targets;
        if (targets.Count == 0) return "no phone has signed up";
        static string Cut(string s, int most) => s.Length <= most ? s : s[..most] + "…";
        var text = new JsonObject { ["id"] = n.Id, ["title"] = Cut(n.Title, 120), ["body"] = Cut(n.Body, 500), ["details"] = Cut(n.Details, 1300), ["at"] = new DateTimeOffset(n.Made).ToUnixTimeSeconds(), ["tag"] = n.Topic };
        var message = System.Text.Encoding.UTF8.GetBytes(text.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        string? problem = null;
        var taken = 0;
        foreach (var t in targets)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, t.Endpoint) { Content = new ByteArrayContent(WebPush.Encrypt(message, t.P256dh, t.Auth)) };
                request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aes128gcm");
                request.Headers.TryAddWithoutValidation("Authorization", WebPush.Authorization(_key, t.Endpoint, Contact, DateTimeOffset.UtcNow));
                request.Headers.TryAddWithoutValidation("TTL", "43200"); // the phone may be off: kept for it for 12 hours
                request.Headers.TryAddWithoutValidation("Urgency", "high");
                if (n.Topic.Length > 0) request.Headers.TryAddWithoutValidation("Topic", n.Topic); // a newer one about the same thing replaces one still waiting
                using var r = await _http.SendAsync(request, ct).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) { taken++; continue; }
                var why = (await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).ReplaceLineEndings(" ");
                problem = $"{new Uri(t.Endpoint).Host} answered {(int)r.StatusCode} {Cut(why, 120)}";
                if (r.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
                {
                    Remove(x => x.Endpoint == t.Endpoint);
                    Log.Write($"Notifications: {t.Name} no longer takes them (removed, or turned off on the phone). It has to sign up again.");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or CryptographicException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                problem = ex.Message;
            }
        }
        return taken > 0 ? null : problem;
    }

    public void Dispose()
    {
        _http.Dispose();
        _key.Dispose();
    }
}
