using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>
/// What a "limited" desktop agent does (desktop.limited), for a machine with production on it. Only what's listed: windows, media, volume and web pages. No command,
/// file, click, key, clipboard, picture of the screen or microphone, and nothing at all with a terminal, a password manager or whatever runs Docker: closing a terminal can end what runs in it.
/// It's checked on that machine, so a mistake on JARVIS's side can't get past it.
/// </summary>
public static partial class AgentLimits
{
    private static readonly HashSet<DesktopKind> Kinds =
    [
        DesktopKind.Open, DesktopKind.Close, DesktopKind.SwitchTo, DesktopKind.Fullscreen, DesktopKind.ExitFullscreen, DesktopKind.Minimize, DesktopKind.Maximize, DesktopKind.Restore, DesktopKind.MoveTo, DesktopKind.Place, DesktopKind.Arrange,
        DesktopKind.ToWorkspace, DesktopKind.Workspace, DesktopKind.ListWindows, DesktopKind.PlayPause, DesktopKind.Play, DesktopKind.Pause, DesktopKind.Next, DesktopKind.Previous,
        DesktopKind.VolumeUp, DesktopKind.VolumeDown, DesktopKind.VolumeSet, DesktopKind.Mute, DesktopKind.Unmute, DesktopKind.OpenUrl,
    ];
    private static readonly HashSet<string> Paths = ["/desktop/status", "/desktop/state", "/desktop/windows", "/desktop/do", "/desktop/halt"];

    public const string No = "That isn't allowed on this computer.";

    public static bool Path(string path) => Paths.Contains(path);
    public static bool Sound(string what) => what is "play" or "volume" or "devices";

    /// <summary>Null: it may be done. An action must name its exact window or app: "the one in front" could be a terminal.</summary>
    /// <param name="windows">What's open there now.</param>
    public static string? Refuse(DesktopCommand c, IReadOnlyList<WindowInfo> windows)
    {
        if (!Kinds.Contains(c.Kind)) return No;
        if (c.Kind is DesktopKind.PlayPause or DesktopKind.Play or DesktopKind.Pause or DesktopKind.Next or DesktopKind.Previous or DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute
            or DesktopKind.ListWindows or DesktopKind.Workspace) return null;
        if (c.Kind == DesktopKind.OpenUrl) return ComputerOrders.Address(c.Value) is { } url && url.StartsWith("https://", StringComparison.Ordinal) ? null : No;
        if (c.WindowId.Length > 0) return windows.FirstOrDefault(w => w.Id == c.WindowId) is { } w && !Off(w.App) && !Off(w.AppId) && !Off(c.AppId) ? null : No;
        return c.Kind is DesktopKind.Open or DesktopKind.SwitchTo && c.AppId.Length > 0 && !Off(c.AppId) && !Off(c.Target) ? null : No;
    }

    private static bool Off(string app) => Untouched().IsMatch(app);

    [GeneratedRegex(@"term|konsole|ptyxis|console|kitty|alacritty|ghostty|foot\b|tilix|guake|yakuake|kgx|shell|docker|podman|portainer|virt-|virtualbox|remmina|anydesk|rustdesk|teamviewer|code\b|codium|jetbrains|dbeaver|workbench|pgadmin|gparted|disks|keyring|seahorse|passw|1password|bitwarden|polkit|software|update|settings|control-center", RegexOptions.IgnoreCase)]
    private static partial Regex Untouched();
}
