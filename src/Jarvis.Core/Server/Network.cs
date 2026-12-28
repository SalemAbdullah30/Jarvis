using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Jarvis.Core.Server;

/// <summary>"Jarvis, turn on my PC": the Wake-on-LAN magic packet (6 × 0xFF, then the PC's card address 16 times).</summary>
public static class WakeOnLan
{
    public const int Port = 9;

    /// <summary>"A8:A1:59:12:34:56", "a8-a1-59-12-34-56" or "a8a159123456". Not all zeros or all FF.</summary>
    public static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = [];
        var hex = new string((text ?? "").Where(c => c is not (':' or '-' or '.' or ' ')).ToArray());
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit)) return false;
        var bytes = new byte[6];
        for (var i = 0; i < 6; i++) bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (bytes.All(b => b == 0) || bytes.All(b => b == 0xFF)) return false;
        mac = bytes;
        return true;
    }

    public static byte[] MagicPacket(byte[] mac)
    {
        if (mac.Length != 6) throw new ArgumentException("A network card address has 6 bytes.", nameof(mac));
        var packet = new byte[102];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 0; i < 16; i++) mac.CopyTo(packet, 6 + i * 6);
        return packet;
    }
}

/// <summary>
/// Who may talk to the server: devices on the home network only (10/8, 172.16/12, 192.168/16, link-local, loopback,
/// IPv6 unique-local), and Tailscale (100.64/10) only when that's turned on. A public address never gets in, even
/// through port forwarding.
/// </summary>
public static class HomeNetwork
{
    /// <summary>Who may knock at the server's door: this machine, his Tailscale devices, and the home network only when he turned that on (or has no Tailscale).</summary>
    public static bool MayEnter(IPAddress address, bool tailscale, bool home)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (home || !tailscale) return IsHome(address, tailscale);
        if (IPAddress.IsLoopback(address)) return true;
        var b = address.GetAddressBytes();
        return b.Length == 4 ? b[0] == 100 && b[1] is >= 64 and <= 127 : b.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xfd, 0x7a, 0x11, 0x5c, 0xa1, 0xe0]);
    }

    public static bool IsHome(IPAddress address, bool allowTailscale)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        var b = address.GetAddressBytes();
        if (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)) return true;
        return allowTailscale && b[0] == 100 && b[1] is >= 64 and <= 127;
    }
}

/// <summary>
/// The Windows JARVIS's way to its brain on the server: /brain/model/... goes to Ollama and /brain/speech/... to
/// whisper.cpp, both of which listen on the server's 127.0.0.1 only. Every /brain request is signed by a paired PC.
/// </summary>
public static class BrainRoutes
{
    public const string ModelPrefix = "/brain/model/";
    public const string SpeechPrefix = "/brain/speech/";
    public const string VoicePath = "/brain/voice";

    /// <summary>Only the Ollama calls JARVIS makes (chat, load and unload, list, embeddings); never pull, push, delete or create.</summary>
    private static readonly HashSet<string> ModelCalls = new(StringComparer.Ordinal) { "api/chat", "api/generate", "api/tags", "api/ps", "api/show", "api/embed", "api/version" };

    private static readonly HashSet<string> SpeechCalls = new(StringComparer.Ordinal) { "health", "inference" };

    /// <summary>Where a /brain request goes: ("model", "api/chat"), ("speech", "inference"), ("voice", ""), or null.</summary>
    public static (string Target, string Path)? Route(string method, string path)
    {
        if (path.StartsWith(ModelPrefix, StringComparison.Ordinal))
        {
            var rest = path[ModelPrefix.Length..];
            return ModelCalls.Contains(rest) && method is "GET" or "POST" ? ("model", rest) : null;
        }
        if (path.StartsWith(SpeechPrefix, StringComparison.Ordinal))
        {
            var rest = path[SpeechPrefix.Length..];
            return SpeechCalls.Contains(rest) && method is "GET" or "POST" ? ("speech", rest) : null;
        }
        if (path == VoicePath && method == "POST") return ("voice", "");
        return null;
    }

    /// <summary>
    /// The biggest body each door accepts: a chat with tools and a screenshot (8 MB), 60 s of 16 kHz speech (4 MB),
    /// and small JSON for everything else.
    /// </summary>
    public const string PicturesPath = "/desktop/pictures";

    public static int MaxBody(string path) =>
        path.StartsWith(ModelPrefix, StringComparison.Ordinal) ? 8 * 1024 * 1024
        : path.StartsWith(SpeechPrefix, StringComparison.Ordinal) ? 4 * 1024 * 1024
        : path.StartsWith(Jarvis.Core.Vision.CameraNetwork.FramePrefix, StringComparison.Ordinal) ? Jarvis.Core.Vision.CameraNetwork.MaxFrame
        : path == "/phone/document" ? 3 * 1024 * 1024
        : path == "/phone/look" ? 6 * 1024 * 1024 // a photo from the iPhone, as text
        : path == PicturesPath ? 8 * 1024 * 1024 // on the desktop helper, which only this machine reaches
        : 16 * 1024;
}
