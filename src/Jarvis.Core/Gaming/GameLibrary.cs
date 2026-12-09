using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Gaming;

public sealed record InstalledGame(string Name, string Store, string LaunchUri);

/// <summary>
/// Installed games, read from the launchers' own records (read-only): Steam's appmanifest_*.acf
/// files and Epic's .item manifests. Launching goes through the launcher, as a desktop shortcut does.
/// </summary>
public static partial class GameLibrary
{
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Steamworks Common Redistributables", "Steam Linux Runtime", "Proton Experimental", "SteamVR",
        "Wallpaper Engine", "Steam Controller Configs",
    };

    public static InstalledGame? ParseSteamManifest(string acf)
    {
        var id = Field("appid", acf);
        var name = Field("name", acf);
        if (id is null || name is null || !id.All(char.IsDigit)) return null;
        if (NotGames.Contains(name) || name.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase)) return null;
        return new InstalledGame(name, "Steam", $"steam://rungameid/{id}");
    }

    public static InstalledGame? ParseEpicManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? Get(string p) => root.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var name = Get("DisplayName");
            var app = Get("AppName");
            var ns = Get("CatalogNamespace");
            var item = Get("CatalogItemId");
            if (name is null || app is null || ns is null || item is null) return null;
            if (root.TryGetProperty("bIsApplication", out var isApp) && isApp.ValueKind == JsonValueKind.False) return null;
            return new InstalledGame(name, "Epic", $"com.epicgames.launcher://apps/{ns}%3A{item}%3A{app}?action=launch&silent=true");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The game the owner means ("call of duty", "black ops", "forza"), or null.</summary>
    public static InstalledGame? Find(IReadOnlyList<InstalledGame> games, string spoken, string? store = null) => Best(games, spoken, store).Game;

    /// <summary>The installed game that fits best, and how well (70-100; 100 = the title exactly).</summary>
    public static (InstalledGame? Game, int Score) Best(IReadOnlyList<InstalledGame> games, string spoken, string? store = null)
    {
        var key = AppNames.Key(Strip(spoken));
        var storeKey = AppNames.Normalize(store);
        var best = games
            .Where(g => storeKey.Length == 0 || storeKey == "any" || AppNames.Normalize(g.Store) == storeKey)
            .Select(g => (Game: g, Score: Math.Max(Math.Max(AppNames.Score(key, g.Name), WordsScore(key, g.Name)), TokenScore(Strip(spoken), g.Name))))
            .Where(x => x.Score >= 70)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Game.Name.Length)
            .FirstOrDefault();
        return best.Game is null ? (null, 0) : (best.Game, best.Score);
    }

    /// <summary>
    /// Which launcher he named, if any: "from Epic" → "epic", "on Battle.net" → "battlenet", "from another launcher" →
    /// "any". Null when he named none: then the default launcher (Steam, 9 Dec: "whatever game I say, it is from Steam,
    /// unless I say Epic or another launcher").
    /// </summary>
    public static string? StoreNamed(string spoken)
    {
        var t = spoken.ToLowerInvariant();
        if (Regex.IsMatch(t, @"\b(?:another|other|a different|different) (?:launcher|store|app|place)\b|\bwherever\b|\bany launcher\b")) return "any";
        if (Regex.IsMatch(t, @"\bepic(?: games)?(?: launcher| store)?\b")) return "epic";
        if (Regex.IsMatch(t, @"\bsteam\b")) return "steam";
        if (Regex.IsMatch(t, @"\bxbox(?: app)?\b|\bgame pass\b|\bmicrosoft store\b")) return "xbox";
        if (Regex.IsMatch(t, @"\bbattle ?\.? ?net\b|\bblizzard\b")) return "battlenet";
        if (Regex.IsMatch(t, @"\bea app\b|\bea desktop\b|\borigin\b")) return "ea";
        if (Regex.IsMatch(t, @"\bubisoft(?: connect)?\b|\buplay\b")) return "ubisoft";
        return null;
    }

    /// <summary>The launcher to look in: the one he named, else the default ("steam"; "any" looks everywhere).</summary>
    public static string Store(string spoken, string? asked, string defaultStore) =>
        asked is { Length: > 0 } ? asked.ToLowerInvariant() : StoreNamed(spoken) ?? (string.IsNullOrWhiteSpace(defaultStore) ? "any" : defaultStore.ToLowerInvariant());

    /// <summary>
    /// "Open X" with both an installed game and an app in mind: the game goes first when its title is what he said
    /// ("Call of Duty", 7 Dec), or when no app has that exact name. An app called exactly that wins over a game that only
    /// contains the word (9 Dec: "Open Brave." launched an Epic game "through Epic", twice).
    /// </summary>
    public static bool GameBeforeApp(int gameScore, bool appCalledThat) => !appCalledThat || gameScore >= 95;

    /// <summary>"call of duty from steam" → "call of duty".</summary>
    public static string Strip(string spoken) =>
        StorePhrase().Replace(spoken, "").Trim();

    private static int WordsScore(string key, string name)
    {
        var n = AppNames.Normalize(name);
        return key.Length >= 5 && n.Contains(key, StringComparison.Ordinal) ? 72 : 0;
    }

    private static readonly Dictionary<string, string> Numbers = new()
    {
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["vi"] = "6", ["vii"] = "7", ["viii"] = "8",
        ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8",
    };

    /// <summary>Every spoken word appears in the title ("black ops 2 zombies" in "Black Ops II - Zombies").</summary>
    private static int TokenScore(string spoken, string name)
    {
        var said = Tokens(spoken);
        var title = Tokens(name);
        if (said.Count < 2 || said.Any(w => !title.Contains(w))) return 0;
        return said.Count == title.Count ? 95 : 80;
    }

    /// <summary>The words of a title, numbers as digits, with "the", "of" and "a" left out.</summary>
    public static List<string> Tokens(string text) =>
        Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0)
            .Select(w => Numbers.GetValueOrDefault(w, w)).Where(w => w is not "the" and not "of" and not "a").ToList();

    private static string? Field(string name, string acf)
    {
        var m = Regex.Match(acf, $"\"{name}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\s+(on|from|in|through|via|using|with)\s+(the\s+)?(steam|epic( games)?( launcher| store)?|xbox( app)?|game pass|battle ?\.? ?net|ea app|origin|ubisoft( connect)?|(an)?other launcher|a different launcher|the launcher)\s*$|^(launch|play|start|run|open)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex StorePhrase();
}
