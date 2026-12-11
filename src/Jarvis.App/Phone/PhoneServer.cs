using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Jarvis.App.Hud;
using Jarvis.Core.Hud;

namespace Jarvis.App.Phone;

/// <summary>
/// The iPhone app's door into JARVIS, on the home network: only /phone/... requests, small bodies, one request per
/// connection. It's only started when phone.enabled is on. Who may do what is decided by the handler (pairing code,
/// signed requests); this class only reads requests and writes answers.
/// </summary>
internal sealed class PhoneServer(int port, Func<HttpRequestHead, byte[], CancellationToken, Task<(int Status, JsonNode Body)>> handle, Action<string> log) : IDisposable
{
    private const int MaxBody = 16 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public int Port => port;

    public string? Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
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
            // Only the home network: a public address (port forwarding, a tunnel) is turned away.
            if (client.Client.RemoteEndPoint is IPEndPoint remote && !IsLocal(remote.Address))
            {
                log($"Phone link: refused a connection from {remote.Address} (not on this network).");
                client.Dispose();
                continue;
            }
            _ = Task.Run(() => Serve(client));
        }
    }

    /// <summary>Private (10/8, 172.16/12, 192.168/16, link-local, loopback, IPv6 unique-local) addresses only.</summary>
    internal static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    private async Task Serve(TcpClient client)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var stream = client.GetStream();
        try
        {
            var (head, extra) = await HudServer.ReadHead(stream, timeout.Token).ConfigureAwait(false);
            var request = head is null ? null : HttpRequestHead.Parse(head);
            if (request is null || !request.Path.StartsWith("/phone/", StringComparison.Ordinal))
            {
                await Send(stream, HudSecurity.Json(404, new JsonObject { ["error"] = "not found" }), timeout.Token);
                return;
            }
            if (request.Method is not ("GET" or "POST"))
            {
                await Send(stream, HudSecurity.Json(405, new JsonObject { ["error"] = "method not allowed" }), timeout.Token);
                return;
            }
            var length = request.Method == "POST" ? request.ContentLength : 0;
            if (length is < 0 or > MaxBody)
            {
                await Send(stream, HudSecurity.Json(400, new JsonObject { ["error"] = "too big" }), timeout.Token);
                return;
            }
            var body = new byte[length];
            var have = Math.Min(extra.Length, length);
            Array.Copy(extra, body, have);
            while (have < length)
            {
                var read = await stream.ReadAsync(body.AsMemory(have, length - have), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                have += read;
            }
            if (have < length) return;
            var (status, json) = await handle(request, body, timeout.Token).ConfigureAwait(false);
            await Send(stream, HudSecurity.Json(status, json), timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
        }
        catch (Exception ex)
        {
            log($"Phone request failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task Send(NetworkStream stream, byte[] bytes, CancellationToken ct) =>
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _stop.Dispose();
    }
}
