using System.Diagnostics;
using Jarvis.Core.Desktop;
using Jarvis.Core.Infrastructure;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>Folders and files: open a known folder, search names with Everything, open a result.</summary>
internal sealed class FileTools(AppPaths paths)
{
    private readonly Lock _lock = new();
    private List<string> _lastResults = [];

    public (bool Ok, string Message) OpenFolder(string spoken)
    {
        var key = KnownFolders.Key(spoken);
        var path = key switch
        {
            null => Directory.Exists(spoken) ? spoken : null,
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "home" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "appdata" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "temp" => Path.GetTempPath(),
            "onedrive" => Environment.GetEnvironmentVariable("OneDrive"),
            "jarvis" => paths.Root,
            "downloads" => Downloads(),
            _ => key, // drive roots and shell: places
        };
        if (path is null)
        {
            var found = Search(spoken, 1, "folder");
            if (found.Ok && _lastResults.Count == 1) path = _lastResults[0];
            else return (false, $"I don't know a folder called \"{spoken}\", and Everything didn't find one.");
        }
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(path))
            return (false, $"{path} doesn't exist.");
        var code = (long)ShellExecuteW(IntPtr.Zero, "open", "explorer.exe", $"\"{path}\"", null, SW_SHOWNORMAL);
        return code > 32 ? (true, $"Opened {Describe(path)}.") : (false, $"Windows wouldn't open {path} (error {code}).");
    }

    public (bool Ok, string Message) Search(string query, int max, string? kind)
    {
        var es = FindEs();
        if (es is null)
            return (false, "File search needs Everything by voidtools and its es.exe command-line tool, and I can't find es.exe.");
        var info = new ProcessStartInfo(es)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var arg in FileSearch.Arguments(query, max, kind)) info.ArgumentList.Add(arg);
        using var p = Process.Start(info);
        if (p is null) return (false, "es.exe didn't start.");
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(10000);
        if (FileSearch.ExitProblem(p.ExitCode) is { } problem) return (false, problem);
        var results = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => !r.Contains(@"\OLD JARVIS\", StringComparison.OrdinalIgnoreCase)).ToList();
        lock (_lock) _lastResults = results;
        return results.Count == 0
            ? (true, $"No files or folders match \"{query}\".")
            : (true, $"Found {results.Count} (newest first):\n{FileSearch.Numbered(results)}");
    }

    /// <summary>A full path, or the path of result N from the last search.</summary>
    public string? Resolve(string pathOrNumber)
    {
        if (int.TryParse(pathOrNumber.Trim().TrimEnd('.'), out var n))
            lock (_lock) return n >= 1 && n <= _lastResults.Count ? _lastResults[n - 1] : null;
        var p = pathOrNumber.Trim().Trim('"');
        return File.Exists(p) || Directory.Exists(p) ? p : null;
    }

    /// <summary>A destination folder as said ("Downloads", "D drive") or a full path.</summary>
    public string? Folder(string spoken)
    {
        var key = KnownFolders.Key(spoken);
        var path = key switch
        {
            null => spoken.Trim().Trim('"'),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "downloads" => Downloads(),
            "home" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            _ when key.Length == 3 && key[1] == ':' => key,
            _ => null,
        };
        return path is not null && Directory.Exists(path) ? path : null;
    }

    /// <summary>Opens a path, or a number from the last search ("open the first one").</summary>
    public (bool Ok, string Message) Open(string pathOrNumber)
    {
        string path;
        if (int.TryParse(pathOrNumber.Trim().TrimEnd('.'), out var n))
        {
            lock (_lock)
            {
                if (n < 1 || n > _lastResults.Count) return (false, $"There's no result number {n} from the last search.");
                path = _lastResults[n - 1];
            }
        }
        else path = pathOrNumber.Trim().Trim('"');

        if (!File.Exists(path) && !Directory.Exists(path)) return (false, $"{path} doesn't exist.");
        if (FileSearch.RefusedToOpen.Contains(Path.GetExtension(path)))
            return (false, $"{Path.GetFileName(path)} is a script or installer. I don't run those; open it yourself if you trust it.");
        var code = (long)ShellExecuteW(IntPtr.Zero, "open", path, null, Path.GetDirectoryName(path), SW_SHOWNORMAL);
        return code > 32 ? (true, $"Opened {Path.GetFileName(path)}.") : (false, $"Windows wouldn't open {path} (error {code}).");
    }

    public (bool Ok, string Message) AdminTerminal()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var code = (long)ShellExecuteW(IntPtr.Zero, "runas", "powershell.exe", null, home, SW_SHOWNORMAL);
        return code > 32
            ? (true, "Opened an administrator PowerShell (you accepted the Windows prompt).")
            : (false, code == 5 ? "The Windows administrator prompt was declined, so nothing opened." : $"It didn't open (error {code}).");
    }

    private static string? Downloads()
    {
        var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}", null) as string;
        return value is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : Environment.ExpandEnvironmentVariables(value);
    }

    internal static string? FindEs()
    {
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything 1.5a", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Everything-ES", "es.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "es.exe"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "es.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string Describe(string path) => path switch
    {
        "shell:RecycleBinFolder" => "the Recycle Bin",
        "shell:MyComputerFolder" => "This PC",
        _ when path.Length == 3 && path[1] == ':' => $"the {path[0]} drive",
        _ => Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path,
    };
}
