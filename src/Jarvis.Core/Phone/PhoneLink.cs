using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core.Phone;

/// <summary>A phone paired with this PC: its name and the secret it signs every request with.</summary>
public sealed record PairedPhone(string Id, string Name, string Token, DateTime AddedUtc);

public enum PairOutcome { Paired, Wrong, NoCode, TooManyTries }

/// <summary>
/// The pairing code shown on the PC ("Pair a phone" in the HUD): 6 digits, good for 3 minutes and one phone, and
/// gone after 5 wrong tries, so it can't be guessed from another device on the network.
/// </summary>
public sealed class PhonePairing
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);
    public const int MaxTries = 5;
    private string? _code;
    private DateTime _until;
    private int _misses;

    public string NewCode(DateTime nowUtc)
    {
        _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        _until = nowUtc + Lifetime;
        _misses = 0;
        return _code;
    }

    public bool Active(DateTime nowUtc) => _code is not null && nowUtc < _until;

    public void Cancel() => _code = null;

    public PairOutcome Try(string? code, DateTime nowUtc)
    {
        if (!Active(nowUtc)) return PairOutcome.NoCode;
        var given = Encoding.ASCII.GetBytes((code ?? "").Trim());
        if (CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(_code!)))
        {
            _code = null; // one phone per code
            return PairOutcome.Paired;
        }
        if (++_misses >= MaxTries)
        {
            _code = null;
            return PairOutcome.TooManyTries;
        }
        return PairOutcome.Wrong;
    }
}

/// <summary>
/// How a paired phone proves it's the phone: every request carries its id, the time, a one-off nonce and an
/// HMAC-SHA256 of the request made with the phone's secret. The secret itself never crosses the network after pairing,
/// an old request can't be replayed (time window and nonce), and a changed body or path fails the check.
/// </summary>
public sealed class PhoneAuth
{
    public const string IdHeader = "X-Jarvis-Phone";
    public const string TimeHeader = "X-Jarvis-Time";
    public const string NonceHeader = "X-Jarvis-Nonce";
    public const string SignHeader = "X-Jarvis-Sign";
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private readonly Queue<string> _nonces = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public static string BodyHash(ReadOnlySpan<byte> body) => Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();

    /// <summary>The signature: HMAC-SHA256(secret, "METHOD\npath\ntime\nnonce\nsha256(body)"), lowercase hex.</summary>
    public static string Sign(string token, string method, string path, string time, string nonce, string bodyHash) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes($"{method.ToUpperInvariant()}\n{path}\n{time}\n{nonce}\n{bodyHash}"))).ToLowerInvariant();

    /// <summary>Null when the request is from that phone and fresh; otherwise why it was refused.</summary>
    public string? Check(PairedPhone? phone, string method, string path, string? time, string? nonce, string? sign, ReadOnlySpan<byte> body, DateTime nowUtc)
    {
        if (phone is null) return "unknown phone: pair it again";
        if (string.IsNullOrEmpty(time) || string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(sign)) return "unsigned request";
        if (nonce.Length is < 8 or > 64) return "bad nonce";
        if (!long.TryParse(time, out var seconds)) return "bad time";
        var sent = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, 253402300799)).UtcDateTime;
        if ((nowUtc - sent).Duration() > Window) return "the phone's clock is off by more than 2 minutes";
        var expected = Sign(phone.Token, method, path, time, nonce, BodyHash(body));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sign.ToLowerInvariant()), Encoding.ASCII.GetBytes(expected)))
            return "bad signature";
        lock (_seen)
        {
            var key = phone.Id + ":" + nonce;
            if (!_seen.Add(key)) return "repeated request";
            _nonces.Enqueue(key);
            while (_nonces.Count > 500) _seen.Remove(_nonces.Dequeue());
        }
        return null;
    }
}

/// <summary>The paired phones, kept in data\phones.json (the secrets are sealed for this Windows account by the app).</summary>
public static class PhoneStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static List<PairedPhone> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<PairedPhone>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Write(IEnumerable<PairedPhone> phones) => JsonSerializer.Serialize(phones.ToList(), Options);

    /// <summary>A name the phone gave itself, made safe to show and log: letters, digits, spaces and a few marks, 40 at most.</summary>
    public static string CleanName(string? name)
    {
        var kept = new string((name ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '\'' or '-' or '_' or '.').ToArray()).Trim();
        return kept.Length == 0 ? "iPhone" : kept.Length > 40 ? kept[..40] : kept;
    }
}
