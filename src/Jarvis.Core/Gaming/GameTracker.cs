using System.Text.RegularExpressions;

namespace Jarvis.Core.Gaming;

/// <summary>
/// "A game is running" = a running program sits inside a known game install folder (same rule as
/// the Python version; no full-screen detection). Each process path is looked up once and cached,
/// so a check every few seconds costs almost nothing.
/// </summary>
public sealed partial class GameTracker
{
    private readonly List<string> _folders;
    private readonly Dictionary<uint, string?> _known = [];

    public GameTracker(IEnumerable<string> folders)
    {
        _folders = folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(NormalizeFolder).Distinct().ToList();
    }

    public IReadOnlyList<string> Folders => _folders;

    public bool IsGamePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Replace('/', '\\');
        return _folders.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Takes the running process ids, returns the paths of running games.</summary>
    public IReadOnlyList<string> Update(IReadOnlyCollection<uint> runningIds, Func<uint, string?> pathOf)
    {
        var alive = runningIds as HashSet<uint> ?? [.. runningIds];
        foreach (var gone in _known.Keys.Where(id => !alive.Contains(id)).ToList())
            _known.Remove(gone);

        foreach (var id in alive)
        {
            if (_known.ContainsKey(id)) continue;
            var path = pathOf(id);
            _known[id] = IsGamePath(path) ? path : null;
        }

        return _known.Values.Where(p => p is not null).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Steam's libraryfolders.vdf lists every library; games live in each one's steamapps\common.</summary>
    public static IReadOnlyList<string> SteamGameFolders(string libraryFoldersVdf)
    {
        var result = new List<string>();
        foreach (Match m in VdfPath().Matches(libraryFoldersVdf))
        {
            var root = m.Groups[1].Value.Replace(@"\\", @"\").TrimEnd('\\');
            if (root.Length > 0) result.Add(root + @"\steamapps\common");
        }
        return result;
    }

    private static string NormalizeFolder(string folder)
    {
        var f = folder.Trim().Replace('/', '\\');
        return f.EndsWith('\\') ? f : f + '\\';
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();
}
