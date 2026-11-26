using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Gaming;

namespace Jarvis.Core.Desktop;

/// <summary>
/// The official ways into apps, so JARVIS is useful in each of them without keys or mouse: VS Code's own
/// command line, Steam's steam:// links, and Windows Settings' ms-settings: pages. Pure helpers (tested);
/// the App runs them.
/// </summary>
public static partial class AppIntegrations
{
    // ------------------------------------------------------------ file names as they're said

    /// <summary>
    /// A file name as speech recognition writes it, made right: "main.python" → "main.py", "main.pyth" → "main.py",
    /// "main.by" → "main.py", "main dot js" → "main.js", "read me dot md" → "readme.md", "my notes.text" → "my notes.txt".
    /// Never a path: slashes and ".." are dropped, so a name can't leave the folder.
    /// </summary>
    public static string? SpokenFileName(string spoken)
    {
        var s = spoken.Trim().Trim('"', '\'', '.', ',', '?', '!').ToLowerInvariant();
        s = Regex.Replace(s, @"^(?:a\s+|the\s+|file\s+|new\s+file\s+)+", "");
        s = Regex.Replace(s, @"\s+dot\s+", ".");
        s = Regex.Replace(s, @"\s*\.\s*", ".");
        s = s.Replace("read me", "readme");
        s = s.Replace("..", ".").Replace("/", "").Replace("\\", "").Replace(":", "");
        if (s.Length == 0) return null;
        var dot = s.LastIndexOf('.');
        if (dot <= 0) return s; // no extension said: keep it as it is
        var stem = s[..dot].Trim();
        var ext = s[(dot + 1)..].Trim().Replace(" ", "");
        ext = ext switch
        {
            "python" or "pyth" or "pie" or "pi" or "by" or "pai" or "pyy" => "py",
            "javascript" or "jay s" or "jays" => "js",
            "typescript" => "ts",
            "csharp" or "c sharp" or "seesharp" or "see sharp" => "cs",
            "text" or "texts" => "txt",
            "markdown" or "mark down" => "md",
            "jason" or "jayson" => "json",
            "yaml" or "yamel" => "yml",
            "html" or "h t m l" => "html",
            "c plus plus" or "cplusplus" or "cpp" => "cpp",
            "powershell" => "ps1",
            "batch" => "bat",
            _ => ext,
        };
        return stem.Length == 0 || ext.Length == 0 ? null : $"{stem}.{ext}";
    }

    // ------------------------------------------------------------ Windows Settings

    private static readonly (string Pattern, string Uri, string Name)[] SettingsPages =
    [
        (@"sound|audio|speakers?|headset|output|input device", "ms-settings:sound", "Sound"),
        (@"bluetooth|devices?", "ms-settings:bluetooth", "Bluetooth & devices"),
        (@"display|screen|monitors?|resolution|scale|scaling|night light|refresh rate|hdr", "ms-settings:display", "Display"),
        (@"wi ?-?fi|wireless", "ms-settings:network-wifi", "Wi-Fi"),
        (@"network|internet|ethernet|vpn|proxy", "ms-settings:network", "Network & internet"),
        (@"default apps?", "ms-settings:defaultapps", "Default apps"),
        (@"startup apps?|startup", "ms-settings:startupapps", "Startup apps"),
        (@"apps?|installed apps?|programs?|uninstall", "ms-settings:appsfeatures", "Installed apps"),
        (@"notifications?|do not disturb|focus assist", "ms-settings:notifications", "Notifications"),
        (@"power|battery|sleep", "ms-settings:powersleep", "Power"),
        (@"storage|disk|space|cleanup", "ms-settings:storagesense", "Storage"),
        (@"mouse|cursor|pointer", "ms-settings:mousetouchpad", "Mouse"),
        (@"keyboard|typing", "ms-settings:typing", "Typing"),
        (@"windows update|updates?", "ms-settings:windowsupdate", "Windows Update"),
        (@"microphone|mic", "ms-settings:privacy-microphone", "Microphone privacy"),
        (@"camera|webcam", "ms-settings:privacy-webcam", "Camera privacy"),
        (@"privacy|security", "ms-settings:privacy", "Privacy & security"),
        (@"background|wallpaper", "ms-settings:personalization-background", "Background"),
        (@"themes?|dark mode|light mode|colou?rs?", "ms-settings:colors", "Colors"),
        (@"taskbar", "ms-settings:taskbar", "Taskbar"),
        (@"date|time|clock|time zone", "ms-settings:dateandtime", "Date & time"),
        (@"language|region", "ms-settings:regionlanguage", "Language & region"),
        (@"accounts?|sign in|password|pin", "ms-settings:signinoptions", "Sign-in options"),
        (@"about|pc info|specs|system info", "ms-settings:about", "About"),
        (@"gaming|game mode|game bar|xbox", "ms-settings:gaming-gamemode", "Game Mode"),
        (@"graphics|gpu", "ms-settings:display-advancedgraphics", "Graphics"),
        (@"windows|system", "ms-settings:", "Settings"),
    ];

    /// <summary>The Settings page for what he said ("sound", "bluetooth settings", "dark mode"), or null.</summary>
    public static (string Uri, string Name)? SettingsPage(string spoken)
    {
        var s = Regex.Replace(spoken.ToLowerInvariant(), @"\b(the|my|windows'?|settings?|page|open|show|go to|take me to)\b", " ").Trim();
        s = Regex.Replace(s, @"\s+", " ");
        if (s.Length == 0) return ("ms-settings:", "Settings");
        foreach (var (pattern, uri, name) in SettingsPages)
            if (Regex.IsMatch(s, $@"\b(?:{pattern})\b")) return (uri, name);
        return null;
    }

    // ------------------------------------------------------------ Steam

    /// <summary>A Steam game's app id, from the launch link JARVIS keeps for it ("steam://rungameid/202970").</summary>
    public static string? SteamAppId(InstalledGame game) =>
        game.Store == "Steam" && SteamId().Match(game.LaunchUri) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>A steam:// link for a place in Steam, or for one game's page in the library or the store.</summary>
    public static string? SteamUri(string place, string? appId = null) => place switch
    {
        "library" or "games" => "steam://open/games",
        "downloads" => "steam://open/downloads",
        "friends" => "steam://open/friends",
        "store" => "steam://store",
        "settings" => "steam://open/settings",
        "game" when appId is not null => $"steam://nav/games/details/{appId}",
        "store_page" when appId is not null => $"steam://store/{appId}",
        _ => null,
    };

    // ------------------------------------------------------------ VS Code

    /// <summary>
    /// The folder open in the VS Code window he's using, from VS Code's own record of its windows
    /// (%APPDATA%\Code\User\globalStorage\storage.json) and the window's title ("main.py - Jarvis - Visual Studio Code").
    /// Null when it can't tell.
    /// </summary>
    public static string? VsCodeFolder(string storageJson, string? windowTitle)
    {
        List<string> folders = [];
        string? last = null;
        try
        {
            using var doc = JsonDocument.Parse(storageJson);
            if (doc.RootElement.TryGetProperty("windowsState", out var ws))
            {
                if (ws.TryGetProperty("lastActiveWindow", out var la) && la.TryGetProperty("folder", out var lf) && lf.GetString() is { } lfs)
                    last = FileUriToPath(lfs);
                if (ws.TryGetProperty("openedWindows", out var ow) && ow.ValueKind == JsonValueKind.Array)
                    foreach (var w in ow.EnumerateArray())
                        if (w.TryGetProperty("folder", out var f) && f.GetString() is { } fs && FileUriToPath(fs) is { } p) folders.Add(p);
            }
        }
        catch (JsonException)
        {
            return null;
        }
        if (last is not null) folders.Insert(0, last);
        if (folders.Count == 0) return null;
        // The title names the folder: "main.py - Jarvis - Visual Studio Code" → "Jarvis".
        var parts = (windowTitle ?? "").Split(" - ").Select(p => p.Trim().TrimStart('●', ' ')).ToList();
        foreach (var part in parts.AsEnumerable().Reverse().Skip(1))
        {
            var match = folders.FirstOrDefault(f => Jarvis.Core.Files.WinPath.Name(f.TrimEnd('\\')).Equals(part, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return last ?? folders[0];
    }

    /// <summary>"file:///c%3A/Users/skyli/Desktop/Jarvis" → @"c:\Users\skyli\Desktop\Jarvis". Null for anything that isn't a local file.</summary>
    public static string? FileUriToPath(string uri)
    {
        if (!uri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) return null;
        var p = Uri.UnescapeDataString(uri["file:///".Length..]).Replace('/', '\\');
        return p.Length >= 2 && p[1] == ':' ? p : null;
    }

    /// <summary>Folders not worth searching for a file by name (build output, dependencies, git).</summary>
    public static bool SkipFolder(string name) =>
        name is "node_modules" or ".git" or "bin" or "obj" or ".vs" or ".venv" or "venv" or "__pycache__" or "dist" or "build" or ".next" or "packages";

    [GeneratedRegex(@"steam://rungameid/(\d+)")]
    private static partial Regex SteamId();
}
