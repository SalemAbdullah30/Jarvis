using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>
/// Opens installed apps by name: everything in Start (classic and Microsoft Store apps, read from the
/// shell's Apps folder) plus a few Windows built-ins. Launching is a normal "open", as if from Start.
/// </summary>
internal sealed class AppLauncher(Action<string> log)
{
    private static readonly Dictionary<string, string> BuiltIns = new()
    {
        ["notepad"] = "notepad.exe", ["calculator"] = "calc.exe", ["paint"] = "mspaint.exe",
        ["fileexplorer"] = "explorer.exe", ["settings"] = "ms-settings:", ["taskmanager"] = "taskmgr.exe",
        ["commandprompt"] = "cmd.exe", ["powershell"] = "powershell.exe", ["terminal"] = "wt.exe",
        ["snippingtool"] = "ms-screenclip:", ["controlpanel"] = "control.exe",
    };

    private static readonly HashSet<string> Fillers = ["and", "the", "to", "for", "it", "one", "open", "app", "application", "please", "break", "that"];

    private static readonly string[] Junk = ["uninstall", "readme", "help", "website", "documentation", "release notes", "license", "manual"];

    private List<(string Name, string Target)>? _apps;
    private DateTime _loaded;

    public (bool Ok, string Message, string? Name) Open(string spoken)
    {
        var key = AppNames.Key(spoken);
        if (BuiltIns.TryGetValue(key, out var builtIn)) return Launch(builtIn, null, Pretty(spoken));
        // "and", "the", "to": filler from a split sentence, never an app. Launching the wrong app is worse than asking.
        if (key.Length < 3 || Fillers.Contains(key)) return (false, $"I didn't catch which app you meant in \"{spoken}\". Say its name again?", null);

        var best = Apps()
            .Select(a => (a.Name, a.Target, Score: AppNames.Score(key, a.Name)))
            .Where(a => a.Score >= 70)
            .OrderByDescending(a => a.Score).ThenBy(a => a.Name.Length)
            .FirstOrDefault();
        if (best.Name is null)
            return (false, $"I couldn't find an app called \"{spoken}\" in Start.", null);
        return best.Target.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase)
            ? Launch("explorer.exe", best.Target, best.Name)
            : Launch(best.Target, null, best.Name);
    }

    public IReadOnlyList<string> Names() => Apps().Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();

    private static (bool, string, string?) Launch(string target, string? arguments, string name)
    {
        var code = (long)ShellExecuteW(IntPtr.Zero, "open", target, arguments, null, SW_SHOWNORMAL);
        return code > 32
            ? (true, $"Started {name}.", name)
            : (false, $"Windows wouldn't start {name} (error {code}).", null);
    }

    private readonly Lock _gate = new();

    // Two asks at once (startup and the HUD) read Start once, not twice.
    private List<(string Name, string Target)> Apps()
    {
        lock (_gate) return LoadApps();
    }

    private List<(string Name, string Target)> LoadApps()
    {
        if (_apps is not null && DateTime.UtcNow - _loaded < TimeSpan.FromMinutes(10)) return _apps;
        var apps = FromAppsFolder();
        if (apps.Count == 0) apps = FromStartMenu();
        _apps = apps.Where(a => !Junk.Any(j => a.Name.Contains(j, StringComparison.OrdinalIgnoreCase))).ToList();
        _loaded = DateTime.UtcNow;
        log($"App list: {_apps.Count} apps from Start.");
        return _apps;
    }

    /// <summary>The shell's Apps folder lists classic and Store apps with a launch id (AUMID).</summary>
    private List<(string Name, string Target)> FromAppsFolder()
    {
        var result = new List<(string Name, string Target)>();
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return result;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (var item in folder.Items())
            {
                string name = item.Name;
                string path = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                    result.Add((name, "shell:AppsFolder\\" + path));
            }
        }
        catch (Exception ex)
        {
            log($"Couldn't read the Apps folder ({ex.GetType().Name}); using Start Menu shortcuts.");
            result.Clear();
        }
        return result;
    }

    private static List<(string Name, string Target)> FromStartMenu()
    {
        var result = new List<(string Name, string Target)>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                 })
        {
            var programs = Path.Combine(root, "Programs");
            if (!Directory.Exists(programs)) continue;
            foreach (var file in Directory.EnumerateFiles(programs, "*.*", SearchOption.AllDirectories))
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    result.Add((Path.GetFileNameWithoutExtension(file), file));
        }
        return result;
    }

    private static string Pretty(string spoken) => spoken.Length > 0 ? char.ToUpperInvariant(spoken[0]) + spoken[1..] : spoken;
}
