using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <summary>
/// The USB cameras on this server, through the kernel's own interface (V4L2). A camera is found by what it is (its USB maker, model and serial number)
/// each time it's needed, so another port, another /dev/video number, a replug or a restart changes nothing. It's opened for one picture and closed
/// a few seconds after the last one: no picture is kept, nothing is recorded, and its light is only on while it's looking.
/// </summary>
internal sealed partial class V4l2Cameras : ICameraSource, IDisposable
{
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(4);
    private sealed class Eye(ServerCameraSettings settings)
    {
        public readonly ServerCameraSettings Settings = settings;
        public readonly SemaphoreSlim One = new(1, 1);
        public Stream? Open;
        public DateTime Used;
        public bool? WasThere;
        public string Id => $"here:{Settings.Role}";
        /// <summary>Those who get every picture. While there are any, one thread has the camera, and single pictures come from the same stream.</summary>
        public readonly List<(Action<CameraShot> Frame, TaskCompletionSource<string?> Done)> Watchers = [];
        public bool Streaming;
    }

    private readonly List<Eye> _eyes;
    private readonly Timer _tidy;

    public V4l2Cameras(IEnumerable<ServerCameraSettings> cameras)
    {
        _eyes = [.. cameras.Select(c => new Eye(c))];
        _tidy = new Timer(_ => Tidy(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <param name="Device">/dev/videoN, only right now.</param>
    public sealed record Found(string Device, string Vendor, string Product, string Serial, string Name, string Port);

    /// <summary>The USB cameras that are plugged in now (the picture device of each, not its metadata twin).</summary>
    public static List<Found> Plugged()
    {
        var found = new List<Found>();
        const string root = "/sys/class/video4linux";
        if (!Directory.Exists(root)) return found;
        foreach (var node in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            if (HealthReader.TryRead(Path.Combine(node, "index")).Trim() != "0") continue;
            var real = new DirectoryInfo(node).ResolveLinkTarget(true)?.FullName ?? node; // …/1-4/1-4:1.0/video4linux/video0: the USB device is three up
            var at = new DirectoryInfo(real).Parent?.Parent?.Parent;
            if (at is null || HealthReader.TryRead(Path.Combine(at.FullName, "idVendor")).Trim() is not { Length: 4 } vendor) continue;
            string Of(string f) => HealthReader.TryRead(Path.Combine(at.FullName, f)).Trim();
            found.Add(new Found("/dev/" + Path.GetFileName(node), vendor, Of("idProduct"), Of("serial"), Of("product"), at.Name));
        }
        return found;
    }

    private static Found? Find(ServerCameraSettings c, List<Found> plugged) =>
        plugged.Find(f => $"{f.Vendor}:{f.Product}".Equals(c.Usb, StringComparison.OrdinalIgnoreCase) && (c.Serial.Length == 0 || c.Serial == f.Serial));

    public IReadOnlyList<CameraInfo> Cameras()
    {
        var plugged = Plugged();
        return [.. _eyes.Select(e =>
        {
            var there = Find(e.Settings, plugged);
            if (e.WasThere != there is not null)
            {
                Log.Write($"Camera: {e.Settings.Name} ({e.Settings.Role}) {(there is null ? "isn't connected" : $"connected at USB {there.Port}")}.");
                e.WasThere = there is not null;
            }
            var info = new CameraInfo(e.Id, e.Settings.Role, e.Settings.Name, "", null);
            return there is null ? info with { Problem = $"{info.Said} isn't connected" } : info;
        })];
    }

    public async Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct)
    {
        if (_eyes.Find(e => e.Id == id) is not { } eye) return CameraShot.Failed("that camera isn't set up here");
        do if (Volatile.Read(ref eye.Streaming)) return await FromStreamAsync(eye, ct).ConfigureAwait(false); while (!await eye.One.WaitAsync(200, ct).ConfigureAwait(false));
        try
        {
            return await Task.Run(() =>
            {
                var problem = "";
                for (var again = 0; again < 2; again++) // pulled out or reset since the last picture: found anew, once
                {
                    if (Find(eye.Settings, Plugged()) is not { } there) { Close(eye); return CameraShot.Failed($"the {eye.Settings.Name} camera isn't connected"); }
                    var (width, height) = fine ? (eye.Settings.Width, eye.Settings.Height) : (800, 448); // a bigger one takes the model longer and tells it no more
                    try
                    {
                        if (eye.Open is { } o && (o.Device != there.Device || o.Asked != (width, height))) Close(eye);
                        eye.Open ??= new Stream(there.Device, width, height, eye.Settings.WarmUpMs);
                        var shot = eye.Open.Fresh(ct);
                        eye.Used = DateTime.UtcNow;
                        return shot;
                    }
                    catch (IOException ex)
                    {
                        Close(eye);
                        problem = ex.Message;
                        ct.WaitHandle.WaitOne(300);
                        ct.ThrowIfCancellationRequested();
                    }
                }
                Log.Write($"Camera: {eye.Settings.Name}: {problem}.");
                return CameraShot.Failed($"the {eye.Settings.Name} camera {problem}");
            }, ct).ConfigureAwait(false);
        }
        finally { eye.One.Release(); }
    }

    private async Task<CameraShot> FromStreamAsync(Eye eye, CancellationToken ct)
    {
        var asked = DateTime.UtcNow;
        CameraShot? got = null;
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(ct);
        enough.CancelAfter(TimeSpan.FromSeconds(5));
        var problem = await WatchAsync(eye.Id, shot => { if (got is null && shot.Taken >= asked) { got = shot; enough.Cancel(); } }, enough.Token).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return got ?? CameraShot.Failed(problem ?? $"the {eye.Settings.Name} camera sends no picture");
    }

    public async Task<string?> WatchAsync(string id, Action<CameraShot> frame, CancellationToken ct)
    {
        if (_eyes.Find(e => e.Id == id) is not { } eye) return "that camera isn't set up here";
        var me = (frame, Done: new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (eye.Watchers)
        {
            eye.Watchers.Add(me);
            if (!eye.Streaming)
            {
                eye.Streaming = true;
                _ = Task.Factory.StartNew(() => StreamTo(eye), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
        using var leaving = ct.Register(() => { lock (eye.Watchers) eye.Watchers.Remove(me); me.Done.TrySetResult(null); });
        return await me.Done.Task.ConfigureAwait(false);
    }

    private static void StreamTo(Eye eye)
    {
        eye.One.Wait();
        string problem;
        try
        {
            if (Find(eye.Settings, Plugged()) is not { } there) problem = "isn't connected";
            else
            {
                if (eye.Open is { } o && (o.Device != there.Device || o.Asked != (1280, 720))) Close(eye);
                eye.Open ??= new Stream(there.Device, 1280, 720, 0);
                while (true)
                {
                    (Action<CameraShot> Frame, TaskCompletionSource<string?>)[] all;
                    lock (eye.Watchers)
                    {
                        if (eye.Watchers.Count == 0) { eye.Streaming = false; return; }
                        all = [.. eye.Watchers];
                    }
                    var shot = eye.Open.Following();
                    foreach (var (frame, _) in all) frame(shot);
                }
            }
        }
        catch (IOException ex) { problem = ex.Message; }
        finally { Close(eye); eye.One.Release(); } // its light goes off at once
        Log.Write($"Camera: {eye.Settings.Name}: {problem}.");
        lock (eye.Watchers)
        {
            foreach (var (_, done) in eye.Watchers) done.TrySetResult($"the {eye.Settings.Name} camera {problem}");
            eye.Watchers.Clear();
            eye.Streaming = false;
        }
    }

    private static void Close(Eye e) { e.Open?.Dispose(); e.Open = null; }

    private void Tidy()
    {
        foreach (var e in _eyes)
        {
            if (e.Open is null || DateTime.UtcNow - e.Used < Linger || !e.One.Wait(0)) continue;
            try { if (DateTime.UtcNow - e.Used >= Linger) Close(e); } finally { e.One.Release(); }
        }
    }

    public void Dispose()
    {
        _tidy.Dispose();
        foreach (var e in _eyes) { if (e.One.Wait(TimeSpan.FromSeconds(2))) Close(e); }
    }

    /// <summary>What a camera can do, for "jarvis cameras": formats with their sizes, biggest first.</summary>
    public static List<string> Abilities(string device)
    {
        var said = new List<string>();
        var fd = open(device, ReadWrite | NonBlock);
        if (fd < 0) return [$"can't be opened (error {Marshal.GetLastPInvokeError()})"];
        try
        {
            for (var f = 0; f < 16; f++)
            {
                var format = new byte[64];
                Put(format, 0, f);
                Put(format, 4, 1);
                if (Call(fd, 0xC0405602, format) < 0) break;
                var sizes = new List<(int W, int H)>();
                for (var s = 0; s < 64; s++)
                {
                    var size = new byte[44];
                    Put(size, 0, s);
                    format.AsSpan(44, 4).CopyTo(size.AsSpan(4));
                    if (Call(fd, 0xC02C564A, size) < 0 || Get(size, 8) != 1) break;
                    sizes.Add((Get(size, 12), Get(size, 16)));
                }
                said.Add($"{System.Text.Encoding.ASCII.GetString(format, 44, 4)}: {string.Join(", ", sizes.Distinct().OrderByDescending(x => x.W * x.H).Select(x => $"{x.W}x{x.H}"))}");
            }
        }
        finally { _ = close(fd); }
        return said;
    }

    /// <summary>An open camera sending JPEGs into four shared buffers.</summary>
    private sealed class Stream : IDisposable
    {
        private const uint QueryBuf = 0xC0585609, Queue = 0xC058560F, Dequeue = 0xC0585611;
        private readonly int _fd;
        private readonly List<(nint At, int Length)> _maps = [];
        private bool _disposed;
        public string Device { get; }
        public (int, int) Asked { get; }

        public Stream(string device, int width, int height, int warmUpMs)
        {
            (Device, Asked) = (device, (width, height));
            _fd = open(device, ReadWrite | NonBlock | CloseOnExec);
            if (_fd < 0) throw Problem("can't be opened");
            try
            {
                var format = new byte[208]; // v4l2_format: the picture's part starts at 8
                Put(format, 0, 1);
                Put(format, 8, width);
                Put(format, 12, height);
                "MJPG"u8.CopyTo(format.AsSpan(16));
                Put(format, 20, 1);
                if (Call(_fd, 0xC0D05605, format) < 0) throw Problem("doesn't take the picture settings");
                if (!format.AsSpan(16, 4).SequenceEqual("MJPG"u8)) throw new IOException("doesn't send JPEG pictures");
                var pace = new byte[204]; // v4l2_streamparm: 30 a second at most; one that can't be told goes at its own
                Put(pace, 0, 1);
                Put(pace, 12, 1);
                Put(pace, 16, 30);
                _ = Call(_fd, 0xC0CC5616, pace);
                var want = new byte[20];
                Put(want, 0, 4);
                Put(want, 4, 1);
                Put(want, 8, 1);
                if (Call(_fd, 0xC0145608, want) < 0) throw Problem("gave no buffers");
                for (var i = 0; i < Get(want, 0); i++)
                {
                    var b = Buffer(i);
                    if (Call(_fd, QueryBuf, b) < 0) throw Problem("gave no buffers");
                    var at = mmap(0, (nuint)Get(b, 72), 3, 1, _fd, (uint)Get(b, 64));
                    if (at == -1) throw Problem("gave no memory");
                    _maps.Add((at, Get(b, 72)));
                    if (Call(_fd, Queue, b) < 0) throw Problem("took no buffers");
                }
                var on = new byte[4];
                Put(on, 0, 1);
                if (Call(_fd, 0x40045612, on) < 0) throw Problem("didn't start");
                // Its light, focus and colours settle first: the first pictures are dark or blurred.
                var until = Environment.TickCount64 + warmUpMs;
                do { Next(CancellationToken.None, 4000); _thrown++; } while (Environment.TickCount64 < until);
            }
            catch { Dispose(); throw; }
        }

        private int _thrown;

        /// <summary>
        /// A picture taken after this call. What already waited in the buffers is older and thrown away, and so is every frame the driver itself says was
        /// taken before now (it stamps each with the kernel's clock).
        /// </summary>
        public CameraShot Fresh(CancellationToken ct)
        {
            var asked = System.Diagnostics.Stopwatch.GetTimestamp();
            while (Ready(0)) { Take(); _thrown++; }
            var broken = 0;
            for (var i = 0; i < 20; i++)
            {
                var picture = Next(ct, 3000);
                // Without a stamp, the first frame may have been under way already; the one after it wasn't.
                if (_stamp is { } at ? at < asked : i == 0) { _thrown++; continue; }
                if (_damaged || JpegPicture.Complete(picture) is not { } whole) { if (++broken == 5) break; continue; }
                var taken = _stamp is { } s ? DateTime.UtcNow - System.Diagnostics.Stopwatch.GetElapsedTime(s) : DateTime.UtcNow;
                var shot = new CameraShot(whole, null) { Taken = taken, Detail = $"frame {_number}, {_thrown} older thrown away{(_stamp is null ? ", no driver time" : "")}" };
                _thrown = 0;
                return shot;
            }
            throw new IOException(broken > 0 ? "sends broken pictures" : "only sends old pictures");
        }

        /// <summary>The next whole picture, for a moving view.</summary>
        public CameraShot Following()
        {
            for (var i = 0; i < 20; i++)
            {
                var picture = Next(CancellationToken.None, 3000);
                if (_damaged || JpegPicture.Complete(picture) is not { } whole) continue;
                return new(whole, null) { Taken = _stamp is { } s ? DateTime.UtcNow - System.Diagnostics.Stopwatch.GetElapsedTime(s) : DateTime.UtcNow, Detail = $"frame {_number}" };
            }
            throw new IOException("sends broken pictures");
        }

        private long? _stamp; // of the frame taken last, on Stopwatch's clock (the kernel's monotonic one)
        private int _number;
        private bool _damaged;

        private byte[] Next(CancellationToken ct, int patienceMs)
        {
            var until = Environment.TickCount64 + patienceMs;
            while (!Ready(100))
            {
                ct.ThrowIfCancellationRequested();
                if (Environment.TickCount64 > until) throw new IOException("sends no picture");
            }
            return Take();
        }

        private bool Ready(int ms)
        {
            var p = new PollFd { Fd = _fd, Events = 1 };
            var n = poll(ref p, 1, ms);
            if (n > 0 && (p.Got & 0x18) != 0) throw new IOException("was disconnected"); // POLLERR, POLLHUP
            return n > 0;
        }

        private byte[] Take()
        {
            var b = Buffer(0);
            if (Call(_fd, Dequeue, b) < 0) throw Problem("was disconnected");
            var (at, length) = _maps[Get(b, 0)];
            var picture = new byte[Math.Clamp(Get(b, 8), 0, length)];
            Marshal.Copy(at, picture, 0, picture.Length);
            var flags = Get(b, 12);
            (_number, _damaged) = (Get(b, 56), (flags & 0x40) != 0);
            // V4L2_BUF_FLAG_TIMESTAMP_MONOTONIC: seconds and microseconds of CLOCK_MONOTONIC, which is what Stopwatch reads here.
            _stamp = (flags & 0xE000) == 0x2000 ? BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(24)) * System.Diagnostics.Stopwatch.Frequency + BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(32)) * (System.Diagnostics.Stopwatch.Frequency / 1_000_000) : null;
            if (Call(_fd, Queue, b) < 0) throw Problem("was disconnected");
            return picture;
        }

        /// <summary>v4l2_buffer (88 bytes): index 0, type 4, bytesused 8, flags 12, time 24 and 32, sequence 56, memory 60, offset 64, length 72.</summary>
        private static byte[] Buffer(int index)
        {
            var b = new byte[88];
            Put(b, 0, index);
            Put(b, 4, 1);
            Put(b, 60, 1);
            return b;
        }

        private static IOException Problem(string what) => new(Marshal.GetLastPInvokeError() switch
        {
            13 or 1 => "can't be opened: JARVIS has no permission for it (group video)",
            16 => "is in use by another program",
            19 or 2 or 5 or 6 => "was disconnected",
            28 => "has no room left on its USB port",
            var e => $"{what} (error {e})",
        });

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (at, length) in _maps) _ = munmap(at, (nuint)length);
            if (_fd >= 0) _ = close(_fd); // stops the stream too
        }
    }

    private static void Put(byte[] b, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), value);
    private static int Get(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));

    private static int Call(int fd, uint request, byte[] data)
    {
        int r;
        do r = ioctl(fd, request, data); while (r < 0 && Marshal.GetLastPInvokeError() == 4);
        return r;
    }

    private const int ReadWrite = 2, NonBlock = 0x800, CloseOnExec = 0x80000;
    [StructLayout(LayoutKind.Sequential)] private struct PollFd { public int Fd; public short Events, Got; }
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)] private static partial int open(string path, int flags);
    [LibraryImport("libc", SetLastError = true)] private static partial int close(int fd);
    [LibraryImport("libc", SetLastError = true)] private static partial int ioctl(int fd, nuint request, byte[] data);
    [LibraryImport("libc", SetLastError = true)] private static partial int poll(ref PollFd fds, nuint n, int ms);
    [LibraryImport("libc", SetLastError = true)] private static partial nint mmap(nint at, nuint length, int protection, int flags, int fd, long offset);
    [LibraryImport("libc", SetLastError = true)] private static partial int munmap(nint at, nuint length);
}
