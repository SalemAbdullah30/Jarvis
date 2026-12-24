using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core.Push;

/// <summary>A phone (or browser) that asked for notifications: where its push service takes them, and the keys only it can open them with.</summary>
public sealed class PushTarget
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTime Added { get; set; }

    /// <summary>The push services of iPhones, Firefox and Chrome. Nothing else is ever sent to, whatever a page asks for.</summary>
    public string? Problem()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var u) || u.Scheme != "https" || !u.IsDefaultPort || u.UserInfo.Length > 0) return "that isn't a push address";
        if (!(u.Host is "fcm.googleapis.com" or "updates.push.services.mozilla.com" || u.Host.EndsWith(".push.apple.com", StringComparison.Ordinal))) return "that isn't a push service I know";
        try { return WebPush.Bytes(P256dh) is { Length: 65 } k && k[0] == 4 && WebPush.Bytes(Auth).Length == 16 ? null : "its keys aren't right"; }
        catch (FormatException) { return "its keys aren't right"; }
    }
}

/// <summary>
/// Web Push without a package: the message is encrypted for the one phone (RFC 8291, aes128gcm), so the push service carries it without
/// being able to read it, and signed with JARVIS's own key (VAPID, RFC 8292), so nobody else can send to that phone in his name.
/// </summary>
public static class WebPush
{
    public const int MaxText = 3000;

    public static byte[] Bytes(string base64Url)
    {
        var s = base64Url.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
    }

    public static string Text(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Encrypt(byte[] message, string p256dh, string auth)
    {
        using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(message, p256dh, auth, mine, RandomNumberGenerator.GetBytes(16));
    }

    public static byte[] Encrypt(byte[] message, string p256dh, string auth, ECDiffieHellman mine, byte[] salt)
    {
        var theirs = Bytes(p256dh);
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = theirs[1..33], Y = theirs[33..65] } });
        var me = Point(mine.ExportParameters(false));
        var shared = mine.DeriveRawSecretAgreement(other.PublicKey);
        var secret = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, Bytes(auth), [.. "WebPush: info\0"u8, .. theirs, .. me]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain = [.. message, 2];
        var sealedText = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, sealedText, tag);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, 4096);
        return [.. salt, .. size, 65, .. me, .. sealedText, .. tag];
    }

    /// <summary>The Authorization header: who sends (the public key) and a signature good for this push service, for some hours.</summary>
    public static string Authorization(ECDsa key, string endpoint, string contact, DateTimeOffset now)
    {
        var claims = JsonSerializer.Serialize(new Dictionary<string, object> { ["aud"] = new Uri(endpoint).GetLeftPart(UriPartial.Authority), ["exp"] = now.AddHours(12).ToUnixTimeSeconds(), ["sub"] = contact });
        var text = $"{Text("""{"typ":"JWT","alg":"ES256"}"""u8.ToArray())}.{Text(Encoding.UTF8.GetBytes(claims))}";
        return $"vapid t={text}.{Text(key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256))}, k={PublicKey(key)}";
    }

    public static string PublicKey(ECDsa key) => Text(Point(key.ExportParameters(false)));

    private static byte[] Point(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];
}
