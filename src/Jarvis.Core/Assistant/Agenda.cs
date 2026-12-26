using System.Text.Encodings.Web;
using System.Text.Json;

namespace Jarvis.Core.Assistant;

/// <summary>Something to come. "remind": he's told Text. "do": Text is a request, carried out as if he said it then.</summary>
public sealed class AgendaItem
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = Remind;
    public string Text { get; set; } = "";
    /// <summary>His own clock: a move to another time zone keeps 8 o'clock at 8 o'clock.</summary>
    public DateTime Due { get; set; }
    public Repeat? Every { get; set; }
    public const string Remind = "remind", Do = "do", Timer = "timer";
}

/// <summary>Reminders, timers and scheduled requests, in data/agenda.json. Safe from any thread. Nothing is lost by a restart.</summary>
public sealed class Agenda
{
    private sealed class State
    {
        public List<AgendaItem> Items { get; set; } = [];
        public bool Aloud { get; set; } = true;
        public bool Proactive { get; set; } = true;
        public string City { get; set; } = "";
        public Dictionary<string, DateTime> Told { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly State _state = new();

    public Agenda(string? file = null)
    {
        _file = file;
        if (file is null || !File.Exists(file)) return;
        try { _state = JsonSerializer.Deserialize<State>(File.ReadAllText(file), Json) ?? _state; }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // Never write over something that couldn't be read: it may be his only copy.
            try { File.Copy(file, file + ".unreadable", overwrite: true); } catch (IOException) { }
        }
    }

    public IReadOnlyList<AgendaItem> Items { get { lock (_lock) return _state.Items.OrderBy(i => i.Due).ToList(); } }
    /// <summary>Whether reminders are also said in the room.</summary>
    public bool Aloud { get { lock (_lock) return _state.Aloud; } set { lock (_lock) { _state.Aloud = value; Save(); } } }
    /// <summary>Whether he speaks up by himself (weather warnings, suggestions, maintenance). Reminders always come.</summary>
    public bool Proactive { get { lock (_lock) return _state.Proactive; } set { lock (_lock) { _state.Proactive = value; Save(); } } }
    public string City { get { lock (_lock) return _state.City; } set { lock (_lock) { _state.City = value; Save(); } } }

    public AgendaItem Add(string kind, string text, DateTime due, Repeat? every = null)
    {
        var item = new AgendaItem { Id = Guid.NewGuid().ToString("N")[..8], Kind = kind, Text = text.Trim(), Due = due, Every = every };
        lock (_lock) { _state.Items.Add(item); Save(); }
        return item;
    }

    public bool Remove(string id) { lock (_lock) { var gone = _state.Items.RemoveAll(i => i.Id == id) > 0; if (gone) Save(); return gone; } }

    public bool Move(string id, DateTime due, Repeat? every)
    {
        lock (_lock)
        {
            if (_state.Items.Find(i => i.Id == id) is not { } item) return false;
            (item.Due, item.Every) = (due, every);
            Save();
            return true;
        }
    }

    /// <summary>What has come due. Repeating ones move on to their next time. A request missed by more than 15 minutes (server off) isn't carried out late; a reminder still is told.</summary>
    public IReadOnlyList<(AgendaItem Item, TimeSpan Late)> TakeDue(DateTime now)
    {
        lock (_lock)
        {
            var due = _state.Items.Where(i => i.Due <= now).OrderBy(i => i.Due).ToList();
            if (due.Count == 0) return [];
            var tell = new List<(AgendaItem, TimeSpan)>();
            foreach (var i in due)
            {
                var late = now - i.Due;
                if (late <= (i.Kind == AgendaItem.Do ? TimeSpan.FromMinutes(15) : i.Every is null ? TimeSpan.FromDays(2) : TimeSpan.FromHours(3)))
                    tell.Add((new AgendaItem { Id = i.Id, Kind = i.Kind, Text = i.Text, Due = i.Due, Every = i.Every }, late));
                if (i.Every is null) _state.Items.Remove(i); else i.Due = i.Every.Next(i.Due, now);
            }
            Save();
            return tell;
        }
    }

    /// <summary>True the first time in <paramref name="within"/>: so the same advice isn't given every day.</summary>
    public bool FirstIn(string what, TimeSpan within, DateTime now)
    {
        lock (_lock)
        {
            if (_state.Told.TryGetValue(what, out var at) && now - at < within && now >= at) return false;
            _state.Told[what] = now;
            foreach (var old in _state.Told.Where(t => now - t.Value > TimeSpan.FromDays(60)).Select(t => t.Key).ToList()) _state.Told.Remove(old);
            Save();
            return true;
        }
    }

    private void Save()
    {
        if (_file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_state, Json));
        File.Move(_file + ".tmp", _file, overwrite: true);
    }
}
