using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// This desktop's own picture, live: GNOME gives it as a PipeWire stream (screen-cast.js) and GStreamer makes JPEGs of it. GNOME sends a picture only when something changes;
/// a still screen costs next to nothing and is sent twice a second. Only while somebody is watching, and nothing is kept. When a monitor is pulled out or put in, GNOME ends
/// the picture; it goes on with the screen that's there then (virtual-screen.js gives one when there's none).
/// </summary>
internal static class ScreenStream
{
    private const string Gst = "/usr/bin/gst-launch-1.0";
    public static bool Ready => File.Exists(Gst) && File.Exists("/usr/lib/x86_64-linux-gnu/gstreamer-1.0/libgstpipewire.so") && Tool.Exists("gjs");

    /// <summary>The cameras on this computer, by their place in the list; only where that's allowed (desktop.cameras).</summary>
    public static IReadOnlyList<(string File, string Name)> Cameras()
    {
        try
        {
            return Directory.Exists("/sys/class/video4linux")
                ? [.. Directory.GetDirectories("/sys/class/video4linux").Where(d => File.ReadAllText(Path.Combine(d, "index")).Trim() == "0").Order().Select(d => ("/dev/" + Path.GetFileName(d), File.ReadAllText(Path.Combine(d, "name")).Trim()))] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <param name="source">"screen", "screen:1", or "camera:0".</param>
    /// <returns>Why it ended, if it wasn't the other side's wish.</returns>
    public static async Task<string?> RunAsync(string source, int width, int fps, ServerDesktopSettings settings, Stream to, CancellationToken ct)
    {
        for (var since = Stopwatch.StartNew(); ;)
        {
            var (sent, again, why) = await OnceAsync(source, width, fps, settings, to, ct);
            if (sent) since.Restart();
            if (!again || since.Elapsed > TimeSpan.FromSeconds(12)) return why;
            try { await Task.Delay(400, ct); } catch (OperationCanceledException) { return null; }
        }
    }

    private static async Task<(bool Sent, bool Again, string? Why)> OnceAsync(string source, int width, int fps, ServerDesktopSettings settings, Stream to, CancellationToken ct)
    {
        (bool, bool, string?) No(string why) => (false, false, why);
        var (camera, sent) = (source.StartsWith("camera:", StringComparison.Ordinal), false);
        if (!File.Exists(Gst)) return No("live pictures need GStreamer (gstreamer1.0-tools and gstreamer1.0-plugins-good) on that computer");
        (width, fps) = (Math.Clamp(width, 320, 1920) / 2 * 2, Math.Clamp(fps, 2, 30));
        var size = $"video/x-raw,width={width.ToString(CultureInfo.InvariantCulture)},pixel-aspect-ratio=1/1";
        Process? cast = null;
        try
        {
            string from;
            if (camera)
            {
                if (!settings.Cameras) return No("the cameras on that computer aren't allowed. Set \"cameras\" to true in its agent's config to allow them");
                if (!int.TryParse(source.AsSpan(7), out var n) || Cameras() is not { Count: > 0 } all || n < 0 || n >= all.Count) return No("there's no such camera on that computer");
                from = $"v4l2src device={all[n].File} ! image/jpeg ! jpegdec ! videorate drop-only=true max-rate={fps}";
            }
            else
            {
                if (!Ready) return No("a live screen needs GNOME with PipeWire (gstreamer1.0-pipewire) on that computer");
                if (await DesktopSession.LockedAsync(ct)) return No("the desktop is locked");
                cast = Start("gjs", ["-m", Path.Combine(AppContext.BaseDirectory, "screen-cast.js"), .. source.StartsWith("screen:", StringComparison.Ordinal) ? new[] { source[7..] } : []]);
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
                soon.CancelAfter(TimeSpan.FromSeconds(8));
                string? line;
                try { line = await cast.StandardOutput.ReadLineAsync(soon.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { line = null; }
                var said = line is null ? null : JsonNode.Parse(line);
                if (said?["node"]?.GetValue<int>() is not { } node) return (false, true, said?["error"]?.ToString() ?? "GNOME didn't give its picture");
                // Both sizes: a virtual screen's pixels come with a nonsense shape, and the height worked out from that is one line.
                if (said["width"]?.GetValue<int>() is > 0 and var w && said["height"]?.GetValue<int>() is > 0 and var h) size += $",height={(int)Math.Round(width * (double)h / w / 2) * 2}";
                from = $"pipewiresrc path={node} keepalive-time=500 do-timestamp=true ! videorate drop-only=true max-rate={fps}";
            }
            using var made = Start(Gst, $"-q {from} ! videoconvert ! videoscale add-borders=false ! {size} ! jpegenc quality=75 ! multipartmux boundary=v ! fdsink fd=1 sync=false".Split(' '));
            try
            {
                using var kill = ct.Register(() => End(made));
                // The screen is gone when GNOME's side ends; GStreamer would show its last picture for ever.
                if (cast is not null) _ = cast.WaitForExitAsync(CancellationToken.None).ContinueWith(_ => End(made), TaskScheduler.Default);
                var pictures = System.Threading.Channels.Channel.CreateBounded<(byte[] Jpeg, DateTime At)>(new System.Threading.Channels.BoundedChannelOptions(1) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });
                // Reading goes on whatever the network does: a picture that can't go in time is dropped, not queued.
                _ = Task.Factory.StartNew(() => { Read(made.StandardOutput.BaseStream, j => pictures.Writer.TryWrite((j, DateTime.UtcNow))); pictures.Writer.TryComplete(); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                await foreach (var (jpeg, at) in pictures.Reader.ReadAllAsync(ct))
                {
                    using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    patience.CancelAfter(TimeSpan.FromSeconds(12));
                    await to.WriteAsync(AgentWire.Picture(jpeg, at), patience.Token);
                    sent = true;
                }
                return camera ? No("the camera stopped, or something else is using it") : (sent, !ct.IsCancellationRequested, "the screen's picture stopped");
            }
            finally { End(made); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { return (sent, false, null); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Text.Json.JsonException) { return No("the screen's picture didn't start"); }
        finally { if (cast is not null) { End(cast); cast.Dispose(); } }
    }

    private static Process Start(string program, string[] args)
    {
        var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true })!;
        p.ErrorDataReceived += (_, e) => { if (e.Data?.Contains("ERROR", StringComparison.Ordinal) == true) Log.Write($"Live screen: {e.Data}"); };
        p.BeginErrorReadLine();
        return p;
    }

    private static void End(Process p)
    {
        try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>multipartmux: a head with Content-Length for each picture.</summary>
    private static void Read(Stream raw, Action<byte[]> picture)
    {
        try
        {
            using var from = new BufferedStream(raw, 128 * 1024);
            var line = new StringBuilder();
            for (var length = -1; ;)
            {
                var c = from.ReadByte();
                if (c < 0 || line.Length > 400) return;
                if (c != '\n') { if (c != '\r') line.Append((char)c); continue; }
                var said = line.ToString();
                line.Clear();
                if (said.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) { length = int.Parse(said.AsSpan(15), CultureInfo.InvariantCulture); continue; }
                if (said.Length > 0 || length is < 0 or > 8_000_000) continue;
                var data = new byte[length];
                from.ReadExactly(data);
                length = -1;
                picture(data);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or FormatException or InvalidOperationException) { }
    }
}
