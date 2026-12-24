namespace Jarvis.Core.Server;

/// <summary>One open window, as GNOME reports it right now.</summary>
public sealed record WindowInfo(string Id, string App, string AppId, string Title = "", bool Focused = false, bool Minimized = false,
    bool Maximized = false, bool Fullscreen = false, int Monitor = 0);

/// <summary>The real desktop at one moment: the open windows (most recently used first), the installed apps, the screens and the sound.</summary>
public sealed record DesktopState(IReadOnlyList<WindowInfo> Windows, IReadOnlyList<DesktopApp> Apps, int Monitors = 1, int? Volume = null, bool Muted = false)
{
    public WindowInfo? Front => Windows.FirstOrDefault(w => w.Focused);
    public WindowInfo? Window(string id) => id.Length == 0 ? null : Windows.FirstOrDefault(w => w.Id == id);
    public WindowInfo? OfApp(string appId) => appId.Length == 0 ? null : Windows.FirstOrDefault(w => w.AppId == appId);

    /// <summary>The window he names: by app first ("firefox"), then by its title ("the movie").</summary>
    public WindowInfo? Named(string spoken) =>
        AppMatcher.Best(spoken, Windows.Select(w => new DesktopApp(w.Id, w.App)).ToList()) is { } byApp ? Window(byApp.Id)
        : AppMatcher.Best(spoken, Windows.Select(w => new DesktopApp(w.Id, w.Title)).ToList()) is { } byTitle ? Window(byTitle.Id) : null;

    public DesktopApp? Installed(string spoken) => AppMatcher.Best(spoken, Apps);

    /// <summary>One line for the model: what's really open, and how.</summary>
    public string Describe() => Windows.Count == 0 ? "No windows are open on the desktop."
        : "Open windows: " + string.Join(", ", Windows.Take(8).Select(w => w.App + (w.Focused ? " (in front)" : w.Minimized ? " (minimized)" : "") +
            (w.Fullscreen ? " (full screen)" : w.Maximized ? " (maximized)" : ""))) + ".";
}

/// <summary>What the desktop said about an order. <see cref="VolumeBefore"/> is only for the sound.</summary>
public sealed record DesktopOutcome(bool Ok, string Say, int? VolumeBefore = null, bool? MutedBefore = null);

/// <summary>The desktop as the dialogue sees it: read it, change it. The server's is GNOME; the tests have a pretend one.</summary>
public interface IDesktop
{
    /// <summary>Null when the desktop can't be reached.</summary>
    Task<DesktopState?> StateAsync(CancellationToken ct);
    Task<DesktopOutcome> DoAsync(DesktopCommand command, CancellationToken ct);
}
