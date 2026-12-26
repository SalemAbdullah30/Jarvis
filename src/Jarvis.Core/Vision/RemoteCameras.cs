using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Phone;

namespace Jarvis.Core.Vision;

/// <summary>The network rule for pictures: only inside Tailscale, which encrypts them, or within this machine. Not even the home network.</summary>
public static class CameraNetwork
{
    public const string PollPath = "/camera/poll", ProblemPath = "/camera/problem", FramePrefix = "/camera/frame/", PreviewPath = "/camera/preview";
    public const int MaxFrame = 8 * 1024 * 1024;

    public static bool Private(IPAddress address) => IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) || Tailscale(address);

    public static bool Tailscale(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        return b.Length == 4 ? b[0] == 100 && b[1] is >= 64 and <= 127 : b is [0xFD, 0x7A, 0x11, 0x5C, 0xA1, 0xE0, ..];
    }
}

/// <summary>
/// Cameras on his other computers. The computer calls this server and waits for an order, so nothing listens there and no port is opened: it says
/// which cameras it has, and sends one picture when one is asked for. Every call is signed by a paired device (PhoneAuth).
/// </summary>
public sealed class RemoteCameras(Func<DateTime> clock) : ICameraSource
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(12), Silent = TimeSpan.FromSeconds(20), Patience = TimeSpan.FromSeconds(15);

    private sealed record Order(string Id, string Role, bool Fine, TaskCompletionSource<CameraShot> Done);
    private sealed class Far
    {
        public string Name = "";
        public DateTime Seen;
        public List<CameraInfo> Cameras = [];
        public readonly Queue<Order> Waiting = new();
        public readonly Dictionary<string, Order> Out = [];
        public TaskCompletionSource? Asleep;
    }

    private readonly Dictionary<string, Far> _far = [];

    public IReadOnlyList<CameraInfo> Cameras()
    {
        lock (_far)
            return [.. _far.Values.SelectMany(f => f.Cameras.Select(c => clock() - f.Seen > Silent ? c with { Problem = $"{c.Said} isn't connected: the PC isn't online" } : c))];
    }

    /// <summary>The computer reports in, and gets the next order as soon as there is one; nothing after 12 seconds, so it calls again.</summary>
    public async Task<JsonObject> PollAsync(string device, string name, JsonArray? cameras, CancellationToken ct)
    {
        var place = device[..Math.Min(4, device.Length)];
        var list = new List<CameraInfo>();
        foreach (var c in (cameras ?? []).OfType<JsonObject>().Take(4))
        {
            var role = Text(c, "role");
            if (!CameraRole.Valid(role) || list.Any(x => x.Role == role)) continue;
            var called = PhoneStore.CleanName(Text(c, "name"));
            var info = new CameraInfo($"pc-{place}:{role}", role, called, PhoneStore.CleanName(name), null);
            list.Add(c["connected"] is JsonValue v && v.TryGetValue<bool>(out var on) && on ? info : info with { Problem = $"{info.Said} isn't connected" });
        }
        var until = clock() + Hold;
        while (true)
        {
            TaskCompletionSource wake;
            lock (_far)
            {
                if (!_far.TryGetValue(device, out var f)) _far[device] = f = new();
                (f.Name, f.Seen, f.Cameras) = (name, clock(), list);
                while (f.Waiting.TryDequeue(out var o))
                {
                    if (o.Done.Task.IsCompleted) continue; // he stopped waiting for it
                    f.Out[o.Id] = o;
                    return new() { ["order"] = o.Id, ["role"] = o.Role, ["fine"] = o.Fine };
                }
                f.Asleep?.TrySetResult(); // an older call of the same computer: it has lost that connection
                f.Asleep = wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            var left = until - clock();
            if (left > TimeSpan.Zero) await Task.WhenAny(wake.Task, Task.Delay(left, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            lock (_far) if (!ReferenceEquals(_far[device].Asleep, wake) || !wake.Task.IsCompleted) return [];
        }
    }

    /// <summary>What came of an order. False: nobody is waiting for it (any more).</summary>
    public bool Answer(string device, string order, CameraShot shot)
    {
        lock (_far) return _far.GetValueOrDefault(device) is { } f && f.Out.Remove(order, out var o) && o.Done.TrySetResult(shot.Jpeg is null ? shot : shot with { Taken = clock().ToUniversalTime(), Detail = "taken there for this order" });
    }

    public void Forget(string device) { lock (_far) _far.Remove(device); }

    public async Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct)
    {
        Order order;
        CameraInfo camera;
        Far far;
        lock (_far)
        {
            var found = _far.Values.SelectMany(f => f.Cameras.Select(c => (f, c))).FirstOrDefault(x => x.c.Id == id);
            if (found.c is null) return CameraShot.Failed("that camera isn't connected");
            (far, camera) = found;
            order = new Order(PhoneAuth.NewId(), camera.Role, fine, new(TaskCreationOptions.RunContinuationsAsynchronously));
            far.Waiting.Enqueue(order);
            far.Asleep?.TrySetResult();
        }
        try { return await order.Done.Task.WaitAsync(Patience, ct).ConfigureAwait(false); }
        catch (TimeoutException) { lock (_far) far.Seen = DateTime.MinValue; return CameraShot.Failed($"{camera.Said} didn't answer in time"); }
        finally { order.Done.TrySetCanceled(CancellationToken.None); lock (_far) far.Out.Remove(order.Id); }
    }

    private static string Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}

/// <summary>The other end, on the computer with the cameras: calls the server, waits, takes a picture when asked, sends it. Nothing else can be asked of it.</summary>
public sealed class CameraClient(HttpClient http, Uri server, string id, string token, string name, ICameraSource cameras, Action<string> log)
{
    /// <summary>An HttpClient that only ever connects to Tailscale addresses (or this machine), whatever a name resolves to; no proxy, no redirects.</summary>
    public static HttpClient TailscaleOnly(TimeSpan timeout) => new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false,
        ConnectCallback = async (context, ct) =>
        {
            var found = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
            var allowed = found.Where(CameraNetwork.Private).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException($"{context.DnsEndPoint.Host} isn't a Tailscale address (is Tailscale on?)");
            var socket = new global::System.Net.Sockets.Socket(global::System.Net.Sockets.SocketType.Stream, global::System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct).ConfigureAwait(false); }
            catch { socket.Dispose(); throw; }
            return new global::System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        },
    }) { Timeout = timeout };

    public async Task RunAsync(CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(2);
        string? last = null;
        while (!ct.IsCancellationRequested)
        {
            string? problem;
            try { problem = await OnceAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested) { problem = $"no connection to JARVIS ({ex.Message})"; }
            catch (OperationCanceledException) { return; }
            if (problem != last) log(problem is null ? "Connected to JARVIS." : $"{problem}. Trying again by itself.");
            last = problem;
            if (problem is null) { wait = TimeSpan.FromSeconds(2); continue; }
            try { await Task.Delay(wait, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromSeconds(Math.Min(30, wait.TotalSeconds * 2));
        }
    }

    /// <summary>One call, and the picture if one was asked for. Null: all well.</summary>
    public async Task<string?> OnceAsync(CancellationToken ct)
    {
        var have = new JsonArray([.. cameras.Cameras().Select(c => (JsonNode)new JsonObject { ["role"] = c.Role, ["name"] = c.Name, ["connected"] = c.Connected })]);
        var (status, answer) = await PostAsync(CameraNetwork.PollPath, "application/json", Encoding.UTF8.GetBytes(new JsonObject { ["name"] = name, ["cameras"] = have }.ToJsonString()), ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK) return $"JARVIS refused ({(int)status}: {answer?["error"]})";
        if (answer?["order"]?.GetValue<string>() is not { } order || !order.All(char.IsAsciiLetterOrDigit)) return null;
        var role = answer["role"]?.GetValue<string>();
        CameraShot shot;
        if (cameras.Cameras().FirstOrDefault(c => c.Role == role) is not { } camera) shot = CameraShot.Failed("that camera isn't set up on the PC");
        else if (camera.Problem is { } off) shot = CameraShot.Failed(off);
        else shot = await cameras.TakeAsync(camera.Id, answer["fine"]?.GetValue<bool>() == true, ct).ConfigureAwait(false);
        log(shot.Jpeg is { } j ? $"One picture for JARVIS from the {role} camera ({j.Length / 1024} KB)." : $"No picture from the {role} camera: {shot.Problem}.");
        if (shot.Jpeg is { } jpeg) await PostAsync(CameraNetwork.FramePrefix + order, "image/jpeg", jpeg, ct).ConfigureAwait(false);
        else await PostAsync(CameraNetwork.ProblemPath, "application/json", Encoding.UTF8.GetBytes(new JsonObject { ["order"] = order, ["problem"] = shot.Problem }.ToJsonString()), ct).ConfigureAwait(false);
        return null;
    }

    private async Task<(HttpStatusCode, JsonNode?)> PostAsync(string path, string type, byte[] body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, path)) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        var (time, nonce) = (DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(global::System.Globalization.CultureInfo.InvariantCulture), PhoneAuth.NewId());
        request.Headers.Add(PhoneAuth.IdHeader, id);
        request.Headers.Add(PhoneAuth.TimeHeader, time);
        request.Headers.Add(PhoneAuth.NonceHeader, nonce);
        request.Headers.Add(PhoneAuth.SignHeader, PhoneAuth.Sign(token, "POST", path, time, nonce, PhoneAuth.BodyHash(body)));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
