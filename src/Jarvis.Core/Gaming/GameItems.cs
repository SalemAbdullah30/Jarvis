using System.Text.RegularExpressions;

namespace Jarvis.Core.Gaming;

/// <summary>
/// Games lying around as loose files: a Steam or Epic shortcut, a game's program, or a folder named after a game.
/// Pure logic. The app reads the shortcut's text or target; this decides whether the item is a game.
/// </summary>
public static class GameItems
{
    /// <summary>A Steam or Epic launch link: the text of a .url shortcut, or a .lnk's target and arguments.</summary>
    public static bool IsLauncherLink(string? text) =>
        !string.IsNullOrEmpty(text)
        && (text.Contains("steam://rungameid/", StringComparison.OrdinalIgnoreCase)
            || text.Contains("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase));

    /// <summary>The same title however it's written: "Call of Duty: World War II" and "call of duty world war 2" match.</summary>
    public static bool SameTitle(string? a, string? b)
    {
        var left = GameLibrary.Tokens(a ?? "");
        var right = GameLibrary.Tokens(b ?? "");
        return left.Count > 0 && left.SequenceEqual(right);
    }

    /// <summary>
    /// Is this loose item a game? It is when it's named after an installed game, or it launches one through Steam or Epic.
    /// name: the file or folder name as it is on disk. linkText: a .url's text or a .lnk's target and arguments, when read.
    /// </summary>
    public static bool IsGame(string name, bool isFolder, IReadOnlyList<InstalledGame> games, string? linkText)
    {
        var title = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        if (games.Any(g => SameTitle(g.Name, title))) return true;
        return IsLauncherLink(linkText);
    }

    /// <summary>"007 First Light, Arc creators, and Call of Duty World War II" → three names. Empty pieces are dropped.</summary>
    public static List<string> SplitNames(string? spoken) =>
        Regex.Split(spoken ?? "", @"\s*,\s*(?:and\s+)?|\s+and\s+|\s*&\s*", RegexOptions.IgnoreCase)
            .Select(n => n.Trim().Trim('"', '\'', '.', '!', '?').Trim())
            .Where(n => n.Length > 0).ToList();
}
