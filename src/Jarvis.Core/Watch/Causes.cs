using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Devices;

namespace Jarvis.Core.Watch;

/// <summary>The last hour and a half of each machine, in memory only: what grew, and since when.</summary>
public sealed class Trend
{
    private sealed record Point(DateTime At, DeviceReading Reading);
    private readonly Dictionary<string, List<Point>> _points = [];

    /// <summary>One point in about ten minutes: enough to see what grew.</summary>
    public void Add(string device, DeviceReading r, DateTime now)
    {
        lock (_points)
        {
            if (!_points.TryGetValue(device, out var list)) _points[device] = list = [];
            if (list.Count > 0 && now - list[^1].At < TimeSpan.FromMinutes(9.5)) return;
            list.Add(new(now, new DeviceReading { MemUsedGb = r.MemUsedGb, SwapUsedGb = r.SwapUsedGb, Disks = r.Disks, Processes = r.Processes }));
            list.RemoveAll(p => now - p.At > TimeSpan.FromMinutes(95));
        }
    }

    public (DeviceReading Reading, TimeSpan Ago)? Earlier(string device, DateTime now)
    {
        lock (_points) return _points.GetValueOrDefault(device)?.FirstOrDefault(p => now - p.At > TimeSpan.FromMinutes(15)) is { } p ? (p.Reading, now - p.At) : null;
    }
}

/// <param name="Why">The cause, or what the evidence allows; said as likely when it isn't certain.</param>
public sealed record Cause(string Why, string Serious, string Do, string Details = "");

/// <summary>
/// Looks for the cause with what was measured: what uses the most, what grew, whether anything is really waiting, what else is wrong at
/// the same time. Rules only: when the measurements don't tell, it says that instead of guessing.
/// </summary>
public static partial class Causes
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static string List(IReadOnlyList<string> of) => of.Count <= 1 ? string.Concat(of) : $"{string.Join(", ", of.SkipLast(1))} and {of[^1]}";
    private static readonly string[] Desktop = ["firefox", "chrome", "chromium", "brave", "steam", "gnome-software", "code", "discord", "spotify", "thunderbird", "libreoffice"];
    private static bool OnDesktop(string program) => Desktop.Any(d => program.Contains(d, StringComparison.OrdinalIgnoreCase));

    /// <param name="others">What else is wrong on that machine now: one cause often shows in several places.</param>
    public static Cause Find(string kind, string subject, DeviceAnswer a, IReadOnlyList<Incident> others, (DeviceReading Reading, TimeSpan Ago)? earlier, string known)
    {
        var r = a.Reading;
        var programs = r?.Processes ?? [];
        var because = known.Length > 0 ? $"You know part of it: {known}. " : "";
        switch (kind)
        {
            case Kinds.Swap or Kinds.Memory or Kinds.Pressure:
            {
                if (r is null) break;
                var parked = programs.Where(p => p.SwapMb >= 100).OrderByDescending(p => p.SwapMb).Take(2).ToList();
                var top = programs.OrderByDescending(p => p.MemMb).Take(3).ToList();
                var grown = Grown(programs, earlier);
                var waiting = r.MemPressure is { } p && p >= 1;
                var busy = r.SwapKbps >= 2000;
                var idle = r is { MemPressure: < 1, SwapKbps: < 2000 };
                string why;
                if (grown is { } g) why = F($"{g.Name} grew by {DeviceSpeech.Size(g.By)} in the last {Ago(earlier!.Value.Ago)}.");
                else if (kind == Kinds.Swap && parked.Count > 0) why = $"Most of it belongs to {List(parked.Select(p => $"{p.Name}, {DeviceSpeech.Size(p.SwapMb)}").ToList())}.";
                else if (top.Count > 0) why = $"The most goes to {List(top.Select(p => $"{p.Name}, {DeviceSpeech.Size(p.MemMb)}").ToList())}.";
                else why = "I can't see which program holds it.";
                var serious = waiting ? F($"It's slowing things down: programs wait for memory {r.MemPressure:0} percent of the time.")
                    : busy ? "Memory is being moved in and out of swap right now, so it may feel slow."
                    : kind == Kinds.Swap ? idle ? "Not serious now: it's old memory put aside, and nothing is waiting for it. It does leave little room for a peak." : "It leaves little room for a peak."
                    : "Serious if it keeps rising: when nothing is left, Linux ends programs by itself.";
                var close = programs.Where(p => OnDesktop(p.Name)).MaxBy(p => p.MemMb + p.SwapMb);
                var room = close is not null && close.MemMb + close.SwapMb >= 300;
                var act = room ? $"Close {close!.Name} there: that frees about {DeviceSpeech.Size(close.MemMb + close.SwapMb)}, without touching a service."
                    : grown is { } b ? $"Look at {b.Name}: if it keeps growing, it needs a restart from you."
                    : kind == Kinds.Swap && idle ? "Nothing needs doing now." : top.Count > 0 ? $"See whether {top[0].Name} needs that much." : "Have a look at what's running there.";
                if (known.Length > 0) act = act.TrimEnd('.') + ". It eases for good once that's undone.";
                return new(because + why, serious, act, Measured(r));
            }
            case Kinds.Cpu:
            {
                if (r is null) break;
                var top = programs.Where(p => p.CpuPercent >= 3).OrderByDescending(p => p.CpuPercent).Take(2).ToList();
                var box = r.Containers?.Where(c => c.Name.Length > 0 && c.CpuPercent >= 10).MaxBy(c => c.CpuPercent);
                var why = top.Count > 0 ? F($"{top[0].Name} uses {top[0].CpuPercent:0} percent of it{(top.Count > 1 ? F($", {top[1].Name} {top[1].CpuPercent:0}") : "")}.") : "No single program stands out.";
                if (box is not null) why += F($" The busiest container is {box.Name}, at {box.CpuPercent:0} percent.");
                return new(why, r.CpuTempC >= 85 ? "It's hot as well, so it matters." : "Things there may be slow while it lasts; it does no harm.",
                    top.Count > 0 ? $"If {top[0].Name} isn't doing something you started, look at its log." : "Have a look at what's running there.", Measured(r));
            }
            case Kinds.Temperature or Kinds.GpuTemperature:
            {
                if (r is null) break;
                var load = kind == Kinds.Temperature ? r.CpuPercent : r.Gpu?.Percent;
                var part = kind == Kinds.Temperature ? "processor" : "graphics card";
                var top = kind == Kinds.Temperature ? programs.Where(p => p.CpuPercent >= 5).MaxBy(p => p.CpuPercent) : null;
                return new(load is not { } l ? $"I can't see how busy the {part} is."
                    : l >= 60 ? F($"It's working hard: the {part} is at {l:0} percent{(top is null ? "" : $", mostly {top.Name}")}.")
                    : F($"The {part} is only at {l:0} percent, so it's more likely the cooling: a fan, dust, or a warm room."),
                    "It protects itself by slowing down, and in the end by switching off.", load >= 60 ? "Let the work finish, or stop it if it isn't needed." : "Check the fan and the airflow.", Measured(r));
            }
            case Kinds.Gpu or Kinds.Vram:
                if (r?.Gpu is not { } gpu) break;
                return new(F($"The {gpu.Name} is at {gpu.Percent ?? 0:0} percent with {gpu.VramUsedGb ?? 0:0.#} gigabytes of video memory in use. I can't see from here which program that is."),
                    "No harm in itself, but other work for the card has to wait.", "See whether a model or a render is still running there.", Measured(r));
            case Kinds.Disk:
            {
                if (r?.Disks?.FirstOrDefault(d => d.Name == subject) is not { } disk) break;
                var before = earlier?.Reading.Disks?.FirstOrDefault(d => d.Name == subject);
                var more = before is null ? 0 : disk.UsedGb - before.UsedGb;
                return new(more >= 0.5 ? F($"{more:0.#} gigabytes were added in the last {Ago(earlier!.Value.Ago)}. I can't see which files from here.") : "It isn't growing quickly now. I can't see which files take the space from here.",
                    F($"{disk.FreeGb:0.#} gigabytes are left. A full disk stops databases and websites."), "Look for old logs, backups and unused Docker images.", Measured(r));
            }
            case Kinds.Service:
            {
                var state = a.Services?.FirstOrDefault(s => s.Name == subject);
                var box = r?.Containers?.Where(c => c.State is not ("running" or "") && Belongs(c.Name, subject) && others.Any(o => o.Kind == Kinds.Container && o.Subject == c.Name)).FirstOrDefault();
                var gone = r is null;
                var why = gone ? $"The whole machine isn't answering, so it's more than {subject}."
                    : box is not null ? $"Its container {box.Name} isn't running. {Exit(box, r!)}"
                    : r!.MemPressure >= 10 ? "The machine is short of memory, which is the likely cause."
                    : state?.Detail.Contains("50", StringComparison.Ordinal) == true ? $"The web server {state.Detail}: it's up, but the program behind it isn't answering properly."
                    : a.Services is { Count: > 1 } all && all.All(s => !s.Ok) ? "All the pages I check there are down while the machine is up, so it's likely the way in: the proxy, the tunnel or the internet connection."
                    : $"The machine is up and I see nothing else wrong there, so it's likely {subject} itself.";
                return new(why, "Serious: visitors can't use it.", gone ? "Check the machine's power and network first." : box is not null ? $"Look at the log: docker logs {box.Name}. Starting it again is up to you." : $"Look at {subject}'s log first.", r is null ? "" : Measured(r));
            }
            case Kinds.Container:
            {
                var c = r?.Containers?.FirstOrDefault(x => x.Name == subject);
                if (c is null) return new("Docker doesn't list it any more, so someone or an update removed it.", "Fine if that was you or a new version.", "Check that its replacement is running.");
                var serves = a.Services?.FirstOrDefault(s => Belongs(subject, s.Name));
                return new(c.State == "restarting" ? "It starts and fails again and again: usually a setting, or something it needs isn't there." : c.Health == "unhealthy" ? "It runs, but its own health check fails." : Exit(c, r!),
                    serves is null ? "I don't know a page that depends on it." : serves.Ok ? $"{serves.Name} still answers." : $"{serves.Name} is down with it.",
                    $"Look at its log: docker logs {subject}.", c.Status.Length > 0 ? $"Docker says: {c.Status}." : "");
            }
            case Kinds.Unit:
                return subject.StartsWith("nmbd", StringComparison.Ordinal)
                    ? new("It's the part of file sharing that announces names to old devices. It often fails when it starts before the network is ready.", "Minor: shared folders keep working by address.", "Nothing urgent. If you don't use it, it can be turned off.")
                    : new("I can only see that it failed, not its log.", "It depends on what it does.", $"On that machine: systemctl status {subject}.");
            case Kinds.Unreachable:
            {
                var up = a.Services?.Where(s => s.Ok).Select(s => s.Name).ToList() ?? [];
                return up.Count > 0
                    ? new($"{List(up)} still answer{(up.Count == 1 ? "s" : "")}, so the machine is on: only its monitoring or its Tailscale connection is down.", "Not serious for visitors, but I can't watch it meanwhile.", "Check Netdata and Tailscale there.")
                    : a.Services is { Count: > 0 } ? new("Its pages don't answer either, so it's off, frozen, or has no network.", "Serious: everything on it is down.", "Check its power and network cable.")
                    : new("I can't tell from here whether it's off or only out of reach.", "I can't watch it meanwhile.", "Check that it's on and connected to Tailscale.");
            }
            case Kinds.Restart:
                return new($"It came up again {(r?.Uptime is { } u ? Ago(u) + " ago" : "just now")}. I can't see from here whether it was you, an update, or the power.",
                    others.Any(o => o.Open && o.Level > Level.Notice) ? "Something there still needs a look." : "Everything I check there is back.", "Nothing, if that was you. Otherwise look at: last -x.");
            case Kinds.Hardware:
                return new(known.Length > 0 ? $"That fits what I know: {known}." : "Either a stick was taken out or added, or one isn't recognised any more.", known.Length > 0 ? "Expected." : "Serious if nobody opened the machine.",
                    known.Length > 0 ? "Nothing." : "If it wasn't you, reseat the RAM.");
            case Kinds.Security: return SecurityEvents.Cause(subject);
            case Kinds.Alarm:
                return new("That comes from its own monitoring.", "What matters of it I measure myself.", "Open Netdata for the details.");
        }
        return new("I don't have the measurements to say why.", "I can't judge it from here.", "Have a look at the machine itself.");
    }

    /// <summary>The program that grew most, when it grew enough to be the cause.</summary>
    private static (string Name, double By)? Grown(IReadOnlyList<ProcessReading> now, (DeviceReading Reading, TimeSpan Ago)? earlier)
    {
        if (earlier?.Reading.Processes is not { } before) return null;
        var most = now.Select(p => (p.Name, By: p.MemMb + p.SwapMb - (before.FirstOrDefault(b => b.Name == p.Name) is { } b ? b.MemMb + b.SwapMb : p.MemMb + p.SwapMb))).OrderByDescending(x => x.By).FirstOrDefault();
        return most.By >= 400 ? most : null;
    }

    /// <summary>What a stopped container's exit code says.</summary>
    private static string Exit(ContainerReading c, DeviceReading r) => ExitCode().Match(c.Status) is { Success: true } m ? m.Groups[1].Value switch
    {
        "0" or "143" => "It was stopped in the normal way, not by a crash: someone, or an update.",
        "137" => r.MemPressure >= 5 || r.MemPercent >= 92 ? "It was killed, and memory is short there: most likely it ran out of memory." : "It was killed: forced to stop, or out of memory.",
        "139" => "It crashed (a memory fault in the program).",
        var code => $"It ended with error {code}, so the program itself failed.",
    } : "Docker doesn't say how it ended.";

    private static bool Belongs(string container, string service)
    {
        static string Bare(string s) => NotWord().Replace(s.ToLowerInvariant(), "");
        return Bare(container).Contains(Bare(service), StringComparison.Ordinal);
    }

    public static string Ago(TimeSpan t) => t.TotalMinutes < 1.5 ? "minute" : Jarvis.Core.Server.ServerHealth.Duration(t.TotalHours >= 1 ? TimeSpan.FromMinutes(Math.Round(t.TotalMinutes / 10) * 10) : t);

    private static string Measured(DeviceReading r)
    {
        var parts = new List<string>();
        if (r.CpuPercent is { } c) parts.Add(F($"processor {c:0} percent"));
        if (r.CpuTempC is { } t) parts.Add(F($"{t:0} degrees"));
        if (r is { MemUsedGb: { } u, MemTotalGb: { } all }) parts.Add(F($"RAM {u:0.#} of {all:0.#} gigabytes"));
        if (r is { SwapUsedGb: { } su, SwapTotalGb: > 0 and { } st }) parts.Add(F($"swap {su:0.#} of {st:0.#} gigabytes"));
        if (r.MemPressure is { } p) parts.Add(F($"memory pressure {p:0.#} percent"));
        var most = (r.Processes ?? []).Take(3).Select(x => $"{x.Name} {DeviceSpeech.Size(x.MemMb)}{(x.SwapMb >= 50 ? $" and {DeviceSpeech.Size(x.SwapMb)} in swap" : "")}").ToList();
        return $"Measured: {List(parts)}.{(most.Count > 0 ? $" Biggest programs: {string.Join("; ", most)}." : "")}";
    }

    [GeneratedRegex(@"Exited \((\d+)\)")]
    private static partial Regex ExitCode();
    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NotWord();
}
