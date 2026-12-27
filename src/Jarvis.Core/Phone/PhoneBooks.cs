using System.Text.RegularExpressions;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;

namespace Jarvis.Core.Phone;

/// <summary>data/conversations.json: names he gave, and where he began or went on with a conversation. What was said stays in the history alone.</summary>
public sealed class SessionBook(string? file)
{
    public sealed class Mark { public DateTime At { get; set; } public DateTime? GoesOn { get; set; } }
    public sealed class Shape { public Dictionary<string, string> Names { get; set; } = []; public List<Mark> Marks { get; set; } = []; }

    private readonly Lock _lock = new();
    private readonly Shape _all = Stored.Read<Shape>(file) ?? new();
    private static string Key(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public IReadOnlyList<Mark> Marks { get { lock (_lock) return [.. _all.Marks]; } }
    public string? Name(DateTime started) { lock (_lock) return _all.Names.GetValueOrDefault(Key(started)); }

    public void Rename(DateTime started, string name)
    {
        lock (_lock)
        {
            var tidy = Regex.Replace(name, @"[\p{C}\s]+", " ").Trim();
            if (tidy.Length == 0) _all.Names.Remove(Key(started)); else _all.Names[Key(started)] = tidy.Length > 80 ? tidy[..80] : tidy;
            Stored.Write(file, _all);
        }
    }

    /// <summary>What's said from now on is a new conversation, or belongs to that one.</summary>
    public void Begin(DateTime now, DateTime? goesOn)
    {
        lock (_lock)
        {
            _all.Marks.RemoveAll(m => now - m.At > TimeSpan.FromDays(91));
            _all.Marks.Add(new() { At = now, GoesOn = goesOn });
            Stored.Write(file, _all);
        }
    }

    public void Forget(DateTime? started)
    {
        lock (_lock)
        {
            if (started is { } s) { _all.Names.Remove(Key(s)); _all.Marks.RemoveAll(m => m.GoesOn is { } g && Key(g) == Key(s)); } else { _all.Names.Clear(); _all.Marks.Clear(); }
            Stored.Write(file, _all);
        }
    }
}

/// <summary>Measurements over days, for the charts: every five minutes, kept a week. What wasn't measured is missing, not zero.</summary>
public sealed class Readings
{
    public sealed record Point(DateTime At, double? Cpu, double? Temp, double? Memory, double? Swap, double? Gpu, double? GpuTemp, double? Vram, double? Disk);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5), Keep = TimeSpan.FromDays(7);
    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<Point>> _all;
    private DateTime _saved;

    public Readings(string? file) => (_file, _all) = (file, Stored.Read<Dictionary<string, List<Point>>>(file) ?? []);

    private static double? Share(double? used, double? total) => used is { } u && total is { } t and > 0 ? Math.Round(100 * u / t, 1) : null;

    public void Add(string device, DeviceReading r, DateTime now)
    {
        lock (_lock)
        {
            if (!_all.TryGetValue(device, out var list)) _all[device] = list = [];
            if (list.Count > 0 && now - list[^1].At < Every - TimeSpan.FromSeconds(20) && now >= list[^1].At) return;
            static double? R(double? v) => v is { } x && double.IsFinite(x) ? Math.Round(x, 1) : null;
            list.Add(new(now, R(r.CpuPercent), R(r.CpuTempC), Share(r.MemUsedGb, r.MemTotalGb), Share(r.SwapUsedGb, r.SwapTotalGb), R(r.Gpu?.Percent), R(r.Gpu?.TempC), Share(r.Gpu?.VramUsedGb, r.Gpu?.VramTotalGb),
                r.Disks is { Count: > 0 } d ? d.Max(x => Share(x.UsedGb, x.TotalGb)) : null));
            list.RemoveAll(p => now - p.At > Keep);
            if (now - _saved < TimeSpan.FromMinutes(30) && now >= _saved) return;
            _saved = now;
            Stored.Write(_file, _all);
        }
    }

    /// <summary>At most this many points: the average of each stretch.</summary>
    public IReadOnlyList<Point> Since(string device, DateTime from, int most = 150)
    {
        List<Point> some;
        lock (_lock) some = _all.TryGetValue(device, out var list) ? list.Where(p => p.At >= from).ToList() : [];
        if (some.Count <= most) return some;
        static double? Mean(IEnumerable<double?> v) => v.Average() is { } a ? Math.Round(a, 1) : null;
        return [.. some.Chunk((some.Count + most - 1) / most).Select(c => new Point(c[c.Length / 2].At, Mean(c.Select(p => p.Cpu)), Mean(c.Select(p => p.Temp)), Mean(c.Select(p => p.Memory)), Mean(c.Select(p => p.Swap)),
            Mean(c.Select(p => p.Gpu)), Mean(c.Select(p => p.GpuTemp)), Mean(c.Select(p => p.Vram)), Mean(c.Select(p => p.Disk))))];
    }
}

/// <summary>What a memory is about, for his list: his own choice, or else by its words.</summary>
public static class MemoryKinds
{
    public static readonly IReadOnlyList<string> All = ["About me", "People", "Preferences", "Work and study", "Home and devices", "Other"];

    public static string Of(string text) =>
        Regex.IsMatch(text, @"\b(?:wife|son|daughter|child|kids?|father|mother|dad|mom|brother|sister|friend|cousin|uncle|aunt|professor|boss|neighbou?r)\b", RegexOptions.IgnoreCase) ? "People"
        : Regex.IsMatch(text, @"\b(?:prefers?|likes?|loves?|hates?|favou?rites?|always|never|don't want|wants? (?:you|jarvis))\b", RegexOptions.IgnoreCase) ? "Preferences"
        : Regex.IsMatch(text, @"\b(?:server|computer|pc|tv|camera|keyboard|mouse|monitor|router|wi-?fi|drive|printer|car|house|apartment|gpu|ram)\b", RegexOptions.IgnoreCase) ? "Home and devices"
        : Regex.IsMatch(text, @"\b(?:class|course|university|oregon state|osu|exam|project|work|job|store|kuwait ?gates|degree|study|studies|student)\b", RegexOptions.IgnoreCase) ? "Work and study"
        : Regex.IsMatch(text, @"\b(?:i|i'm|my|me|salem|born|birthday|name|lives?|from)\b", RegexOptions.IgnoreCase) ? "About me" : "Other";
}
