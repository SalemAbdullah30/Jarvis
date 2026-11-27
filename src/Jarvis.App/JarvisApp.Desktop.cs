using System.Runtime.InteropServices;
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
    private int? _tidyMonitor;
    private TidyRecord? _lastTidy;

    /// <summary>What the last tidy moved (from, to), the folders it made and where each icon was, so "undo" puts it all back.</summary>
    private sealed record TidyRecord(List<(string From, string To)> Moves, List<string> Made, Dictionary<string, (int X, int Y)> Spots, int? Monitor);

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

    /// <summary>
    /// The monitor a tidy works on: the one he named, else the one he last focused ("focus monitor 2"), else all of them.
    /// Every monitor shows the same Desktop folder, so this decides which icons count.
    /// </summary>
    private int? TidyMonitor(int? named) => named ?? _focusedMonitor;

    /// <summary>The desktop icons drawn on one monitor, or null with a problem when Windows wouldn't say where they are.</summary>
    private List<Jarvis.App.Tools.DesktopIcons.Icon>? IconsOn(int monitor, out string? problem)
    {
        problem = null;
        var screen = _pc!.ListMonitors().FirstOrDefault(m => m.Number == monitor);
        if (screen is null) { problem = $"There's no monitor {monitor}."; return null; }
        try
        {
            return Jarvis.App.Tools.DesktopIcons.Read().Where(i => DesktopPlan.On(screen.Bounds, i.X, i.Y)).ToList();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
        {
            _log.Write($"Desktop icons: couldn't read where they are ({e.Message})");
            problem = "I couldn't read where the desktop icons are";
            return null;
        }
    }

    private static int? MonitorNumber(string? spoken) => spoken?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "1" or "one" or "first" or "main" => 1,
        "2" or "two" or "too" or "second" or "other" => 2,
        "3" or "three" or "third" => 3,
        var x when int.TryParse(x, out var n) => n,
        _ => null,
    };

    /// <summary>Starts a tidy: with a way given, the plan is made now; without one, JARVIS asks first.</summary>
    private ToolResult StartTidy(string? by, string? monitor)
    {
        _tidyMonitor = TidyMonitor(MonitorNumber(monitor));
        if (TidyChoice(by) is { } chosen) return PlanTidy(chosen, _tidyMonitor);
        _tidyAskUntil = DateTime.UtcNow.AddMinutes(1);
        var ask = _tidyMonitor is { } m
            ? $"How should I tidy monitor {m}'s desktop: by type, by date, or by size?"
            : "How should I tidy the desktop: by type, by date, or by size?";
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
        var planned = PlanTidy(by, _tidyMonitor);
        return new(planned.Say ?? planned.Message);
    }

    /// <summary>
    /// The loose files and shortcuts a tidy may move: on one monitor's part of the desktop, or all of it.
    /// Folders, hidden and system items, desktop.ini and protected paths are never moved.
    /// </summary>
    private (List<FileInfo>? Files, string Where, string? Problem) LooseFiles(string desktop, int? monitor)
    {
        HashSet<string>? onScreen = null;
        if (monitor is { } m)
        {
            var icons = IconsOn(m, out var problem);
            if (icons is null) return (null, "", $"{problem}, so I won't tidy, in case I move monitor 1's icons by mistake.");
            onScreen = icons.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var files = new List<FileInfo>();
        foreach (var entry in Directory.EnumerateFiles(desktop))
        {
            var file = new FileInfo(entry);
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (ProtectedPaths.ChangeRefusal(entry, _paths.Root) is not null) continue;
            if (onScreen is not null && !onScreen.Contains(entry)) continue;
            files.Add(file);
        }
        return (files, monitor is { } n ? $"on monitor {n}" : "on the desktop", null);
    }

    /// <summary>Works out where each loose desktop item would go, and asks for a yes. Nothing moves here.</summary>
    private ToolResult PlanTidy(string by, int? monitor)
    {
        var desktop = _pc!.Files.Folder("desktop");
        if (desktop is null) return ToolResult.Fail("I can't find the Desktop.");
        var (files, where, problem) = LooseFiles(desktop, monitor);
        if (files is null) return ToolResult.Fail(problem!);
        var moves = new JsonArray();
        var groups = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var group = by switch
            {
                "date" => file.LastWriteTime.ToString("yyyy-MM"),
                "size" => file.Length < 1_000_000 ? "Small files" : file.Length < 100_000_000 ? "Medium files" : "Large files",
                _ => TypeGroup(file.Name),
            };
            var target = Path.Combine(desktop, group, file.Name);
            if (File.Exists(target) || Directory.Exists(target)) continue;   // never overwrite
            moves.Add(new JsonObject { ["from"] = file.FullName, ["to"] = target });
            groups[group] = groups.TryGetValue(group, out var count) ? count + 1 : 1;
        }
        if (moves.Count == 0) return ToolResult.Done($"Nothing loose {where} to tidy.", $"Nothing loose {where} to tidy.");

        var summary = string.Join(", ", groups.Select(g => $"{g.Key} {g.Value}"));
        var question = $"Move the {moves.Count} loose items {where} into folders ({summary})?";
        var plan = new JsonObject { ["moves"] = moves, ["by"] = by };
        if (monitor is { } mon) plan["monitor"] = mon;
        lock (_pendingLock) _pending = new PendingAction("organize", plan, question, DateTime.UtcNow.AddMinutes(2));
        _log.Write($"Waiting for a yes: tidy by {by} {where}, {moves.Count} moves");
        return ToolResult.Done($"Waiting for Salem's yes: {question} Nothing has moved yet.", question + " Say yes to confirm.");
    }

    /// <summary>"Put every file that isn't an app or a game into Random Files": many loose files into one folder, after a yes.</summary>
    private ToolResult GatherDesktop(string? to, string? keep, string? monitor)
    {
        var desktop = _pc!.Files.Folder("desktop");
        if (desktop is null) return ToolResult.Fail("I can't find the Desktop.");
        var name = (to ?? "").Trim().Trim('"');
        if (name.Length == 0) return ToolResult.Fail("Which folder should they go into?");
        var target = _pc.Files.Folder(name) ?? (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : Path.Combine(desktop, name));
        if (target is null) return ToolResult.Fail($"\"{to}\" isn't a folder name I can use.");
        if (ProtectedPaths.ChangeRefusal(target, _paths.Root) is { } refusal) return ToolResult.Fail($"I won't move things there: {refusal}");
        var scope = TidyMonitor(MonitorNumber(monitor));
        var (files, where, problem) = LooseFiles(desktop, scope);
        if (files is null) return ToolResult.Fail(problem!);
        var keepApps = keep is not null && System.Text.RegularExpressions.Regex.IsMatch(keep, @"app|game|shortcut|program", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var moves = new JsonArray();
        foreach (var file in files)
        {
            if (keepApps && DesktopPlan.IsAppOrGame(file.Name)) continue;
            var dest = Path.Combine(target, file.Name);
            if (File.Exists(dest) || Directory.Exists(dest)) continue;
            moves.Add(new JsonObject { ["from"] = file.FullName, ["to"] = dest });
        }
        var folderName = Path.GetFileName(target.TrimEnd('\\'));
        if (moves.Count == 0) return ToolResult.Done($"Nothing {where} to move into {folderName}.", $"Nothing {where} to move into {folderName}.");
        var question = $"Move {moves.Count} files {where} into {folderName}{(keepApps ? ", leaving the apps and games where they are" : "")}?";
        var plan = new JsonObject { ["moves"] = moves, ["by"] = "folder" };
        if (scope is { } mon) plan["monitor"] = mon;
        lock (_pendingLock) _pending = new PendingAction("organize", plan, question, DateTime.UtcNow.AddMinutes(2));
        _log.Write($"Waiting for a yes: gather {moves.Count} into {target}");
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
        var monitor = pending.Arguments["monitor"]?.GetValue<int>();
        // Where each icon was, so "undo" can put it back in the same spot (and on the same monitor).
        var spots = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var icon in Jarvis.App.Tools.DesktopIcons.Read()) spots[icon.Path] = (icon.X, icon.Y);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
        {
            _log.Write($"Desktop icons: couldn't note their spots before the tidy ({e.Message})");
        }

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
        _lastTidy = moved.Count > 0 ? new TidyRecord(moved, made, spots, monitor) : null;

        // New folders appear where Windows puts new icons (the main monitor's top left): move them to the monitor he tidied.
        var placedNote = "";
        if (monitor is { } m && made.Count > 0 && PlaceOnMonitor(made, m) is { } trouble) placedNote = " " + trouble;

        var where = monitor is { } n ? $" on monitor {n}" : " on the desktop";
        var result = moved.Count == 0
            ? "Nothing moved. Everything was in use or already there."
            : $"Done. Moved {moved.Count} items into folders{where}."
              + (stuck > 0 ? $" {stuck} stayed where they were, in use or already there." : "")
              + placedNote + " Say undo to put them back.";
        _actions.Write("organize_desktop", new JsonObject { ["moved"] = moved.Count, ["stuck"] = stuck, ["by"] = pending.Arguments["by"]?.GetValue<string>(), ["monitor"] = monitor }, moved.Count > 0, result);
        _log.Write($"Tidy: {result}");
        return result;
    }

    /// <summary>Puts these desktop items' icons in free grid spots on a monitor. Returns a problem in words, or null.</summary>
    private string? PlaceOnMonitor(IReadOnlyList<string> paths, int monitor)
    {
        var screen = _pc!.ListMonitors().FirstOrDefault(s => s.Number == monitor);
        if (screen is null) return null;
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Thread.Sleep(600);   // Explorer shows a new folder's icon a moment after it's made
                var icons = Jarvis.App.Tools.DesktopIcons.Read();
                if (!paths.All(p => icons.Any(i => i.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))) continue;
                var (w, h) = Jarvis.App.Tools.DesktopIcons.Spacing();
                var taken = icons.Where(i => DesktopPlan.On(screen.Bounds, i.X, i.Y) && !paths.Contains(i.Path, StringComparer.OrdinalIgnoreCase)).Select(i => (i.X, i.Y));
                var free = DesktopPlan.FreeSpots(screen.Work, taken, w, h, paths.Count);
                if (free.Count < paths.Count) return $"Monitor {monitor} is full, so some new folders stayed where Windows put them.";
                var problem = Jarvis.App.Tools.DesktopIcons.Place(paths.Select((p, i) => (p, free[i].X, free[i].Y)).ToList());
                if (problem is null) _log.Write($"Placed {paths.Count} new folder(s) on monitor {monitor}.");
                return problem is null ? null : $"The new folders stayed where Windows put them: {problem}";
            }
            return "Windows hadn't shown the new folders yet, so they're where it put them.";
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
        {
            _log.Write($"Desktop icons: couldn't place the new folders ({e.Message})");
            return "I couldn't move the new folders' icons, so they're where Windows put them.";
        }
    }

    /// <summary>Puts the last tidy back: each file to where it was, its icon in its old spot, then the folders it made, if empty.</summary>
    private ToolResult UndoTidy()
    {
        if (_lastTidy is not { } tidy) return ToolResult.Fail("There's no tidy to undo.");
        _lastTidy = null;
        var back = new List<string>();
        foreach (var (from, to) in tidy.Moves.AsEnumerable().Reverse())
        {
            try
            {
                if (!File.Exists(to) || File.Exists(from)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                File.Move(to, from);
                back.Add(from);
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
        // The icons come back where Windows puts new ones; put each in its old spot.
        var spots = back.Where(tidy.Spots.ContainsKey).Select(p => (p, tidy.Spots[p].X, tidy.Spots[p].Y)).ToList();
        if (spots.Count > 0)
        {
            try
            {
                Thread.Sleep(900);
                if (Jarvis.App.Tools.DesktopIcons.Place(spots) is { } problem) _log.Write($"Undo tidy: icons not all back in place ({problem})");
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
            {
                _log.Write($"Undo tidy: couldn't put the icons back in their spots ({e.Message})");
            }
        }
        _actions.Write("undo_tidy", new JsonObject { ["back"] = back.Count }, back.Count > 0, $"Put {back.Count} back");
        return ToolResult.Done($"Put {back.Count} items back on the desktop.", $"Put {back.Count} items back where they were.");
    }
}
