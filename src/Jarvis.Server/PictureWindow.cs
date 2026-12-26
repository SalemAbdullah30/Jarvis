using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Server;

/// <summary>
/// The desktop helper's side of showing pictures: the window (picture-window.js, one process while it's open) and the picture of the screen itself.
/// The pictures go to the window through a pipe. A screenshot is in the session's own memory folder for a moment, and deleted.
/// </summary>
internal static class PictureWindow
{
    private const string Title = "JARVIS pictures";
    private static readonly SemaphoreSlim One = new(1, 1);
    private static Process? _open;
    private static string Script(string name) => Path.Combine(AppContext.BaseDirectory, name);

    /// <param name="More">Another frame of a live view: if he has closed the window meanwhile, it stays closed.</param>
    public static async Task<JsonObject> ShowAsync(IReadOnlyList<(string Caption, byte[] Jpeg)> pictures, bool live, bool more, CancellationToken ct)
    {
        static JsonObject Not(string why) => new() { ["ok"] = false, ["error"] = why };
        if (pictures.Count is 0 or > 4) return Not("no pictures to show");
        await One.WaitAsync(ct);
        try
        {
            var open = _open is { HasExited: false };
            if (!open && more) return new() { ["ok"] = false, ["closed"] = true, ["error"] = "closed" };
            if (!open)
            {
                if (await DesktopSession.LockedAsync(ct)) return Not("the desktop is locked");
                if (!File.Exists(Script("picture-window.js")) || !Tool.Exists("gjs")) return Not("the picture window isn't installed");
                _open?.Dispose();
                var info = new ProcessStartInfo("gjs") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("-m");
                info.ArgumentList.Add(Script("picture-window.js"));
                _open = Process.Start(info);
                if (_open is null) return Not("the picture window didn't start");
                _open.ErrorDataReceived += (_, _) => { }; // the graphics library talks a lot
                _open.BeginErrorReadLine();
            }
            var window = _open!;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
            patience.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var head = new JsonObject { ["live"] = live, ["pictures"] = new JsonArray([.. pictures.Select(p => (JsonNode)new JsonObject { ["caption"] = p.Caption, ["length"] = p.Jpeg.Length })]) };
                var to = window.StandardInput.BaseStream;
                await to.WriteAsync(Encoding.UTF8.GetBytes(head.ToJsonString() + "\n"), patience.Token);
                foreach (var p in pictures) await to.WriteAsync(p.Jpeg, patience.Token);
                await to.FlushAsync(patience.Token);
                if (await window.StandardOutput.ReadLineAsync(patience.Token) is not { } line) return new() { ["ok"] = false, ["closed"] = true, ["error"] = "the picture window closed" };
                var said = JsonNode.Parse(line);
                if (said?["shown"]?.GetValue<int>() != pictures.Count) return Not(said?["error"]?.ToString() ?? "the pictures weren't drawn");
            }
            catch (Exception ex) when (ex is IOException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                End();
                return Not("the picture window didn't answer");
            }
            // Drawn isn't yet in front: GNOME lets a new window wait behind the one he's in.
            if (!open && !await InFrontAsync(window.Id, ct)) return Not("the pictures are open, but behind another window");
            return new() { ["ok"] = true };
        }
        finally { One.Release(); }
    }

    private static async Task<bool> InFrontAsync(int pid, CancellationToken ct)
    {
        for (var i = 0; i < 12; i++)
        {
            var w = ((await GnomeShell.CallAsync("Windows", ct))?["windows"] as JsonArray)?.FirstOrDefault(x => x?["title"]?.ToString() == Title && x["pid"]?.GetValue<int>() == pid);
            if (w?["focused"]?.GetValue<bool>() == true) return true;
            if (w is not null) { await GnomeShell.CloseOverviewAsync(ct); await GnomeShell.CallAsync("Window", ct, "ss", w["id"]!.ToString(), "focus"); }
            await Task.Delay(120, ct);
        }
        return false;
    }

    /// <summary>GNOME gives the keyboard back to the window he was in before.</summary>
    public static async Task<bool> CloseAsync(CancellationToken ct)
    {
        await One.WaitAsync(ct);
        try
        {
            var was = _open is { HasExited: false };
            End();
            return was;
        }
        finally { One.Release(); }
    }

    private static void End()
    {
        if (_open is not { } p) return;
        _open = null;
        try
        {
            p.StandardInput.Close();
            if (!p.WaitForExit(1500)) p.Kill();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        p.Dispose();
    }

    public static async Task<JsonObject> CaptureAsync(CancellationToken ct)
    {
        if (await DesktopSession.LockedAsync(ct)) return new() { ["ok"] = false, ["error"] = "the desktop is locked" };
        var stem = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath(), $"jarvis-{Guid.NewGuid():N}");
        try
        {
            var r = await GnomeShell.CallAsync("Screenshot", ct, "s", stem + ".png");
            if (r?["ok"]?.GetValue<bool>() != true) return new() { ["ok"] = false, ["error"] = r?["error"]?.ToString() ?? Desktop.NoExtension };
            var small = await Tool.RunAsync("gjs", ["-m", Script("picture-shrink.js"), stem + ".png", stem + ".jpg", "1920"], TimeSpan.FromSeconds(10), ct);
            if (small.Exit != 0 || !File.Exists(stem + ".jpg")) return new() { ["ok"] = false, ["error"] = "the screenshot couldn't be made smaller" };
            return new() { ["ok"] = true, ["jpeg"] = Convert.ToBase64String(await File.ReadAllBytesAsync(stem + ".jpg", ct)) };
        }
        finally { File.Delete(stem + ".png"); File.Delete(stem + ".jpg"); }
    }
}
