using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Devices;

/// <summary>
/// The one connection between JARVIS and an agent, both ways: the agent opens it (it listens nowhere) and keeps it. Every message is signed with the pairing's key, this
/// connection's own number and a count, so none can be made up, changed, played again or left out. Tailscale encrypts what's in it.
/// A message: its length (4 bytes, high byte first), the signature (32), then JSON.
/// </summary>
public sealed class AgentWire(Stream stream, string token, string nonce, bool server) : IDisposable
{
    public const int Most = 12 * 1024 * 1024;
    public const string LinkPath = "/agent/link", StreamPrefix = "/agent/stream/", Kind = "agent";
    /// <summary>One side says something at least this often; silence for three times as long is a lost connection.</summary>
    public static readonly TimeSpan Beat = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly byte[] _key = Encoding.UTF8.GetBytes(token);
    private long _sent, _got;

    private byte[] Sign(bool fromServer, long count, byte[] body)
    {
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        mac.AppendData(Encoding.UTF8.GetBytes($"{nonce}|{(fromServer ? "server" : "agent")}|{count}|"));
        mac.AppendData(body);
        return mac.GetHashAndReset();
    }

    public async Task SendAsync(JsonObject message, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        if (body.Length > Most) throw new InvalidDataException("too big for one message");
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = new byte[36 + body.Length];
            BinaryPrimitives.WriteInt32BigEndian(all, body.Length);
            Sign(server, _sent++, body).CopyTo(all, 4);
            body.CopyTo(all, 36);
            // Never half a message: cancelled in the middle, everything after it would be nonsense.
            using var patience = new CancellationTokenSource(Beat * 3);
            await stream.WriteAsync(all, patience.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) { throw new IOException("the other side takes nothing any more", ex); }
        finally { _one.Release(); }
    }

    /// <summary>Null when the other side ended it. Throws IOException when it went quiet, InvalidDataException when a message isn't genuine.</summary>
    public async Task<JsonObject?> ReceiveAsync(CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Beat * 3);
        try
        {
            var head = new byte[36];
            if (await stream.ReadAtLeastAsync(head, 36, throwOnEndOfStream: false, patience.Token).ConfigureAwait(false) < 36) return null;
            var length = BinaryPrimitives.ReadInt32BigEndian(head);
            if (length is < 2 or > Most) throw new InvalidDataException("that isn't a message");
            patience.CancelAfter(TimeSpan.FromMinutes(1));
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, patience.Token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(head.AsSpan(4), Sign(!server, _got, body))) throw new InvalidDataException("the signature is wrong");
            _got++;
            return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("that isn't a message");
        }
        catch (EndOfStreamException) { return null; }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("that isn't a message", ex); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("nothing was heard for a while"); }
    }

    public void Dispose() => _one.Dispose();

    // ------------------------------------------------------------ pictures, on a connection of their own

    /// <summary>One JPEG with the time it was taken: kind (1), length (4), milliseconds since 1970 (8), the picture. Kind 0 is a sentence: why it ended.</summary>
    public static byte[] Picture(byte[] data, DateTime taken, bool words = false)
    {
        var all = new byte[13 + data.Length];
        all[0] = (byte)(words ? 0 : 1);
        BinaryPrimitives.WriteInt32BigEndian(all.AsSpan(1), data.Length);
        BinaryPrimitives.WriteInt64BigEndian(all.AsSpan(5), new DateTimeOffset(taken, TimeSpan.Zero).ToUnixTimeMilliseconds());
        data.CopyTo(all, 13);
        return all;
    }

    /// <summary>Null at the end of the stream.</summary>
    public static async Task<(byte[] Data, DateTime Taken, bool Words)?> NextPictureAsync(Stream from, CancellationToken ct)
    {
        var head = new byte[13];
        if (await from.ReadAtLeastAsync(head, 13, throwOnEndOfStream: false, ct).ConfigureAwait(false) < 13) return null;
        var length = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(1));
        if (head[0] > 1 || length is < 0 or > 8_000_000) throw new InvalidDataException("that isn't a picture");
        var data = new byte[length];
        await from.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return (data, DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(5))).UtcDateTime, head[0] == 0);
    }
}
