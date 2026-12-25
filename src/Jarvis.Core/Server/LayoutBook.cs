using System.Text.Json;

namespace Jarvis.Core.Server;

/// <summary>One window in a layout: which app, which share of which screen, and how it stood.</summary>
public sealed record PlacedWindow(string App, string AppId, string WindowId, int Screen, Part? Place, bool Minimized = false, bool Maximized = false, bool Fullscreen = false, int Workspace = 0);

/// <summary>A whole desktop, as it was at one moment.</summary>
public sealed record Layout(string Name, DateTime At, IReadOnlyList<PlacedWindow> Windows);

/// <summary>
/// The layouts he saved by name ("my programming workspace") and how the desktop was before JARVIS began changing it ("put everything back").
/// Kept in data/layouts.json across restarts. Only app names and places: no window titles, which can say what he was reading.
/// </summary>
public sealed class LayoutBook
{
    /// <summary>After this long without a change, the next one starts a new "before".</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(15);
    private sealed record Kept(List<Layout> Named, Layout? Before, DateTime LastChange);
    private readonly string? _file;
    private readonly Lock _lock = new();
    private Kept _kept = new([], null, DateTime.MinValue);

    public LayoutBook(string? file = null)
    {
        _file = file;
        try
        {
            if (file is not null && File.Exists(file)) _kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(file)) is { Named: not null } k ? k : _kept;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    public IReadOnlyList<Layout> Named { get { lock (_lock) return _kept.Named.ToList(); } }
    public Layout? Before { get { lock (_lock) return _kept.Before; } }

    /// <summary>"programming" for "Programming", "my programming set-up"…: the name he most likely means.</summary>
    public Layout? Find(string name)
    {
        var all = Named;
        return AppMatcher.Best(name, all.Select(l => new DesktopApp(l.Name, l.Name)).ToList()) is { } best ? all.First(l => l.Name == best.Name) : null;
    }

    public void Save(Layout layout)
    {
        lock (_lock)
        {
            _kept.Named.RemoveAll(l => AppMatcher.Squash(l.Name) == AppMatcher.Squash(layout.Name));
            _kept.Named.Add(layout);
            Write();
        }
    }

    public bool Forget(string name)
    {
        if (Find(name) is not { } found) return false;
        lock (_lock)
        {
            _kept.Named.RemoveAll(l => l.Name == found.Name);
            Write();
        }
        return true;
    }

    /// <summary>Called before every change to a window: the first one after a quiet while keeps how everything stood.</summary>
    public void Changing(DesktopState desk, DateTime now)
    {
        lock (_lock)
        {
            var before = _kept.Before is null || now - _kept.LastChange > Quiet || now < _kept.LastChange ? Snapshot("", desk, now) : _kept.Before;
            _kept = _kept with { Before = before, LastChange = now };
            Write();
        }
    }

    public static Layout Snapshot(string name, DesktopState desk, DateTime now) => new(name, now, desk.Windows.Select(w => new PlacedWindow(
        w.App, w.AppId, w.Id, w.Monitor, w.Frame is { } f && desk.ScreenOf(w)?.Work is { Width: > 0, Height: > 0 } work ? Part.Of(f, work) : null, w.Minimized, w.Maximized, w.Fullscreen, w.Workspace)).ToList());

    private void Write()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_kept));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
