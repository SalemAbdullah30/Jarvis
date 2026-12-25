using System.Text.Json;
using System.Text.Json.Serialization;
using Jarvis.Core.Chat;

namespace Jarvis.Core.Server;

/// <summary>
/// One thing JARVIS did (or tried): when, what, to which window, and how things were before, so "it", "undo that" and "do it
/// again" have something real to stand on. <see cref="Ok"/> is only true once the desktop was seen to have changed.
/// </summary>
public sealed record ActionRecord(DateTime At, string Kind, string Request, bool Ok, string Result)
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>"server" (this Ubuntu desktop) or "pc" (the Windows PC).</summary>
    public string Device { get; init; } = "server";
    /// <summary>For something done on a machine (Control): what, and to which container, service or app.</summary>
    public string Verb { get; init; } = "";
    public string TargetKind { get; init; } = "";
    public string Target { get; init; } = "";
    public string App { get; init; } = "";
    public string AppId { get; init; } = "";
    public string WindowId { get; init; } = "";
    public WindowInfo? Before { get; init; }
    /// <summary>Done together ("minimize both", "side by side"): "them" means all of these, and undo takes them all back.</summary>
    public string Group { get; init; } = "";
    public string FrontBefore { get; init; } = "";
    public int? VolumeBefore { get; init; }
    public bool? MutedBefore { get; init; }
    public string FactId { get; init; } = "";
    public string FactBefore { get; init; } = "";
    /// <summary>Taken back, or nothing had changed: "undo" goes past it.</summary>
    public bool Undone { get; init; }
    /// <summary>For an undo: the action it took back.</summary>
    public string UndoOf { get; init; } = "";
    /// <summary>What it needs to be done again. Typed text and commands stay in memory only, never on disk.</summary>
    [JsonIgnore] public string Value { get; init; } = "";

    [JsonIgnore] public DesktopKind? Desktop => Enum.TryParse<DesktopKind>(Kind, out var k) ? k : null;
}

/// <summary>The last things JARVIS did, newest last: 40 at most, kept in data/actions.json across restarts.</summary>
public sealed class ActionMemory
{
    public const int Max = 40;
    public const string Remembered = "Remember", Command = "Command", OnPc = "Pc";
    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly List<ActionRecord> _all = [];

    public ActionMemory(string? file = null)
    {
        _file = file;
        try
        {
            if (file is not null && File.Exists(file)) _all = JsonSerializer.Deserialize<List<ActionRecord>>(File.ReadAllText(file)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _all = [];
        }
    }

    public IReadOnlyList<ActionRecord> All() { lock (_lock) return _all.ToList(); }
    public ActionRecord? Last { get { lock (_lock) return _all.LastOrDefault(); } }
    public ActionRecord? Find(string id) { lock (_lock) return _all.FirstOrDefault(a => a.Id == id); }

    public void Add(ActionRecord action)
    {
        if (LongTermMemory.HasSecret(action.Request) || LongTermMemory.HasSecret(action.Result)) action = action with { Request = "(private)", Result = action.Ok ? "Done." : "Failed." };
        lock (_lock)
        {
            _all.Add(action);
            while (_all.Count > Max) _all.RemoveAt(0);
            Save();
        }
    }

    public void MarkUndone(string id, bool undone = true)
    {
        lock (_lock)
        {
            var i = _all.FindIndex(a => a.Id == id);
            if (i < 0) return;
            _all[i] = _all[i] with { Undone = undone };
            Save();
        }
    }

    /// <summary>The apps and windows he and JARVIS were just dealing with, most recent first, each once.</summary>
    public IReadOnlyList<ActionRecord> Subjects(DateTime now, TimeSpan within)
    {
        lock (_lock)
            return _all.Where(a => a.App.Length > 0 && a.Device == "server" && now - a.At <= within).Reverse()
                .DistinctBy(a => a.AppId.Length > 0 ? a.AppId : a.App).ToList();
    }

    /// <summary>For the model: the last few things done, with their real results.</summary>
    public string? Note(DateTime now)
    {
        List<ActionRecord> recent;
        lock (_lock) recent = _all.Where(a => now - a.At < TimeSpan.FromMinutes(30)).TakeLast(4).ToList();
        return recent.Count == 0 ? null
            : "What you did last (real results): " + string.Join("; ", recent.Select(a => $"{a.At:HH:mm} {Describe(a)}: {(a.Ok ? "worked" : "failed")}")) + ".";
    }

    private static string Describe(ActionRecord a) => a.Target.Length > 0 ? $"{a.Verb} {a.TargetKind} {a.Target}" : a.Kind + (a.App.Length > 0 ? " " + a.App : "");

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_all));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
