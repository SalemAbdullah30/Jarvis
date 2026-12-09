using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Desktop;

public enum WindowState { Normal, Minimized, Maximized }

public sealed record WindowInfo(long Handle, string Title, string Process, int Monitor, WindowState State)
{
    public string App => AppNames.Friendly(Process, Title);
}

public sealed record ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public sealed record MonitorInfo(int Number, ScreenRect Bounds, ScreenRect Work, bool Primary, string Device = "")
{
    /// <summary>Windows' own display number (\\.\DISPLAY2 → 2), or 0 if unknown.</summary>
    public int DisplayNumber => int.TryParse(new string(Device.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray()), out var n) ? n : 0;

    public string Describe(IReadOnlyList<MonitorInfo> all)
    {
        var side = all.Count < 2 ? ""
            : Bounds.Left == all.Min(m => m.Bounds.Left) ? " (left)"
            : Bounds.Left == all.Max(m => m.Bounds.Left) ? " (right)"
            : " (middle)";
        return $"monitor {Number}{side}{(Primary ? ", main" : "")}, {Bounds.Width}x{Bounds.Height}";
    }
}

/// <summary>
/// Turns what the owner says ("chat GBT", "explore", "the steam") into the app he means. Names come from
/// speech recognition, so near misses count.
/// </summary>
public static class AppNames
{
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["chatgbt"] = "chatgpt", ["chatgpd"] = "chatgpt", ["chatgp"] = "chatgpt", ["gpt"] = "chatgpt", ["gbt"] = "chatgpt",
        ["chatgpttab"] = "chatgpt", ["openai"] = "chatgpt",
        ["explore"] = "fileexplorer", ["explorer"] = "fileexplorer", ["files"] = "fileexplorer", ["myfiles"] = "fileexplorer",
        ["windowsexplorer"] = "fileexplorer", ["folder"] = "fileexplorer", ["folders"] = "fileexplorer", ["fileexplore"] = "fileexplorer",
        ["claudeai"] = "claude", ["cloud"] = "claude", ["clawed"] = "claude", ["claud"] = "claude",
        ["bravebrowser"] = "brave", ["browser"] = "brave", ["brave browser"] = "brave",
        ["vscode"] = "vscode", ["visualstudiocode"] = "vscode", ["code"] = "vscode",
        ["terminal"] = "terminal", ["windowsterminal"] = "terminal", ["cmd"] = "commandprompt",
        ["edge"] = "edge", ["microsoftedge"] = "edge", ["googlechrome"] = "chrome",
        ["steamclient"] = "steam", ["discordapp"] = "discord", ["taskmanager"] = "taskmanager",
        ["settings"] = "settings", ["windowssettings"] = "settings", ["calc"] = "calculator",
        // OBS as Whisper hears it
        // HandBrake as Whisper hears it: "Open Hand Break" came out "handbraking", "and break"
        ["handbraking"] = "handbrake", ["handbreak"] = "handbrake", ["handbrakes"] = "handbrake", ["andbreak"] = "handbrake", ["andbrake"] = "handbrake",
        // MobaXterm as Whisper hears it (6 Dec: "MOBA extern", "mobilex term")
        ["mobaextern"] = "mobaxterm", ["mobaexterm"] = "mobaxterm", ["mobaxtern"] = "mobaxterm", ["mobilexterm"] = "mobaxterm",
        ["mobilextern"] = "mobaxterm", ["mobileexterm"] = "mobaxterm", ["mobaterm"] = "mobaxterm", ["mobbaxterm"] = "mobaxterm",
        ["moba"] = "mobaxterm", ["mobilexterminal"] = "mobaxterm",
        // Notepad as Whisper hears it (5 Dec: "Notbird", "note bad", "Not Add")
        ["notbird"] = "notepad", ["notebad"] = "notepad", ["notadd"] = "notepad", ["notepat"] = "notepad", ["notpad"] = "notepad", ["notebird"] = "notepad",
        // SteelSeries GG is just "GG" when he says it (6 Dec: "Open GG" came out "OpenGG")
        ["gg"] = "steelseriesgg", ["steelseries"] = "steelseriesgg", ["steelseriesengine"] = "steelseriesgg",
        // Call of Duty runs as cod.exe; Logitech G HUB as lghub.exe (7 Dec: "Focused Cod.", "OpenLogitech GitHub")
        ["cod"] = "callofduty", ["callofdutyhq"] = "callofduty", ["ghub"] = "logitechghub", ["lghub"] = "logitechghub",
        ["logitechgithub"] = "logitechghub", ["logitechgehub"] = "logitechghub", ["gehub"] = "logitechghub",
        ["obsstudio"] = "obs", ["opsstudio"] = "obs", ["ops"] = "obs", ["obvious"] = "obs", ["ups"] = "obs", ["obvs"] = "obs", ["obs64"] = "obs",
    };

    private static readonly Dictionary<string, string> ProcessFriendly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["explorer"] = "File Explorer", ["brave"] = "Brave", ["chrome"] = "Chrome", ["msedge"] = "Edge",
        ["firefox"] = "Firefox", ["steamwebhelper"] = "Steam", ["steam"] = "Steam", ["chatgpt"] = "ChatGPT",
        ["claude"] = "Claude", ["code"] = "VS Code", ["windowsterminal"] = "Terminal", ["cmd"] = "Command Prompt",
        ["powershell"] = "PowerShell", ["pwsh"] = "PowerShell", ["discord"] = "Discord", ["spotify"] = "Spotify",
        ["taskmgr"] = "Task Manager", ["systemsettings"] = "Settings", ["calculatorapp"] = "Calculator",
        ["notepad"] = "Notepad", ["winword"] = "Word", ["excel"] = "Excel", ["powerpnt"] = "PowerPoint",
        ["devenv"] = "Visual Studio", ["obs64"] = "OBS", ["whatsapp"] = "WhatsApp", ["vlc"] = "VLC",
        ["mobaxterm"] = "MobaXterm", ["steelseriesgg"] = "SteelSeries GG", ["steelseriesggclient"] = "SteelSeries GG",
        ["cod"] = "Call of Duty", ["lghub"] = "Logitech G HUB",
    };

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        var n = sb.ToString();
        foreach (var filler in new[] { "the", "my", "app", "window", "application", "program" })
            if (n.Length > filler.Length + 2 && n.StartsWith(filler, StringComparison.Ordinal)) n = n[filler.Length..];
        foreach (var filler in new[] { "app", "window", "windows", "application", "exe" })
            if (n.Length > filler.Length + 2 && n.EndsWith(filler, StringComparison.Ordinal)) n = n[..^filler.Length];
        return n;
    }

    /// <summary>Whether what he said names this app (by what he called it, its window's name, or a way speech gets it wrong).</summary>
    public static bool Mentioned(string said, params string?[] names)
    {
        var words = Regex.Matches(said.ToLowerInvariant(), @"[\w']+").Select(m => m.Value).ToList();
        var keys = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => Key(n)).Where(k => k.Length > 0).ToHashSet();
        // one to three words in a row, as one name ("call of duty", "vs code")
        for (var i = 0; i < words.Count; i++)
            for (var n = 1; n <= 3 && i + n <= words.Count; n++)
                if (keys.Contains(Key(string.Concat(words.Skip(i).Take(n))))) return true;
        return false;
    }

    /// <summary>A known way speech gets an app's name wrong ("note bad" is Notepad).</summary>
    public static bool IsAlias(string? spoken) => Aliases.ContainsKey(Normalize(spoken));

    /// <summary>The canonical key for a spoken name, after aliases ("explore" → "fileexplorer").</summary>
    public static string Key(string? spoken)
    {
        var n = Normalize(spoken);
        return Aliases.GetValueOrDefault(n, n);
    }

    /// <summary>
    /// A name fit to say: a Start-menu or program name that's really a short code ("LGHUB", 9 Dec: "Opening LGHUB.")
    /// becomes the app's real name ("Logitech G HUB"); anything else stays as it is.
    /// </summary>
    public static string Display(string name)
    {
        var key = new string([.. (name ?? "").Where(char.IsLetterOrDigit)]);
        return key.Length > 0 && ProcessFriendly.TryGetValue(key, out var friendly) ? friendly : name ?? "";
    }

    public static string Friendly(string process, string title)
    {
        var p = Path.GetFileNameWithoutExtension(process);
        if (ProcessFriendly.TryGetValue(p, out var friendly)) return friendly;
        // The portable MobaXterm runs as "MobaXterm_Personal_24.2.exe": still MobaXterm.
        if (p.StartsWith("MobaXterm", StringComparison.OrdinalIgnoreCase)) return "MobaXterm";
        if (p.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return title;
        return p.Length > 0 ? char.ToUpperInvariant(p[0]) + p[1..] : title;
    }

    /// <summary>How well a spoken key fits a name (0 = not at all, 100 = exact).</summary>
    public static int Score(string key, string name)
    {
        var n = Key(name);
        if (key.Length == 0 || n.Length == 0) return 0;
        if (n == key) return 100;
        if (key.Length >= 3 && n.StartsWith(key, StringComparison.Ordinal)) return 90;
        if (key.Length >= 4 && n.Contains(key, StringComparison.Ordinal)) return 70;
        var distance = Levenshtein(key, n);
        if (key.Length >= 4 && distance <= 1) return 80;
        if (key.Length >= 7 && distance <= 2) return 75;
        if (key.Length >= 5 && distance <= 2 && key[0] == n[0] && Math.Abs(key.Length - n.Length) <= 1) return 60; // "steve" → Steam (a mis-heard name)
        return 0;
    }

    public static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}

public static class WindowFinder
{
    private static readonly HashSet<string> Pronouns = ["it", "that", "this", "thatwindow", "thiswindow", "thatone", "thisone", "same"];

    /// <summary>
    /// The window the owner means. App names beat title words; ties go to the window used most recently
    /// (the list is in Windows' front-to-back order). "it"/"that" means the last app JARVIS acted on.
    /// </summary>
    /// <summary>Apps that run inside another program's window: "PowerShell" is a Windows Terminal window.</summary>
    private static readonly Dictionary<string, string[]> HostedIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["powershell"] = ["windowsterminal", "powershell", "pwsh"], ["pwsh"] = ["windowsterminal", "pwsh"],
        ["cmd"] = ["windowsterminal", "cmd", "conhost"], ["commandprompt"] = ["windowsterminal", "cmd", "conhost"],
        ["terminal"] = ["windowsterminal", "powershell", "cmd"], ["wsl"] = ["windowsterminal", "wsl"], ["ubuntu"] = ["windowsterminal", "wsl"],
    };

    public static WindowInfo? Find(IReadOnlyList<WindowInfo> windows, string spoken, string? lastApp = null)
    {
        var key = AppNames.Key(spoken);
        if (Pronouns.Contains(key) || key.Length == 0)
        {
            if (lastApp is null) return null;
            key = AppNames.Key(lastApp);
        }
        var hosts = HostedIn.GetValueOrDefault(AppNames.Normalize(spoken)) ?? HostedIn.GetValueOrDefault(key) ?? [];
        WindowInfo? best = null;
        var bestScore = 0;
        foreach (var w in windows)
        {
            var process = Path.GetFileNameWithoutExtension(w.Process).ToLowerInvariant();
            // The program that hosts it beats a folder or page that merely has the word in its title.
            var hosted = hosts.Contains(process) ? 95 - Array.IndexOf(hosts, process) : 0;
            var score = Math.Max(hosted, Math.Max(AppNames.Score(key, w.App), AppNames.Score(key, Path.GetFileNameWithoutExtension(w.Process))));
            score = Math.Max(score, TitleScore(key, w.Title));
            if (score > bestScore)
            {
                best = w;
                bestScore = score;
            }
        }
        return bestScore >= 60 ? best : null;
    }

    public static IReadOnlyList<WindowInfo> FindAll(IReadOnlyList<WindowInfo> windows, string spoken)
    {
        var first = Find(windows, spoken);
        return first is null ? [] : windows.Where(w => w.Process.Equals(first.Process, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // A word in the title (a site in a browser tab, a folder in Explorer) is a weaker match than the app name.
    private static int TitleScore(string key, string title)
    {
        if (key.Length < 3) return 0;
        var words = title.Split([' ', '-', '|', '—', '–', ':', '·', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Select(AppNames.Normalize).Where(w => w.Length > 0).ToList();
        if (words.Contains(key)) return 65;
        return AppNames.Normalize(title).Contains(key, StringComparison.Ordinal) && key.Length >= 5 ? 60 : 0;
    }
}

public static class Monitors
{
    /// <summary>
    /// Numbers monitors the way the owner counts them. "main_first" (default, as the old JARVIS did): the
    /// main display is 1, then Windows' display order. "windows": Windows' display numbers.
    /// "left_to_right": by position on the desk.
    /// </summary>
    public static IReadOnlyList<MonitorInfo> Number(IEnumerable<(ScreenRect Bounds, ScreenRect Work, bool Primary)> raw, string order = "left_to_right") =>
        Number(raw.Select(m => (m.Bounds, m.Work, m.Primary, "")), order);

    public static IReadOnlyList<MonitorInfo> Number(IEnumerable<(ScreenRect Bounds, ScreenRect Work, bool Primary, string Device)> raw, string order)
    {
        var list = raw.Select(m => new MonitorInfo(0, m.Bounds, m.Work, m.Primary, m.Device)).ToList();
        IEnumerable<MonitorInfo> sorted = AppNames.Normalize(order) switch
        {
            "windows" => list.OrderBy(m => m.DisplayNumber == 0 ? int.MaxValue : m.DisplayNumber).ThenBy(m => m.Bounds.Left),
            "lefttoright" => list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top),
            "righttoleft" => list.OrderByDescending(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top),
            _ => list.OrderByDescending(m => m.Primary).ThenBy(m => m.DisplayNumber == 0 ? int.MaxValue : m.DisplayNumber).ThenBy(m => m.Bounds.Left),
        };
        return sorted.Select((m, i) => m with { Number = i + 1 }).ToList();
    }

    public static bool IsValidOrder(string? order) =>
        AppNames.Normalize(order) is "mainfirst" or "windows" or "lefttoright" or "righttoleft";

    public static int NumberAt(IReadOnlyList<MonitorInfo> monitors, int x, int y) =>
        monitors.FirstOrDefault(m => x >= m.Bounds.Left && x < m.Bounds.Right && y >= m.Bounds.Top && y < m.Bounds.Bottom)?.Number
        ?? monitors.FirstOrDefault(m => m.Primary)?.Number ?? 1;

    /// <summary>"2", "second", "left", "main", "other"... relative to the monitor the window is on now.</summary>
    public static MonitorInfo? Resolve(string spoken, IReadOnlyList<MonitorInfo> monitors, int current)
    {
        if (monitors.Count == 0) return null;
        var s = AppNames.Normalize(spoken).Replace("monitor", "").Replace("screen", "").Replace("display", "");
        int? number = s switch
        {
            "1" or "one" or "first" or "1st" => 1,
            "2" or "two" or "second" or "2nd" => 2,
            "3" or "three" or "third" or "3rd" => 3,
            "left" or "leftone" => monitors.MinBy(m => m.Bounds.Left)!.Number,
            "right" or "rightone" => monitors.MaxBy(m => m.Bounds.Left)!.Number,
            "main" or "primary" => monitors.First(m => m.Primary).Number,
            "other" or "next" or "otherone" or "" => current % monitors.Count + 1,
            "previous" => (current + monitors.Count - 2) % monitors.Count + 1,
            _ => null,
        };
        return number is null ? null : monitors.FirstOrDefault(m => m.Number == number);
    }

    /// <summary>Same relative position and size on the new monitor's work area, clamped to fit.</summary>
    public static ScreenRect Move(ScreenRect window, ScreenRect fromWork, ScreenRect toWork)
    {
        var width = Math.Min(window.Width, toWork.Width);
        var height = Math.Min(window.Height, toWork.Height);
        var relX = fromWork.Width > window.Width ? (double)(window.Left - fromWork.Left) / (fromWork.Width - window.Width) : 0;
        var relY = fromWork.Height > window.Height ? (double)(window.Top - fromWork.Top) / (fromWork.Height - window.Height) : 0;
        var left = toWork.Left + (int)Math.Round(Math.Clamp(relX, 0, 1) * (toWork.Width - width));
        var top = toWork.Top + (int)Math.Round(Math.Clamp(relY, 0, 1) * (toWork.Height - height));
        return new ScreenRect(left, top, left + width, top + height);
    }
}

/// <summary>Processes JARVIS will never close. The built-in floor can't be removed by editing config.</summary>
public sealed class ProtectedProcesses
{
    public static readonly IReadOnlySet<string> Floor = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "services", "lsass", "winlogon", "explorer", "dwm",
        "svchost", "fontdrvhost", "memory compression", "audiodg", "spoolsv", "lsaiso", "sihost", "ctfmon",
        "securityhealthservice", "msmpeng", "jarvis",
    };

    private readonly HashSet<string> _names;

    public ProtectedProcesses(IEnumerable<string> extra)
    {
        _names = new HashSet<string>(Floor, StringComparer.OrdinalIgnoreCase);
        foreach (var name in extra) _names.Add(Clean(name));
    }

    public bool IsProtected(string name) => _names.Contains(Clean(name));

    public static string Clean(string name)
    {
        var n = name.Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    /// <summary>Reads {"processes": [...]} from config/protected_processes.json; missing file = floor only.</summary>
    public static ProtectedProcesses Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return new ProtectedProcesses([]);
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var names = doc.RootElement.TryGetProperty("processes", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(e => e.GetString() ?? "").Where(n => n.Length > 0)
                : [];
            return new ProtectedProcesses(names);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new ProtectedProcesses([]);
        }
    }
}
