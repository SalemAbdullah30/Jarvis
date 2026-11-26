using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Schedule;

/// <summary>A reminder that comes back: every day, on weekdays or at weekends, at a clock time.</summary>
public sealed record DailyReminder(string Label, int Hour, int Minute, string Days = "every", string? LastFired = null)
{
    public bool RunsOn(DayOfWeek day) => Days switch
    {
        "weekdays" => day is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        "weekends" => day is DayOfWeek.Saturday or DayOfWeek.Sunday,
        _ => true,
    };

    public string When => $"{(Days == "every" ? "every day" : "on " + Days)} at {Routines.Clock(Hour, Minute)}";
}

/// <summary>
/// Something to keep an eye on. Kind "app" (Target = app name, Limit = GB of memory), "ram" (Limit = percent
/// in use), "disk" (Target = drive letter, Limit = GB free; warns when it drops below).
/// </summary>
public sealed record Watch(string Kind, string? Target, double Limit, string Label)
{
    public string Describe() => Kind switch
    {
        "app" => $"{Target} using more than {Routines.Number(Limit)} GB",
        "ram" => $"memory above {Routines.Number(Limit)} percent",
        _ => $"the {Target} drive below {Routines.Number(Limit)} GB free",
    };
}

/// <summary>
/// Daily reminders, watches and the date of the last morning briefing, in data/routines.json.
/// Safe from any thread. Nothing here touches an app or a file other than its own.
/// </summary>
public sealed class Routines(string file)
{
    private readonly Lock _lock = new();
    private State _state = new();

    private sealed class State
    {
        public List<DailyReminder> Reminders { get; set; } = [];
        public List<Watch> Watches { get; set; } = [];
        public string? LastBriefing { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                _state = File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file), Json) ?? new State() : new State();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _state = new State();
            }
        }
    }

    public IReadOnlyList<DailyReminder> Reminders { get { lock (_lock) return _state.Reminders.ToList(); } }
    public IReadOnlyList<Watch> Watches { get { lock (_lock) return _state.Watches.ToList(); } }

    public DailyReminder AddReminder(string label, int hour, int minute, string days, DateTime nowLocal)
    {
        // Set at 9:05 for 9:00 today: it starts tomorrow, not straight away.
        var today = nowLocal.Date.AddHours(hour).AddMinutes(minute);
        var reminder = new DailyReminder(label.Trim(), hour, minute, days, today <= nowLocal ? Day(nowLocal) : null);
        lock (_lock)
        {
            _state.Reminders.RemoveAll(r => r.Label.Equals(reminder.Label, StringComparison.OrdinalIgnoreCase) && r.Hour == hour && r.Minute == minute);
            _state.Reminders.Add(reminder);
            Save();
        }
        return reminder;
    }

    /// <summary>A new watch replaces one of the same kind and target ("Brave over 4 GB" replaces "Brave over 3 GB").</summary>
    public Watch AddWatch(Watch watch)
    {
        lock (_lock)
        {
            _state.Watches.RemoveAll(w => w.Kind == watch.Kind && string.Equals(w.Target, watch.Target, StringComparison.OrdinalIgnoreCase));
            _state.Watches.Add(watch);
            Save();
        }
        return watch;
    }

    /// <summary>Removes reminders and watches whose label or target contains the words; "all" removes everything.</summary>
    public (IReadOnlyList<DailyReminder> Reminders, IReadOnlyList<Watch> Watches) Remove(string which)
    {
        var key = AppNames.Normalize(which);
        var all = key is "all" or "everything" or "allofthem";
        lock (_lock)
        {
            var reminders = _state.Reminders.Where(r => all || Matches(r.Label, key)).ToList();
            var watches = _state.Watches.Where(w => all || Matches(w.Label, key) || Matches(w.Target ?? "", key) || Matches(w.Kind, key)).ToList();
            foreach (var r in reminders) _state.Reminders.Remove(r);
            foreach (var w in watches) _state.Watches.Remove(w);
            if (reminders.Count + watches.Count > 0) Save();
            return (reminders, watches);
        }
    }

    private static bool Matches(string text, string key) =>
        key.Length > 0 && AppNames.Normalize(text) is var n && n.Length > 0 && (n.Contains(key, StringComparison.Ordinal) || key.Contains(n, StringComparison.Ordinal));

    /// <summary>
    /// Reminders whose time has come today and haven't been said yet (each once a day). A reminder missed
    /// because the PC was off is still said within three hours; after that it waits for tomorrow.
    /// </summary>
    public IReadOnlyList<DailyReminder> TakeDue(DateTime nowLocal)
    {
        var today = Day(nowLocal);
        lock (_lock)
        {
            var due = new List<DailyReminder>();
            var changed = false;
            for (var i = 0; i < _state.Reminders.Count; i++)
            {
                var r = _state.Reminders[i];
                if (r.LastFired == today || !r.RunsOn(nowLocal.DayOfWeek)) continue;
                var at = nowLocal.Date.AddHours(r.Hour).AddMinutes(r.Minute);
                if (nowLocal < at) continue;
                _state.Reminders[i] = r with { LastFired = today };
                changed = true;
                if (nowLocal - at <= TimeSpan.FromHours(3)) due.Add(r);
            }
            if (changed) Save(); // only when a reminder came due (this runs every second)
            return due;
        }
    }

    /// <summary>Daily reminders still to come today, for the briefing.</summary>
    public IReadOnlyList<DailyReminder> LaterToday(DateTime nowLocal)
    {
        lock (_lock)
            return _state.Reminders.Where(r => r.RunsOn(nowLocal.DayOfWeek) && r.LastFired != Day(nowLocal)
                    && nowLocal.Date.AddHours(r.Hour).AddMinutes(r.Minute) >= nowLocal)
                .OrderBy(r => r.Hour * 60 + r.Minute).ToList();
    }

    public bool BriefedToday(DateTime nowLocal)
    {
        lock (_lock) return _state.LastBriefing == Day(nowLocal);
    }

    public void MarkBriefed(DateTime nowLocal)
    {
        lock (_lock)
        {
            _state.LastBriefing = Day(nowLocal);
            Save();
        }
    }

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(_state, Json));
        }
        catch (IOException)
        {
        }
    }

    /// <summary>"9 AM", "6:30 PM".</summary>
    public static string Clock(int hour, int minute)
    {
        var t = new DateTime(2000, 1, 1, hour, minute, 0);
        return t.ToString(minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);
    }

    public static string Number(double n) => n.ToString(n % 1 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture);
}

/// <summary>
/// The words for routines: "remind me every weekday at 8 am to stretch", "warn me if Brave goes over 3 GB",
/// "tell me when my C drive gets below 20 GB free".
/// </summary>
public static partial class RoutineWords
{
    public sealed record DailyRequest(string Time, string Label, string Days);

    public static DailyRequest? Daily(string text)
    {
        var t = Clean(text);
        var m = DailyFirst().Match(t);
        if (!m.Success) m = DailyLast().Match(t);
        if (!m.Success) return null;
        var label = m.Groups["label"].Value.Trim();
        if (label.Length is < 2 or > 80) return null;
        var days = m.Groups["days"].Value switch
        {
            "weekday" or "weekdays" or "work day" or "workday" or "working day" => "weekdays",
            "weekend" or "weekends" => "weekends",
            _ => "every",
        };
        var time = m.Groups["time"].Value.Trim();
        // "every morning at 7": morning means AM; "every night at 10": PM.
        if (m.Groups["part"].Value is "morning" && !time.Contains("am", StringComparison.Ordinal) && !time.Contains("pm", StringComparison.Ordinal)) time += " am";
        if (m.Groups["part"].Value is "night" or "evening" && !time.Contains("am", StringComparison.Ordinal) && !time.Contains("pm", StringComparison.Ordinal)) time += " pm";
        return new DailyRequest(time, label, days);
    }

    public static Watch? WatchFor(string text)
    {
        var m = WatchRule().Match(Clean(text));
        if (!m.Success) return null;
        var what = m.Groups["what"].Value.Trim();
        what = LeadWords().Replace(what, "").Trim();
        if (!double.TryParse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n <= 0) return null;
        var unit = m.Groups["unit"].Value;
        var below = m.Groups["dir"].Value is "below" or "under" or "less than" or "lower than";

        if (what is "ram" or "memory" or "the memory" or "ram usage" or "memory usage" or "pc memory")
        {
            if (below || n > 100 || unit is "gb" or "gigabyte" or "gigabytes" or "g" or "mb") return null;
            return new Watch("ram", null, n, "memory");
        }
        if (DriveWords().Match(what) is { Success: true } drive)
        {
            if (!below || unit is "percent" or "%") return null;
            var letter = drive.Groups["l"].Value.ToUpperInvariant();
            return new Watch("disk", letter, Gb(n, unit), $"{letter} drive");
        }
        if (below || unit is "percent" or "%" || what.Length is < 2 or > 30) return null;
        var app = UsingWords().Replace(what, "").Trim();
        if (app.Length < 2) return null;
        return new Watch("app", Title(app), Gb(n, unit), Title(app));
    }

    private static double Gb(double n, string unit) => unit is "mb" or "megabyte" or "megabytes" ? Math.Round(n / 1024, 2) : n;

    private static string Title(string s) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s);

    private static string Clean(string text)
    {
        var t = text.Trim().ToLowerInvariant().TrimEnd('.', '!', '?');
        t = Regex.Replace(t, @"^(?:(?:hey |ok |okay )?jarvis[, ]+|please |can you |could you )+", "");
        t = t.Replace(",", " ").Replace("%", " percent").Replace("a.m.", "am").Replace("p.m.", "pm");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private const string Days = @"(?:every|each)\s+(?:(?<days>day|weekday|weekdays|work day|workday|working day|weekend|weekends)|(?<part>morning|evening|night))|daily";

    [GeneratedRegex(@"^(?:remind me|tell me|remember to remind me)\s+(?:" + Days + @")\s+at\s+(?<time>[\d: ]+(?:\s*(?:am|pm))?|noon|midnight)\s+(?:to|that|about)\s+(?<label>.+)$")]
    private static partial Regex DailyFirst();

    [GeneratedRegex(@"^(?:" + Days + @")\s+at\s+(?<time>[\d: ]+(?:\s*(?:am|pm))?|noon|midnight)\s+(?:remind me|tell me)\s+(?:to|that|about)\s+(?<label>.+)$")]
    private static partial Regex DailyLast();

    [GeneratedRegex(@"^(?:warn|tell|alert|notify|ping) me\s+(?:if|when|whenever|once)\s+(?<what>.+?)\s+(?:goes|gets|is|uses|use|reaches|hits|has|drops|falls|climbs)?\s*(?<dir>over|above|more than|past|higher than|beyond|below|under|less than|lower than)\s+(?<n>\d+(?:\.\d+)?)\s*(?<unit>gb|gigabytes?|g|mb|megabytes?|percent)?(?:\s+(?:free|of ram|of memory|left|of space))?$")]
    private static partial Regex WatchRule();

    [GeneratedRegex(@"^(?:my |the )+")]
    private static partial Regex LeadWords();

    [GeneratedRegex(@"^(?:(?<l>[a-z]) drive|drive (?<l>[a-z])|disk (?<l>[a-z])|(?<l>[a-z]) disk|(?<l>[a-z]):)(?:'s)?(?: free space| space)?$")]
    private static partial Regex DriveWords();

    [GeneratedRegex(@"\s+(?:memory|ram|usage|memory usage)$")]
    private static partial Regex UsingWords();
}
