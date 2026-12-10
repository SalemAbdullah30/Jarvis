using System.Text.RegularExpressions;

namespace Jarvis.Core.Desktop;

/// <summary>Reading back what a window tool did, so "close it" right after means that window.</summary>
public static partial class WindowResult
{
    /// <summary>
    /// The app a window tool's result names ("Minimized Notepad.", "Moved Notepad to monitor 2.", "Notepad is on the left
    /// half."), "" when the window was closed (nothing left to close), null when it names none.
    /// </summary>
    public static string? App(string message)
    {
        if (Closed().IsMatch(message)) return "";
        var m = Named().Match(message);
        return m.Success ? m.Groups["app"].Value : null;
    }

    [GeneratedRegex(@"^(?:Closed|Asked) (?<app>.+?)(?: to close)?\.")]
    private static partial Regex Closed();

    [GeneratedRegex(@"^(?:Minimized|Maximized|Restored|Moved|Made) (?<app>.+?)(?: to monitor \d+| smaller| bigger)?\.|^(?<app>.+?) (?:is (?:on|in|back|in front)|is already)")]
    private static partial Regex Named();
}
