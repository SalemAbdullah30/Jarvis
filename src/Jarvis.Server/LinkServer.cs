using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Hud;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>One answer: status, content type and bytes.</summary>
internal sealed record Reply(int Status, string ContentType, byte[] Body)
{
    /// <summary>Goes on sending after the head, until it's done or the other side is gone.</summary>
    public Func<Stream, CancellationToken, Task>? Goes { get; init; }
    public static Reply Json(int status, JsonNode body) => new(status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(body.ToJsonString()));
    public static Reply Error(int status, string message) => Json(status, new JsonObject { ["error"] = message });
}

/// <summary>
/// The server's door (port 47830): the iPhone app (/phone/…), the Windows JARVIS's brain (/brain/…), the TV
/// dashboard's read-only /status, and the server's own command line (/local/…, from 127.0.0.1 with the control key).
/// His own devices only (HomeNetwork.MayEnter); one request per connection; bodies limited per door, connections per address. Who may do what is decided by the handler.
/// </summary>
internal sealed class LinkServer(int port, bool allowTailscale, Func<HttpRequestHead, byte[], IPAddress, CancellationToken, Task<Reply>> handle,
    IPAddress? only = null, bool allowHome = false) : IDisposable
{
    /// <summary>Open connections one device may have: the app with live pictures needs under ten.</summary>
    private const int MostEach = 48;
    private static readonly TimeSpan HeadTime = TimeSpan.FromSeconds(15);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IPAddress, int> _open = new();
    private const int MaxHead = 16 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public string? Start()
    {
        try
        {
            if (only is not null)
            {
                _listener = new TcpListener(only, port); // the desktop helper: this machine only
                _listener.Start();
                _ = Task.Run(Loop);
                return null;
            }
            try
            {
                _listener = new TcpListener(IPAddress.IPv6Any, port);
                _listener.Server.DualMode = true;
                _listener.Start();
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported)
            {
                _listener = new TcpListener(IPAddress.Any, port); // IPv6 turned off on this server
                _listener.Start();
            }
        }
        catch (SocketException ex)
        {
            return $"port {port} is in use or blocked ({ex.SocketErrorCode}).";
        }
        _ = Task.Run(Loop);
        return null;
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !HomeNetwork.MayEnter(remote.Address, allowTailscale, allowHome))
            {
                Log.Write($"Link: refused a connection from {(client.Client.RemoteEndPoint as IPEndPoint)?.Address} (not one of his devices on Tailscale).");
                client.Dispose();
                continue;
            }
            var who = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;
            if (_open.AddOrUpdate(who, 1, (_, n) => n + 1) > MostEach && !IPAddress.IsLoopback(who))
            {
                _open.AddOrUpdate(who, 0, (_, n) => n - 1);
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await Serve(client, who).ConfigureAwait(false); }
                finally { _open.AddOrUpdate(who, 0, (_, n) => n - 1); }
            });
        }
    }

    private async Task Serve(TcpClient client, IPAddress remote)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5)); // a long model answer for the PC's brain
        var stream = client.GetStream();
        try
        {
            // Whoever connects says what they want at once; a connection that's only held open is let go.
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            soon.CancelAfter(HeadTime);
            var (head, extra) = await ReadHead(stream, soon.Token).ConfigureAwait(false);
            var request = head is null ? null : HttpRequestHead.Parse(head);
            if (request is null)
            {
                await Send(stream, Reply.Error(400, "bad request"), timeout.Token).ConfigureAwait(false);
                return;
            }
            var limit = request.Path.StartsWith("/local/", StringComparison.Ordinal) ? 64 * 1024 : BrainRoutes.MaxBody(request.Path);
            byte[]? body;
            if (request.Method is not ("POST" or "PUT")) body = [];
            else if (request.Headers.GetValueOrDefault("Transfer-Encoding", "").Contains("chunked", StringComparison.OrdinalIgnoreCase))
                body = await ReadChunked(stream, extra, limit, timeout.Token).ConfigureAwait(false); // .NET's JSON posts come this way
            else body = await ReadLength(stream, extra, request.ContentLength, limit, timeout.Token).ConfigureAwait(false);
            if (body is null)
            {
                await Send(stream, Reply.Error(413, "too big or cut short"), timeout.Token).ConfigureAwait(false);
                return;
            }
            var reply = await handle(request, body, remote, timeout.Token).ConfigureAwait(false);
            if (reply.Goes is { } goes)
            {
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                client.NoDelay = true;
                // TCP_NOTSENT_LOWAT: what waits, waits here, where it can still be left out, and not in the kernel as seconds of old video.
                try { client.Client.SetRawSocketOption(6, 25, BitConverter.GetBytes(16 * 1024)); } catch (SocketException) { }
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {reply.ContentType}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n"), timeout.Token).ConfigureAwait(false);
                await goes(stream, timeout.Token).ConfigureAwait(false);
                return;
            }
            await Send(stream, reply, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
        }
        catch (Exception ex)
        {
            Log.Write($"Link: a request failed ({ex.GetType().Name}: {ex.Message}).");
            try { await Send(stream, Reply.Error(500, "the server hit a problem; its log says what"), CancellationToken.None).ConfigureAwait(false); }
            catch (Exception inner) when (inner is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    /// <summary>The request line and headers (up to the blank line), and any body bytes that came with them.</summary>
    internal static async Task<(string? Head, byte[] Extra)> ReadHead(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHead];
        var got = 0;
        while (got < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(got), ct).ConfigureAwait(false);
            if (read == 0) return (null, []);
            got += read;
            var end = buffer.AsSpan(0, got).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return (Encoding.ASCII.GetString(buffer, 0, end), buffer[(end + 4)..got]);
        }
        return (null, []);
    }

    private static async Task<byte[]?> ReadLength(Stream stream, byte[] extra, int length, int limit, CancellationToken ct)
    {
        if (length < 0 || length > limit) return null;
        var body = new byte[length];
        var have = Math.Min(extra.Length, length);
        Array.Copy(extra, body, have);
        while (have < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(have, length - have), ct).ConfigureAwait(false);
            if (read == 0) return null;
            have += read;
        }
        return body;
    }

    /// <summary>A chunked body ("size in hex CRLF, bytes CRLF", ending with a 0 chunk), at most <paramref name="limit"/> bytes.</summary>
    internal static async Task<byte[]?> ReadChunked(Stream stream, byte[] extra, int limit, CancellationToken ct)
    {
        var input = new MemoryStream();
        input.Write(extra);
        var body = new MemoryStream();
        var pos = 0;
        var one = new byte[16 * 1024];
        async Task<bool> More()
        {
            if (input.Length > limit + 64 * 1024) return false;
            var read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (read == 0) return false;
            input.Write(one, 0, read);
            return true;
        }
        while (true)
        {
            int lineEnd;
            while ((lineEnd = input.GetBuffer().AsSpan(pos, (int)input.Length - pos).IndexOf("\r\n"u8)) < 0)
                if (!await More().ConfigureAwait(false)) return null;
            var sizeText = Encoding.ASCII.GetString(input.GetBuffer(), pos, lineEnd).Split(';')[0].Trim();
            if (!int.TryParse(sizeText, System.Globalization.NumberStyles.HexNumber, null, out var size) || size < 0) return null;
            pos += lineEnd + 2;
            if (size == 0) return body.ToArray();
            if (body.Length + size > limit) return null;
            while (input.Length - pos < size + 2)
                if (!await More().ConfigureAwait(false)) return null;
            body.Write(input.GetBuffer(), pos, size);
            pos += size + 2;
        }
    }

    private static Task Send(NetworkStream stream, Reply reply, CancellationToken ct)
    {
        var reason = reply.Status switch
        {
            200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
            413 => "Payload Too Large", 502 => "Bad Gateway", 503 => "Service Unavailable", _ => "Error",
        };
        var head = $"HTTP/1.1 {reply.Status} {reason}\r\nContent-Type: {reply.ContentType}\r\nContent-Length: {reply.Body.Length}\r\n" +
                   "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
        return stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. reply.Body], ct).AsTask();
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _stop.Dispose();
    }
}
