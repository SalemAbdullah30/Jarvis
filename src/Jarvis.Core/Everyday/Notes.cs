using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Everyday;

/// <summary>
/// Plain Markdown notes in a folder the owner can open himself (Documents\JARVIS Notes by default).
/// "Note that…" goes to Notes.md; "add eggs to my shopping list" goes to Shopping list.md. Every line
/// is saved the moment it's said. JARVIS only adds lines; he never deletes a note.
/// </summary>
public sealed partial class NoteBook(string folder)
{
    public const string Inbox = "Notes";
    public string Folder => folder;

    /// <summary>"my shopping list" → "Shopping list"; "" or "notes" → "Notes".</summary>
    public static string Name(string? spoken)
    {
        var s = Regex.Replace((spoken ?? "").Trim(), @"^(?:my|the|a)\s+", "", RegexOptions.IgnoreCase).Trim().TrimEnd('.');
        s = Regex.Replace(s, @"\.md$", "", RegexOptions.IgnoreCase);
        s = BadChars().Replace(s, "").Trim();
        if (s.Length == 0 || s.Equals("notes", StringComparison.OrdinalIgnoreCase) || s.Equals("note", StringComparison.OrdinalIgnoreCase)) return Inbox;
        if (s.Length > 60) s = s[..60].TrimEnd();
        return char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
    }

    public string PathOf(string? spoken) => Path.Combine(folder, Name(spoken) + ".md");

    /// <summary>Adds one line ("- text" with the time in the inbox). Returns the note's name.</summary>
    public string Add(string text, string? note, DateTime nowLocal)
    {
        var name = Name(note);
        var file = Path.Combine(folder, name + ".md");
        Directory.CreateDirectory(folder);
        var clean = Regex.Replace(text.Trim(), @"\s+", " ");
        if (clean.Length > 0) clean = char.ToUpperInvariant(clean[0]) + clean[1..];
        var line = name == Inbox
            ? $"- {nowLocal.ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture)}: {clean}"
            : $"- {clean}";
        var header = File.Exists(file) ? "" : $"# {name}\n\n";
        File.AppendAllText(file, header + line + "\n");
        return name;
    }

    /// <summary>The note's lines (without the title), newest last. Empty when it doesn't exist.</summary>
    public IReadOnlyList<string> Lines(string? note)
    {
        var file = PathOf(note);
        if (!File.Exists(file)) return [];
        return File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? l[2..] : l).ToList();
    }

    /// <summary>The notes that exist, most recently changed first.</summary>
    public IReadOnlyList<(string Name, DateTime Changed, int Lines)> All()
    {
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).GetFiles("*.md").OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => (Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTime, Lines(Path.GetFileNameWithoutExtension(f.Name)).Count)).ToList();
    }

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1f]")]
    private static partial Regex BadChars();
}
