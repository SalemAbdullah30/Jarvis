using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Files;

/// <summary>Windows path pieces that behave the same when the tests run on Linux.</summary>
public static class WinPath
{
    public static string Name(string path)
    {
        var p = path.Replace('/', '\\').TrimEnd('\\');
        return p[(p.LastIndexOf('\\') + 1)..];
    }

    public static string Extension(string path)
    {
        var name = Name(path);
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[dot..] : "";
    }

    public static string Join(params string[] parts) => string.Join('\\', parts.Select((p, i) => i == 0 ? p.TrimEnd('\\') : p.Trim('\\')));
}

/// <summary>
/// Layer 1 (from the old JARVIS rules): places JARVIS never moves, renames or recycles, even with a
/// yes, and files it never reads (secrets). Checked in code at one choke point, not left to the model.
/// </summary>
public static partial class ProtectedPaths
{
    private static readonly string[] SystemFolders =
    [
        @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", @"C:\Recovery",
        @"C:\System Volume Information", @"C:\$Recycle.Bin", @"C:\Boot", @"C:\EFI",
    ];

    private static readonly string[] SystemFiles = ["bootmgr", "bootnxt", "pagefile.sys", "hiberfil.sys", "swapfile.sys"];

    /// <summary>Why JARVIS won't change this path, or null if it may (with a yes).</summary>
    public static string? ChangeRefusal(string path, string jarvisRoot)
    {
        var p = Normalize(path);
        if (p.Length <= 3 && p.EndsWith(":\\", StringComparison.Ordinal)) return $"{p} is a whole drive.";
        foreach (var folder in SystemFolders)
            if (Under(p, folder)) return $"{folder} is a Windows system folder.";
        var name = WinPath.Name(p).ToLowerInvariant();
        if (SystemFiles.Contains(name) || name.StartsWith("ntuser.dat", StringComparison.Ordinal)) return $"{name} is a Windows system file.";
        if (Under(p, Normalize(jarvisRoot))) return "that's JARVIS's own folder.";
        if (SecretReason(p) is { } secret) return secret;
        return null;
    }

    /// <summary>Files JARVIS never opens or sends to a model: keys, passwords, credentials.</summary>
    public static string? SecretReason(string path)
    {
        var p = Normalize(path).ToLowerInvariant();
        var name = WinPath.Name(p);
        if (name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal) && !name.EndsWith(".example", StringComparison.Ordinal))
            return $"{name} holds secrets.";
        if (Secret().IsMatch(p)) return $"{name} looks like a key, password or credentials file.";
        return null;
    }

    public static string Normalize(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    private static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"(\\\.ssh\\|\\\.aws\\|\\\.gnupg\\|\\id_(rsa|ed25519|ecdsa)(\.pub)?$|\.(pem|pfx|p12|key|kdbx)$|\\(credentials|secrets?)(\.json|\.txt)?$|\\login data$|\\wallet)", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
}

/// <summary>An action that waits for the owner's yes, for at most a minute.</summary>
public sealed record PendingAction(string Tool, JsonObject Arguments, string Question, DateTime ExpiresUtc);

/// <summary>Reads a short answer to "shall I?": yes, no, or not an answer at all.</summary>
public static partial class Answer
{
    public static bool? YesNo(string text)
    {
        var t = text.Trim().ToLowerInvariant().TrimEnd('.', '!', '?');
        if (Yes().IsMatch(t)) return true;
        if (No().IsMatch(t)) return false;
        return null;
    }

    [GeneratedRegex(@"^(yes|yeah|yep|yup|sure|ok|okay|do it|go ahead|confirm(ed)?|correct|please do|yes please|yes do it|go for it|affirmative)( please| jarvis)?$")]
    private static partial Regex Yes();

    [GeneratedRegex(@"^(no|nope|nah|cancel|stop|don't|do not|never mind|nevermind|forget it|no thanks|no thank you)( jarvis)?$")]
    private static partial Regex No();
}

/// <summary>What JARVIS may read aloud or summarize: text files, not too big.</summary>
public static class Readable
{
    private static readonly HashSet<string> Text = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".log", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".toml", ".cs", ".py", ".js", ".ts",
        ".html", ".css", ".sql", ".java", ".c", ".cpp", ".h", ".swift", ".kt", ".go", ".rs", ".ps1", ".bat", ".sh", ".tex", ".m",
    };

    public const int MaxBytes = 300_000;

    public static string? Problem(string path, long size)
    {
        if (!Text.Contains(WinPath.Extension(path))) return $"I can only read text files, not {WinPath.Extension(path)} files.";
        return size > MaxBytes ? $"{WinPath.Name(path)} is too big to read ({size / 1024} KB; the limit is {MaxBytes / 1024} KB)." : null;
    }
}

/// <summary>How a project runs its own tests, from its files (never from the owner's words).</summary>
public static class ProjectTests
{
    public static (string Exe, IReadOnlyList<string> Args)? Command(IReadOnlyCollection<string> topLevelFiles, bool hasVenv, string root)
    {
        var names = topLevelFiles.Select(WinPath.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Contains("package.json")) return ("npm.cmd", ["test", "--silent"]);
        if (names.Contains("pyproject.toml") || names.Contains("pytest.ini") || names.Contains("setup.py"))
            return (hasVenv ? WinPath.Join(root, ".venv", "Scripts", "python.exe") : "python", ["-m", "pytest", "-q"]);
        var sln = names.FirstOrDefault(n => n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase));
        if (sln is not null) return ("dotnet", ["test", sln, "--nologo"]);
        return null;
    }

    /// <summary>The line that says how it went (pytest/npm/dotnet print one near the end).</summary>
    public static string Summary(string output, int exitCode)
    {
        var lines = output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line = lines.LastOrDefault(l => Regex.IsMatch(l, @"\b(passed|failed|Passed!|Failed!|tests?|error)\b", RegexOptions.IgnoreCase)) ?? lines.LastOrDefault() ?? "(no output)";
        return $"{(exitCode == 0 ? "Tests passed" : $"Tests failed (exit {exitCode})")}: {(line.Length > 300 ? line[..300] : line)}";
    }
}

/// <summary>Read-only git summaries; secret-looking file names are counted, never listed.</summary>
public static class GitSummary
{
    public static string Changes(string porcelain, string log)
    {
        var files = porcelain.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Length > 3 ? l[3..].Trim().Trim('"') : l).ToList();
        var secret = files.Count(f => ProtectedPaths.SecretReason("\\" + f.Replace('/', '\\')) is not null);
        var shown = files.Where(f => ProtectedPaths.SecretReason("\\" + f.Replace('/', '\\')) is null).Take(15).ToList();
        var commits = log.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(5).ToList();
        var text = files.Count == 0 ? "No uncommitted changes." : $"{files.Count} changed file(s): {string.Join(", ", shown)}{(files.Count > shown.Count + secret ? ", …" : "")}{(secret > 0 ? $" (+{secret} secret-looking, not listed)" : "")}.";
        return text + (commits.Count > 0 ? "\nLast commits:\n" + string.Join("\n", commits) : "");
    }
}
