using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Devices;

/// <summary>
/// What's different on a computer with production on it. Everything the desktop can do is allowed there; closing what may be running something is asked first, keys never
/// go into a terminal by voice (a command has its own way, with his yes to the exact words), and project folders aren't moved or thrown away. The agent checks it as well.
/// </summary>
public static partial class AgentGuard
{
    /// <summary>In a command's value: he said yes to this.</summary>
    public const string Confirmed = "confirmed";
    public const string NotHere = "That's a terminal, on a computer with production on it. Say \"run the command …\": I'll repeat it and ask you first. Or type it yourself on its live screen in the app.";

    public static bool Running(string app) => Runs().IsMatch(app);

    /// <summary>Why it isn't done, or null.</summary>
    public static string? Refuse(DesktopCommand c, IReadOnlyList<WindowInfo> windows)
    {
        if (c.Kind is DesktopKind.Type or DesktopKind.Press or DesktopKind.Click or DesktopKind.DoubleClick && windows.FirstOrDefault(w => w.Focused) is { } front && c.WindowId.Length == 0 && Terminal().IsMatch(front.App + " " + front.AppId)
            && !(c.Kind == DesktopKind.Press && Regex.IsMatch(c.Value, @"^(?:(?:ctrl|control)[ +]shift[ +][ct]|copy|super.*|alt[ +]tab)$", RegexOptions.IgnoreCase))) return NotHere;
        if (c.Kind != DesktopKind.Close || c.Value == Confirmed) return null;
        var closing = c.WindowId.Length > 0 ? windows.FirstOrDefault(w => w.Id == c.WindowId) : c.Target.Length > 0 ? windows.FirstOrDefault(w => w.App.Contains(c.Target, StringComparison.OrdinalIgnoreCase)) : windows.FirstOrDefault(w => w.Focused);
        return closing is not null && Running(closing.App + " " + closing.AppId) ? AskClose(closing.App) : null;
    }

    public const string Asks = "Shall I close it?";
    public static string AskClose(string app) => $"Something may be running in {app}, and this computer has production on it. {Asks}";

    /// <summary>A folder that is a project, holds one, or is inside one: websites, containers, code.</summary>
    public static bool Project(string home, string path)
    {
        static bool Is(string folder)
        {
            try { return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(f => Mark().IsMatch(Path.GetFileName(f))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        home = Path.TrimEndingDirectorySeparator(home);
        for (var at = path; at.Length > home.Length; at = Path.GetDirectoryName(at)!) if (Is(at)) return true;
        try { return Directory.Exists(path) && Directory.EnumerateDirectories(path).Take(200).Any(d => Is(d) || Directory.EnumerateDirectories(d).Take(200).Any(Is)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    [GeneratedRegex(@"term|konsole|ptyxis|console|kitty|alacritty|ghostty|\bfoot\b|tilix|guake|yakuake|kgx|powershell|cmd\.exe", RegexOptions.IgnoreCase)]
    private static partial Regex Terminal();
    [GeneratedRegex(@"term|konsole|ptyxis|console|kitty|alacritty|ghostty|\bfoot\b|tilix|guake|yakuake|kgx|powershell|cmd\.exe|docker|podman|portainer|virt-|virtualbox|vmware|code\b|codium|jetbrains|dbeaver|workbench|pgadmin|remmina|gparted|disks", RegexOptions.IgnoreCase)]
    private static partial Regex Runs();
    [GeneratedRegex(@"^(?:\.git|\.env.*|(?:docker-)?compose(?:\..+)?\.ya?ml|Dockerfile|package\.json|composer\.json|wp-config\.php|requirements\.txt|pyproject\.toml|.+\.(?:sln|csproj)|artisan|nginx\.conf|Caddyfile)$", RegexOptions.IgnoreCase)]
    private static partial Regex Mark();
}
