namespace Jarvis.Core.Assistant;

public sealed class SubTask
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>Something he has to do. It stays until he says it's done or takes it off.</summary>
public sealed class TaskItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>1 high, 0 normal, -1 low.</summary>
    public int Priority { get; set; }
    public DateTime? Due { get; set; }
    /// <summary>He named a time of day; otherwise the whole of that day counts.</summary>
    public bool AtTime { get; set; }
    public Repeat? Every { get; set; }
    public List<SubTask> Steps { get; set; } = [];
    public DateTime Created { get; set; }
    public DateTime? Done { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? Deadline => Due is not { } d ? null : AtTime ? d : d.Date.AddDays(1).AddSeconds(-1);
    public bool Overdue(DateTime now) => Done is null && Deadline is { } d && d < now;
    public bool DueOn(DateTime day) => Done is null && Due?.Date == day.Date;
}

public sealed record Finished(string Title, DateTime At);

/// <summary>His tasks, in data/tasks.json. Safe from any thread. Finished ones are kept for 90 days, for the summaries.</summary>
public sealed class TaskBook
{
    private sealed class State { public List<TaskItem> Items { get; set; } = []; public List<Finished> Finished { get; set; } = []; }

    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly State _state;

    public TaskBook(string? file = null) => (_file, _state) = (file, Stored.Read<State>(file) ?? new());

    private static int Rank(TaskItem t, DateTime now) => t.Overdue(now) ? 0 : t.DueOn(now) ? 1 : t.Priority > 0 ? 2 : t.Due is not null ? 3 : t.Priority < 0 ? 5 : 4;

    /// <summary>What's open: overdue first, then today, high priority, the rest by date.</summary>
    public IReadOnlyList<TaskItem> Open(DateTime now) { lock (_lock) return _state.Items.Where(t => t.Done is null).OrderBy(t => Rank(t, now)).ThenBy(t => t.Deadline ?? DateTime.MaxValue).ThenByDescending(t => t.Priority).ThenBy(t => t.Created).ToList(); }
    public TaskItem? Find(string id) { lock (_lock) return _state.Items.Find(t => t.Id == id); }
    public IReadOnlyList<Finished> DoneSince(DateTime from) { lock (_lock) return _state.Finished.Where(f => f.At >= from).OrderBy(f => f.At).ToList(); }
    public IReadOnlyList<TaskItem> LatelyDone { get { lock (_lock) return _state.Items.Where(t => t.Done is not null).OrderByDescending(t => t.Done).Take(20).ToList(); } }

    public TaskItem Add(TaskItem t)
    {
        t.Id = Guid.NewGuid().ToString("N")[..8];
        lock (_lock) { _state.Items.Add(t); Save(); }
        return t;
    }

    public bool Edit(string id, Action<TaskItem> change)
    {
        lock (_lock)
        {
            if (_state.Items.Find(t => t.Id == id) is not { } t) return false;
            change(t);
            Save();
            return true;
        }
    }

    public bool Remove(string id) { lock (_lock) { var gone = _state.Items.RemoveAll(t => t.Id == id) > 0; if (gone) Save(); return gone; } }
    public int Clear() { lock (_lock) { var n = _state.Items.RemoveAll(t => t.Done is null); Save(); return n; } }

    /// <summary>Done. One that repeats moves to its next time with its steps open again.</summary>
    public bool Complete(string id, DateTime now)
    {
        lock (_lock)
        {
            if (_state.Items.Find(t => t.Id == id && t.Done is null) is not { } t) return false;
            _state.Finished.Add(new(t.Title, now));
            if (t.Every is { } every)
            {
                var due = t.Due ?? now;
                t.Due = every.Next(due, t.Deadline > now ? t.Deadline.Value : now);
                foreach (var s in t.Steps) s.Done = false;
            }
            else t.Done = now;
            _state.Finished.RemoveAll(f => now - f.At > TimeSpan.FromDays(90));
            _state.Items.RemoveAll(x => now - x.Done > TimeSpan.FromDays(90));
            Save();
            return true;
        }
    }

    public bool Reopen(string id)
    {
        lock (_lock)
        {
            if (_state.Items.Find(t => t.Id == id && t.Done is not null) is not { } t) return false;
            if (_state.Finished.FindLastIndex(f => f.Title == t.Title) is >= 0 and var i) _state.Finished.RemoveAt(i);
            t.Done = null;
            Save();
            return true;
        }
    }

    private void Save() => Stored.Write(_file, _state);
}
