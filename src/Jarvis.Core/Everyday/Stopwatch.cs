using System.Globalization;

namespace Jarvis.Core.Everyday;

/// <summary>A stopwatch with laps. Time comes from the caller, so it can be tested.</summary>
public sealed class LapWatch
{
    private DateTime? _startedUtc;
    private TimeSpan _banked;
    private readonly List<TimeSpan> _laps = [];

    public bool Running => _startedUtc is not null;
    public bool Used => Running || _banked > TimeSpan.Zero;
    public IReadOnlyList<TimeSpan> Laps => _laps;

    public TimeSpan Elapsed(DateTime nowUtc) => _banked + (_startedUtc is { } s ? nowUtc - s : TimeSpan.Zero);

    public void Start(DateTime nowUtc) => _startedUtc ??= nowUtc;

    public TimeSpan Stop(DateTime nowUtc)
    {
        _banked = Elapsed(nowUtc);
        _startedUtc = null;
        return _banked;
    }

    /// <summary>Marks a lap; returns the lap's own length.</summary>
    public TimeSpan Lap(DateTime nowUtc)
    {
        var total = Elapsed(nowUtc);
        var lap = total - _laps.Aggregate(TimeSpan.Zero, (a, b) => a + b);
        _laps.Add(lap);
        return lap;
    }

    public void Reset()
    {
        _startedUtc = null;
        _banked = TimeSpan.Zero;
        _laps.Clear();
    }

    /// <summary>"3:07.4", or "1:02:07" past an hour.</summary>
    public static string Show(TimeSpan t) => t.TotalHours >= 1
        ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";

    /// <summary>"3 minutes 7 seconds", for saying.</summary>
    public static string Say(TimeSpan t)
    {
        var parts = new List<string>();
        if (t.Hours > 0) parts.Add($"{t.Hours} hour{(t.Hours == 1 ? "" : "s")}");
        if (t.Minutes > 0) parts.Add($"{t.Minutes} minute{(t.Minutes == 1 ? "" : "s")}");
        if (t.Seconds > 0 || parts.Count == 0) parts.Add($"{t.Seconds} second{(t.Seconds == 1 ? "" : "s")}");
        return string.Join(" ", parts);
    }
}

/// <summary>How far along a timer is, 0 to 1, for the ring around the island.</summary>
public static class TimerRing
{
    public static double Progress(DateTime dueUtc, int seconds, DateTime nowUtc) =>
        seconds <= 0 ? 1 : Math.Clamp(1 - (dueUtc - nowUtc).TotalSeconds / seconds, 0, 1);
}
