using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <summary>
/// A camera live in his app, until he closes it or says stop. The camera's own JPEGs become H.264 on the processor (GStreamer's x264, from Ubuntu) and go down one signed
/// connection as they're made. What the network can't take in time is left out, up to the next whole picture, and the quality steps down: late is worse than coarse.
/// Nothing is written or kept. The camera is shared with his eyes, so he can be asked about what's to be seen meanwhile, and let go when the last one stops watching.
/// </summary>
internal sealed class LiveVideo(ServerVisionSettings settings, Sight sight, ComputerHub hub) : IDisposable
{
    /// <summary>Said to the app in the answers it polls: open this camera. <c>N</c> grows, so each is opened once.</summary>
    public sealed record Offer(long N, CameraInfo Camera, DateTime At);
    private sealed record Quality(int Width, int Height, int Kbit);
    private static readonly Quality[] Steps = [new(1280, 720, 2500), new(960, 540, 1000), new(640, 360, 450)];
    // A screen has small letters on it, and mostly stands still.
    private static readonly Quality[] Screens = [new(1600, 900, 3500), new(1280, 720, 1500), new(960, 540, 600)];
    private static Quality[] For(CameraInfo c) => c.Role == ComputerHub.ScreenRole ? Screens : Steps;
    private Task<string?> WatchAsync(CameraInfo c, Action<CameraShot> frame, CancellationToken ct) => c.Role == ComputerHub.ScreenRole ? hub.WatchAsync(c, frame, ct) : sight.Book.WatchAsync(c, frame, ct);
    private const string X264 = "/usr/lib/x86_64-linux-gnu/gstreamer-1.0/libgstx264.so";
    private const int MostViewers = 3;

    private sealed class Viewer(string phone, CameraInfo camera)
    {
        public readonly string Phone = phone;
        public readonly DateTime Since = DateTime.Now;
        public CameraInfo Camera = camera;
        public CancellationTokenSource Turn = new(); // cancelled to go on with something else: another camera, or the end
        public bool Over;
        public bool? Full;
        public int Sent, Left;
    }

    private readonly Lock _lock = new();
    private readonly List<Viewer> _viewers = [];
    private readonly Dictionary<string, DateTime> _open = []; // phones with an app that can do this, and when it last asked how things are
    private readonly Dictionary<string, Offer> _offers = [];
    private CancellationTokenSource? _ready; // a camera held open for an app that is about to connect

    public bool Watching { get { lock (_lock) return _viewers.Count > 0; } }
    /// <summary>Since when, for "close it": what he did after that is what he means.</summary>
    public DateTime? Since { get { lock (_lock) return _viewers.Count > 0 ? _viewers.Max(v => v.Since) : null; } }
    public IReadOnlyList<string> Roles { get { lock (_lock) return [.. _viewers.Select(v => v.Camera.Role).Distinct()]; } }

    public void Seen(string phone) { lock (_lock) _open[phone] = DateTime.UtcNow; }
    public bool Can(string phone) { lock (_lock) return _open.ContainsKey(phone); }
    /// <summary>The phone with the app open in front of him, for something said in the room.</summary>
    public string? Near { get { lock (_lock) return _open.Where(p => DateTime.UtcNow - p.Value < TimeSpan.FromSeconds(10)).OrderByDescending(p => p.Value).Select(p => p.Key).FirstOrDefault(); } }
    public Offer? For(string phone) { lock (_lock) return _offers.GetValueOrDefault(phone) is { } o && DateTime.Now - o.At < TimeSpan.FromSeconds(30) ? o : null; }

    // ------------------------------------------------------------ what he says

    public async Task<(string Say, string? Problem)> DoAsync(VideoOrder order, string? phone, DateTime now, CancellationToken ct)
    {
        switch (order.Verb)
        {
            case VideoVerb.Stop: return Stop("he said so") ? ("Live video closed.", null) : ("There's no live video open.", null);
            case VideoVerb.Full or VideoVerb.Small:
                Each(v => { v.Full = order.Verb == VideoVerb.Full; v.Turn.Cancel(); });
                return (order.Verb == VideoVerb.Full ? "Full screen." : "Back to the smaller view.", null);
        }
        if (!settings.Enabled) return ("My cameras are turned off in the settings, sir.", "vision off");
        if (!Ready) return ("Live video needs its encoder on the server. Run the deploy again to install it.", "no encoder");
        CameraInfo? now_;
        lock (_lock) now_ = _viewers.LastOrDefault()?.Camera;
        var camera = order.Role is { } role ? sight.Book.For(role, false, now)
            : order.Verb == VideoVerb.Switch && now_ is not null ? sight.Book.All().Where(c => c.Connected && c.Place.Length == 0 && c.Id != now_.Id).FirstOrDefault()
            : now_ ?? (sight.Book.Current(now) is { Place.Length: 0 } current ? current : null) ?? sight.Book.For(CameraRole.Desk, false, now);
        if (camera is null) return (order.Verb == VideoVerb.Switch ? "There's no other camera connected to switch to." : "That camera isn't set up here.", "camera");
        if (camera.Problem is { } off) return ($"I can't show it live: {off}.", "camera");
        // Opened now, so that "here it is" is true, and the app has it at once.
        if (await FirstAsync(camera, ct).ConfigureAwait(false) is { } problem) return ($"I can't show it live: {problem}.", "camera");
        sight.Book.Used(camera, now);
        if (Watching) Each(v => { v.Camera = camera; v.Turn.Cancel(); });
        else if (phone is not null) lock (_lock) _offers[phone] = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), camera, now);
        var also = order.Both ? " One at a time in the app: say \"switch camera\" for the other." : "";
        return ($"Here's {(camera.Role == CameraRole.Desk ? "your desk" : "you")}, live.{also}", null);
    }

    /// <summary>A computer's screen (or a camera on it), live in his app, where he can touch it: "show me Server 1's screen".</summary>
    public async Task<(string Say, string? Problem)> ShowScreenAsync(string id, string? phone, CancellationToken ct)
    {
        if (!Ready) return ("Live video needs its encoder on the server. Run the deploy again to install it.", "no encoder");
        if (hub.Live(id) is not { } screen) return ("I don't know that computer.", "unknown computer");
        if (screen.Problem is { } off) return (off + ".", "not reachable");
        if (phone is null && !Watching) return ("I show live screens in my app: open it on your phone and say that again.", "no app");
        if (await FirstAsync(screen, ct).ConfigureAwait(false) is { } problem) return ($"I can't show {screen.Name}'s screen: {problem}.", "no picture");
        if (Watching) Each(v => { v.Camera = screen; v.Turn.Cancel(); });
        else lock (_lock) _offers[phone!] = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), screen, DateTime.Now);
        return ($"Here's {screen.Name}'s screen, live.", null);
    }

    /// <summary>A camera by the name he gave it, live in his app.</summary>
    public async Task<(string Say, string? Problem)> ShowCameraAsync(CameraInfo camera, string? phone, CancellationToken ct)
    {
        if (!settings.Enabled) return ("My cameras are turned off in the settings, sir.", "vision off");
        if (!Ready) return ("Live video needs its encoder on the server. Run the deploy again to install it.", "no encoder");
        if (camera.Problem is { } off) return ($"I can't show {camera.Said}: {off}.", "camera");
        if (phone is null && !Watching) return ("I show live cameras in my app: open it on your phone and say that again.", "no app");
        if (await FirstAsync(camera, ct).ConfigureAwait(false) is { } problem) return ($"I can't show {camera.Said}: {problem}.", "camera");
        sight.Book.Used(camera, DateTime.Now);
        if (Watching) Each(v => { v.Camera = camera; v.Turn.Cancel(); });
        else lock (_lock) _offers[phone!] = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), camera, DateTime.Now);
        return ($"Here's {camera.Said}, live.", null);
    }

    public bool Stop(string why)
    {
        bool any;
        lock (_lock) { any = _viewers.Count > 0 || _offers.Count > 0 && _offers.Values.Any(o => DateTime.Now - o.At < TimeSpan.FromSeconds(30)); _offers.Clear(); }
        Each(v => { v.Over = true; v.Turn.Cancel(); });
        LetGo();
        if (any) Log.Write($"Live video: closing ({why}).");
        return any;
    }

    private void Each(Action<Viewer> act) { lock (_lock) foreach (var v in _viewers) act(v); }

    private static bool Ready => File.Exists(X264) || Environment.GetEnvironmentVariable("GST_PLUGIN_PATH") is { Length: > 0 };

    private void LetGo(CancellationTokenSource? next = null) => Interlocked.Exchange(ref _ready, next)?.Cancel();

    /// <summary>Null once the camera gives pictures. It stays open for the moment the app needs to connect, and no longer.</summary>
    private async Task<string?> FirstAsync(CameraInfo camera, CancellationToken ct)
    {
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        LetGo(hold);
        _ = Task.Run(async () =>
        {
            var ended = await WatchAsync(camera, _ => first.TrySetResult(null), hold.Token).ConfigureAwait(false);
            first.TrySetResult(ended ?? $"{(camera.Role == ComputerHub.ScreenRole ? camera.Name : camera.Said)} gave no picture");
        }, CancellationToken.None);
        return await first.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ one app watching

    /// <summary>Why it can't start, or null.</summary>
    public (CameraInfo? Camera, string? Problem) Choose(string id)
    {
        if (!Ready) return (null, "Live video needs its encoder on the server. Run the deploy again to install it.");
        if (hub.Live(id) is { } screen) { lock (_lock) if (_viewers.Count >= MostViewers) return (null, "Too many are watching already."); return screen.Problem is { } off ? (null, off + ".") : (screen, null); }
        if (!settings.Enabled) return (null, "Cameras are turned off on the server.");
        lock (_lock) if (_viewers.Count >= MostViewers) return (null, "Too many are watching already.");
        return sight.Book.All().FirstOrDefault(c => c.Id == id) is not { } camera ? (null, "No such camera.")
            : camera.Place.Length > 0 ? (null, "That camera is on another computer, and can't send live video yet.") : (camera, null);
    }

    /// <summary>
    /// Messages, each with a head of 13 bytes: what it is (0: JSON about the picture, 1: a whole picture in H.264, 2: a change to the one before), its length, and when the
    /// camera took it (milliseconds since 1970). Numbers have their high byte first.
    /// </summary>
    public async Task ServeAsync(string phone, CameraInfo camera, Stream to, CancellationToken ct)
    {
        var me = new Viewer(phone, camera);
        // One view for each phone: what an earlier connection of it left behind makes way.
        lock (_lock) { foreach (var old in _viewers.Where(v => v.Phone == phone)) { old.Over = true; old.Turn.Cancel(); } _viewers.Add(me); _offers.Remove(phone); }
        var (clock, step) = (Stopwatch.StartNew(), 0);
        var why = "the app closed it";
        Log.Write($"Live video: {camera.Id} to a phone. Nothing is recorded.");
        try
        {
            var (calm, wait) = (Stopwatch.StartNew(), 20.0);
            for (var missing = 0; !me.Over && !ct.IsCancellationRequested;)
            {
                CancellationTokenSource turn;
                lock (_lock) { if (me.Turn.IsCancellationRequested) me.Turn = new(); turn = me.Turn; }
                camera = me.Camera;
                using var round = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Token);
                await SayAsync(to, new() { ["camera"] = camera.Id, ["role"] = camera.Role, ["name"] = camera.Name, ["full"] = me.Full, ["height"] = For(camera)[step].Height }, ct).ConfigureAwait(false);
                me.Full = null;
                var r = await RoundAsync(camera, For(camera)[step], step > 0 ? wait : 0, me, to, round.Token, ct).ConfigureAwait(false);
                if (r.Sent > 0) missing = 0;
                switch (r.End)
                {
                    case End.Slow when step < Steps.Length - 1:
                        // A better picture that failed soon is tried again later and later.
                        if (calm.Elapsed < TimeSpan.FromSeconds(15)) wait = Math.Min(wait * 2, 300);
                        step++; calm.Restart();
                        Log.Write($"Live video: the connection is slow; now {For(camera)[step].Height}p.");
                        break;
                    case End.Calm: step--; calm.Restart(); break;
                    case End.Broken:
                        if (++missing > 40) { why = r.Problem!; return; }
                        await SayAsync(to, new() { ["problem"] = VisionTalk.Capital(r.Problem!) + "." }, ct).ConfigureAwait(false);
                        try { await Task.Delay(1500, round.Token).ConfigureAwait(false); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                        break;
                }
            }
            if (me.Over) { why = "stopped"; await SayAsync(to, new() { ["closed"] = true }, ct).ConfigureAwait(false); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            lock (_lock) _viewers.Remove(me);
            Log.Write($"Live video: {camera.Id} ended ({why}): {me.Sent} pictures in {clock.Elapsed.TotalSeconds:0} s, {me.Left} left out.");
        }
    }

    private enum End { Asked, Slow, Calm, Broken }

    /// <summary>One camera at one quality, until something else is wanted.</summary>
    /// <param name="better">After this many seconds without trouble, end as <see cref="End.Calm"/>; 0: never.</param>
    private async Task<(End End, int Sent, string? Problem)> RoundAsync(CameraInfo camera, Quality q, double better, Viewer me, Stream to, CancellationToken round, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(round);
        using var encoder = new Encoder(q);
        var last = 0L;
        var watching = WatchAsync(camera, shot =>
        {
            // A camera may send 60 a second; half of that is plenty.
            var at = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(last, at) < TimeSpan.FromMilliseconds(27)) return;
            last = at;
            encoder.Offer(shot);
        }, stop.Token);
        var (sent, skip, falls, began) = (0, false, 0, Stopwatch.StartNew());
        try
        {
            while (true)
            {
                var next = encoder.NextAsync(stop.Token);
                if (await Task.WhenAny(next, watching).ConfigureAwait(false) == watching && !stop.IsCancellationRequested) return (End.Broken, sent, await watching.ConfigureAwait(false) ?? $"{camera.Said} stopped");
                if (await next.ConfigureAwait(false) is not { } unit) return (End.Broken, sent, encoder.Problem ?? "the video encoder stopped");
                // More than a third of a second behind: go on from the next whole picture.
                if (!skip && encoder.Waiting > 10) { skip = true; falls++; }
                if (skip && !(unit.Key && encoder.Waiting <= 10)) { me.Left++; continue; }
                skip = false;
                var writing = Stopwatch.GetTimestamp();
                await SendAsync(to, (byte)(unit.Key ? 1 : 2), unit.Data, unit.Taken, ct).ConfigureAwait(false);
                (sent, me.Sent) = (sent + 1, me.Sent + 1);
                if (sent == 1) LetGo(); // this view keeps the camera open itself now
                if (falls >= 2 || Stopwatch.GetElapsedTime(writing) > TimeSpan.FromSeconds(1.5)) return (End.Slow, sent, null);
                if (falls == 1 && began.Elapsed > TimeSpan.FromSeconds(20)) { falls = 0; began.Restart(); }
                if (better > 0 && falls == 0 && began.Elapsed.TotalSeconds > better) return (End.Calm, sent, null);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && round.IsCancellationRequested) { return (End.Asked, sent, null); }
        finally { await stop.CancelAsync().ConfigureAwait(false); }
    }

    private static Task SayAsync(Stream to, JsonObject what, CancellationToken ct) => SendAsync(to, 0, Encoding.UTF8.GetBytes(what.ToJsonString()), DateTime.UtcNow, ct);

    private static async Task SendAsync(Stream to, byte kind, byte[] data, DateTime taken, CancellationToken ct)
    {
        var all = new byte[13 + data.Length];
        all[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(all.AsSpan(1), data.Length);
        BinaryPrimitives.WriteInt64BigEndian(all.AsSpan(5), new DateTimeOffset(taken, TimeSpan.Zero).ToUnixTimeMilliseconds());
        data.CopyTo(all, 13);
        // A phone that's gone says nothing: its connection just stops taking anything.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(12));
        await to.WriteAsync(all, patience.Token).ConfigureAwait(false);
    }

    public void Dispose() => Stop("JARVIS is stopping");

    /// <summary>JPEGs in, H.264 out, one for one and in order: a gst-launch of its own, which ends with it.</summary>
    private sealed class Encoder : IDisposable
    {
        public sealed record Unit(byte[] Data, bool Key, DateTime Taken);
        private readonly Process _run;
        private readonly System.Threading.Channels.Channel<CameraShot> _in = System.Threading.Channels.Channel.CreateBounded<CameraShot>(new System.Threading.Channels.BoundedChannelOptions(2) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });
        private readonly System.Threading.Channels.Channel<Unit> _out = System.Threading.Channels.Channel.CreateUnbounded<Unit>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<DateTime> _taken = new();
        private bool _ended;
        public string? Problem { get; private set; }
        public int Waiting => _out.Reader.Count;

        public Encoder(Quality q)
        {
            // No B-pictures and no look-ahead (zerolatency); a whole picture every second, for what was left out and for whoever joins.
            // Each picture gets the time it came (do-timestamp): without it the encoder believes no time passes and gives the picture next to nothing.
            var line = "-q fdsrc fd=0 do-timestamp=true ! multipartdemux single-stream=true boundary=j ! image/jpeg ! jpegdec ! videoscale ! videoconvert ! " +
                $"video/x-raw,format=I420,width={q.Width},height={q.Height} ! x264enc tune=zerolatency speed-preset=superfast bitrate={q.Kbit} vbv-buf-capacity=300 key-int-max=30 threads=2 sliced-threads=true ! " +
                "video/x-h264,stream-format=byte-stream,alignment=au,profile=main ! multipartmux boundary=v ! fdsink fd=1 sync=false";
            var start = new ProcessStartInfo("/usr/bin/gst-launch-1.0", line.Split(' ')) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["GST_REGISTRY"] = Path.Combine(Environment.GetEnvironmentVariable("CACHE_DIRECTORY") ?? Path.GetTempPath(), "gstreamer.bin");
            _run = Process.Start(start)!;
            _run.ErrorDataReceived += (_, e) => { if (Problem is null && e.Data?.Contains("ERROR", StringComparison.Ordinal) == true) { Problem = "the video encoder failed"; Log.Write($"Live video: {e.Data}"); } };
            _run.BeginErrorReadLine();
            _ = Task.Run(FeedAsync);
            _ = Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Offer(CameraShot shot) => _in.Writer.TryWrite(shot);

        public async Task<Unit?> NextAsync(CancellationToken ct)
        {
            try { return await _out.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (System.Threading.Channels.ChannelClosedException) { return null; }
        }

        private async Task FeedAsync()
        {
            try
            {
                var to = _run.StandardInput.BaseStream;
                await to.WriteAsync("--j\r\n"u8.ToArray()).ConfigureAwait(false);
                await foreach (var shot in _in.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    _taken.Enqueue(shot.Taken ?? DateTime.UtcNow);
                    // The line that ends a picture goes with it: it's encoded now, not when the next one comes.
                    await to.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"Content-Type: image/jpeg\r\nContent-Length: {shot.Jpeg!.Length}\r\n\r\n"), .. shot.Jpeg, .. "\r\n--j\r\n"u8]).ConfigureAwait(false);
                    await to.FlushAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        private void Read()
        {
            try
            {
                using var from = new BufferedStream(_run.StandardOutput.BaseStream, 128 * 1024);
                var line = new StringBuilder();
                for (var length = -1; ;)
                {
                    var c = from.ReadByte();
                    if (c < 0) break;
                    if (c != '\n') { if (c != '\r') line.Append((char)c); if (line.Length > 400) break; continue; }
                    var said = line.ToString();
                    line.Clear();
                    if (said.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) { length = int.Parse(said.AsSpan(15), System.Globalization.CultureInfo.InvariantCulture); continue; }
                    if (said.Length > 0 || length < 0) continue;
                    if (length > 4_000_000) break;
                    var data = new byte[length];
                    from.ReadExactly(data);
                    length = -1;
                    // One out for one in; a picture the decoder refused would leave its time behind.
                    while (_taken.Count > 6) _taken.TryDequeue(out _);
                    _out.Writer.TryWrite(new(data, H264.Whole(data), _taken.TryDequeue(out var at) ? at : DateTime.UtcNow));
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or FormatException) { }
            _out.Writer.TryComplete();
        }

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            _in.Writer.TryComplete();
            try { _run.Kill(); _run.WaitForExit(2000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _run.Dispose();
        }
    }
}
