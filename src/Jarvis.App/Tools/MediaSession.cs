using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Jarvis.Core.Hud;

namespace Jarvis.App.Tools;

/// <summary>
/// What's playing on the PC, from Windows' own media session (the same one behind the volume flyout):
/// Spotify, YouTube in Brave, any player. Title, artist, album, the timeline and play state, the album art,
/// and play/pause/next/previous/seek through the session itself, never keys.
///
/// It talks to Windows Runtime directly (no extra packages). Every interface slot and id below is copied
/// from Microsoft's generated bindings (windows-rs, Windows.Media.Control and windows-future), so nothing is
/// guessed. Everything runs on one background thread of its own.
/// </summary>
internal sealed unsafe class MediaSession : IDisposable
{
    // IInspectable: 0-2 IUnknown (QueryInterface, AddRef, Release), 3-5 GetIids/GetRuntimeClassName/GetTrustLevel.
    private const int Release = 2;
    // IGlobalSystemMediaTransportControlsSessionManagerStatics
    private const int RequestAsync = 6;
    // IGlobalSystemMediaTransportControlsSessionManager
    private const int GetCurrentSession = 6;
    // IGlobalSystemMediaTransportControlsSession
    private const int SourceAppUserModelId = 6, TryGetMediaPropertiesAsync = 7, GetTimelineProperties = 8, GetPlaybackInfo = 9,
        TrySkipNextAsync = 16, TrySkipPreviousAsync = 17, TryTogglePlayPauseAsync = 20, TryChangePlaybackPositionAsync = 24;
    // IGlobalSystemMediaTransportControlsSessionMediaProperties
    private const int Title = 6, Artist = 9, AlbumTitle = 10, Thumbnail = 15;
    // IGlobalSystemMediaTransportControlsSessionTimelineProperties (TimeSpan / DateTime are 64-bit ticks)
    private const int StartTime = 6, EndTime = 7, Position = 10, LastUpdatedTime = 11;
    // IGlobalSystemMediaTransportControlsSessionPlaybackInfo
    private const int PlaybackStatus = 7; // 4 = Playing
    // IRandomAccessStreamReference
    private const int OpenReadAsync = 6;
    // IAsyncOperation<T>: 6 SetCompleted, 7 Completed, 8 GetResults. IAsyncInfo: 7 Status (0 started, 1 completed, 2 canceled, 3 error).
    private const int GetResults = 8, AsyncStatus = 7;

    private static readonly Guid StaticsIid = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid AsyncInfoIid = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid StreamIid = new("0000000c-0000-0000-c000-000000000046"); // classic IStream
    private const string ManagerClass = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";

    private readonly Action<string> _log;
    private readonly Thread _thread;
    private readonly BlockingCollection<Action> _work = new();
    private readonly CancellationTokenSource _stop = new();
    private IntPtr _manager;
    private string _artKey = "";
    private volatile bool _wanted;

    /// <summary>The latest reading (null: nothing playing). Read from any thread.</summary>
    public NowPlaying? Current { get; private set; }

    /// <summary>The album art as 64×64 BGRA pixels for the current track, and its colour. Null when there's none.</summary>
    public (byte[] Pixels, (byte R, byte G, byte B)? Color)? Art { get; private set; }

    public MediaSession(Action<string> log)
    {
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "JARVIS media session" };
        _thread.Start();
    }

    /// <summary>Only read while the island can show it (not while gaming or hidden).</summary>
    public bool Wanted { get => _wanted; set => _wanted = value; }

    public void PlayPause() => _work.Add(() => Command(TryTogglePlayPauseAsync));

    public void Next() => _work.Add(() => Command(TrySkipNextAsync));

    public void Previous() => _work.Add(() => Command(TrySkipPreviousAsync));

    public void Seek(TimeSpan to) => _work.Add(() =>
    {
        var session = Session();
        if (session == IntPtr.Zero) return;
        try
        {
            var op = IntPtr.Zero;
            var hr = ((delegate* unmanaged<IntPtr, long, IntPtr*, int>)Slot(session, TryChangePlaybackPositionAsync))(session, to.Ticks, &op);
            if (hr >= 0 && op != IntPtr.Zero)
            {
                WaitDone(op, 1500); // IAsyncOperation<bool>: never fetch its result
                Rel(op);
            }
        }
        finally
        {
            Rel(session);
        }
        Refresh();
    });

    private void Run()
    {
        try
        {
            RoInitialize(1); // multithreaded; already-initialised is fine
            var start = new GdiplusStartupInput { GdiplusVersion = 1 };
            if (GdiplusStartup(out _, ref start, IntPtr.Zero) != 0) _log("Album art: GDI+ didn't start; the notch will show no art.");
            while (!_stop.IsCancellationRequested)
            {
                if (_work.TryTake(out var job, _wanted ? 1000 : 3000, _stop.Token)) job();
                if (_wanted) Refresh();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or DllNotFoundException or EntryPointNotFoundException)
        {
            _log($"Now playing stopped: {ex.Message}");
            Current = null;
        }
    }

    private void Command(int slot)
    {
        var session = Session();
        if (session == IntPtr.Zero) return;
        try
        {
            var op = IntPtr.Zero;
            if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(session, slot))(session, &op) >= 0 && op != IntPtr.Zero)
            {
                // IAsyncOperation<bool>: its result is one byte, not an object, so wait for it but never fetch it
                WaitDone(op, 1500);
                Rel(op);
            }
        }
        finally
        {
            Rel(session);
        }
        Thread.Sleep(150); // let the app catch up before reading the new state
        Refresh();
    }

    private void Refresh()
    {
        var session = Session();
        if (session == IntPtr.Zero)
        {
            Current = null;
            Art = null;
            _artKey = "";
            return;
        }
        try
        {
            var app = NowPlaying.AppName(GetString(session, SourceAppUserModelId));
            string title = "", artist = "", album = "";
            IntPtr thumb = IntPtr.Zero;
            IntPtr op;
            if (Get(session, TryGetMediaPropertiesAsync, out op) && Await(op, 1500, out var props))
            {
                title = GetString(props, Title);
                artist = GetString(props, Artist);
                album = GetString(props, AlbumTitle);
                Get(props, Thumbnail, out thumb);
                Rel(props);
            }
            if (op != IntPtr.Zero) Rel(op);

            long start = 0, end = 0, pos = 0, updated = 0;
            if (Get(session, GetTimelineProperties, out var timeline))
            {
                GetLong(timeline, StartTime, out start);
                GetLong(timeline, EndTime, out end);
                GetLong(timeline, Position, out pos);
                GetLong(timeline, LastUpdatedTime, out updated);
                Rel(timeline);
            }
            var playing = false;
            if (Get(session, GetPlaybackInfo, out var info))
            {
                if (GetInt(info, PlaybackStatus, out var status)) playing = status == 4;
                Rel(info);
            }

            if (title.Length == 0)
            {
                Current = null;
                if (thumb != IntPtr.Zero) Rel(thumb);
                return;
            }
            var at = updated > 0 ? DateTime.FromFileTimeUtc(updated) : DateTime.UtcNow;
            if (at > DateTime.UtcNow) at = DateTime.UtcNow;
            Current = new NowPlaying(title, artist, album, app, playing,
                TimeSpan.FromTicks(Math.Max(0, pos - start)), TimeSpan.FromTicks(Math.Max(0, end - start)), at);

            var key = title + "|" + artist;
            if (key != _artKey)
            {
                _artKey = key;
                Art = thumb != IntPtr.Zero ? ReadArt(thumb) : null;
            }
            if (thumb != IntPtr.Zero) Rel(thumb);
        }
        finally
        {
            Rel(session);
        }
    }

    /// <summary>The current session (AddRef'd: release it), or zero when nothing is playing.</summary>
    private IntPtr Session()
    {
        if (_manager == IntPtr.Zero && !Connect()) return IntPtr.Zero;
        return Get(_manager, GetCurrentSession, out var session) ? session : IntPtr.Zero;
    }

    private bool Connect()
    {
        var name = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(ManagerClass, ManagerClass.Length, out name) < 0) return false;
            var iid = StaticsIid;
            if (RoGetActivationFactory(name, ref iid, out var statics) < 0 || statics == IntPtr.Zero) return false;
            try
            {
                if (!Get(statics, RequestAsync, out var op)) return false;
                var ok = Await(op, 3000, out var manager);
                Rel(op);
                if (!ok) return false;
                _manager = manager;
                return true;
            }
            finally
            {
                Rel(statics);
            }
        }
        finally
        {
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    /// <summary>The album art, scaled to 64×64 BGRA, and its colour.</summary>
    private (byte[] Pixels, (byte R, byte G, byte B)? Color)? ReadArt(IntPtr streamReference)
    {
        if (!Get(streamReference, OpenReadAsync, out var op)) return null;
        IntPtr winrtStream = IntPtr.Zero, stream = IntPtr.Zero, image = IntPtr.Zero, small = IntPtr.Zero;
        try
        {
            if (!Await(op, 2000, out winrtStream)) return null;
            var iid = StreamIid;
            if (CreateStreamOverRandomAccessStream(winrtStream, ref iid, out stream) < 0 || stream == IntPtr.Zero) return null;
            if (GdipCreateBitmapFromStream(stream, out image) != 0 || image == IntPtr.Zero) return null;
            if (GdipGetImageThumbnail(image, 64, 64, out small, IntPtr.Zero, IntPtr.Zero) != 0 || small == IntPtr.Zero) return null;
            var pixels = new byte[64 * 64 * 4];
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    if (GdipBitmapGetPixel(small, x, y, out var argb) != 0) continue;
                    var i = (y * 64 + x) * 4;
                    pixels[i] = (byte)argb;               // B
                    pixels[i + 1] = (byte)(argb >> 8);    // G
                    pixels[i + 2] = (byte)(argb >> 16);   // R
                    pixels[i + 3] = (byte)(argb >> 24);   // A
                }
            return (pixels, AlbumColor.From(pixels));
        }
        finally
        {
            if (small != IntPtr.Zero) GdipDisposeImage(small);
            if (image != IntPtr.Zero) GdipDisposeImage(image);
            if (stream != IntPtr.Zero) Rel(stream);
            if (winrtStream != IntPtr.Zero) Rel(winrtStream);
            Rel(op);
        }
    }

    // ------------------------------------------------------------ Windows Runtime by hand

    private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    private static void Rel(IntPtr obj)
    {
        if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, Release))(obj);
    }

    private static bool Get(IntPtr obj, int slot, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (obj == IntPtr.Zero) return false;
        var r = IntPtr.Zero;
        var hr = ((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(obj, slot))(obj, &r);
        result = hr >= 0 ? r : IntPtr.Zero;
        return result != IntPtr.Zero;
    }

    private static bool GetLong(IntPtr obj, int slot, out long value)
    {
        long v = 0;
        var hr = obj == IntPtr.Zero ? -1 : ((delegate* unmanaged<IntPtr, long*, int>)Slot(obj, slot))(obj, &v);
        value = v;
        return hr >= 0;
    }

    private static bool GetInt(IntPtr obj, int slot, out int value)
    {
        int v = 0;
        var hr = obj == IntPtr.Zero ? -1 : ((delegate* unmanaged<IntPtr, int*, int>)Slot(obj, slot))(obj, &v);
        value = v;
        return hr >= 0;
    }

    private static string GetString(IntPtr obj, int slot)
    {
        if (!Get(obj, slot, out var hstring)) return ""; // an empty HSTRING is null: that's ""
        try
        {
            var buffer = WindowsGetStringRawBuffer(hstring, out var length);
            return buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(buffer, (int)length) ?? "";
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    /// <summary>
    /// Waits for an async operation whose result is an object (an interface pointer) and takes it (AddRef'd).
    /// Only for operations that return objects: never for IAsyncOperation&lt;bool&gt;.
    /// </summary>
    private static bool Await(IntPtr operation, int timeoutMs, out IntPtr result)
    {
        result = IntPtr.Zero;
        return WaitDone(operation, timeoutMs) && Get(operation, GetResults, out result);
    }

    /// <summary>Waits until an async operation has finished (polling its IAsyncInfo). True when it completed.</summary>
    private static bool WaitDone(IntPtr operation, int timeoutMs)
    {
        if (operation == IntPtr.Zero) return false;
        var iid = AsyncInfoIid;
        if (Marshal.QueryInterface(operation, in iid, out var info) < 0 || info == IntPtr.Zero) return false;
        try
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                if (!GetInt(info, AsyncStatus, out var status)) return false;
                if (status == 1) break;
                if (status is 2 or 3 || Environment.TickCount64 > deadline) return false;
                Thread.Sleep(10);
            }
        }
        finally
        {
            Marshal.Release(info);
        }
        return true;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _work.Add(() => { });
        _thread.Join(1000);
        if (_manager != IntPtr.Zero) Rel(_manager);
        _manager = IntPtr.Zero;
        _stop.Dispose();
    }

    // ------------------------------------------------------------ native

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
    [DllImport("shcore.dll")] private static extern int CreateStreamOverRandomAccessStream(IntPtr randomAccessStream, ref Guid riid, out IntPtr stream);
    [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref GdiplusStartupInput input, IntPtr output);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateBitmapFromStream(IntPtr stream, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageThumbnail(IntPtr image, uint width, uint height, out IntPtr thumbnail, IntPtr callback, IntPtr callbackData);
    [DllImport("gdiplus.dll")] private static extern int GdipBitmapGetPixel(IntPtr bitmap, int x, int y, out uint argb);
    [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
}
