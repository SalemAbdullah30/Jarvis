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
    /// <summary>Kept, but it doesn't come until he resumes it.</summary>
    public bool Paused { get; set; }
    /// <summary>Told only when something is wrong, and once more when it's fine again; every run is in the history.</summary>
    public bool OnlyProblems { get; set; }
    /// <summary>He has been told about the trouble it found, so not at every run.</summary>
    public bool Told { get; set; }
    public WatchRule? Rule { get; set; }
    public DateTime? LastRun { get; set; }
    public bool? LastOk { get; set; }
    public const string Remind = "remind", Do = "do", Timer = "timer", Watch = "watch";

    /// <summary>Comes back by itself: what he calls an automation.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Automatic => Kind == Watch || Every is not null;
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
        public DateTime Day { get; set; }
        public int SentToday { get; set; }
    }

    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly State _state = new();

    public Agenda(string? file = null)
    {
        _file = file;
        _state = Stored.Read<State>(file) ?? _state;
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

    public AgendaItem? Find(string id) { lock (_lock) return _state.Items.Find(i => i.Id == id); }

    public AgendaItem Watch(WatchRule rule)
    {
        var item = new AgendaItem { Id = Guid.NewGuid().ToString("N")[..8], Kind = AgendaItem.Watch, Text = "alert", Due = DateTime.MaxValue, Rule = rule };
        lock (_lock) { _state.Items.Add(item); Save(); }
        return item;
    }

    public bool Edit(string id, Action<AgendaItem> change) { lock (_lock) { if (_state.Items.Find(i => i.Id == id) is not { } item) return false; change(item); Save(); return true; } }

    /// <summary>Paused, or going again from its next time on: what it missed meanwhile isn't made up for.</summary>
    public bool Pause(string id, bool paused, DateTime now) => Edit(id, i =>
    {
        i.Paused = paused;
        i.Told = false;
        if (!paused && i.Every is { } every && i.Due <= now) i.Due = every.Next(i.Due, now);
    });

    /// <summary>His clock was set to another time zone: what runs by the length of time goes on as it was, what's set for an hour of the day stays at it.</summary>
    public void Shift(TimeSpan by)
    {
        lock (_lock)
        {
            foreach (var i in _state.Items.Where(i => i.Kind == AgendaItem.Timer || i.Every is { Minutes: > 0 })) i.Due += by;
            Save();
        }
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

    /// <summary>Something scheduled that was skipped because the server was off at its time; wired up by the server, for the history.</summary>
    public Action<AgendaItem>? Missed { get; set; }

    /// <summary>
    /// What has come due. Repeating ones move on to their next time. A request missed by more than 15 minutes (server off) isn't carried out late; a
    /// briefing still is within three hours, and a reminder still is told.
    /// </summary>
    public IReadOnlyList<(AgendaItem Item, TimeSpan Late)> TakeDue(DateTime now)
    {
        lock (_lock)
        {
            var due = _state.Items.Where(i => i.Due <= now && !i.Paused).OrderBy(i => i.Due).ToList();
            if (due.Count == 0) return [];
            var tell = new List<(AgendaItem, TimeSpan)>();
            var skipped = new List<AgendaItem>();
            foreach (var i in due)
            {
                var late = now - i.Due;
                if (late <= (i.Kind == AgendaItem.Do ? i.Text is DayBrief.MorningRequest or DayBrief.EveningRequest or DayBrief.WeeklyRequest ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(15) : i.Every is null ? TimeSpan.FromDays(2) : TimeSpan.FromHours(3)))
                    tell.Add((new AgendaItem { Id = i.Id, Kind = i.Kind, Text = i.Text, Due = i.Due, Every = i.Every, OnlyProblems = i.OnlyProblems }, late));
                // What comes several times a day is simply done the next time.
                else if (i is { Kind: AgendaItem.Do, Every: not { Minutes: > 0 } }) skipped.Add(new AgendaItem { Id = i.Id, Kind = i.Kind, Text = i.Text, Due = i.Due, Every = i.Every });
                if (i.Every is null) _state.Items.Remove(i); else i.Due = i.Every.Next(i.Due, now);
            }
            Save();
            foreach (var i in skipped) Missed?.Invoke(i);
            return tell;
        }
    }

    public bool WasTold(string what, TimeSpan within, DateTime now) { lock (_lock) return _state.Told.TryGetValue(what, out var at) && now - at < within && now >= at; }

    /// <summary>One more notification he didn't ask for today; false when that's enough for one day.</summary>
    public bool Another(int most, DateTime now)
    {
        lock (_lock)
        {
            if (_state.Day != now.Date) (_state.Day, _state.SentToday) = (now.Date, 0);
            if (_state.SentToday >= most) return false;
            _state.SentToday++;
            Save();
            return true;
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
        Stored.Write(_file, _state);
    }
}
