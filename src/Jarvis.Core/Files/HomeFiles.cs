using System.Text.RegularExpressions;

namespace Jarvis.Core.Files;

public enum FileVerb { OpenFolder, OpenFile, List, Find, CreateFolder, Move, Copy, Rename, Trash, Restore }

/// <param name="Name">The file or folder he named. For <see cref="FileVerb.Restore"/> and taking back a move, its path under the home folder.</param>
/// <param name="Place">The folder it's in ("downloads"), or empty: wherever it is.</param>
/// <param name="To">Where it goes, or its new name.</param>
public sealed record FileOrder(FileVerb Verb, string Name = "", string Place = "", string To = "");

/// <param name="From">What it was done to, and <paramref name="To"/> where it is now: paths under the home folder, for undo.</param>
public sealed record FileOutcome(bool Ok, string Say, string From = "", string To = "", string Open = "");

/// <summary>File orders, said plainly: "open my downloads folder", "find the file budget", "move report.pdf to documents", "delete the folder old games".</summary>
public static partial class FileOrders
{
    public static FileOrder? Parse(string request)
    {
        var t = Regex.Replace(request.Trim().TrimEnd('.', '?', '!'), @"\s+", " ");
        t = Courtesy().Replace(t, "");
        t = Regex.Replace(t, @"(?:,?\s+(?:please|for me|now|thanks))+$", "", RegexOptions.IgnoreCase);
        Match m;
        if ((m = Listing().Match(t)).Success) return new(FileVerb.List, Place: m.Groups["place"].Value.ToLowerInvariant());
        if ((m = Creating().Match(t)).Success) return new(FileVerb.CreateFolder, Clean(m.Groups["name"].Value), m.Groups["place"].Value.ToLowerInvariant());
        if ((m = Renaming().Match(t)).Success && (FileWord().IsMatch(t) || Dotted().IsMatch(m.Groups["name"].Value))) return new(FileVerb.Rename, Clean(m.Groups["name"].Value), "", Clean(m.Groups["to"].Value));
        if ((m = Moving().Match(t)).Success && (FileWord().IsMatch(m.Groups["name"].Value + " " + m.Groups["kind"].Value) || Dotted().IsMatch(m.Groups["name"].Value)))
            return new(m.Groups["verb"].Value.StartsWith("copy", StringComparison.OrdinalIgnoreCase) ? FileVerb.Copy : FileVerb.Move, Clean(m.Groups["name"].Value), m.Groups["place"].Value.ToLowerInvariant(), Clean(m.Groups["to"].Value));
        if ((m = Deleting().Match(t)).Success && (FileWord().IsMatch(m.Groups["name"].Value + " " + m.Groups["kind"].Value) || Dotted().IsMatch(m.Groups["name"].Value)))
            return new(FileVerb.Trash, Clean(m.Groups["name"].Value), m.Groups["place"].Value.ToLowerInvariant());
        if ((m = Finding().Match(t)).Success) return new(FileVerb.Find, Clean(m.Groups["name"].Value));
        if ((m = OpeningPlace().Match(t)).Success) return new(FileVerb.OpenFolder, Place: m.Groups["place"].Value.ToLowerInvariant());
        if ((m = OpeningFolder().Match(t)).Success && Clean(m.Groups["name"].Value) is { Length: > 0 } folder && folder is not ("new" or "home")) return new(FileVerb.OpenFolder, folder);
        if ((m = OpeningFile().Match(t)).Success) return new(FileVerb.OpenFile, Clean(m.Groups["name"].Value));
        return null;
    }

    private static string Clean(string name) => SpokenNames.Clean(name);

    private const string Places = @"(?<place>desktop|documents|downloads|music|pictures|videos|home)";
    [GeneratedRegex(@"^(?:(?:hey|ok|okay|please|jarvis|can you|could you|would you|will you)[\s,]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Courtesy();
    [GeneratedRegex(@"^(?:what(?:'s| is| files are)|list(?: the files)?|show me what(?:'s| is))\s+(?:in|on)\s+(?:my |the )?" + Places + @"(?:\s+folder)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Listing();
    [GeneratedRegex(@"^(?:create|make|add)\s+(?:me\s+)?(?:a\s+)?(?:new\s+)?folder\s+(?:called|named)\s+(?<name>.+?)(?:\s+(?:on|in)\s+(?:my |the )?" + Places + @"(?:\s+folder)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Creating();
    [GeneratedRegex(@"^rename\s+(?<name>.+?)\s+(?:to|as)\s+(?<to>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Renaming();
    [GeneratedRegex(@"^(?<verb>move|copy|put)\s+(?:the\s+|my\s+)?(?:(?<kind>file|folder|document)\b)?\s*(?<name>.+?)(?:\s+from\s+(?:my |the )?" + Places + @")?\s+(?:to|into|in|onto|on)\s+(?:my |the )?(?<to>.+?)(?:\s+folder)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Moving();
    [GeneratedRegex(@"^(?:delete|trash|remove|throw away|bin)\s+(?:the\s+|my\s+)?(?:(?<kind>file|folder|document)\b)?\s*(?<name>.+?)(?:\s+(?:from|in|on)\s+(?:my |the )?" + Places + @"(?:\s+folder)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Deleting();
    [GeneratedRegex(@"^(?:find|where(?:'s| is)|look for|search for|locate)\s+(?:me\s+)?(?:the |my |a )?(?:file|folder|document)\s+(?:called\s+|named\s+)?(?<name>.+)$|^(?:find|where(?:'s| is)|look for|locate)\s+(?:the |my )?(?<name>.+?)\s+(?:file|folder|document)$|^(?:find|where(?:'s| is)|locate)\s+(?<name>[\w -]+\.\w{2,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex Finding();
    [GeneratedRegex(@"^(?:open|show|go to|show me)\s+(?:my |the )?(?:(?<place>downloads|documents)(?:\s+folder)?|" + Places + @"\s+folder)$", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningPlace();
    [GeneratedRegex(@"^open\s+(?:the |my )?(?:folder\s+(?:called\s+|named\s+)?(?<name>.+)|(?<name>.+?)\s+folder)$", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningFolder();
    [GeneratedRegex(@"^open\s+(?:the |my )?(?:(?:file|document)\s+(?:called\s+|named\s+)?(?<name>.+)|(?<name>[\w -]+\.(?:pdf|txt|md|docx?|xlsx?|pptx?|csv|png|jpe?g|mp[34]|mkv|odt|ods|zip)))$", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningFile();
    [GeneratedRegex(@"\b(?:file|folder|document)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FileWord();
    [GeneratedRegex(@"\.\w{2,5}$")]
    private static partial Regex Dotted();
}

/// <summary>
/// Carries file orders out, as the person signed in, inside their home folder only: never a hidden file or folder, never keys or
/// passwords, never over something that's already there, and "delete" is the trash. Runs in the device agent; what it needs of the system comes in.
/// </summary>
public sealed class HomeFiles(string home, Func<string, Task<bool>> trash, Func<string, Task<bool>> untrash)
{
    private const int MostSeen = 30_000;
    private static readonly string[] Folders = ["Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos"];
    private readonly string _home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));

    public async Task<FileOutcome> DoAsync(FileOrder o, CancellationToken ct)
    {
        try
        {
            switch (o.Verb)
            {
                case FileVerb.OpenFolder when o.Name.Length == 0:
                    return PlaceOf(o.Place) is { } p && Directory.Exists(p) ? new(true, $"Opening {Said(p)}.", Open: p) : new(false, $"There's no {o.Place} folder.");
                case FileVerb.List:
                    if (PlaceOf(o.Place) is not { } dir || !Directory.Exists(dir)) return new(false, $"There's no {o.Place} folder.");
                    var names = new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(f => !f.Name.StartsWith('.')).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.Name).ToList();
                    return new(true, names.Count == 0 ? $"{Said(dir)} is empty." : $"{names.Count} {(names.Count == 1 ? "thing" : "things")} in {Said(dir)}. {(names.Count > 6 ? "The newest: " : "")}{string.Join(", ", names.Take(6))}.");
                case FileVerb.CreateFolder:
                    if (BadName(o.Name) is { } bad) return new(false, bad);
                    var made = Path.Combine(PlaceOf(o.Place.Length == 0 ? "documents" : o.Place)!, o.Name);
                    if (Path.Exists(made)) return new(false, $"There's already something called {o.Name} in {Said(Path.GetDirectoryName(made)!)}.");
                    Directory.CreateDirectory(made);
                    return Directory.Exists(made) ? new(true, $"Made the folder {o.Name} in {Said(Path.GetDirectoryName(made)!)}.", To: Rel(made)) : new(false, "The folder didn't appear.");
                case FileVerb.Restore:
                    var was = Path.GetFullPath(Path.Combine(_home, o.Name));
                    if (Refused(was) is { } no) return new(false, no);
                    return await untrash(was).ConfigureAwait(false) && Path.Exists(was) ? new(true, $"{Path.GetFileName(was)} is back in {Said(Path.GetDirectoryName(was)!)}.") : new(false, "I couldn't get it back out of the trash.");
            }

            var found = Find(o.Name, o.Place, o.Verb == FileVerb.OpenFolder, ct);
            if (o.Verb == FileVerb.Find)
                return found.Count == 0 ? new(false, $"I can't find anything called {o.Name} in your folders.")
                    : new(true, found.Count == 1 ? $"{Path.GetFileName(found[0])} is in {Said(Path.GetDirectoryName(found[0])!)}." : $"I found {found.Count}: {string.Join("; ", found.Take(5).Select(f => $"{Path.GetFileName(f)} in {Said(Path.GetDirectoryName(f)!)}"))}.");
            if (found.Count == 0) return new(false, $"I can't find anything called {o.Name}{(o.Place.Length > 0 ? $" in {o.Place}" : " in your folders")}.");
            if (found.Count > 1 && o.Verb is not (FileVerb.OpenFolder or FileVerb.OpenFile))
                return new(false, $"There are {found.Count} of those: {string.Join("; ", found.Take(4).Select(Rel))}. Say which folder it's in.");
            var it = found[0];
            if (Refused(it) is { } refused) return new(false, refused);
            var name = Path.GetFileName(it);
            switch (o.Verb)
            {
                case FileVerb.OpenFolder or FileVerb.OpenFile:
                    return new(true, $"Opening {name}.", Rel(it), Open: it);
                case FileVerb.Trash:
                    return await trash(it).ConfigureAwait(false) && !Path.Exists(it) ? new(true, $"{name} is in the trash.", Rel(it)) : new(false, $"I couldn't move {name} to the trash.");
                case FileVerb.Rename:
                    // "rename budget.txt to plan" keeps the .txt.
                    var fresh = Path.HasExtension(o.To) || Directory.Exists(it) ? o.To : o.To + Path.GetExtension(it);
                    return BadName(fresh) is { } wrong ? new(false, wrong) : Put(it, Path.Combine(Path.GetDirectoryName(it)!, fresh), false, $"{name} is called {fresh} now.");
                default:
                    var into = PlaceOf(o.To) ?? Find(o.To, "", true, ct).FirstOrDefault();
                    if (into is null || !Directory.Exists(into)) return new(false, $"I can't find a folder called {o.To}.");
                    if (Refused(into) is { } shut && into != _home) return new(false, shut);
                    return Put(it, Path.Combine(into, name), o.Verb == FileVerb.Copy, $"{name} is {(o.Verb == FileVerb.Copy ? "copied to" : "in")} {Said(into)}{(o.Verb == FileVerb.Copy ? "" : " now")}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(false, $"That didn't work: {ex.Message.TrimEnd('.')}.");
        }
    }

    /// <summary>Takes a move or a rename back: exact paths under the home folder, as they were remembered.</summary>
    public FileOutcome MoveBack(string now, string was)
    {
        var (a, b) = (Path.GetFullPath(Path.Combine(_home, now)), Path.GetFullPath(Path.Combine(_home, was)));
        if ((Refused(a) ?? Refused(b)) is { } no) return new(false, no);
        if (!Path.Exists(a)) return new(false, $"{Path.GetFileName(a)} isn't there any more.");
        try { return Put(a, b, false, $"{Path.GetFileName(b)} is back in {Said(Path.GetDirectoryName(b)!)}."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"That didn't work: {ex.Message.TrimEnd('.')}."); }
    }

    private FileOutcome Put(string from, string to, bool copy, string done)
    {
        if (Path.Exists(to)) return new(false, $"There's already something called {Path.GetFileName(to)} there, so I left it.");
        if (to.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return new(false, "A folder can't go inside itself.");
        if (copy && Directory.Exists(from)) return new(false, "I only copy files, not whole folders.");
        if (copy) File.Copy(from, to); else if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
        return Path.Exists(to) && (copy || !Path.Exists(from)) ? new(true, done, Rel(from), Rel(to)) : new(false, "It didn't end up where it should. Have a look, please.");
    }

    private string? PlaceOf(string spoken) => spoken.Trim().ToLowerInvariant() is var s && s is "home" ? _home : Folders.FirstOrDefault(f => f.Equals(s, StringComparison.OrdinalIgnoreCase)) is { } f ? Path.Combine(_home, f) : null;
    private string Rel(string path) => Path.GetRelativePath(_home, path);
    private string Said(string folder) => folder == _home ? "your home folder" : Rel(folder).Replace('/', ' ').Trim() is var r && r.Contains(' ') ? Rel(folder) : r;

    private static string? BadName(string name) =>
        name.Length is 0 or > 120 || name.Contains('/') || name.Contains('\0') || name.StartsWith('.') ? "That isn't a name I can use for a file or folder." : null;

    /// <summary>Why this path is left alone, or null. Links are followed first, so one can't lead outside.</summary>
    private string? Refused(string path)
    {
        var real = path;
        for (var at = path; at is not null && at.Length > _home.Length; at = Path.GetDirectoryName(at))
            if (new FileInfo(at).LinkTarget is not null) return $"{Path.GetFileName(at)} is a link, so I left it alone.";
        if (!real.StartsWith(_home + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return "I only touch files in your home folder.";
        var rel = Rel(real);
        if (rel.Split('/').Any(p => p.StartsWith('.'))) return "I leave hidden files and folders alone.";
        if (rel.Split('/')[0] == "snap" || Folders.Contains(rel)) return $"{rel} is one of the system's own folders, so I left it alone.";
        return ProtectedPaths.SecretReason("\\" + rel.Replace('/', '\\')) is { } secret ? $"I left it alone: {secret}" : null;
    }

    /// <summary>By name, with or without its ending, in his folders (the exact name before one that only contains it); never hidden ones.</summary>
    private List<string> Find(string name, string place, bool folders, CancellationToken ct)
    {
        if (AlnumOf(name).Length < 2) return [];
        var exact = new List<string>();
        var near = new List<string>();
        var seen = 0;
        var queue = new Queue<(string Dir, int Depth)>();
        foreach (var start in place.Length > 0 && PlaceOf(place) is { } p ? [p] : Folders.Select(f => Path.Combine(_home, f)).Append(_home)) queue.Enqueue((start, start == _home ? 5 : 0));
        while (queue.Count > 0 && seen < MostSeen)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            if (!Directory.Exists(dir)) continue;
            IEnumerable<FileSystemInfo> items;
            try { items = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in items)
            {
                seen++;
                if (f.Name.StartsWith('.') || f.LinkTarget is not null) continue;
                var isDir = f is DirectoryInfo;
                if (isDir && depth < 4 && f.Name is not ("node_modules" or "snap")) queue.Enqueue((f.FullName, depth + 1));
                if (folders && !isDir || dir == _home && Folders.Contains(f.Name)) continue;
                if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || SpokenNames.SameName(f.Name, name) || !isDir && SpokenNames.SameName(Path.GetFileNameWithoutExtension(f.Name), name)) exact.Add(f.FullName);
                else if (AlnumOf(name).Length >= 3 && AlnumOf(f.Name).Contains(AlnumOf(name), StringComparison.Ordinal)) near.Add(f.FullName);
            }
        }
        return exact.Count > 0 ? exact : near;
    }

    private static string AlnumOf(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
