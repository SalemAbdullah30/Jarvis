using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Hud;

namespace Jarvis.App.Hud;

/// <summary>
/// A tiny HTTP server for the HUD on 127.0.0.1 only: the HUD's files, and a JSON API that requires
/// this session's key. One request per connection; small bodies only.
/// </summary>
internal sealed class HudServer(int port, string hudFolder, string key, Func<HttpRequestHead, JsonObject?, CancellationToken, Task<(int Status, JsonNode Body)>> api, Action<string> log) : IDisposable
{
    private const int MaxBody = 256 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public int Port => port;
    public string Key => key;
    public string Address => $"http://127.0.0.1:{port}/?k={key}";

    public string? Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
        }
        catch (SocketException ex)
        {
            return $"port {port} is in use ({ex.SocketErrorCode}).";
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
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stream = client.GetStream();
        try
        {
            var (head, extra) = await ReadHead(stream, timeout.Token).ConfigureAwait(false);
            var request = head is null ? null : HttpRequestHead.Parse(head);
            if (request is null)
            {
                await Send(stream, HudSecurity.Json(400, new JsonObject { ["error"] = "bad request" }), timeout.Token);
                return;
            }
            var refused = HudSecurity.Check(request, port, key);
            if (refused is not null)
            {
                await Send(stream, HudSecurity.Json(403, new JsonObject { ["error"] = refused }), timeout.Token);
                return;
            }

            if (!request.Path.StartsWith("/api/", StringComparison.Ordinal))
            {
                var file = request.Method == "GET" ? HudSecurity.StaticFile(hudFolder, request.Path) : null;
                await Send(stream, file is null
                    ? HudSecurity.Json(404, new JsonObject { ["error"] = "not found" })
                    : HudSecurity.Response(200, HudSecurity.ContentType(file), await File.ReadAllBytesAsync(file, timeout.Token)), timeout.Token);
                return;
            }

            JsonObject? body = null;
            if (request.Method == "POST")
            {
                var length = request.ContentLength;
                if (length > MaxBody)
                {
                    await Send(stream, HudSecurity.Json(400, new JsonObject { ["error"] = "too big" }), timeout.Token);
                    return;
                }
                var bytes = new byte[length];
                var have = Math.Min(extra.Length, length);
                Array.Copy(extra, bytes, have);
                while (have < length)
                {
                    var read = await stream.ReadAsync(bytes.AsMemory(have, length - have), timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    have += read;
                }
                try
                {
                    body = length == 0 ? new JsonObject() : JsonNode.Parse(Encoding.UTF8.GetString(bytes, 0, have)) as JsonObject;
                }
                catch (System.Text.Json.JsonException)
                {
                    body = null;
                }
                if (body is null)
                {
                    await Send(stream, HudSecurity.Json(400, new JsonObject { ["error"] = "body must be a JSON object" }), timeout.Token);
                    return;
                }
            }
            else if (request.Method != "GET")
            {
                await Send(stream, HudSecurity.Json(405, new JsonObject { ["error"] = "method not allowed" }), timeout.Token);
                return;
            }

            var (status, json) = await api(request, body, timeout.Token).ConfigureAwait(false);
            await Send(stream, HudSecurity.Json(status, json), timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
        }
        catch (Exception ex)
        {
            log($"HUD request failed: {ex.GetType().Name}: {ex.Message}");
            try
            {
                await Send(stream, HudSecurity.Json(500, new JsonObject { ["error"] = ex.Message }), CancellationToken.None);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task Send(NetworkStream stream, byte[] bytes, CancellationToken ct) =>
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);

    /// <summary>Reads up to the blank line; returns any body bytes that came in the same read.</summary>
    internal static async Task<(string? Head, byte[] Extra)> ReadHead(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
            if (read == 0) return (null, []);
            count += read;
            var end = IndexOf(buffer, count);
            if (end >= 0) return (Encoding.Latin1.GetString(buffer, 0, end), buffer[(end + 4)..count]);
        }
        return (null, []);
    }

    private static int IndexOf(byte[] b, int count)
    {
        for (var i = 3; i < count; i++)
            if (b[i - 3] == '\r' && b[i - 2] == '\n' && b[i - 1] == '\r' && b[i] == '\n') return i - 3;
        return -1;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
    }
}
