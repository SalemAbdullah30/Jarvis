using System.Globalization;
using Jarvis.Core.Devices;

namespace Jarvis.Core.Watch;

/// <summary>One thing that's wrong in one reading.</summary>
/// <param name="Subject">Which disk, service, container…; "" when the machine has only one.</param>
/// <param name="What">After the machine's name: "is short of RAM (95 percent used)".</param>
public sealed record Finding(string Kind, string Subject, Level Level, double Value, string What);

/// <summary>What the watch remembers about a machine between readings and restarts.</summary>
public sealed class DeviceMemory
{
    /// <summary>Containers that were running, and when that was last seen. Only these can "stop"; old ones that were never running aren't news.</summary>
    public Dictionary<string, DateTime> Running { get; set; } = [];
    /// <summary>What had already failed when the watch began: written down, not announced.</summary>
    public List<string>? OldUnits { get; set; }
    public double? RamGb { get; set; }
    public DateTime? Booted { get; set; }
    /// <summary>The last of the guard's events that was taken over.</summary>
    public long Guard { get; set; }
}

/// <summary>A reading against the limits. Only says what's wrong now; how long, how often and whether to tell is for Incidents.</summary>
public static class Checks
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <param name="open">Whether this is already an incident: it then has to drop clearly below the limit to be over, so it doesn't flicker.</param>
    /// <returns>What's wrong, and the kinds this reading could judge: the others are unknown, which isn't the same as fine.</returns>
    public static (List<Finding> Wrong, HashSet<string> Judged) Look(DeviceAnswer a, WatchSettings s, DeviceMemory memory, Func<string, string, bool> open, DateTime now)
    {
        var wrong = new List<Finding>();
        var judged = new HashSet<string>();
        var id = a.Device.Id;

        void Measure(string kind, double? value, Func<double, string> what, string subject = "", double margin = 5, Level? cap = null)
        {
            if (value is not { } v) return;
            judged.Add(kind);
            var limit = s.For(id, kind);
            var slack = open(kind, subject) ? margin : 0;
            Level? level = limit.Critical > 0 && v >= limit.Critical - slack / 2 ? Level.Critical : limit.Warn > 0 && v >= limit.Warn - slack ? Level.Warning : null;
            if (level is { } l) wrong.Add(new(kind, subject, cap is { } most && l > most ? most : l, v, what(v)));
        }

        if (a.Services is { } services)
        {
            judged.Add(Kinds.Service);
            var limit = s.For(id, Kinds.Service);
            wrong.AddRange(services.Where(x => !x.Ok).Select(x => new Finding(Kinds.Service, x.Name, limit.Critical > 0 ? Level.Critical : Level.Warning, 1, $"{x.Name} is down")));
        }
        if (a.Device.ExpectedUp)
        {
            judged.Add(Kinds.Unreachable);
            if (a.Reading is null) wrong.Add(new(Kinds.Unreachable, "", Level.Critical, 1, "doesn't answer"));
        }
        if (a.Reading is not { } r) return (wrong, judged);

        Measure(Kinds.Cpu, r.CpuPercent, v => F($"processor is at {v:0} percent"), margin: 15);
        Measure(Kinds.Temperature, r.CpuTempC, v => F($"processor is at {v:0} degrees"));
        Measure(Kinds.Gpu, r.Gpu?.Percent, v => F($"graphics card is at {v:0} percent"), margin: 15);
        Measure(Kinds.GpuTemperature, r.Gpu?.TempC, v => F($"graphics card is at {v:0} degrees"));
        Measure(Kinds.Vram, r.Gpu is { VramUsedGb: { } vu, VramTotalGb: > 0 and { } vt } ? 100 * vu / vt : null, v => F($"video memory is {v:0} percent full"));
        Measure(Kinds.Pressure, r.MemPressure, v => F($"programs are waiting for memory {v:0} percent of the time"), margin: 5);
        foreach (var d in r.Disks ?? []) Measure(Kinds.Disk, d.TotalGb > 0 ? 100 * (1 - d.FreeGb / d.TotalGb) : null, v => F($"{(d.Name is "/" or "C:" ? "main disk" : d.Name)} is {v:0} percent full"), d.Name, 1);

        // RAM: nearly full by itself, or both it and the swap: then nothing is left to catch the next peak, and Linux starts ending programs.
        // This is never excused by a known change: that would hide the very thing that change makes likelier.
        Measure(Kinds.Memory, r.MemPercent, v => F($"RAM is {v:0} percent full"), margin: 4);
        if (r is { MemUsedGb: { } mu, MemTotalGb: > 0 and { } mt, SwapUsedGb: { } su, SwapTotalGb: > 0 and { } st })
        {
            var left = 100 * (mt - mu + st - su) / (mt + st);
            var slack = open(Kinds.Memory, "") ? 2 : 0;
            if (left < 10 + slack && wrong.All(w => w.Kind != Kinds.Memory))
                wrong.Add(new(Kinds.Memory, "", left < 5 + slack ? Level.Critical : Level.Warning, 100 - left, F($"RAM and swap together have only {left:0} percent left")));
            // Full swap alone: with nothing waiting it's old memory put aside, worth knowing, not worth waking him for when he knows why.
            Measure(Kinds.Swap, 100 * su / st, v => F($"swap is {v:0} percent full"), margin: 8, cap: s.KnownFor(id, Kinds.Swap, now) is not null ? Level.Notice : Level.Warning);
        }

        if (r.Containers is { } containers && (containers.Count == 0 && memory.Running.Count > 0 || containers.Any(c => c.State.Length > 0)))
        {
            judged.Add(Kinds.Container);
            foreach (var c in containers.Where(c => c.State == "running")) memory.Running[c.Name] = now;
            foreach (var old in memory.Running.Where(x => now - x.Value > TimeSpan.FromDays(7)).Select(x => x.Key).ToList()) memory.Running.Remove(old);
            foreach (var c in containers)
            {
                if (c.State == "restarting") wrong.Add(new(Kinds.Container, c.Name, Level.Warning, 1, $"container {c.Name} keeps restarting"));
                else if (c.Health == "unhealthy") wrong.Add(new(Kinds.Container, c.Name, Level.Warning, 1, $"container {c.Name} reports it's unhealthy"));
                else if (c.State != "running" && memory.Running.ContainsKey(c.Name)) wrong.Add(new(Kinds.Container, c.Name, Level.Warning, 1, $"container {c.Name} has stopped"));
            }
            foreach (var name in memory.Running.Keys.Where(n => containers.All(c => c.Name != n)))
                wrong.Add(new(Kinds.Container, name, Level.Notice, 1, $"container {name} was removed"));
        }

        if (r.FailedUnits is { } units)
        {
            judged.Add(Kinds.Unit);
            memory.OldUnits ??= units.ToList();
            memory.OldUnits.RemoveAll(u => !units.Contains(u)); // it recovered once: from now on it's news again
            wrong.AddRange(units.Select(u => new Finding(Kinds.Unit, u, memory.OldUnits.Contains(u) ? Level.Notice : Level.Warning, 1, $"system service {u} has failed")));
        }

        if (r.Alarms is { } alarms)
        {
            judged.Add(Kinds.Alarm); // written down only: what matters of it is measured above
            wrong.AddRange(alarms.Select(x => new Finding(Kinds.Alarm, x, Level.Notice, 1, $"monitoring raises \"{x}\"")));
        }
        return (wrong, judged);
    }

    /// <summary>What happens in a moment rather than lasting: a restart, or a different amount of RAM than last time.</summary>
    public static List<Finding> Moments(DeviceAnswer a, DeviceMemory memory, DateTime now)
    {
        var said = new List<Finding>();
        if (a.Reading?.Uptime is { } up)
        {
            var booted = now - up;
            if (memory.Booted is { } before && booted - before > TimeSpan.FromMinutes(3)) said.Add(new(Kinds.Restart, "", Level.Warning, up.TotalMinutes, "restarted"));
            memory.Booted = booted;
        }
        if (a.Reading?.MemTotalGb is > 0 and { } ram)
        {
            if (memory.RamGb is { } was && Math.Abs(was - ram) > 1)
                said.Add(new(Kinds.Hardware, "", ram < was ? Level.Critical : Level.Warning, ram, F($"has {ram:0.#} gigabytes of RAM now instead of {was:0.#}")));
            memory.RamGb = ram;
        }
        return said;
    }
}
