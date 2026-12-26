using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Devices;

public enum Metric { Overview, Cpu, Temperature, Gpu, Vram, Memory, Swap, Disk, Network, Uptime, Containers, Processes, Busiest, Services, Alarms, Details }

/// <param name="ServiceName">One service he asked about by name ("is WCS up?").</param>
/// <param name="Change">He wants something changed there, which JARVIS can't do.</param>
/// <param name="Why">He wants the cause, not the number.</param>
public sealed record DeviceQuestion(IReadOnlyList<Device> Devices, IReadOnlyList<Metric> Metrics, bool Compare = false, string ServiceName = "", bool Change = false, bool Why = false);

/// <summary>
/// Questions about his machines: which one, and what about it. "It", "the other one", "and yours?" and a bare "how much RAM?" lean on
/// the last question. A sentence without a machine in it only counts when nothing else is left in it: "what's the temperature?" after
/// Server One is about Server One, "what's the temperature in Kuwait?" isn't.
/// </summary>
public sealed partial class DeviceTalk(DeviceRegistry registry)
{
    public static readonly TimeSpan Remembers = TimeSpan.FromMinutes(10);
    private static readonly string[] Numbers = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
    private static readonly string[] Ordinals = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth"];
    private (IReadOnlyList<Device> Devices, IReadOnlyList<Metric> Metrics, DateTime At)? _last;

    private readonly IReadOnlyList<(Device Device, Regex Names)> _names = registry.All.Select(d =>
    {
        var names = d.Aka.Append(d.Name).Select(Plain).ToList();
        var place = registry.Servers.ToList().IndexOf(d);
        if (place is >= 0 and < 9) names.AddRange([$"server {Numbers[place]}", $"{Ordinals[place]} server"]);
        if (d.IsSelf) names.AddRange(["your own server", "your own machine", "your own", "your server", "your machine", "your computer", "your hardware", "this server", "this machine", "yourself", "yours", "jarvis server", "server you run on", "server you are on", "server you are running on"]);
        if (d.Kind == "pc") names.AddRange(new[] { "", "main ", "gaming ", "windows " }.SelectMany(w => new[] { $"my {w}pc", $"the {w}pc", $"my {w}computer" }));
        return (d, new Regex($@"\b(?:{string.Join('|', names.Distinct().OrderByDescending(n => n.Length).Select(Regex.Escape))})\b"));
    }).ToList();

    public void Note(DeviceQuestion q, DateTime now) => _last = (q.Devices, q.Metrics, now);

    /// <summary>What he wants to know, or null when it isn't about his machines.</summary>
    public DeviceQuestion? Parse(string request, DateTime now) => Understand(request, now) is not { } q ? null
        : q is { Change: false, Compare: false } && WhyWord().IsMatch(Plain(request)) ? q with { Why = true } : q;

    /// <summary>The machines named in a sentence, in his order; empty when he names none.</summary>
    public IReadOnlyList<Device> Named(string request)
    {
        var t = Plain(request);
        if (EveryOne().IsMatch(t) && Servers().IsMatch(t)) return registry.Servers;
        return _names.Select(n => (n.Device, At: n.Names.Match(t))).Where(x => x.At.Success).OrderBy(x => x.At.Index).Select(x => x.Device).ToList();
    }

    /// <summary>The sentence without the machines' names ("restart web on server one": "restart web").</summary>
    public string Without(string request)
    {
        var t = Plain(request);
        foreach (var (_, names) in _names) t = Regex.Replace(t, $@"(?:\b(?:on|of|from|at|in|for)\s+)?(?:\b(?:the|my)\s+)?(?:{names})", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    /// <summary>The one machine that was just the subject.</summary>
    public Device? LastOne(DateTime now) => _last is { Devices: [var one] } l && now - l.At <= Remembers ? one : null;

    private DeviceQuestion? Understand(string request, DateTime now)
    {
        var t = Plain(request);
        if (t.Length == 0 || OtherThings().IsMatch(t)) return null;
        // His PC is asked about here only once it's in the list; what he wants done there is for the JARVIS on it.
        if (PcWords().IsMatch(t) && (registry.All.All(d => d.Kind != "pc") || Changing().IsMatch(t) && !Asking().IsMatch(t) || ServerRouter.Route(request) == ServerAct.WakePc)) return null;
        var last = _last is { } l && now - l.At <= Remembers ? _last : null;

        // Which machine.
        var rest = t;
        var devices = new List<(Device Device, int At)>();
        foreach (var (device, names) in _names)
        {
            if (names.Match(rest) is { Success: true } m) devices.Add((device, m.Index));
            rest = names.Replace(rest, m => new string(' ', m.Length));
        }
        var chosen = devices.OrderBy(d => d.At).Select(d => d.Device).ToList();
        var named = chosen.Count > 0;
        var other = Other().IsMatch(rest);
        if (EveryOne().IsMatch(rest) && (Servers().IsMatch(rest) || last is not null)) (chosen, named) = (registry.Servers.ToList(), true);
        else if (!named && other && last is { Devices.Count: 1 } one && registry.Servers.Where(d => d != one.Devices[0]).ToList() is { Count: 1 } remaining) (chosen, named) = (remaining, true);

        // What he'd change there: only looking is possible, whatever the wording.
        if (Changing().IsMatch(t) && !Asking().IsMatch(t))
        {
            var where = named ? chosen : last is { } before && Leaning().IsMatch(t) ? before.Devices.ToList() : [];
            return where.FirstOrDefault(d => !d.IsSelf) is { } far ? new([far], [], Change: true) : null;
        }

        // What about it.
        var service = registry.All.SelectMany(d => d.Services.Select(s => (Device: d, Service: s)))
            .FirstOrDefault(x => x.Service.Aka.Append(x.Service.Name).Any(n => Regex.IsMatch(t, $@"\b{Regex.Escape(Plain(n))}\b")));
        var metrics = Metrics(t, named || last is not null);
        // "Are all my projects running?": the production pages, wherever they run; not a tour of the machines.
        if (Projects().IsMatch(t) && ServiceState().IsMatch(t) && Asking().IsMatch(t) && metrics.All(m => m == Metric.Services) && Leftover(rest).Count == 0 &&
            (named && Servers().IsMatch(t) ? chosen : registry.All).Where(d => d.Services.Count > 0).ToList() is { Count: > 0 } hosts)
            return new(hosts, [Metric.Services]);
        // "Tell me more", after a short answer about a machine.
        if (More().IsMatch(t) && Leftover(rest).Count == 0 && (named ? chosen : last?.Devices) is { Count: > 0 } those)
            return new(those, metrics.Count > 0 ? metrics : [Metric.Details]);
        var compare = Comparing().IsMatch(t) || WhichOne().IsMatch(t);

        if (service.Service is not null && metrics.Count == 0 && (ServiceState().IsMatch(t)) && Asking().IsMatch(t) && (!named || chosen.Contains(service.Device)))
            return new([service.Device], [Metric.Services], ServiceName: service.Service.Name);

        if (compare)
        {
            if (WhichOne().IsMatch(t) && (metrics.Count > 0 || Servers().IsMatch(rest))) chosen = registry.Servers.ToList();
            else if (WhichOne().IsMatch(t)) return null; // "which one do you prefer?"
            else if (chosen.Count < 2 && last is { } from) chosen = [.. from.Devices.Where(d => !chosen.Contains(d)), .. chosen];
            else if (!named && !Servers().IsMatch(rest)) return null;
            if (chosen.Count < 2) chosen = [.. chosen, .. registry.Servers.Where(d => !chosen.Contains(d)).Take(2 - chosen.Count)];
            return chosen.Count < 2 ? null : new(chosen, metrics.Count > 0 ? metrics : [Metric.Overview], Compare: true);
        }

        if (named)
        {
            if (metrics.Count > 0) return new(chosen, metrics);
            if (Overall().IsMatch(t)) return new(chosen, [Metric.Overview]);
            // "And yours?", "what about server two?": the same question again.
            if (chosen.All(d => d.Kind == "pc") && ServerRouter.Route(request) == ServerAct.PcStatus) return new(chosen, [Metric.Overview]); // "is my PC on?"
            return AndThis().IsMatch(t) && Leftover(rest).Count == 0 ? new(chosen, last?.Metrics ?? [Metric.Overview]) : null;
        }

        var self = registry.Self;
        var generic = OneServer().IsMatch(rest);
        var you = You().IsMatch(t);
        if (Leftover(rest).Count > 0) return null;
        var about = last is not null && !you ? last.Value.Devices : self is not null ? [self] : [];
        if (about.Count == 0) return null;
        if (metrics.Count > 0)
            // Out of the blue, "what's the temperature?" is about the weather, and "it" is about something else.
            return last is null && !generic && !you && (metrics is [Metric.Temperature] && !Part().IsMatch(t) || Pointing().IsMatch(t) || metrics is [Metric.Alarms]) ? null : new(about, metrics);
        if (Overall().IsMatch(t) && (generic || last is not null && Pointing().IsMatch(t) && !you)) return new(about, [Metric.Overview]);
        return null;
    }

    private static List<Metric> Metrics(string t, bool known)
    {
        var found = new List<Metric>();
        var gpu = GpuWord().IsMatch(t);
        var vram = VramWord().IsMatch(t);
        var hot = HotWord().IsMatch(t);
        var ram = RamWord().IsMatch(t) && !vram || !vram && Regex.IsMatch(t, @"\bmemory\b") && (known || MemoryUse().IsMatch(t));
        if (Hungry().IsMatch(t) && (ram || Regex.IsMatch(t, @"\bprocess"))) return [Metric.Processes];
        if (Hungry().IsMatch(t) && !gpu && Regex.IsMatch(t, @"\b(?:cpu|processor)\b")) return [Metric.Busiest];
        if (gpu) found.Add(Metric.Gpu);
        if (vram) found.Add(Metric.Vram);
        if (hot && (!gpu || CpuWord().IsMatch(t))) found.Add(Metric.Temperature);
        if (CpuWord().IsMatch(t) && (!hot || Regex.IsMatch(t, @"\b(?:usage|use|used|using|load|percent|busy)\b"))) found.Add(Metric.Cpu);
        if (ram) found.Add(Metric.Memory);
        if (Regex.IsMatch(t, @"\bswap\b")) found.Add(Metric.Swap);
        if (DiskWord().IsMatch(t)) found.Add(Metric.Disk);
        if (NetWord().IsMatch(t)) found.Add(Metric.Network);
        if (UpWord().IsMatch(t)) found.Add(Metric.Uptime);
        if (Regex.IsMatch(t, @"\b(?:containers?|docker)\b")) found.Add(Metric.Containers);
        if (Regex.IsMatch(t, @"\bprocess(?:es)?\b")) found.Add(Metric.Processes);
        if (Regex.IsMatch(t, @"\bservices?\b")) found.Add(Metric.Services);
        if (found.Count == 0 && WrongWord().IsMatch(t)) found.Add(Metric.Alarms);
        return found;
    }

    /// <summary>The words that aren't about measuring or pointing: with any of these left, the sentence is about something else.</summary>
    private static List<string> Leftover(string t) => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Known().IsMatch(w)).ToList();

    /// <summary>"My server too" is how speech-to-text writes "Server Two", and "diagnose" is how he asks for its health: otherwise the model has to guess.</summary>
    public static string Heard(string request)
    {
        var said = ServerToo().Replace(request, "server two");
        if (Diagnose().Match(said.Trim()) is not { Success: true } m) return said;
        return m.Groups["n"].Value.Equals("one", StringComparison.OrdinalIgnoreCase) || m.Groups["n"].Value == "1" ? "How is Server One doing?" : "Check your server health";
    }

    [GeneratedRegex(@"\bserver (?:too|to)(?=\s*[?.!,]*$|\s+(?:is|doing|does|has|status|health)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ServerToo();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you|i|wanna|want to|want you to|would like to|let's)[\s,]+)*(?:(?:run|do|start|give me|perform)\s+)?(?:an? |the |full |quick )*(?:diagnos(?:e|is|tics?)|diagnostic (?:check|test|scan)|check-?up)(?:\s+(?:on|of|for))?\s+(?:(?:my|the|your|this|home)\s+)*server(?:\s+(?<n>one|two|1|2))?\s*[?.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Diagnose();

    public static string Plain(string text)
    {
        var t = text.ToLowerInvariant().Replace('’', '\'');
        t = Regex.Replace(t, @"\b(what|how|it|that|who|which|there|where)'s\b", "$1 is");
        t = Regex.Replace(Regex.Replace(t, @"'s\b|s'(?=\s|$)", m => m.Value[0] == 's' ? "s" : ""), @"you're\b", "you are");
        t = Regex.Replace(t, @"[^\p{L}\p{N}\s]", " ");
        t = Regex.Replace(t, @"\b(server|machine)\s+(?:number\s+|no\s+)?(\d|won)\b", m => $"{m.Groups[1].Value} {(m.Groups[2].Value is "won" ? "one" : m.Groups[2].Value is "0" ? "0" : Numbers[m.Groups[2].Value[0] - '1'])}");
        t = Regex.Replace(t, @"\bserver\s+number\s+", "server ");
        t = Regex.Replace(t, @"\b1st\b", "first");
        t = Regex.Replace(t, @"\b2nd\b", "second");
        t = Regex.Replace(t, @"\bserver(one|two|three)\b", "server $1");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"\b(?:projects?|websites?|sites|web ?apps?|production services)\b")]
    private static partial Regex Projects();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you|ok|okay|and)\s+)*(?:tell me more|more details?|more|give me (?:more|the)?\s*(?:details?|full (?:report|status|picture))|details?|go on|full (?:report|status))\b|\bin (?:more )?detail\b|\bdetails (?:of|about|on|for)\b|\bfull (?:report|status)\b")]
    private static partial Regex More();
    [GeneratedRegex(@"\b(?:why|how come|reason|caus(?:e|ed|es|ing))\b")]
    private static partial Regex WhyWord();

    // The weather, the PC (asked there), his phone, and facts to remember.
    [GeneratedRegex(@"\b(?:my|the|our)\s+(?:main\s+|gaming\s+|windows\s+)?(?:pc|computer)\b")]
    private static partial Regex PcWords();
    [GeneratedRegex(@"\b(?:my|the|our)\s+(?:laptop|macbook|phone|iphone)\b|\b(?:weather|outside|forecast|remember|remind)\b|\bin (?:your|the) memory\b")]
    private static partial Regex OtherThings();
    [GeneratedRegex(@"\b(?:both|all|each|every|them)\b|\b(?:my|the|our)\s+(?:servers|devices|machines)\b")]
    private static partial Regex EveryOne();
    [GeneratedRegex(@"\b(?:servers?|devices?|machines?)\b")]
    private static partial Regex Servers();
    [GeneratedRegex(@"\b(?:the|my|our|home)\s+server\b|^server\b|\bsystem status\b")]
    private static partial Regex OneServer();
    [GeneratedRegex(@"\bother\s+(?:one|server|machine)\b")]
    private static partial Regex Other();
    [GeneratedRegex(@"\b(?:compare|compared|comparison|versus|vs|difference between)\b")]
    private static partial Regex Comparing();
    [GeneratedRegex(@"\bwhich\s+(?:one|server|machine|of (?:them|the (?:two|servers)))\b")]
    private static partial Regex WhichOne();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you|would you|will you|go ahead and|just|now|then|and|i want you to|i need you to)\s+)*(?:restart|reboot|shut\s*down|power off|turn off|stop|kill|start|update|upgrade|delete|remove|install|uninstall|deploy|run|execute|fix|repair|clear|clean|free up|prune|change|edit|write|copy|move|log ?in|ssh|connect)\b")]
    private static partial Regex Changing();
    [GeneratedRegex(@"\b(?:it|that|there|containers?|docker|services?|server)\b")]
    private static partial Regex Leaning();
    [GeneratedRegex(@"^(?:(?:and|so|now|jarvis|hey|ok|okay|then|but|also|please|sir)\s+)*(?:how|what|which|who|is|are|was|does|do|did|has|have|can you (?:check|tell|show|see)|could you (?:check|tell)|check|show|tell|give|any|compare)\b")]
    private static partial Regex Asking();
    [GeneratedRegex(@"\b(?:up|down|running|working|online|offline|ok|okay|alive|healthy|health|status|reachable|doing|available|broken|fine)\b")]
    private static partial Regex ServiceState();
    [GeneratedRegex(@"\bhow (?:is|are)\b|\b(?:doing|status|health|healthy|okay|ok|alright|fine|online|offline|alive|reachable|stats|statistics|measurements|report|summary|overview|performance|up|down|running|check|usage|resources|slow|slower|slowly)\b")]
    private static partial Regex Overall();
    [GeneratedRegex(@"^(?:(?:and|now|so|ok|okay|also|what about|how about|same for|the same for|for|on|the|then)\s*)+(?:\s|$)|^\S*$")]
    private static partial Regex AndThis();
    [GeneratedRegex(@"\b(?:you|your)\b(?!\s+(?:check|tell|show|see|say|give|know|look))")]
    private static partial Regex You();
    [GeneratedRegex(@"\b(?:it|its|that|there|they|their)\b")]
    private static partial Regex Pointing();
    [GeneratedRegex(@"\b(?:cpu|processor|gpu|graphics|core)\b")]
    private static partial Regex Part();

    [GeneratedRegex(@"\b(?:gpu|graphics(?: card)?|video card)\b")]
    private static partial Regex GpuWord();
    [GeneratedRegex(@"\b(?:vram|v ram|(?:video|graphics|gpu) memory)\b")]
    private static partial Regex VramWord();
    [GeneratedRegex(@"\b(?:temperatures?|temps?|hot|hotter|hottest|cool|cooler|cold|colder|warm|warmer|degrees|overheating)\b")]
    private static partial Regex HotWord();
    [GeneratedRegex(@"\b(?:cpu|processor|load|busy|busier)\b")]
    private static partial Regex CpuWord();
    [GeneratedRegex(@"\bram\b")]
    private static partial Regex RamWord();
    [GeneratedRegex(@"\b(?:usage|use|used|using|uses|free|left|available|much|full|consum\w+|eating|most|percent)\b")]
    private static partial Regex MemoryUse();
    [GeneratedRegex(@"\b(?:what|which|who|whats|top|highest|biggest|show|list)\b.*\b(?:most|top|highest|biggest|consum\w+|eating|taking|hogging|hog|using (?:all|up|so much|the))\b|\btop (?:process|memory|ram)|\bbiggest (?:process|memory|ram)")]
    private static partial Regex Hungry();
    [GeneratedRegex(@"\b(?:disks?|storage|space|drives?|ssd|hard drive)\b")]
    private static partial Regex DiskWord();
    [GeneratedRegex(@"\b(?:network|bandwidth|traffic|internet|downloading|uploading|throughput)\b")]
    private static partial Regex NetWord();
    [GeneratedRegex(@"\buptime\b|\bhow long\b.*\b(?:up|on|running|online)\b|\b(?:last|when)\b.*\b(?:restart\w*|reboot\w*|boot\w*)\b")]
    private static partial Regex UpWord();
    [GeneratedRegex(@"\b(?:alarms?|alerts?|warnings?|wrong|problems?|issues?|trouble|errors?)\b")]
    private static partial Regex WrongWord();

    [GeneratedRegex(@"^(?:and|so|now|then|also|but|ok|okay|please|jarvis|sir|hey|just|again|well|right|current|currently|moment|at|what|which|who|how|when|why|is|are|was|were|be|been|does|do|did|has|have|had|can|could|would|will|you|your|me|i|we|my|our|the|a|an|this|that|there|it|its|they|their|them|these|those|of|on|in|for|to|with|by|from|about|any|some|everything|anything|something|much|many|long|most|more|less|least|top|highest|biggest|lowest|all|both|each|every|other|one|ones|tell|show|give|check|see|look|know|list|get|say|want|need|like|" +
        @"server|servers|machine|machines|device|devices|system|home|cpu|processor|processors|load|busy|busier|gpu|graphics|video|card|vram|ram|memory|swap|disk|disks|storage|space|drive|drives|ssd|hard|network|bandwidth|traffic|internet|downloading|uploading|throughput|uptime|restart|restarted|reboot|rebooted|boot|booted|last|time|temperature|temperatures|temp|temps|hot|hotter|hottest|cool|cooler|cold|colder|warm|warmer|degrees|overheating|containers|container|docker|process|processes|program|programs|app|apps|service|services|production|alarm|alarms|alert|alerts|warning|warnings|wrong|problem|problems|issue|issues|trouble|error|errors|" +
        @"usage|use|used|uses|using|consuming|consumes|consumption|eating|eats|taking|takes|hogging|hog|free|left|remaining|available|full|total|percent|percentage|amount|level|levels|up|down|running|online|offline|alive|reachable|working|doing|correctly|properly|ok|project|projects|website|websites|sites|web|high|higher|low|slow|slower|slowly|reason|cause|caused|causes|causing|come|because|detail|details|detailed|picture|go|status|health|healthy|unhealthy|fine|alright|good|bad|stats|statistics|measurements|report|summary|overview|performance|resources|compare|compared|comparison|versus|vs|difference|between|same|live|number|numbers|going|getting|too|still|really|not|if)$")]
    private static partial Regex Known();
}

/// <summary>Measurements as sentences. Only what was measured is said; what wasn't is said to be missing.</summary>
public static class DeviceSpeech
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static string Gb(double v) => v >= 100 ? F($"{v:0}") : F($"{v:0.#}");
    public static string Size(double mb) => mb is >= 973 and < 1075 ? "1 gigabyte" : mb >= 1000 ? F($"{mb / 1024:0.#} gigabytes") : F($"{mb:0} megabytes");
    private static string List(IReadOnlyList<string> of) => of.Count <= 1 ? string.Concat(of) : $"{string.Join(", ", of.SkipLast(1))} and {of[^1]}";
    private static string Rate(double mbps) => mbps < 1 ? F($"{mbps * 1000:0} kilobits") : F($"{mbps:0.#} megabits");

    /// <summary>One metric of one machine: the part after its name ("is at 29 degrees").</summary>
    public static string Say(string name, DeviceReading r, Metric m, string service = "")
    {
        switch (m)
        {
            case Metric.Cpu:
                return r.CpuPercent is { } cpu ? F($"{name}'s processor is at {cpu:0} percent.") : Missing(name, "processor use");
            case Metric.Temperature:
                return r.CpuTempC is { } c ? F($"{name}'s processor is at {c:0} degrees{(r.Gpu?.TempC is { } g ? F($", and its graphics card at {g:0}") : "")}.{(c >= 85 ? " That's hot." : "")}") : Missing(name, "temperature");
            case Metric.Gpu or Metric.Vram:
                if (r.Gpu is not { } gpu) return Missing(name, "graphics card");
                var parts = new List<string>();
                if (gpu.Percent is { } p && m == Metric.Gpu) parts.Add(F($"at {p:0} percent"));
                if (gpu.TempC is { } gt && m == Metric.Gpu) parts.Add(F($"at {gt:0} degrees"));
                if (gpu is { VramUsedGb: { } vu, VramTotalGb: { } vt }) parts.Add($"using {Gb(vu)} of {Gb(vt)} gigabytes of video memory");
                return parts.Count == 0 ? $"{name} has a {gpu.Name}, but its driver doesn't report {(m == Metric.Vram ? "video memory" : "its use")}."
                    : $"{name}'s {gpu.Name} is {List(parts)}.{(gpu.Percent is null || gpu.VramTotalGb is null ? " Its driver doesn't report the rest." : "")}";
            case Metric.Memory:
                return r is { MemUsedGb: { } mu, MemTotalGb: { } mt } ? F($"{name} is using {Gb(mu)} of {Gb(mt)} gigabytes of RAM, {r.MemPercent:0} percent.{(r.MemPercent >= 90 ? " That's nearly full." : "")}") : Missing(name, "RAM");
            case Metric.Swap:
                return r is { SwapUsedGb: { } su, SwapTotalGb: { } st } ? st == 0 ? $"{name} has no swap." : $"{name} is using {Gb(su)} of {Gb(st)} gigabytes of swap." : Missing(name, "swap");
            case Metric.Disk:
                return r.Disks is not { Count: > 0 } disks ? Missing(name, "storage")
                    : $"{name}: " + string.Join("; ", disks.Select(d => F($"{(d.Name == "/" ? "the main disk" : d.Name)} has {Gb(d.FreeGb)} gigabytes free of {Gb(d.TotalGb)}{(Full(d) ? ", nearly full" : "")}"))) + ".";
            case Metric.Network:
                return r is { NetInMbps: { } i, NetOutMbps: { } o } ? $"{name} is receiving {Rate(i)} and sending {Rate(o)} a second." : Missing(name, "network");
            case Metric.Uptime:
                return r.Uptime is { } up ? $"{name} has been up for {ServerHealth.Duration(up)}." : Missing(name, "uptime");
            case Metric.Containers:
                return Containers(name, r);
            case Metric.Processes:
                return r.Processes is not { Count: > 0 } ps ? Missing(name, "processes")
                    : $"On {name}, the most RAM goes to {ps[0].Name}, {Size(ps[0].MemMb)}{(ps.Count > 1 ? $", then {List(ps.Skip(1).Take(2).Select(p => $"{p.Name} with {Size(p.MemMb)}").ToList())}" : "")}." +
                      (r.Containers?.Where(c => c.Name.Length > 0 && c.MemMb is not null).MaxBy(c => c.MemMb) is { } big ? $" The biggest container is {big.Name}, {Size(big.MemMb!.Value)}." : "");
            case Metric.Busiest:
                var busy = (r.Processes ?? []).Where(p => p.CpuPercent >= 0.5).OrderByDescending(p => p.CpuPercent).Take(3).ToList();
                return r.Processes is not { Count: > 0 } ? Missing(name, "processes")
                    : (busy.Count == 0 ? $"Nothing on {name} is using the processor to speak of." : $"On {name}, the processor goes mostly to {List(busy.Select(p => F($"{p.Name}, {p.CpuPercent:0.#} percent")).ToList())}.") +
                      (r.Containers?.Where(c => c is { Name.Length: > 0, CpuPercent: >= 0.5 }).MaxBy(c => c.CpuPercent) is { } hot ? F($" The busiest container is {hot.Name}, {hot.CpuPercent:0.#} percent.") : "");
            case Metric.Services:
                return Services(name, r, service);
            case Metric.Alarms:
                var wrong = Wrong(r);
                return wrong.Count == 0 ? $"Nothing wrong that I can see on {name}." : $"{name}: {List(wrong)}.";
            case Metric.Details:
                return Details(name, r);
            default:
                return Overview(name, r);
        }
    }

    private static bool Full(DiskReading d) => d.TotalGb > 0 && d.FreeGb / d.TotalGb < 0.1;
    private static string Missing(string name, string what) => $"I don't have a measurement of {name}'s {what}.";

    private static string Containers(string name, DeviceReading r)
    {
        if (r.Containers is not { } all) return Missing(name, "containers");
        if (all.Count == 0) return $"{name} has no containers running.";
        var known = all.Any(c => c.State.Length > 0);
        var say = known ? $"{name} has {all.Count(c => c.State == "running")} of {all.Count} containers running" : $"{name} has {all.Count} container{(all.Count == 1 ? "" : "s")} running";
        var cpu = all.Sum(c => c.CpuPercent ?? 0);
        say += F($", using {Size(all.Sum(c => c.MemMb ?? 0))} of RAM and {cpu:0.#} percent of the processor.");
        if (!known) return say + " I can't see their names or health from here yet.";
        var bad = Sick(all);
        return say + (bad.Count == 0 ? $" {all.Count(c => c.Health == "healthy")} report healthy, none unhealthy." : $" Needs a look: {List(bad)}.") +
            (all.Where(c => c.MemMb is not null).OrderByDescending(c => c.MemMb).Take(2).ToList() is { Count: > 0 } big ? $" The biggest: {List(big.Select(c => $"{c.Name}, {Size(c.MemMb!.Value)}").ToList())}." : "");
    }

    private static List<string> Sick(IReadOnlyList<ContainerReading> all) =>
        all.Where(c => c.Health == "unhealthy" || c.State is "restarting" or "dead").Select(c => $"{c.Name} is {(c.Health == "unhealthy" ? "unhealthy" : c.State)}").ToList();

    private static string Services(string name, DeviceReading r, string only)
    {
        if (r.Services is not { Count: > 0 } all) return Missing(name, "services");
        if (only.Length > 0) return all.FirstOrDefault(s => s.Name == only) is { } one ? one.Ok ? $"{one.Name} is up on {name}, sir. It answered just now." : $"{one.Name} on {name} isn't well: {one.Detail}." : Missing(name, only);
        var down = all.Where(s => !s.Ok).ToList();
        return (down.Count == 0 ? all.Count == 1 ? $"{all[0].Name} on {name} is up." : $"All {all.Count} services I check on {name} are up: {List(all.Select(s => s.Name).ToList())}."
            : $"On {name}, {List(down.Select(s => $"{s.Name} isn't well ({s.Detail})").ToList())}. {(all.Count > down.Count ? $"Up: {List(all.Where(s => s.Ok).Select(s => s.Name).ToList())}." : "")}".TrimEnd()) +
            (r.FailedUnits is { Count: > 0 } f ? $" Failed on the system: {List(f)}." : "");
    }

    private static List<string> Wrong(DeviceReading r)
    {
        var wrong = new List<string>();
        if (r.CpuTempC >= 85) wrong.Add("the processor is hot");
        if (r.MemPercent >= 90) wrong.Add("RAM is nearly full");
        if (r.SwapTotalGb > 0 && r.SwapUsedGb / r.SwapTotalGb >= 0.75) wrong.Add(F($"its swap is {100 * r.SwapUsedGb / r.SwapTotalGb:0} percent full"));
        wrong.AddRange((r.Disks ?? []).Where(Full).Select(d => $"{(d.Name == "/" ? "the main disk" : d.Name)} is nearly full"));
        wrong.AddRange((r.Services ?? []).Where(s => !s.Ok).Select(s => $"{s.Name} {s.Detail}"));
        wrong.AddRange(Sick(r.Containers ?? []));
        if (r.FailedUnits is { Count: > 0 } f) wrong.Add($"{List(f)} {(f.Count == 1 ? "has" : "have")} failed");
        wrong.AddRange((r.Alarms ?? []).Select(a => $"its monitoring raises \"{a}\""));
        return wrong;
    }

    /// <summary>How it is, short enough to listen to: the three numbers that matter, or only what needs a look. The rest is one "tell me more" away.</summary>
    private static string Overview(string name, DeviceReading r)
    {
        var wrong = Wrong(r);
        if (wrong.Count > 0) return $"{name} is running, but {List(wrong.Take(3).ToList())}{(wrong.Count > 3 ? $", and {wrong.Count - 3} more" : "")}.";
        var parts = new List<string>();
        if (r.CpuPercent is { } cpu) parts.Add(F($"processor {cpu:0} percent"));
        if (r.CpuTempC is { } c) parts.Add(F($"{c:0} degrees"));
        if (r.MemPercent is { } mem) parts.Add(F($"RAM {mem:0} percent"));
        return parts.Count == 0 ? $"{name} is doing well." : $"{name} is doing well: {List(parts)}.";
    }

    private static string Details(string name, DeviceReading r)
    {
        var parts = new List<string>();
        if (r.CpuPercent is { } cpu) parts.Add(F($"processor at {cpu:0} percent{(r.CpuTempC is { } c ? F($" and {c:0} degrees") : "")}"));
        if (r is { MemUsedGb: { } mu, MemTotalGb: { } mt }) parts.Add($"RAM {Gb(mu)} of {Gb(mt)} gigabytes");
        if (r.MainDisk is { } disk) parts.Add($"{Gb(disk.FreeGb)} gigabytes free on the disk");
        if (r.Containers is { Count: > 0 } all) { var on = all.Count(c => c.State is "" or "running"); parts.Add($"{on} container{(on == 1 ? "" : "s")} running"); }
        if (r.Uptime is { } up) parts.Add($"up for {ServerHealth.Duration(up)}");
        var wrong = Wrong(r);
        return $"{name}: {List(parts)}.{(wrong.Count == 0 ? " Nothing wrong that I can see." : $" To look at: {List(wrong)}.")}";
    }

    public static string Compare(IReadOnlyList<(string Name, DeviceReading Reading)> all, IReadOnlyList<Metric> metrics)
    {
        var rows = metrics is [Metric.Overview] ? [Metric.Cpu, Metric.Temperature, Metric.Memory, Metric.Disk] : metrics;
        var said = new List<string>();
        foreach (var m in rows)
        {
            (string What, Func<DeviceReading, double?> Of, Func<DeviceReading, string> Say, string More)? row = m switch
            {
                Metric.Cpu => ("Processor", r => r.CpuPercent, r => F($"{r.CpuPercent:0} percent"), "is busier"),
                Metric.Temperature => ("Temperature", r => r.CpuTempC, r => F($"{r.CpuTempC:0} degrees"), "is hotter"),
                Metric.Memory => ("RAM", r => r.MemPercent, r => F($"{Gb(r.MemUsedGb ?? 0)} of {Gb(r.MemTotalGb ?? 0)} gigabytes, {r.MemPercent:0} percent"), "is fuller"),
                Metric.Swap => ("Swap", r => r.SwapUsedGb, r => $"{Gb(r.SwapUsedGb ?? 0)} gigabytes", "uses more"),
                Metric.Disk => ("Free disk", r => r.MainDisk?.FreeGb, r => $"{Gb(r.MainDisk!.FreeGb)} gigabytes", "has more"),
                Metric.Uptime => ("Uptime", r => r.Uptime?.TotalMinutes, r => ServerHealth.Duration(r.Uptime ?? default), "has been up longer"),
                Metric.Network => ("Network", r => r.NetInMbps + r.NetOutMbps, r => $"{Rate((r.NetInMbps ?? 0) + (r.NetOutMbps ?? 0))} a second", "is busier"),
                Metric.Gpu => ("Graphics card", r => r.Gpu?.TempC, r => F($"{r.Gpu!.TempC:0} degrees{(r.Gpu.Percent is { } p ? F($", {p:0} percent") : "")}"), "is hotter"),
                Metric.Vram => ("Video memory", r => r.Gpu?.VramUsedGb, r => $"{Gb(r.Gpu!.VramUsedGb ?? 0)} gigabytes", "uses more"),
                Metric.Containers => ("Containers", r => r.Containers?.Count, r => $"{r.Containers!.Count}", "runs more"),
                _ => null,
            };
            if (row is not { } w) { said.AddRange(all.Select(a => Say(a.Name, a.Reading, m))); continue; }
            var known = all.Where(a => w.Of(a.Reading) is not null).ToList();
            if (known.Count < all.Count && metrics is not [Metric.Overview]) said.AddRange(all.Except(known).Select(a => Missing(a.Name, w.What.ToLowerInvariant())));
            if (known.Count == 0) continue;
            var line = $"{w.What}: {List(known.Select(a => $"{a.Name} {w.Say(a.Reading)}").ToList())}";
            var order = known.OrderByDescending(a => w.Of(a.Reading)).ToList();
            if (rows.Count == 1 && order.Count > 1 && w.Say(order[0].Reading) != w.Say(order[1].Reading)) line += $". {char.ToUpperInvariant(order[0].Name[0])}{order[0].Name[1..]} {w.More}";
            said.Add(line + ".");
        }
        return string.Join(" ", said);
    }
}

/// <summary>A question about his machines, measured now and answered by rule: no model, so no made-up numbers.</summary>
public sealed class DeviceDialog(DeviceRegistry registry, IDeviceMonitor monitor)
{
    private readonly DeviceTalk _talk = new(registry);
    public DeviceTalk Talk => _talk;

    /// <summary>Finds the cause for a "why" (Watch.WatchTalk). Null: it isn't one he can look into.</summary>
    public Func<DeviceQuestion, IReadOnlyList<DeviceAnswer>, DateTime, string?>? Why { get; set; }
    /// <summary>Hears about every other answer, so follow-ups are about the newest one.</summary>
    public Action<DeviceQuestion, IReadOnlyList<DeviceAnswer>, DateTime>? Told { get; set; }

    public async Task<DialogReply?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        if (_talk.Parse(request, now) is not { } q) return null;
        if (q.Change) return new(q.Devices[0].Control is null ? $"I can only look at {Name(q.Devices[0])}, not change anything on it."
            : $"I can't do that on {Name(q.Devices[0])}. There I only start, stop and restart what you've approved, close approved apps, and read logs.", false);
        var read = await Task.WhenAll(q.Devices.Select(d => monitor.ReadAsync(d, ct))).ConfigureAwait(false);
        _talk.Note(q, now);
        if (q.Why && Why?.Invoke(q, read, now) is { } cause) return new(cause, true);
        Told?.Invoke(q, read, now);
        var said = new List<string>();
        var ok = read.Where(a => a.Reading is not null).ToList();
        if (q.Compare && ok.Count > 1) said.Add(DeviceSpeech.Compare(ok.Select(a => (Name(a.Device), a.Reading!)).ToList(), q.Metrics));
        else foreach (var a in ok) said.AddRange(q.Metrics.Select(m => DeviceSpeech.Say(Name(a.Device), a.Reading!, m, q.ServiceName)));
        said.AddRange(read.Where(a => a.Reading is null).Select(a => $"I can't get measurements from {Name(a.Device)} right now: {a.Problem}.{(a.Device.Kind == "pc" ? " It may be off or asleep." : "")}"));
        var text = string.Join(" ", said.Select(s => char.ToUpperInvariant(s[0]) + s[1..]));
        return new(text, ok.Count == read.Length);
    }

    public static string Name(Device d) => d.IsSelf ? "my server" : d.Name;

    /// <summary>For the model: which machines there are, and that numbers about them aren't its to give.</summary>
    public string? Note() => registry.All.Count < 2 ? null
        : $" His machines: {string.Join("; ", registry.All.Select(d => $"{d.Name} ({(d.IsSelf ? "you run on it" : d.Role)})"))}. You can change nothing on them yourself. You have no measurements here, so never state any; tell him to ask \"how is {registry.All.First(d => !d.IsSelf).Name} doing\".";
}
