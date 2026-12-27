using System.Text.Json;

namespace Jarvis.Core.Watch;

/// <summary>One thing that went wrong, from beginning to end, with what was found out about it.</summary>
public sealed class Incident
{
    public string Id { get; set; } = "";
    public string Device { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Subject { get; set; } = "";
    public Level Level { get; set; }
    public double Worst { get; set; }
    /// <summary>What happened, why, how serious it is and what he recommends: said and sent from these.</summary>
    public string What { get; set; } = "";
    public string Why { get; set; } = "";
    public string Serious { get; set; } = "";
    public string Do { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime LastSeen { get; set; }
    public DateTime? Ended { get; set; }
    /// <summary>When his phone was last told. Null: never, so its end isn't told either.</summary>
    public DateTime? Told { get; set; }
    public Level ToldLevel { get; set; }
    /// <summary>It began during announced maintenance.</summary>
    public bool Maintenance { get; set; }
    /// <summary>The change of his that explains it.</summary>
    public string Known { get; set; } = "";

    public bool Open => Ended is null;
    public string Key => $"{Device}/{Kind}/{Subject}";
}

public enum ChangeKind { Began, Worse, Still, Over }
public sealed record Change(ChangeKind Kind, Incident Incident);

/// <summary>One notification: what was sent, whether the push service took it, and whether the phone said it arrived.</summary>
public sealed class Notice
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Details { get; set; } = "";
    public string Topic { get; set; } = "";
    public bool Urgent { get; set; }
    public DateTime Made { get; set; }
    public DateTime? Sent { get; set; }
    public DateTime? Arrived { get; set; }
    public string Problem { get; set; } = "";
    /// <summary>He has seen it in the app.</summary>
    public DateTime? Read { get; set; }
    /// <summary>servers, reminders, deadlines, email, calendar, automations, briefings or other; empty in older ones.</summary>
    public string Category { get; set; } = "";
    public string Group => Category.Length > 0 ? Category : Topic.StartsWith("agenda-", StringComparison.Ordinal) ? "reminders" : Topic == "test" ? "other" : "servers";
}

/// <summary>
/// The incident history (data/incidents.json) and the rules that turn findings into news: it has to last, it's told once, coming and
/// going is one story, a known change or maintenance is written down rather than announced.
/// </summary>
public sealed class Incidents(string? file)
{
    public const int KeepDays = 90, KeepCount = 500;

    private sealed class Shape
    {
        public List<Incident> Incidents { get; set; } = [];
        public List<Notice> Notices { get; set; } = [];
        public Dictionary<string, DeviceMemory> Devices { get; set; } = [];
        public Dictionary<string, DateTime> Maintenance { get; set; } = [];
        public DateTime? MutedUntil { get; set; }
        public DateTime? Began { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime Since, DateTime Last)> _pending = [];
    private readonly Dictionary<string, DateTime> _clearing = [];
    private Shape _all = Read(file);

    private static Shape Read(string? file)
    {
        try { return file is not null && File.Exists(file) ? JsonSerializer.Deserialize<Shape>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>Written whole and swapped in, so a power cut leaves the old file or the new one.</summary>
    public string? Save()
    {
        if (file is null) return null;
        try
        {
            string text;
            lock (_gate) text = JsonSerializer.Serialize(_all, Jarvis.Core.Config.JarvisConfig.JsonOptions);
            File.WriteAllText(file + ".new", text);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file + ".new", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(file + ".new", file, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    public IReadOnlyList<Incident> All { get { lock (_gate) return _all.Incidents.ToList(); } }
    public IReadOnlyList<Incident> OpenNow => All.Where(i => i.Open).ToList();
    public IReadOnlyList<Notice> Notices { get { lock (_gate) return _all.Notices.ToList(); } }
    /// <summary>When the watch first ran: nothing before that can be spoken for.</summary>
    public DateTime? Began { get { lock (_gate) return _all.Began; } }
    public DeviceMemory Memory(string device) { lock (_gate) return _all.Devices.TryGetValue(device, out var m) ? m : _all.Devices[device] = new(); }
    public bool IsOpen(string device, string kind, string subject) { lock (_gate) return _all.Incidents.Any(i => i.Open && i.Device == device && i.Kind == kind && i.Subject == subject); }

    // ------------------------------------------------------------ maintenance and quiet

    public void Maintain(string device, DateTime until) { lock (_gate) _all.Maintenance[device] = until; }
    public bool EndMaintenance(string device) { lock (_gate) return _all.Maintenance.Remove(device); }
    public DateTime? MaintenanceUntil(string device, DateTime now) { lock (_gate) return _all.Maintenance.TryGetValue(device, out var u) && now < u ? u : null; }
    public DateTime? MutedUntil(DateTime now) { lock (_gate) return _all.MutedUntil is { } u && now < u ? u : null; }
    public void Mute(DateTime? until) { lock (_gate) _all.MutedUntil = until; }

    // ------------------------------------------------------------ what's news

    /// <summary>One round for one machine: what began, got worse, is still there after hours, or is over.</summary>
    public List<Change> Observe(string device, IReadOnlyList<Finding> wrong, IReadOnlySet<string> judged, IReadOnlyList<Finding> moments, WatchSettings s, DateTime now)
    {
        lock (_gate)
        {
            _all.Began ??= now;
            var news = new List<Change>();
            var maintained = _all.Maintenance.TryGetValue(device, out var until) && now < until;
            var seen = new HashSet<string>();
            foreach (var f in wrong)
            {
                var key = $"{device}/{f.Kind}/{f.Subject}";
                seen.Add(key);
                _clearing.Remove(key);
                if (_all.Incidents.FirstOrDefault(i => i.Open && i.Key == key) is { } open)
                {
                    open.LastSeen = now;
                    open.Worst = Math.Max(open.Worst, f.Value);
                    if (open.Maintenance && !maintained)
                    {
                        // The maintenance is over and this isn't: now it's news.
                        open.Maintenance = false;
                        open.What = f.What;
                        news.Add(new(ChangeKind.Began, open));
                    }
                    if (f.Level > open.Level) { open.Level = f.Level; open.What = f.What; news.Add(new(ChangeKind.Worse, open)); }
                    else if (open is { Level: Level.Critical, Told: { } told } && s.RemindHours > 0 && now - told >= TimeSpan.FromHours(s.RemindHours)) news.Add(new(ChangeKind.Still, open));
                    continue;
                }
                // It has to last. A gap in the watch (a restart, sleep) starts the count again.
                var since = _pending.TryGetValue(key, out var p) && now - p.Last < TimeSpan.FromSeconds(s.EverySeconds * (s.FullEvery + 2.5)) ? p.Since : now;
                _pending[key] = (since, now);
                if (now - since < TimeSpan.FromMinutes(s.For(device, f.Kind).Minutes)) continue;
                _pending.Remove(key);
                news.Add(new(ChangeKind.Began, Begin(device, f, since, s, maintained, now)));
            }
            foreach (var gone in _pending.Keys.Where(k => k.StartsWith(device + "/", StringComparison.Ordinal) && !seen.Contains(k) && judged.Contains(k.Split('/')[1])).ToList()) _pending.Remove(gone);

            foreach (var i in _all.Incidents.Where(i => i.Open && i.Device == device && judged.Contains(i.Kind) && !seen.Contains(i.Key)).ToList())
            {
                var good = _clearing.TryGetValue(i.Key, out var from) ? from : _clearing[i.Key] = now;
                if (now - good < TimeSpan.FromMinutes(s.ClearMinutes)) continue;
                _clearing.Remove(i.Key);
                i.Ended = good;
                news.Add(new(ChangeKind.Over, i));
            }
            foreach (var m in moments)
            {
                var i = Begin(device, m, now, s, maintained, now);
                i.Ended = now;
                news.Add(new(ChangeKind.Began, i));
            }
            _all.Incidents.RemoveAll(i => !i.Open && now - i.Ended > TimeSpan.FromDays(KeepDays));
            if (_all.Incidents.Count > KeepCount) _all.Incidents.RemoveRange(0, _all.Incidents.Count - KeepCount);
            return news;
        }
    }

    private Incident Begin(string device, Finding f, DateTime since, WatchSettings s, bool maintained, DateTime now)
    {
        var known = s.KnownFor(device, f.Kind, now);
        var i = new Incident
        {
            Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Device = device, Kind = f.Kind, Subject = f.Subject,
            Level = known is not null && f.Kind is Kinds.Hardware ? Level.Notice : f.Level, Worst = f.Value, What = f.What, Started = since, LastSeen = now, Maintenance = maintained, Known = known?.What ?? "",
        };
        _all.Incidents.Add(i);
        return i;
    }

    /// <summary>Whether his phone should hear about this change now. Marks it as told.</summary>
    public bool Tell(Change c, WatchSettings s, DateTime now)
    {
        lock (_gate)
        {
            var i = c.Incident;
            if (_all.MutedUntil is { } m && now < m) return false;
            if (c.Kind == ChangeKind.Over)
                return i.Told is not null && !(s.Quiet(now) && i.ToldLevel < Level.Critical);
            if (i.Maintenance || i.Level < s.NotifyFrom || s.Quiet(now) && i.Level < Level.Critical) return false;
            // Coming and going: the last time he was told about the same thing counts, also when that one has ended since.
            var before = _all.Incidents.Where(x => x.Key == i.Key && x.Told is not null).MaxBy(x => x.Told);
            if (c.Kind != ChangeKind.Still && before is { Told: { } last } && now - last < TimeSpan.FromMinutes(s.CooldownMinutes) && i.Level <= before.ToldLevel) return false;
            i.Told = now;
            i.ToldLevel = i.Level;
            return true;
        }
    }

    /// <summary>Open ones he hasn't heard of though he should: held back by the night, the cooldown or a mute that's over now.</summary>
    public List<Change> Held(string device) { lock (_gate) return _all.Incidents.Where(i => i.Open && i.Device == device && i.Told is null).Select(i => new Change(ChangeKind.Began, i)).ToList(); }

    /// <summary>The same thing earlier, newest first, without this one.</summary>
    public IReadOnlyList<Incident> Before(Incident i, DateTime now, int days = 30) =>
        All.Where(x => x.Key == i.Key && x.Id != i.Id && !x.Maintenance && now - x.Started < TimeSpan.FromDays(days)).OrderByDescending(x => x.Started).ToList();

    public void Edit(Action change) { lock (_gate) change(); }

    public void Add(Notice n)
    {
        lock (_gate)
        {
            _all.Notices.Add(n);
            if (_all.Notices.Count > 300) _all.Notices.RemoveRange(0, _all.Notices.Count - 300);
        }
    }

    public void RemoveNotices(Predicate<Notice> which) { lock (_gate) _all.Notices.RemoveAll(which); }

    public bool Arrived(string id, DateTime now)
    {
        lock (_gate)
        {
            if (_all.Notices.FirstOrDefault(x => x.Id == id) is not { } n) return false;
            n.Arrived ??= now;
            return true;
        }
    }
}
