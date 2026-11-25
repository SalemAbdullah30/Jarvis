using System.Text.Json;
using Jarvis.Core.Tools;

namespace Jarvis.Core.Desktop;

public sealed record JarvisTimer(string Label, DateTime DueUtc, int Seconds);

/// <summary>
/// Timers and reminders, saved to data/timers.json so they survive a restart. They touch no app,
/// file or process; JARVIS just speaks when one is due. Safe to use from any thread.
/// </summary>
public sealed class TimerBook(string file)
{
    private readonly Lock _lock = new();
    private List<JarvisTimer> _timers = [];

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                _timers = File.Exists(file) ? JsonSerializer.Deserialize<List<JarvisTimer>>(File.ReadAllText(file)) ?? [] : [];
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _timers = [];
            }
        }
    }

    public JarvisTimer Add(int seconds, string? label, DateTime nowUtc)
    {
        var name = string.IsNullOrWhiteSpace(label) ? $"{Durations.Speak(TimeSpan.FromSeconds(seconds))}" : label.Trim();
        var timer = new JarvisTimer(name, nowUtc.AddSeconds(seconds), seconds);
        lock (_lock)
        {
            _timers.Add(timer);
            Save();
        }
        return timer;
    }

    /// <summary>A reminder at a clock time ("at 6 pm").</summary>
    public JarvisTimer AddAt(DateTime dueUtc, string label, DateTime nowUtc)
    {
        var timer = new JarvisTimer(string.IsNullOrWhiteSpace(label) ? "reminder" : label.Trim(), dueUtc, (int)Math.Max(1, (dueUtc - nowUtc).TotalSeconds));
        lock (_lock)
        {
            _timers.Add(timer);
            Save();
        }
        return timer;
    }

    public IReadOnlyList<JarvisTimer> List()
    {
        lock (_lock) return _timers.OrderBy(t => t.DueUtc).ToList();
    }

    /// <summary>Cancels timers whose label contains the words; "all" cancels everything.</summary>
    public IReadOnlyList<JarvisTimer> Cancel(string which)
    {
        lock (_lock)
        {
            var key = AppNames.Normalize(which);
            var gone = key is "all" or "everything" or "alltimers"
                ? _timers.ToList()
                : _timers.Where(t => AppNames.Normalize(t.Label).Contains(key, StringComparison.Ordinal)).ToList();
            if (gone.Count == 0 && _timers.Count == 1 && key is "timer" or "it" or "thetimer" or "reminder") gone = _timers.ToList();
            foreach (var t in gone) _timers.Remove(t);
            if (gone.Count > 0) Save();
            return gone;
        }
    }

    public IReadOnlyList<JarvisTimer> TakeDue(DateTime nowUtc)
    {
        lock (_lock)
        {
            var due = _timers.Where(t => t.DueUtc <= nowUtc).OrderBy(t => t.DueUtc).ToList();
            if (due.Count == 0) return due;
            foreach (var t in due) _timers.Remove(t);
            Save();
            return due;
        }
    }

    public static string Describe(JarvisTimer timer, DateTime nowUtc) =>
        $"{timer.Label}: {Durations.Speak(timer.DueUtc - nowUtc)} left";

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(_timers));
        }
        catch (IOException)
        {
        }
    }
}
