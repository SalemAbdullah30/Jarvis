using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Coding;

/// <summary>One change to a file: this exact text, replaced by that text. Path relative to the Jarvis folder.</summary>
public sealed record CodeEdit(string File, string Search, string Replace);

/// <summary>
/// The local model's proposed fix to JARVIS's own code, as search-and-replace blocks:
/// <code>
/// FILE: src/Jarvis.Core/Tools/QuickCommands.cs
/// &lt;&lt;&lt;&lt;&lt;&lt;&lt; SEARCH
/// the exact lines now in the file
/// =======
/// the lines that replace them
/// &gt;&gt;&gt;&gt;&gt;&gt;&gt; REPLACE
/// </code>
/// Nothing is applied until Salem approves it; a change goes only into JARVIS's source (src, tests, hud, scripts),
/// never his settings, secrets or anything outside the folder, and its text must match the file exactly once.
/// </summary>
public static partial class CodeEdits
{
    public static IReadOnlyList<CodeEdit> Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return [];
        var text = Think().Replace(reply, "").Replace("\r\n", "\n");
        var edits = new List<CodeEdit>();
        string? file = null;
        foreach (Match m in Block().Matches(text))
        {
            if (m.Groups["file"].Success) file = m.Groups["file"].Value.Trim().Trim('`', '"', '*').Trim();
            if (!m.Groups["search"].Success || file is null) continue;
            var search = m.Groups["search"].Value;
            if (search.Trim().Length == 0) continue; // an empty search would match anywhere
            edits.Add(new CodeEdit(Normalize(file), search, m.Groups["replace"].Value));
        }
        return edits;
    }

    /// <summary>"src\Jarvis.App\X.cs" → "src/Jarvis.App/X.cs". The path as the model wrote it, made relative-looking.</summary>
    public static string Normalize(string path) => path.Replace('\\', '/').TrimStart('.', '/');

    /// <summary>
    /// Whether JARVIS may change this file: inside src, tests, hud or scripts, a code or page file, never bin, obj,
    /// .git, his settings or anything that climbs out of the folder.
    /// </summary>
    public static bool Allowed(string path)
    {
        var p = Normalize(path);
        if (p.Length == 0 || p.Contains("..", StringComparison.Ordinal) || p.Contains(':') || p.StartsWith('/')) return false;
        var parts = p.Split('/');
        if (parts.Length < 2 || parts[0] is not ("src" or "tests" or "hud" or "scripts")) return false;
        if (parts.Any(s => s is "bin" or "obj" or ".git" or "node_modules")) return false;
        return Path.GetExtension(p).ToLowerInvariant() is ".cs" or ".js" or ".html" or ".css" or ".ps1";
    }

    /// <summary>
    /// The file with the edit made, or the reason it can't be: the search text must be there exactly once. Line endings
    /// don't have to match (the model writes \n; a file may use \r\n); the file keeps its own.
    /// </summary>
    public static (string? Result, string? Problem) Apply(string content, CodeEdit edit)
    {
        var crlf = content.Contains("\r\n", StringComparison.Ordinal);
        var plain = content.Replace("\r\n", "\n");
        var search = edit.Search.Replace("\r\n", "\n");
        var replace = edit.Replace.Replace("\r\n", "\n");
        var first = plain.IndexOf(search, StringComparison.Ordinal);
        if (first < 0)
        {
            // the model often trims the last newline or the indentation's trailing spaces: try without them
            search = search.TrimEnd('\n', ' ');
            replace = replace.TrimEnd('\n', ' ');
            first = search.Length == 0 ? -1 : plain.IndexOf(search, StringComparison.Ordinal);
        }
        if (first < 0) return (null, $"the text to change isn't in {edit.File} as written");
        if (plain.IndexOf(search, first + 1, StringComparison.Ordinal) >= 0) return (null, $"the text to change appears more than once in {edit.File}");
        var result = plain[..first] + replace + plain[(first + search.Length)..];
        return (crlf ? result.Replace("\n", "\r\n") : result, null);
    }

    /// <summary>The change as lines for the box: "- old" then "+ new", at most <paramref name="max"/> lines.</summary>
    public static IReadOnlyList<string> Preview(CodeEdit edit, int max = 40)
    {
        var lines = new List<string> { $"{edit.File}" };
        lines.AddRange(edit.Search.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select(l => "- " + l));
        lines.AddRange(edit.Replace.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select(l => "+ " + l));
        return lines.Count <= max ? lines : [.. lines.Take(max - 1), $"… {lines.Count - max + 1} more lines"];
    }

    [GeneratedRegex(@"<think>[\s\S]*?</think>")]
    private static partial Regex Think();

    // FILE: lines and SEARCH/REPLACE blocks, in order; a block uses the latest FILE above it
    [GeneratedRegex(@"(?m)^\s*(?:\*\*)?FILE:\s*(?<file>[^\n]+?)\s*$|^<{5,9} ?SEARCH[^\n]*\n(?<search>[\s\S]*?)\n?^={5,9}\s*\n(?<replace>[\s\S]*?)\n?^>{5,9} ?REPLACE[^\n]*$")]
    private static partial Regex Block();
}

/// <summary>
/// Finding a project folder by its spoken name, to open in VS Code: "Minecraft" finds ".minecraft" or "Minecraft",
/// "jarvis" finds "Jarvis". Candidates come in priority order (Desktop, Documents, source\repos, home, AppData).
/// </summary>
public static class CodeFolders
{
    /// <summary>The best folder for the name, or null. Exact names first, then a folder whose name starts with it.</summary>
    public static string? Best(IEnumerable<string> folders, string spoken)
    {
        var want = Key(spoken);
        if (want.Length < 2) return null;
        var list = folders.ToList();
        return list.FirstOrDefault(f => Key(Leaf(f)) == want)
               ?? list.FirstOrDefault(f => want.Length >= 4 && Key(Leaf(f)).StartsWith(want, StringComparison.Ordinal));
    }

    /// <summary>The last part of a path, whichever slash it uses.</summary>
    private static string Leaf(string path) => path.TrimEnd('\\', '/').Split('\\', '/').Last();

    /// <summary>Letters and digits only, lower case, no leading dot: ".minecraft" and "Minecraft" are both "minecraft".</summary>
    public static string Key(string name) =>
        new string(name.Trim().TrimStart('.').ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}

/// <summary>
/// Typing his request back as the message: "Paste the screenshot to ChatGPT and send it" once typed those very words
/// into ChatGPT and sent them. Text that is his whole request (or nearly) is never typed.
/// </summary>
public static class TypeGuard
{
    public static bool IsRequestEcho(string text, string? request)
    {
        if (string.IsNullOrWhiteSpace(request)) return false;
        var t = Words(text);
        var r = Words(request);
        if (t.Split(' ').Length < 4 || r.Length == 0) return false; // a few words could be anything
        if (t == r) return true;
        return r.Contains(t, StringComparison.Ordinal) && t.Length >= r.Length * 0.7;
    }

    private static string Words(string s) =>
        string.Join(' ', new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>A new file of code JARVIS wrote for Salem ("write me a script that renames my photos").</summary>
public sealed record WrittenCode(string FileName, string Code, string Language, string? Summary);

/// <summary>
/// Turning the model's answer into a file: the code from its fenced block, a safe file name with the right
/// extension, and a name that never overwrites a file already there.
/// </summary>
public static partial class CodeFiles
{
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = ".py", ["py"] = ".py", ["powershell"] = ".ps1", ["ps1"] = ".ps1", ["pwsh"] = ".ps1",
        ["csharp"] = ".cs", ["c#"] = ".cs", ["cs"] = ".cs", ["javascript"] = ".js", ["js"] = ".js", ["node"] = ".js",
        ["typescript"] = ".ts", ["ts"] = ".ts", ["html"] = ".html", ["css"] = ".css", ["bash"] = ".sh", ["shell"] = ".sh",
        ["sh"] = ".sh", ["batch"] = ".bat", ["bat"] = ".bat", ["cmd"] = ".bat", ["java"] = ".java", ["cpp"] = ".cpp",
        ["c++"] = ".cpp", ["c"] = ".c", ["go"] = ".go", ["golang"] = ".go", ["rust"] = ".rs", ["sql"] = ".sql",
        ["json"] = ".json", ["php"] = ".php", ["ruby"] = ".rb", ["kotlin"] = ".kt", ["swift"] = ".swift", ["lua"] = ".lua",
        ["matlab"] = ".m", ["verilog"] = ".v", ["vhdl"] = ".vhd", ["arduino"] = ".ino", ["r"] = ".r",
    };

    /// <summary>The language he named ("a Python script", "in C#"), or null to let the model choose.</summary>
    public static string? LanguageIn(string request)
    {
        var t = " " + request.ToLowerInvariant() + " ";
        foreach (var (word, lang) in new[]
                 {
                     ("python", "python"), ("powershell", "powershell"), ("c#", "csharp"), ("c sharp", "csharp"), ("csharp", "csharp"),
                     ("javascript", "javascript"), ("typescript", "typescript"), ("node", "javascript"), ("html", "html"),
                     ("bash", "bash"), ("batch", "batch"), ("java ", "java"), ("c++", "cpp"), ("rust", "rust"), (" go ", "go"),
                     ("sql", "sql"), ("verilog", "verilog"), ("vhdl", "vhdl"), ("arduino", "arduino"), ("matlab", "matlab"),
                     (" in c ", "c"), (" c program", "c"), ("php", "php"), ("kotlin", "kotlin"), ("swift", "swift"), ("lua", "lua"),
                 })
            if (t.Contains(word, StringComparison.Ordinal)) return lang;
        return null;
    }

    /// <summary>"in my homework folder", "on the desktop", "into the Projects folder": the folder he named, or null.</summary>
    public static string? FolderIn(string request)
    {
        var m = FolderWords().Match(request);
        return m.Success ? m.Groups["f"].Value.Trim() : null;
    }

    /// <summary>The file from the model's reply: "FILE: name.ext", one fenced code block, "SUMMARY: …". Null without code.</summary>
    public static WrittenCode? Extract(string? reply, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        var text = Think().Replace(reply, "").Replace("\r\n", "\n");
        var fence = Fence().Match(text);
        if (!fence.Success || fence.Groups["code"].Value.Trim().Length == 0) return null;
        var lang = (fence.Groups["lang"].Value.Trim() is { Length: > 0 } l ? l : language) ?? "text";
        var named = FileLine().Match(text) is { Success: true } f ? f.Groups[1].Value.Trim().Trim('`', '"', '*') : null;
        var summary = SummaryLine().Match(text) is { Success: true } s ? s.Groups[1].Value.Trim() : null;
        return new WrittenCode(SafeName(named, lang), fence.Groups["code"].Value.TrimEnd() + "\n", lang, summary);
    }

    /// <summary>A file name that is safe on Windows, with the language's extension when it has none.</summary>
    public static string SafeName(string? name, string language)
    {
        var ext = Extensions.GetValueOrDefault(language.Trim(), ".txt");
        var leaf = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
        leaf = Unsafe().Replace(leaf, "_").Trim(' ', '.', '_');
        if (leaf.Length == 0) leaf = "script";
        if (leaf.Length > 80) leaf = leaf[..80];
        if (Path.GetExtension(leaf).Length == 0) leaf += ext;
        var stem = Path.GetFileNameWithoutExtension(leaf).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "COM1" or "LPT1") leaf = "_" + leaf;
        return leaf;
    }

    /// <summary>The name, or name-2, name-3 … when one with that name is already there.</summary>
    public static string Unique(string name, Func<string, bool> exists)
    {
        if (!exists(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; i < 1000; i++)
            if (!exists($"{stem}-{i}{ext}")) return $"{stem}-{i}{ext}";
        return $"{stem}-{Guid.NewGuid():N}{ext}";
    }

    [GeneratedRegex(@"<think>[\s\S]*?</think>")]
    private static partial Regex Think();

    [GeneratedRegex(@"```(?<lang>[\w#+.-]*)[^\n]*\n(?<code>[\s\S]*?)```")]
    private static partial Regex Fence();

    [GeneratedRegex(@"(?im)^\s*(?:\*\*)?FILE(?:NAME)?:\s*(?:\*\*)?\s*(.+?)\s*$")]
    private static partial Regex FileLine();

    [GeneratedRegex(@"(?im)^\s*(?:\*\*)?SUMMARY:\s*(?:\*\*)?\s*(.+?)\s*$")]
    private static partial Regex SummaryLine();

    [GeneratedRegex(@"[^\w.\- ]")]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"\b(?:in|into|inside|under|to)\s+(?:my|the)\s+(?<f>[\w .-]{1,40}?)\s+folder\b|\b(?:on|to|in)\s+(?:my|the)\s+(?<f>desktop|documents|downloads)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FolderWords();
}
