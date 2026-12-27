using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// Apple's own notifications for the app. Off until there's a key: data/push/apns.p8 (from his Apple Developer account) and data/push/apns.json {"key_id":"…","team_id":"…"},
/// readable by this account only. The app has to be signed with a profile that allows notifications; then it gives its address here by itself.
/// </summary>
internal sealed class ApnsSender : IDisposable
{
    public sealed class Phone { public string Device { get; set; } = ""; public string Token { get; set; } = ""; public string Topic { get; set; } = ""; public bool Sandbox { get; set; } public DateTime Added { get; set; } }
    private sealed class Account { [System.Text.Json.Serialization.JsonPropertyName("key_id")] public string KeyId { get; set; } = ""; [System.Text.Json.Serialization.JsonPropertyName("team_id")] public string TeamId { get; set; } = ""; }

    private readonly string _folder, _phonesFile;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) }) { Timeout = TimeSpan.FromSeconds(20), DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };
    private readonly Lock _lock = new();
    private readonly List<Phone> _phones;
    private (string Jwt, DateTime At)? _jwt;

    public ApnsSender(string folder)
    {
        (_folder, _phonesFile) = (folder, Path.Combine(folder, "apns-phones.json"));
        _phones = Stored.Read<List<Phone>>(_phonesFile) ?? [];
    }

    public bool HasKey => File.Exists(Path.Combine(_folder, "apns.p8")) && File.Exists(Path.Combine(_folder, "apns.json"));
    public IReadOnlyList<Phone> Phones { get { lock (_lock) return [.. _phones]; } }
    public bool Ready => HasKey && Phones.Count > 0;

    public string? Register(string device, string token, string topic, bool sandbox)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9a-f]{32,200}$") || !System.Text.RegularExpressions.Regex.IsMatch(topic, @"^[A-Za-z0-9.-]{3,150}$")) return "That isn't a notification address.";
        lock (_lock)
        {
            if (_phones.Exists(p => p.Device == device && p.Token == token && p.Topic == topic && p.Sandbox == sandbox)) return null;
            _phones.RemoveAll(p => p.Device == device || p.Token == token);
            _phones.Add(new() { Device = device, Token = token, Topic = topic, Sandbox = sandbox, Added = DateTime.Now });
            Stored.Write(_phonesFile, _phones);
        }
        Log.Write("Notifications: the app can get Apple's own now (its address is kept).");
        return null;
    }

    private string Jwt()
    {
        if (_jwt is { } j && DateTime.UtcNow - j.At < TimeSpan.FromMinutes(40)) return j.Jwt;
        var account = JsonSerializer.Deserialize<Account>(File.ReadAllText(Path.Combine(_folder, "apns.json")))!;
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(Path.Combine(_folder, "apns.p8")));
        static string U(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var head = U(Encoding.UTF8.GetBytes($$"""{"alg":"ES256","kid":"{{account.KeyId}}"}""")) + "." + U(Encoding.UTF8.GetBytes($$"""{"iss":"{{account.TeamId}}","iat":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}"""));
        var jwt = head + "." + U(key.SignData(Encoding.UTF8.GetBytes(head), HashAlgorithmName.SHA256));
        _jwt = (jwt, DateTime.UtcNow);
        return jwt;
    }

    /// <summary>Null when Apple took it for at least one phone; otherwise why not.</summary>
    public async Task<string?> SendAsync(Notice n, int unread, CancellationToken ct)
    {
        if (!HasKey) return "there's no Apple notification key yet";
        string? problem = "no app has signed up for Apple's notifications";
        foreach (var p in Phones)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{(p.Sandbox ? "api.sandbox.push.apple.com" : "api.push.apple.com")}/3/device/{p.Token}");
                request.Headers.TryAddWithoutValidation("authorization", "bearer " + Jwt());
                request.Headers.TryAddWithoutValidation("apns-topic", p.Topic);
                request.Headers.TryAddWithoutValidation("apns-push-type", "alert");
                request.Headers.TryAddWithoutValidation("apns-priority", "10");
                request.Headers.TryAddWithoutValidation("apns-expiration", DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
                static string Cut(string s, int most) => s.Length <= most ? s : s[..most] + "…";
                request.Content = JsonContent.Create(new JsonObject
                {
                    ["aps"] = new JsonObject { ["alert"] = new JsonObject { ["title"] = Cut(n.Title, 120), ["body"] = Cut(n.Body, 600) }, ["sound"] = "default", ["badge"] = unread, ["thread-id"] = n.Group, ["interruption-level"] = n.Urgent ? "time-sensitive" : "active" },
                    ["id"] = n.Id, ["category"] = n.Group,
                });
                using var r = await _http.SendAsync(request, ct).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) { problem = null; continue; }
                var why = (JsonNode.Parse(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) as JsonObject)?["reason"]?.ToString() ?? "";
                if (problem is not null) problem = $"Apple answered {(int)r.StatusCode} {why}";
                if (r.StatusCode == HttpStatusCode.Gone || why is "BadDeviceToken" or "Unregistered") lock (_lock) { _phones.RemoveAll(x => x.Token == p.Token); Stored.Write(_phonesFile, _phones); }
            }
            catch (Exception ex) when (ex is HttpRequestException or CryptographicException or JsonException or IOException or UnauthorizedAccessException or NullReferenceException || ex is OperationCanceledException && !ct.IsCancellationRequested) { problem ??= ex.GetType().Name; }
        }
        return problem;
    }

    public void Dispose() => _http.Dispose();
}
