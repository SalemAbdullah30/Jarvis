using Jarvis.Core.Gaming;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>Finds installed Steam and Epic games and starts them through their launcher.</summary>
internal sealed class GameLauncher(Action<string> log)
{
    private List<InstalledGame>? _games;
    private DateTime _loaded;
    private readonly Lock _gate = new();

    // Two asks at once (startup and the HUD) read the list once, not twice.
    public IReadOnlyList<InstalledGame> Games()
    {
        lock (_gate) return LoadGames();
    }

    private IReadOnlyList<InstalledGame> LoadGames()
    {
        if (_games is not null && DateTime.UtcNow - _loaded < TimeSpan.FromMinutes(10)) return _games;
        var games = new List<InstalledGame>();
        foreach (var steamapps in SteamAppsFolders())
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
                    if (GameLibrary.ParseSteamManifest(SafeRead(file)) is { } game) games.Add(game);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(epic))
            foreach (var file in Directory.EnumerateFiles(epic, "*.item"))
                if (GameLibrary.ParseEpicManifest(SafeRead(file)) is { } game) games.Add(game);
        _games = games.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(g => g.Name).ToList();
        _loaded = DateTime.UtcNow;
        log($"Game list: {_games.Count} installed games ({_games.Count(g => g.Store == "Steam")} Steam, {_games.Count(g => g.Store == "Epic")} Epic).");
        return _games;
    }

    /// <summary>The installed game he means, if any.</summary>
    public InstalledGame? Find(string spoken) => GameLibrary.Find(Games(), spoken, null);

    /// <summary>The installed game that fits best, and how well (100 = its title exactly).</summary>
    public (InstalledGame? Game, int Score) Best(string spoken) => GameLibrary.Best(Games(), spoken, null);

    public (bool Ok, string Message, string? Say) Launch(string spoken, string? store)
    {
        var game = GameLibrary.Find(Games(), spoken, store);
        if (game is null) return (false, $"I couldn't find an installed game called \"{GameLibrary.Strip(spoken)}\".", null);
        var code = (long)ShellExecuteW(IntPtr.Zero, "open", game.LaunchUri, null, null, SW_SHOWNORMAL);
        return code > 32
            ? (true, $"Asked {game.Store} to start {game.Name}.", $"Launching {Clean(game.Name)} through {game.Store}.")
            : (false, $"{game.Store} didn't take the request to start {game.Name} (error {code}). Is {game.Store} installed?", null);
    }

    private static string Clean(string name) => name.Replace("®", "").Replace("™", "").Trim();

    private static IEnumerable<string> SteamAppsFolders()
    {
        var steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                     ?? @"C:\Program Files (x86)\Steam").Replace('/', '\\');
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        var folders = File.Exists(vdf)
            ? GameTracker.SteamGameFolders(SafeRead(vdf)).Select(common => Path.GetDirectoryName(common)!).ToList()
            : [Path.Combine(steam, "steamapps")];
        return folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
