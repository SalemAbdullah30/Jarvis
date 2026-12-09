using System.Runtime.InteropServices;
using Jarvis.App.Tools;
using Jarvis.Core.Desktop;
using Jarvis.Core.Everyday;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Tier 3 of the everyday list: offline unit conversions, and a random wallpaper from the owner's pictures.
/// Draw on the screen is in JarvisApp.Markup.cs (it shares the markup window).
/// </summary>
internal sealed partial class JarvisApp
{
    private const uint SpiSetDeskWallpaper = 0x0014, SpifUpdateIniFile = 0x01, SpifSendChange = 0x02;
    private static readonly string[] WallpaperTypes = [".jpg", ".jpeg", ".png", ".bmp"];
    private string? _lastWallpaper;

    private void RegisterTier3Tools(ToolRegistry r)
    {
        r.Add(new ToolSpec("convert_units",
            "Convert between units, offline: lengths, weights, volumes, speeds and temperatures (5 miles to kilometres, 100 F in C). Plain arithmetic, no lookups.",
            [
                new ToolParam("value", "number", "The amount, e.g. 5."),
                new ToolParam("from", "string", "The unit it's in, e.g. miles, kg, F."),
                new ToolParam("to", "string", "The unit to convert to, e.g. km, pounds, C."),
            ], Risk.Read,
            (a, _) =>
            {
                var conversion = Units.Convert(a.Number("value") ?? 0, a.Text("from") ?? "", a.Text("to") ?? "");
                return Task.FromResult(conversion.Ok ? ToolResult.Done(conversion.Text, conversion.Text) : ToolResult.Fail(conversion.Text));
            }, QuickAction: true));

        r.Add(new ToolSpec("change_wallpaper",
            "Change the desktop wallpaper to a random picture from Salem's Pictures folder (not the one it just was). Nothing is deleted or moved.",
            [], Risk.Change,
            async (_, ct) => await Task.Run(ChangeWallpaper, ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("minimize_all",
            "Minimize every open app window, except JARVIS, the Windows shell and any app that is full screen (a game or a video). Nothing is closed.",
            [], Risk.Change,
            async (_, ct) => await Task.Run(MinimizeAll, ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("close_all",
            "Close every open app window (\"close everything\", \"close all the apps\"), the same as pressing each one's X, so an app with " +
            "unsaved work still asks first. Leaves JARVIS, Ollama, the Windows shell and anything full screen (a game or a video) alone.",
            [], Risk.Change,
            async (_, ct) => await Task.Run(CloseAll, ct).ConfigureAwait(false), QuickAction: true));
    }

    /// <summary>Closes every app window, one by one, the way its own X button does. Never JARVIS, Ollama, the shell, or a full-screen game or video.</summary>
    private ToolResult CloseAll()
    {
        var monitors = _pc!.Desktop.Monitors();
        var windows = _pc.Desktop.Windows()
            .Where(w => w.Title != "JARVIS" && w.Title != "Program Manager" && !ShellProcesses.Contains(w.Process)
                        && !w.Process.Contains("ollama", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(w.Process, "JARVIS.exe", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var closed = new List<string>();
        var kept = new List<string>();
        var stuck = new List<string>();
        var asked = new List<WindowInfo>();
        foreach (var window in windows)
        {
            var monitor = monitors.FirstOrDefault(m => m.Number == window.Monitor);
            if (window.State != WindowState.Minimized && monitor is not null && CoversMonitor(DesktopControl.RectOf(window.Handle), monitor.Bounds))
            {
                kept.Add(window.App);
                continue;
            }
            // Every window is asked at once, then they're all waited for together (9 Dec: one by one, 1.5 s each, took 30 s).
            DesktopControl.AskToClose(window);
            asked.Add(window);
        }
        var until = DateTime.UtcNow.AddSeconds(2.5);
        while (DateTime.UtcNow < until && asked.Any(DesktopControl.IsOpen)) Thread.Sleep(100);
        foreach (var window in asked)
        {
            if (!DesktopControl.IsOpen(window)) closed.Add(window.App);
            else if (_pc.Desktop.WhyNot(window, "close") is { } why) stuck.Add(why);
            else closed.Add(window.App); // asked to close; it may be asking to save something first
        }
        var names = closed.Distinct().ToList();
        var parts = new List<string> { names.Count == 0 ? "Nothing was closed." : $"Closed {string.Join(", ", names)}." };
        if (kept.Count > 0) parts.Add($"Left alone, full screen: {string.Join(", ", kept.Distinct())}.");
        if (stuck.Count > 0) parts.Add(string.Join(" ", stuck));
        var text = string.Join(" ", parts);
        var say = names.Count == 0 ? text : names.Count == 1 ? $"Closed {names[0]}." : $"Closed {names.Count} apps.";
        return names.Count > 0 ? ToolResult.Done(text, say) : ToolResult.Fail(text);
    }

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
        { "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost", "TextInputHost" };

    /// <summary>Minimizes every app window, one by one. Full-screen windows (games, videos) are left alone, and so is the shell.</summary>
    private ToolResult MinimizeAll()
    {
        var monitors = _pc!.Desktop.Monitors();
        var windows = _pc.Desktop.Windows()
            .Where(w => w.Title != "JARVIS" && w.Title != "Program Manager" && w.State != WindowState.Minimized && !ShellProcesses.Contains(w.Process))
            .ToList();
        var minimized = 0;
        var kept = new List<string>();
        var stuck = new List<string>();
        foreach (var window in windows)
        {
            var monitor = monitors.FirstOrDefault(m => m.Number == window.Monitor);
            if (monitor is not null && CoversMonitor(DesktopControl.RectOf(window.Handle), monitor.Bounds))
            {
                kept.Add(window.App);
                continue;
            }
            var (ok, message) = _pc.Desktop.SetState(window, "minimize");
            if (ok) minimized++;
            else stuck.Add(message);
        }
        var parts = new List<string> { minimized == 1 ? "Minimized 1 window." : $"Minimized {minimized} windows." };
        if (kept.Count > 0) parts.Add($"Left alone, full screen: {string.Join(", ", kept.Distinct())}.");
        if (stuck.Count > 0) parts.Add(string.Join(" ", stuck));
        var text = string.Join(" ", parts);
        return minimized > 0 ? ToolResult.Done(text, text) : ToolResult.Fail(text);
    }

    private static bool CoversMonitor(ScreenRect window, ScreenRect monitor) =>
        window.Left <= monitor.Left && window.Top <= monitor.Top && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    private ToolResult ChangeWallpaper()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        List<string> pictures;
        try
        {
            pictures = Directory.Exists(root)
                ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(f => WallpaperTypes.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Take(3000).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Fail($"I couldn't read your Pictures folder ({ex.Message}).");
        }
        if (pictures.Count == 0) return ToolResult.Fail("I didn't find any pictures in your Pictures folder.");

        var choices = pictures.Where(p => p != _lastWallpaper).ToList();
        if (choices.Count == 0) choices = pictures;
        var pick = choices[Random.Shared.Next(choices.Count)];
        if (!SystemParametersInfoW(SpiSetDeskWallpaper, 0, pick, SpifUpdateIniFile | SpifSendChange))
            return ToolResult.Fail("Windows didn't let me change the wallpaper just now.");
        _lastWallpaper = pick;
        _log.Write($"Wallpaper: {Path.GetFileName(pick)}.");
        return ToolResult.Done($"Wallpaper is now {Path.GetFileName(pick)}.", "Done. New wallpaper.");
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint action, uint param, string path, uint flags);
}
