using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Files;
using Jarvis.Core.Gaming;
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
    private string? _lastFolderMemory;
    private FolderAsk? _folderAsk;

    /// <summary>"Which folder should I take the games out of?": the owner's next words are the answer, for a short while.</summary>
    private sealed record FolderAsk(string? Names, string? To, DateTime UntilUtc);

    /// <summary>
    /// The folder JARVIS last worked on: "move every game from this file" with no folder in view means this one.
    /// Kept in data/ so an update's restart doesn't lose it.
    /// </summary>
    private string? LastFolder
    {
        get
        {
            if (_lastFolderMemory is not null) return _lastFolderMemory;
            try
            {
                var file = LastFolderFile;
                if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } saved && Directory.Exists(saved)) _lastFolderMemory = saved;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return _lastFolderMemory;
        }
    }

    private string LastFolderFile => Path.Combine(_paths.Root, "data", "last-folder.txt");

    private void RememberFolder(string path)
    {
        _lastFolderMemory = path;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LastFolderFile)!);
            File.WriteAllText(LastFolderFile, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Couldn't remember the folder {path}: {e.Message}");
        }
    }

    /// <summary>What the last tidy moved (from, to), the folders it made and where each icon was, so "undo" puts it all back.</summary>
    private sealed record TidyRecord(List<(string From, string To)> Moves, List<string> Made, Dictionary<string, (int X, int Y)> Spots, int? Monitor);

    // ------------------------------------------------------------ new folder

    private ToolResult MakeFolder(string spoken, string? where)
    {
        var name = SpokenNames.Clean(spoken);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return ToolResult.Fail($"\"{spoken}\" isn't a valid folder name.");
        var parent = _pc!.Files.Folder(string.IsNullOrWhiteSpace(where) ? "desktop" : where);
        if (parent is null) return ToolResult.Fail($"I can't find the folder \"{where}\".");
        var path = Path.Combine(parent, name);
        if (ProtectedPaths.ChangeRefusal(path, _paths.Root) is { } refusal) return ToolResult.Fail($"I won't make that: {refusal}");
        if (Directory.Exists(path))
        {
            // "make a new file called games" when games is there already: that's the folder he means, so it's used as it is.
            RememberFolder(path);
            var there = $"There's already a folder called {name} in {Path.GetFileName(parent.TrimEnd('\\'))}, so I'll use that one.";
            return ToolResult.Done(there, there);
        }
        if (File.Exists(path)) return ToolResult.Fail($"{name} is already there, as a file.");
        Directory.CreateDirectory(path);
        _actions.Write("new_folder", new JsonObject { ["path"] = path }, true, name);
        _log.Write($"Made folder {path}");
        RememberFolder(path);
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

    /// <summary>The first yes for a folder: the owner is asked again, because everything inside goes with it.</summary>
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
        if (moves.Count == 0) return ArrangeDesktop(monitor?.ToString());   // nothing loose: still line the icons up

        var summary = string.Join(", ", groups.Select(g => $"{g.Key} {g.Value}"));
        var question = $"Move the {moves.Count} loose items {where} into folders ({summary}), then line the icons up in a clean grid?";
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
        RememberFolder(target);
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

    private static int GroupRank(string path)
    {
        if (Directory.Exists(path)) return 0;                 // folders first
        return DesktopPlan.IsAppOrGame(Path.GetFileName(path)) ? 1 : 2;   // then shortcuts and programs, then files
    }

    private int[] AllMonitors() => _pc!.ListMonitors().Select(s => s.Number).ToArray();

    /// <summary>
    /// Lines the desktop icons on the given monitors up in a clean grid, from the top left of each monitor, no gaps.
    /// Only icons drawn on those monitors move. expect: folders that must show up first (new ones from a tidy).
    /// </summary>
    private (int Placed, Dictionary<string, (int X, int Y)> Before, string? Problem) ArrangeScreens(IReadOnlyList<int> monitors, IReadOnlyList<string>? expect = null)
    {
        var before = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        var screens = _pc!.ListMonitors();
        try
        {
            IReadOnlyList<Jarvis.App.Tools.DesktopIcons.Icon> icons = [];
            for (var attempt = 0; attempt < 5; attempt++)
            {
                icons = Jarvis.App.Tools.DesktopIcons.Read();
                if (expect is null || expect.All(p => icons.Any(i => i.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))) break;
                Thread.Sleep(600);   // Explorer shows a new folder's icon a moment after it's made
            }
            var (w, h) = Jarvis.App.Tools.DesktopIcons.Spacing();
            var spots = new List<(string Path, int X, int Y)>();
            string? problem = null;
            foreach (var number in monitors)
            {
                var screen = screens.FirstOrDefault(x => x.Number == number);
                if (screen is null) continue;
                var here = icons.Where(i => DesktopPlan.On(screen.Bounds, i.X, i.Y))
                    .OrderBy(i => GroupRank(i.Path)).ThenBy(i => Path.GetFileName(i.Path), StringComparer.OrdinalIgnoreCase).ToList();
                var grid = DesktopPlan.GridSpots(screen.Work, w, h, here.Count);
                for (var i = 0; i < Math.Min(here.Count, grid.Count); i++)
                {
                    before[here[i].Path] = (here[i].X, here[i].Y);
                    spots.Add((here[i].Path, grid[i].X, grid[i].Y));
                }
                if (grid.Count < here.Count)
                    problem = $"Monitor {number} fits {grid.Count} icons in a grid, so {here.Count - grid.Count} stayed where they were.";
            }
            if (spots.Count == 0) return (0, before, problem);
            var place = Jarvis.App.Tools.DesktopIcons.Place(spots);
            return (spots.Count, before, place ?? problem);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
        {
            _log.Write($"Desktop icons: couldn't line them up ({e.Message})");
            return (0, before, "I couldn't read or move the desktop icons, so they're unchanged.");
        }
    }

    /// <summary>"Rearrange my desktop", "make it look beautiful": the icons on the focused monitor (or each, if none) in a clean grid. Undoable.</summary>
    private ToolResult ArrangeDesktop(string? monitor)
    {
        var scope = MonitorNumber(monitor) ?? _focusedMonitor;
        var lined = ArrangeScreens(scope is { } one ? new[] { one } : AllMonitors());
        if (lined.Placed == 0)
            return lined.Problem is null
                ? ToolResult.Done("There's nothing on the desktop to line up there.", "Nothing to line up there.")
                : ToolResult.Fail(lined.Problem);
        _lastTidy = new TidyRecord([], [], lined.Before, scope);
        var where = scope is { } m ? $"monitor {m}" : "every monitor";
        var say = $"Lined up {lined.Placed} icons on {where} in a clean grid. Say undo to put them back." + (lined.Problem is null ? "" : " " + lined.Problem);
        _actions.Write("arrange_desktop", new JsonObject { ["placed"] = lined.Placed, ["monitor"] = scope }, true, say);
        _log.Write($"Arranged {lined.Placed} icons on {where}");
        return ToolResult.Done(say, say);
    }

    /// <summary>Runs a tidy that the owner said yes to: moves the files, then lines every icon up in a clean grid. Never overwrites anything.</summary>
    private string ExecuteTidy(PendingAction pending)
    {
        var monitor = pending.Arguments["monitor"]?.GetValue<int>();
        var toFolder = pending.Arguments["to"]?.GetValue<string>(); // set when the games went into a folder; null means the Desktop
        // Every icon's spot before the tidy, so "undo" puts each one back where it was.
        var snapshot = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var icon in Jarvis.App.Tools.DesktopIcons.Read()) snapshot[icon.Path] = (icon.X, icon.Y);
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

        // Then the grid, on the monitor he tidied (or every monitor if none was focused). The new folders are lined up too.
        // The new folders, and any game or file that landed on the desktop itself, have to show before the grid is drawn.
        var desktopRoot = _pc!.Files.Folder("desktop") ?? "";
        var expect = made.Concat(moved.Where(mv => string.Equals(Path.GetDirectoryName(mv.To), desktopRoot, StringComparison.OrdinalIgnoreCase)).Select(mv => mv.To)).ToList();
        var lined = ArrangeScreens(monitor is { } m ? new[] { m } : AllMonitors(), expect);
        _lastTidy = moved.Count > 0 || lined.Placed > 0 ? new TidyRecord(moved, made, snapshot, monitor) : null;

        var where = monitor is { } n ? $" on monitor {n}" : "";
        var result = moved.Count == 0 && lined.Placed == 0
            ? "Nothing moved. Everything was in use or already there."
            : (moved.Count > 0 ? $"Done. Moved {moved.Count} items {(string.IsNullOrEmpty(toFolder) ? "to the desktop" : $"to {toFolder}")}{where}" : $"Done. Lined up the icons{where}")
              + (moved.Count > 0 && lined.Placed > 0 ? $", and lined up {lined.Placed} icons in a clean grid" : "")
              + "."
              + (stuck > 0 ? $" {stuck} stayed where they were, in use or already there." : "")
              + (lined.Problem is null ? "" : " " + lined.Problem)
              + " Say undo to put them back.";
        _actions.Write("organize_desktop", new JsonObject { ["moved"] = moved.Count, ["stuck"] = stuck, ["placed"] = lined.Placed, ["by"] = pending.Arguments["by"]?.GetValue<string>(), ["monitor"] = monitor }, moved.Count > 0 || lined.Placed > 0, result);
        _log.Write($"Tidy: {result}");
        return result;
    }

    /// <summary>Puts the last tidy (or arrange) back: files to where they were, folders it made removed if empty, every icon in its old spot.</summary>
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
        // Every icon back in its old spot, wherever it is now.
        var restore = tidy.Spots.Where(kv => File.Exists(kv.Key) || Directory.Exists(kv.Key))
            .Select(kv => (Path: kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        var note = "";
        if (restore.Count > 0)
        {
            try
            {
                Thread.Sleep(900);
                if (Jarvis.App.Tools.DesktopIcons.Place(restore) is { } problem) note = " " + problem;
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or COMException or InvalidCastException)
            {
                _log.Write($"Undo tidy: couldn't put the icons back in their spots ({e.Message})");
                note = " I couldn't put the icons back in their old spots.";
            }
        }
        var said = (back > 0 ? $"Put {back} items back" : "Undid the last change") + (restore.Count > 0 ? " and the icons in their old places" : "") + ".";
        _actions.Write("undo_tidy", new JsonObject { ["back"] = back, ["icons"] = restore.Count }, back > 0 || restore.Count > 0, said);
        return ToolResult.Done(said + note, said + note);
    }

    // ------------------------------------------------------------ games back to the desktop

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static readonly string[] SearchRoots = ["desktop", "documents", "downloads"];

    /// <summary>
    /// "Move every game from this file into the desktop", "move every game from desktop to the new file called games",
    /// "move 007 First Light to the desktop". The games come out of the folder said (or the one in view) and go to the
    /// folder said (made if it's new), or the Desktop. Asks first; undo puts them back.
    /// </summary>
    private ToolResult MoveGames(string? from, string? names, string? to)
    {
        var desktop = _pc!.Files.Folder("desktop");
        if (desktop is null) return ToolResult.Fail("I can't find the Desktop.");

        // Where they go: the Desktop, or a folder by its name (made with the move if it isn't there yet).
        var toName = SpokenNames.IsDesktop(to) || SpokenNames.IsThisOne(to) ? "" : SpokenNames.Clean(to);
        var dest = desktop;
        var destNew = false;
        if (toName.Length > 0)
        {
            if (toName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return ToolResult.Fail($"\"{to}\" isn't a folder name I can use.");
            dest = _pc.Files.Folder(toName) ?? FindFolder(toName) ?? Path.Combine(desktop, toName);
            destNew = !Directory.Exists(dest);
            if (ProtectedPaths.ChangeRefusal(dest, _paths.Root) is { } badDest) return ToolResult.Fail($"I won't move things there: {badDest}");
        }

        // Where they come from: the folder said, the folder in view for "this file", or the Desktop when they're going to a folder.
        var spoken = (from ?? "").Trim().Trim('"');
        string? source;
        if (SpokenNames.IsThisOne(spoken)) source = FolderInView();
        else if (SpokenNames.IsDesktop(spoken)) source = desktop;
        else source = _pc.Files.Folder(spoken) ?? FindFolder(spoken) ?? FindFolder(SpokenNames.Clean(spoken));
        if (source is null && !SpokenNames.IsThisOne(spoken))
            return ToolResult.Fail($"I can't find a folder called \"{SpokenNames.Clean(spoken)}\" on the Desktop, in Documents or in Downloads.");
        if (source is null)
        {
            if (toName.Length > 0) source = desktop;   // "move every game to games": they're on the Desktop
            else
            {
                // Nothing in view and nothing said: ask, and his next words are the answer.
                _folderAsk = new FolderAsk(names, to, DateTime.UtcNow.AddMinutes(2));
                const string askAgain = "Which folder should I take the games out of? Say its name, like Random Files.";
                return ToolResult.Done(askAgain, askAgain);
            }
        }
        if (ProtectedPaths.ChangeRefusal(source, _paths.Root) is { } refusal) return ToolResult.Fail($"I won't move things out of there: {refusal}");

        var fromName = Same(source, desktop) ? "the Desktop" : Path.GetFileName(source.TrimEnd('\\'));
        var toLabel = toName.Length == 0 ? "the Desktop" : Path.GetFileName(dest.TrimEnd('\\')) + (destNew ? " (a new folder)" : "");

        // Named items are moved as named; otherwise every game in the folder.
        var wanted = GameItems.SplitNames(names);
        var items = ItemsIn(source);
        var chosen = new List<(string Path, bool IsFolder)>();
        var missing = new List<string>();
        if (wanted.Count > 0)
        {
            foreach (var name in wanted)
            {
                var hit = items.FirstOrDefault(i => NamedAs(i.Path, name));
                if (hit.Path is null) missing.Add(name);
                else chosen.Add((hit.Path, hit.IsFolder));
            }
        }
        else chosen = GameItemsIn(items, _pc.Games());

        var moves = new JsonArray();
        var labels = new List<string>();
        var already = 0;
        foreach (var (path, isFolder) in chosen)
        {
            var target = Path.Combine(dest, Path.GetFileName(path));
            if (Same(Path.GetDirectoryName(path), dest) || File.Exists(target) || Directory.Exists(target)) { already++; continue; }
            if (ProtectedPaths.ChangeRefusal(path, _paths.Root) is not null) continue;
            moves.Add(new JsonObject { ["from"] = path, ["to"] = target });
            labels.Add(isFolder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path));
        }
        var note = missing.Count > 0 ? $" I can't find {string.Join(", ", missing)} in {fromName}." : "";
        if (moves.Count == 0)
        {
            var nothing = already > 0 && labels.Count == 0 ? "They're already where they're going."
                : wanted.Count > 0 ? $"I can't find {string.Join(", ", missing)} in {fromName}."
                : $"I didn't find any games in {fromName}.";
            return ToolResult.Done(nothing, nothing);
        }

        var shown = labels.Take(6).ToList();
        var list = string.Join(", ", shown) + (labels.Count > shown.Count ? $", and {labels.Count - shown.Count} more" : "");
        var ask = $"Move {Plural(moves.Count, wanted.Count > 0 ? "item" : "game")} from {fromName} to {toLabel}: {list}?"
            + note + (already > 0 ? $" {already} are already there, so they stay." : "");
        var plan = new JsonObject { ["moves"] = moves, ["by"] = "games" };
        if (toName.Length > 0) plan["to"] = Path.GetFileName(dest.TrimEnd('\\'));
        if (_focusedMonitor is { } mon) plan["monitor"] = mon;
        lock (_pendingLock) _pending = new PendingAction("organize", plan, ask, DateTime.UtcNow.AddMinutes(2));
        RememberFolder(toName.Length > 0 ? dest : source);
        _log.Write($"Waiting for a yes: {moves.Count} from {fromName} to {toLabel}");
        return ToolResult.Done($"Waiting for Salem's yes: {ask} Nothing has moved yet.", ask + " Say yes to confirm.");
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The answer to "which folder?" after a move: the name said, a no, or a yes that wants the name first.
    /// Only short replies count, so a new request still gets through.
    /// </summary>
    private TurnOutcomeText? FolderAnswer(string text)
    {
        if (_folderAsk is not { } ask) return null;
        _folderAsk = null;
        if (DateTime.UtcNow > ask.UntilUtc) return null;
        if (Answer.YesNo(text) == false) return new("Okay, I'll leave them where they are.");
        if (text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 4) return null;
        if (Answer.YesNo(text) == true)
        {
            _folderAsk = ask with { UntilUtc = DateTime.UtcNow.AddMinutes(2) };
            return new("Tell me the folder's name, like Random Files.");
        }
        var result = MoveGames(text, ask.Names, ask.To);
        return new(result.Say ?? result.Message);
    }

    /// <summary>The folder the owner means by "this file": the one in front in File Explorer (or the Desktop), else the last one JARVIS worked on.</summary>
    private string? FolderInView()
    {
        var title = ExplorerTitleInFront();
        if (title is not null)
        {
            // The Desktop's own window is titled "Program Manager".
            if (title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase)) return _pc!.Files.Folder("desktop");
            // Downloads and Documents by their own names, else a folder inside them.
            var viewed = _pc!.Files.Folder(title) ?? FindFolder(title);
            if (viewed is not null) return viewed;
        }
        return LastFolder;
    }

    /// <summary>The title of the window in front when it's File Explorer (its title is the folder's name), else null.</summary>
    private static string? ExplorerTitleInFront()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (!process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (ArgumentException) { return null; }
        var text = new System.Text.StringBuilder(512);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString().Trim();
    }

    /// <summary>A folder by its name: straight inside the Desktop, Documents or Downloads, else one folder further down in them.</summary>
    private string? FindFolder(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var roots = SearchRoots.Select(r => _pc!.Files.Folder(r)).OfType<string>().ToList();
        foreach (var root in roots)
        {
            var direct = Path.Combine(root, name);
            if (Directory.Exists(direct)) return direct;
        }
        foreach (var root in roots)
            foreach (var dir in SubfoldersOf(root))
                if (Path.GetFileName(dir).Equals(name, StringComparison.OrdinalIgnoreCase)) return dir;
        // The same name written differently: "Super Chest Mod" is the folder super-chest-mod.
        foreach (var root in roots)
            foreach (var dir in SubfoldersOf(root))
                if (SpokenNames.SameName(Path.GetFileName(dir), name)) return dir;
        return null;
    }

    /// <summary>The item is the name the owner said: the full name, the name without its extension, or the same title.</summary>
    internal static bool NamedAs(string path, string name)
    {
        var full = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(path);
        return full.Equals(name, StringComparison.OrdinalIgnoreCase) || stem.Equals(name, StringComparison.OrdinalIgnoreCase)
            || GameItems.SameTitle(stem, name) || SpokenNames.SameName(stem, name);
    }

    /// <summary>What's in a folder: its items, and the files one folder further down (a game kept in a subfolder). Never deeper.</summary>
    private static List<(string Path, bool IsFolder, bool Deep)> ItemsIn(string folder)
    {
        var items = EntriesOf(folder).Select(e => (Path: e, IsFolder: Directory.Exists(e), Deep: false)).ToList();
        foreach (var dir in SubfoldersOf(folder))
            items.AddRange(EntriesOf(dir).Where(e => !Directory.Exists(e)).Select(e => (Path: e, IsFolder: false, Deep: true)));
        return items;
    }

    /// <summary>The items that are games: named after an installed game, or a Steam or Epic launch link. Subfolders are never games unless named so.</summary>
    private static List<(string Path, bool IsFolder)> GameItemsIn(List<(string Path, bool IsFolder, bool Deep)> items, IReadOnlyList<InstalledGame> games)
    {
        var lnks = items.Where(i => !i.IsFolder && Path.GetExtension(i.Path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Path).ToList();
        var targets = ShortcutTexts(lnks);
        var found = new List<(string Path, bool IsFolder)>();
        foreach (var item in items)
        {
            var linkText = item.IsFolder ? null : targets.GetValueOrDefault(item.Path) ?? ReadLinkFile(item.Path);
            if (GameItems.IsGame(Path.GetFileName(item.Path), item.IsFolder, games, linkText)) found.Add((item.Path, item.IsFolder));
        }
        return found;
    }

    /// <summary>A .url shortcut's text, where its Steam or Epic link is. Null for anything else, or a file too big to be one.</summary>
    private static string? ReadLinkFile(string path)
    {
        if (!Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return new FileInfo(path).Length <= 64 * 1024 ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Each .lnk's target and arguments (Steam's launch link is in the arguments), read through the Windows Script Host
    /// on one STA thread. A shortcut that can't be read is left out.
    /// </summary>
    private static Dictionary<string, string> ShortcutTexts(IReadOnlyList<string> lnks)
    {
        if (lnks.Count == 0) return new Dictionary<string, string>();
        return OnStaThread(() =>
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object? shell = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type is null) return texts;
                shell = Activator.CreateInstance(type);
                foreach (var lnk in lnks)
                {
                    object? shortcut = null;
                    try
                    {
                        shortcut = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [lnk]);
                        if (shortcut is null) continue;
                        var target = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string ?? "";
                        var args = shortcut.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null) as string ?? "";
                        texts[lnk] = $"{target} {args}".Trim();
                    }
                    catch (Exception e) when (e is COMException or TargetInvocationException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                    {
                        // This shortcut can't be read: it's judged by its name alone.
                    }
                    finally
                    {
                        if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
                    }
                }
            }
            catch (Exception e) when (e is COMException or TargetInvocationException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or InvalidComObjectException)
            {
                // The Windows Script Host isn't available: shortcuts are judged by their names alone.
            }
            finally
            {
                if (shell is not null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
            return texts;
        }, new Dictionary<string, string>());
    }

    /// <summary>Runs work on a single-threaded-apartment thread (the Windows Script Host needs one) and waits for it. The fallback when it doesn't finish.</summary>
    private static T OnStaThread<T>(Func<T> work, T fallback)
    {
        var result = fallback;
        Exception? failure = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(6))) return fallback;
        return failure is null ? result : fallback;
    }

    /// <summary>The subfolders of a folder (hidden and system ones left out). None when it can't be read.</summary>
    private static IEnumerable<string> SubfoldersOf(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder).Where(d => !IsHiddenOrSystem(d)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The items directly in a folder (hidden, system and desktop.ini left out). None when it can't be read.</summary>
    private static IEnumerable<string> EntriesOf(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder)
                .Where(e => !IsHiddenOrSystem(e) && !Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsHiddenOrSystem(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
