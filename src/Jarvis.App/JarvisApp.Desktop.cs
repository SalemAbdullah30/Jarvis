using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Files;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Tidying the Desktop: a new folder (made straight away), a plan that moves the loose files and shortcuts
/// into folders by type, date or size (asked how first, shown, then a yes), undo for the last tidy, and the
/// second yes a folder needs before it goes to the Recycle Bin.
/// </summary>
internal sealed partial class JarvisApp
{
    private DateTime? _tidyAskUntil;
    private TidyRecord? _lastTidy;

    /// <summary>What the last tidy moved (from, to) and which folders it made, so "undo tidy" can put it back.</summary>
    private sealed record TidyRecord(List<(string From, string To)> Moves, List<string> Made);

    // ------------------------------------------------------------ new folder

    private ToolResult MakeFolder(string spoken, string? where)
    {
        var name = spoken.Trim().Trim('"', '\'');
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return ToolResult.Fail($"\"{spoken}\" isn't a valid folder name.");
        var parent = _pc!.Files.Folder(string.IsNullOrWhiteSpace(where) ? "desktop" : where);
        if (parent is null) return ToolResult.Fail($"I can't find the folder \"{where}\".");
        var path = Path.Combine(parent, name);
        if (ProtectedPaths.ChangeRefusal(path, _paths.Root) is { } refusal) return ToolResult.Fail($"I won't make that: {refusal}");
        if (File.Exists(path) || Directory.Exists(path)) return ToolResult.Fail($"{name} is already there.");
        Directory.CreateDirectory(path);
        _actions.Write("new_folder", new JsonObject { ["path"] = path }, true, name);
        _log.Write($"Made folder {path}");
        return ToolResult.Done($"Made a folder called {name} in {Path.GetFileName(parent.TrimEnd('\\'))}.", $"Made the folder {name}.");
    }

    // ------------------------------------------------------------ what's on the desktop

    /// <summary>The Desktop folder's folders and loose files, by name. Read only.</summary>
    private ToolResult DesktopItems()
    {
        var desktop = _pc!.Files.Folder("desktop");
        if (desktop is null) return ToolResult.Fail("I can't find the Desktop.");
        var entries = Directory.EnumerateFileSystemEntries(desktop)
            .Where(e => !Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            .Where(e => (File.GetAttributes(e) & (FileAttributes.Hidden | FileAttributes.System)) == 0)
            .ToList();
        var folders = entries.Where(Directory.Exists).Select(Path.GetFileName).OrderBy(n => n).ToList();
        var files = entries.Where(File.Exists).Select(e => Path.GetFileNameWithoutExtension(e)).OrderBy(n => n).ToList();
        if (folders.Count == 0 && files.Count == 0) return ToolResult.Done("The desktop is empty.", "The desktop is empty.");
        string Few(List<string?> names) => string.Join(", ", names.Take(8)) + (names.Count > 8 ? $", and {names.Count - 8} more" : "");
        var say = $"On the desktop: {Plural(folders.Count, "folder")} and {Plural(files.Count, "file")}."
            + (folders.Count > 0 ? $" Folders: {Few(folders)}." : "")
            + (files.Count > 0 ? $" Files include {Few(files!)}." : "");
        var full = $"Desktop ({desktop}):\nFolders: {string.Join(", ", folders)}\nFiles: {string.Join(", ", entries.Where(File.Exists).Select(Path.GetFileName))}";
        return ToolResult.Done(full, say);
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    // ------------------------------------------------------------ folder deletes: a second yes

    /// <summary>How much a folder holds, said in words: "empty", "3 items", "over 1000 items".</summary>
    internal static string ItemCount(string folder)
    {
        try
        {
            var n = Directory.EnumerateFileSystemEntries(folder).Take(1001).Count();
            return n switch { 0 => "nothing in it", 1 => "1 item", > 1000 => "over 1000 items", _ => $"{n} items" };
        }
        catch (IOException) { return "items I can't count"; }
        catch (UnauthorizedAccessException) { return "items I can't count"; }
    }

    /// <summary>The first yes for a folder: Salem is asked again, because everything inside goes with it.</summary>
    private static PendingAction FolderSecondYes(PendingAction first)
    {
        var path = first.Arguments["path"]!.GetValue<string>();
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return new PendingAction("recycle", new JsonObject { ["path"] = path, ["stage"] = 2 },
            $"Are you sure? Say yes again to send {name} and everything in it to the Recycle Bin.", DateTime.UtcNow.AddMinutes(1));
    }

    // ------------------------------------------------------------ tidy the desktop

    /// <summary>"by type", "by the date", "biggest first": the way he chose, or null when he didn't say one.</summary>
    internal static string? TidyChoice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.ToLowerInvariant();
        if (Regex.IsMatch(t, @"\b(type|types|kind|kinds|extension|extensions)\b")) return "type";
        if (Regex.IsMatch(t, @"\b(date|dates|month|months|modified|when)\b")) return "date";
        // "bitesize" is how speech hears "bite size": small chunks, so size.
        if (Regex.IsMatch(t, @"\b(size|sizes|big|bigger|biggest|large|larger|small|smaller|smallest|bite ?size|bite-sized|chunks?)\b")) return "size";
        return null;
    }

    /// <summary>Starts a tidy: with a way given, the plan is made now; without one, JARVIS asks first.</summary>
    private ToolResult StartTidy(string? by)
    {
        if (TidyChoice(by) is { } chosen) return PlanTidy(chosen);
        _tidyAskUntil = DateTime.UtcNow.AddMinutes(1);
        const string ask = "How should I tidy the desktop: by type, by date, or by size?";
        return ToolResult.Done(ask, ask);
    }

    /// <summary>The answer to "by type, by date, or by size?": a way is planned, a no is dropped, anything else is a new request.</summary>
    private TurnOutcomeText? TidyAnswer(string text)
    {
        if (_tidyAskUntil is not { } until) return null;
        _tidyAskUntil = null;
        if (DateTime.UtcNow > until) return null;
        if (Answer.YesNo(text) == false) return new("Okay, I'll leave the desktop as it is.");
        if (TidyChoice(text) is not { } by) return null;
        var planned = PlanTidy(by);
        return new(planned.Say ?? planned.Message);
    }

    /// <summary>Works out where each loose desktop item would go, and asks for a yes. Nothing moves here.</summary>
    private ToolResult PlanTidy(string by)
    {
        var desktop = _pc!.Files.Folder("desktop");
        if (desktop is null) return ToolResult.Fail("I can't find the Desktop.");
        var moves = new JsonArray();
        var groups = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Directory.EnumerateFileSystemEntries(desktop))
        {
            // Folders stay where they are; only loose files and shortcuts move. Hidden and system items are left alone.
            FileSystemInfo info = Directory.Exists(entry) ? new DirectoryInfo(entry) : new FileInfo(entry);
            if (info is DirectoryInfo || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            if (info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (ProtectedPaths.ChangeRefusal(entry, _paths.Root) is not null) continue;
            var file = (FileInfo)info;
            var group = by switch
            {
                "date" => file.LastWriteTime.ToString("yyyy-MM"),
                "size" => file.Length < 1_000_000 ? "Small files" : file.Length < 100_000_000 ? "Medium files" : "Large files",
                _ => TypeGroup(file.Name),
            };
            var target = Path.Combine(desktop, group, file.Name);
            if (File.Exists(target) || Directory.Exists(target)) continue;   // never overwrite
            moves.Add(new JsonObject { ["from"] = entry, ["to"] = target });
            groups[group] = groups.TryGetValue(group, out var count) ? count + 1 : 1;
        }
        if (moves.Count == 0) return ToolResult.Done("The desktop has nothing loose to tidy.", "Nothing loose on the desktop to tidy.");

        var summary = string.Join(", ", groups.Select(g => $"{g.Key} {g.Value}"));
        var question = $"Move {moves.Count} loose items into folders on the desktop ({summary})? Go ahead?";
        lock (_pendingLock)
            _pending = new PendingAction("organize", new JsonObject { ["moves"] = moves, ["by"] = by }, question, DateTime.UtcNow.AddMinutes(2));
        _log.Write($"Waiting for a yes: tidy by {by}, {moves.Count} moves");
        return ToolResult.Done($"Waiting for Salem's yes: {question} Nothing has moved yet.", question + " Say yes to confirm.");
    }

    private static string TypeGroup(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".lnk" or ".url" => "Shortcuts",
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".svg" => "Images",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "Videos",
        ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => "Audio",
        ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".rtf" or ".xls" or ".xlsx" or ".csv" or ".ppt" or ".pptx" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Archives",
        ".exe" or ".msi" => "Installers",
        ".py" or ".cs" or ".js" or ".ts" or ".json" or ".html" or ".css" or ".ps1" or ".bat" => "Code",
        _ => "Other files",
    };

    /// <summary>Runs a tidy that Salem said yes to. Only moves files into folders; never overwrites anything.</summary>
    private string ExecuteTidy(PendingAction pending)
    {
        var moved = new List<(string From, string To)>();
        var made = new List<string>();
        var stuck = 0;
        foreach (var node in pending.Arguments["moves"]!.AsArray())
        {
            var from = node!["from"]!.GetValue<string>();
            var to = node["to"]!.GetValue<string>();
            try
            {
                var folder = Path.GetDirectoryName(to)!;
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    made.Add(folder);
                }
                if (!File.Exists(from) || File.Exists(to) || Directory.Exists(to)) { stuck++; continue; }
                File.Move(from, to);
                moved.Add((from, to));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stuck++;
            }
        }
        _lastTidy = moved.Count > 0 ? new TidyRecord(moved, made) : null;
        var result = moved.Count == 0
            ? "Nothing moved. Everything was in use or already there."
            : $"Done. Moved {moved.Count} items into folders on the desktop."
              + (stuck > 0 ? $" {stuck} stayed where they were, in use or already there." : "")
              + " Say undo tidy to put them back.";
        _actions.Write("organize_desktop", new JsonObject { ["moved"] = moved.Count, ["stuck"] = stuck, ["by"] = pending.Arguments["by"]?.GetValue<string>() }, moved.Count > 0, result);
        _log.Write($"Tidy: {result}");
        return result;
    }

    /// <summary>Puts the last tidy back: each file to where it was, then the folders it made, if they're empty.</summary>
    private ToolResult UndoTidy()
    {
        if (_lastTidy is not { } tidy) return ToolResult.Fail("There's no tidy to undo.");
        _lastTidy = null;
        var back = 0;
        foreach (var (from, to) in tidy.Moves.AsEnumerable().Reverse())
        {
            try
            {
                if (!File.Exists(to) || File.Exists(from)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                File.Move(to, from);
                back++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write($"Undo tidy could not move {to}: {ex.Message}");
            }
        }
        foreach (var folder in tidy.Made)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write($"Undo tidy left {folder}: {ex.Message}");
            }
        }
        _actions.Write("undo_tidy", new JsonObject { ["back"] = back }, back > 0, $"Put {back} back");
        return ToolResult.Done($"Put {back} items back on the desktop.", $"Put {back} items back where they were.");
    }
}
