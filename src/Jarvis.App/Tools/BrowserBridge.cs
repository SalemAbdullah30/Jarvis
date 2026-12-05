using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Browser;

namespace Jarvis.App.Tools;

/// <summary>
/// The local link to the JARVIS Tab Control extension in Brave. Listens on 127.0.0.1 only and
/// accepts the extension's own origin with the secret token. JARVIS sends requests; the extension
/// only answers. Tab titles and addresses are data, never instructions.
/// </summary>
internal sealed class BrowserBridge(int port, string token, Action<string> log) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private TcpListener? _listener;
    private WebSocket? _socket;
    private int _ids;

    public bool Connected => _socket is { State: WebSocketState.Open };
    public string? Problem { get; private set; }
    public int ExtensionProtocol { get; private set; }

    /// <summary>The extension's own version ("1.10.2"), from its hello; empty for very old ones.</summary>
    public string ExtensionVersion { get; private set; } = "";

    public bool Start()
    {
        if (token.Length < 32)
        {
            Problem = "no extension token found";
            return false;
        }
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
        }
        catch (SocketException ex)
        {
            Problem = $"port {port} is already in use ({ex.SocketErrorCode}). Is the old JARVIS still running?";
            return false;
        }
        _ = Task.Run(AcceptLoop);
        return true;
    }

    /// <summary>Sends one request and waits for its reply. Throws with a plain reason if it can't.</summary>
    public async Task<JsonNode?> SendAsync(string action, JsonObject? args, CancellationToken ct, int timeoutMs = 6000)
    {
        var socket = _socket;
        // JARVIS just restarted, or Brave woke its extension: it comes back within a few seconds, so wait a moment first.
        for (var waited = 0; socket is not { State: WebSocketState.Open } && waited < 3000; waited += 100)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            socket = _socket;
        }
        if (socket is not { State: WebSocketState.Open })
            throw new InvalidOperationException("Brave's JARVIS extension isn't connected. Is Brave open, with the JARVIS Tab Control extension on?");
        var id = Interlocked.Increment(ref _ids);
        var reply = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(BrowserProtocol.Request(id, action, args));
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            JsonObject answer;
            try
            {
                answer = await reply.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException("Brave's extension didn't answer in time.");
            }
            if (answer["ok"]?.GetValue<bool>() != true)
                throw new InvalidOperationException($"Brave said: {answer["error"]?.GetValue<string>() ?? "unknown error"}");
            return answer["result"];
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task AcceptLoop()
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
        var stream = client.GetStream();
        try
        {
            var head = await ReadHead(stream).ConfigureAwait(false);
            var (response, problem) = WsHandshake.Evaluate(head ?? "", BrowserProtocol.Origin, token);
            if (response is null)
            {
                Problem = problem;
                log($"Browser link refused: {problem}.");
                var forbidden = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"u8.ToArray();
                await stream.WriteAsync(forbidden).ConfigureAwait(false);
                return;
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response)).ConfigureAwait(false);
            var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
            var previous = Interlocked.Exchange(ref _socket, socket);
            previous?.Abort();
            Problem = null;
            log("Brave extension connected.");
            await Receive(socket).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            if (_socket is { State: not WebSocketState.Open }) log("Brave extension disconnected.");
        }
    }

    private async Task Receive(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer, _stop.Token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, result.Count);
            if (message.Length > 8 * 1024 * 1024) return; // far bigger than any tab list
            if (!result.EndOfMessage) continue;
            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
            JsonObject? json;
            try
            {
                json = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }
            if (json is null) continue;
            if (json["type"]?.GetValue<string>() == "hello")
            {
                ExtensionProtocol = json["version"] is JsonValue v && v.TryGetValue<int>(out var version) ? version : 0;
                ExtensionVersion = json["extension"] is JsonValue ev && ev.TryGetValue<string>(out var evs) ? evs : "";
                log($"Brave extension says hello (protocol {ExtensionProtocol}, version {json["extension"]}).");
                continue;
            }
            if (json["id"] is JsonValue idValue && idValue.TryGetValue<int>(out var id) && _pending.TryGetValue(id, out var waiter))
                waiter.TrySetResult(json);
        }
    }

    private static async Task<string?> ReadHead(NetworkStream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var data = new List<byte>();
        var one = new byte[1];
        while (data.Count < 8192)
        {
            var read = await stream.ReadAsync(one, timeout.Token).ConfigureAwait(false);
            if (read == 0) return null;
            data.Add(one[0]);
            var n = data.Count;
            if (n >= 4 && data[n - 4] == '\r' && data[n - 3] == '\n' && data[n - 2] == '\r' && data[n - 1] == '\n')
                return Encoding.Latin1.GetString(data.ToArray());
        }
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _socket?.Abort();
        _listener?.Stop();
    }
}
