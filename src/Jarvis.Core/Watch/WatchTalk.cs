using System.Text.RegularExpressions;
using Jarvis.Core.Devices;

namespace Jarvis.Core.Watch;

/// <summary>
/// Talking about incidents: "what happened?", "why?", "how serious is it?", "what should I do?", "tell me more", "has it happened
/// before?", and telling him about maintenance and quiet. Answers come from the history and from what's measured now, never the model.
/// </summary>
public sealed partial class WatchTalk(DeviceRegistry registry, Incidents incidents, Trend trend, WatchSettings settings, DeviceTalk machines)
{
    private List<Incident> _about = [];
    private DateTime _aboutAt;
    private bool _briefly;

    /// <summary>Sends a test to his phone; wired up by the server.</summary>
    public Func<string>? Test { get; set; }
    /// <summary>Whether notifications can reach a phone at all, as a sentence.</summary>
    public Func<DateTime, string>? Delivery { get; set; }

    private string Name(string id) => registry.Find(id) is { } d ? DeviceDialog.Name(d) : id;
    private void About(IEnumerable<Incident> what, DateTime now) => (_about, _aboutAt, _briefly) = (what.ToList(), now, false);

    /// <param name="follows">The last thing talked about was his machines: only then a bare "why?" or "how serious is it?" is about them.</param>
    public string? Handle(string request, DateTime now, bool follows)
    {
        var t = DeviceTalk.Plain(request);
        if (t.Length == 0 || Remember().IsMatch(t)) return null;
        if (TestWords().IsMatch(t)) return Test?.Invoke() ?? "Notifications aren't set up.";
        if (Muting().IsMatch(t))
        {
            if (Resume().IsMatch(t)) { incidents.Mute(null); incidents.Save(); return "Notifications are on again."; }
            var until = now + (Length(t, now) ?? TimeSpan.FromHours(1));
            incidents.Mute(until);
            incidents.Save();
            return $"No notifications until {Clock(until, now)}. I keep watching and write everything down.";
        }
        if (DeliveryWords().IsMatch(t)) return Delivery?.Invoke(now);
        if (Maintenance(t, request, now) is { } m) return m;

        if (follows && _about.Count > 0 && now - _aboutAt < TimeSpan.FromMinutes(10) && FollowUp(t, now) is { } more) { _aboutAt = now; return more; }
        if (!History().IsMatch(t) || Other().IsMatch(t)) return null;

        var named = machines.Named(request).Select(d => d.Id).ToList();
        var bare = named.Count == 0 && !Topic().IsMatch(t);
        var since = Since(t, now);
        var all = incidents.All.Where(i => !i.Maintenance && (named.Count == 0 || named.Contains(i.Device)) && (i.Open || i.Started >= since)).OrderByDescending(i => i.Open).ThenByDescending(i => i.Level).ThenByDescending(i => i.Started).ToList();
        var worth = all.Where(i => i.Level > Level.Notice).ToList();
        // "What happened?" on its own could be about anything: only taken when something did happen that he was told about.
        if (bare && !follows && !worth.Any(i => i.Told is { } told && now - told < TimeSpan.FromHours(24))) return null;
        if (LastOne().IsMatch(t) && worth.Where(i => i.Told is not null).MaxBy(i => i.Told) is { } last) worth = [last];
        if (worth.Count == 0)
        {
            var small = all.Count == 0 ? "" : $" Only small things: {string.Join("; ", all.Take(2).Select(i => $"on {Name(i.Device)}, {i.What}"))}.";
            About(all, now);
            return $"Nothing important{(named.Count > 0 ? $" on {string.Join(" and ", named.Select(Name))}" : "")} since {(incidents.Began is { } began && began > since ? $"I started watching, {Telling.When(began, now)}" : Telling.When(since, now).Replace("at ", ""))}.{small}";
        }
        About(worth, now);
        var say = Telling.Say(worth[0], Name(worth[0].Device), now);
        return worth.Count == 1 ? say : $"{say} And {worth.Count - 1} more: {string.Join("; ", worth.Skip(1).Take(2).Select(i => Telling.Title(i, Name(i.Device))))}{(worth.Count > 3 ? "; and others" : "")}.";
    }

    private string? FollowUp(string t, DateTime now)
    {
        var i = _about[0];
        if (Again().IsMatch(t))
        {
            var before = incidents.Before(i, now);
            return before.Count == 0 ? "Not in the last 30 days, or not since I started watching." : $"Yes, {(before.Count == 1 ? "once" : $"{before.Count} times")} in the last 30 days. The last time was {Telling.When(before[0].Started, now)}, for {Telling.Lasted(before[0], now)}.";
        }
        if (Still().IsMatch(t)) return i.Open && i.Id.Length > 0 ? $"It's still there, since {Telling.When(i.Started, now).Replace("at ", "")}." : i.Id.Length == 0 ? null : $"Yes, it ended {Telling.When(i.Ended ?? now, now)}.";
        if (Serious().IsMatch(t)) return i.Serious;
        if (Advice().IsMatch(t)) return i.Do;
        if (BareWhy().IsMatch(t)) return i.Why;
        if (SinceWhen().IsMatch(t) && i.Id.Length > 0) return $"It started {Telling.When(i.Started, now)}.";
        if (MoreWords().IsMatch(t)) return _briefly ? null : $"{i.Do} {i.Details}{(_about.Count > 1 ? $" Also: {string.Join(" ", _about.Skip(1).Take(3).Select(x => Telling.Say(x, Name(x.Device), now)))}" : "")}".Trim();
        return null;
    }

    /// <summary>"Why is the swap so high?": looked into with what was measured this moment.</summary>
    public string? Why(DeviceQuestion q, IReadOnlyList<DeviceAnswer> read, DateTime now)
    {
        var found = Look(q, read, now);
        if (found.Count == 0)
            return read.All(a => a.Reading is not null) && q.Metrics is [Metric.Overview] or [Metric.Alarms] ? $"I see nothing wrong on {string.Join(" and ", read.Select(a => DeviceDialog.Name(a.Device)))} right now, so I can't give you a cause." : null;
        About(found, now);
        return string.Join(" ", found.Select(i => i.Level == Level.Notice && i.What.EndsWith('.') ? $"{i.What} {i.Why}" : $"{Telling.Title(i, Name(i.Device))}. {i.Why}{(found.Count == 1 ? " " + i.Serious : "")}"));
    }

    /// <summary>He was just told how a machine is: "why?" and "what should I do?" are about that from now on, not about something earlier.</summary>
    public void Noted(DeviceQuestion q, IReadOnlyList<DeviceAnswer> read, DateTime now) =>
        (_about, _aboutAt, _briefly) = (Look(q, read, now), now, true); // "tell me more" is then the machine's full report

    private List<Incident> Look(DeviceQuestion q, IReadOnlyList<DeviceAnswer> read, DateTime now)
    {
        var found = new List<Incident>();
        foreach (var a in read)
        {
            var open = incidents.OpenNow.Where(i => i.Device == a.Device.Id).ToList();
            var (wrong, _) = Checks.Look(a, settings, new DeviceMemory { Running = new(incidents.Memory(a.Device.Id).Running), OldUnits = incidents.Memory(a.Device.Id).OldUnits }, (k, s) => open.Any(i => i.Kind == k && i.Subject == s), now);
            var kinds = q.Metrics.SelectMany(KindsOf).ToList();
            var asked = wrong.Where(w => kinds.Contains(w.Kind)).OrderByDescending(w => w.Level).ToList();
            if (asked.Count == 0 && kinds.Count > 0 && q.Metrics is not [Metric.Overview] and not [Metric.Alarms])
                // Not over any limit: he still gets the reason for the number.
                asked = kinds.Take(1).Where(_ => a.Reading is not null).Select(k => new Finding(k, k == Kinds.Disk ? a.Reading!.MainDisk?.Name ?? "" : "", Level.Notice, 0, DeviceSpeech.Say(DeviceDialog.Name(a.Device), a.Reading!, q.Metrics[0]))).ToList();
            foreach (var w in asked.Take(q.Metrics is [Metric.Overview] ? 2 : 1))
            {
                var known = settings.KnownFor(a.Device.Id, w.Kind, now)?.What ?? "";
                var c = Causes.Find(w.Kind, w.Subject, a, open, trend.Earlier(a.Device.Id, now), known);
                var history = open.FirstOrDefault(i => i.Kind == w.Kind && i.Subject == w.Subject);
                found.Add(new Incident { Id = history?.Id ?? "", Device = a.Device.Id, Kind = w.Kind, Subject = w.Subject, Level = w.Level, What = w.What, Why = c.Why, Serious = c.Serious, Do = c.Do, Details = c.Details, Started = history?.Started ?? now });
            }
        }
        return found;
    }

    private static string[] KindsOf(Metric m) => m switch
    {
        Metric.Cpu => [Kinds.Cpu], Metric.Temperature => [Kinds.Temperature, Kinds.GpuTemperature], Metric.Gpu => [Kinds.Gpu, Kinds.GpuTemperature], Metric.Vram => [Kinds.Vram],
        Metric.Memory or Metric.Processes => [Kinds.Memory, Kinds.Pressure], Metric.Swap => [Kinds.Swap, Kinds.Memory], Metric.Disk => [Kinds.Disk], Metric.Containers => [Kinds.Container], Metric.Services => [Kinds.Service, Kinds.Unit],
        Metric.Overview or Metric.Alarms or Metric.Details => [Kinds.Unreachable, Kinds.Service, Kinds.Memory, Kinds.Pressure, Kinds.Temperature, Kinds.Cpu, Kinds.Container, Kinds.Disk, Kinds.Swap, Kinds.Unit],
        _ => [],
    };

    // ------------------------------------------------------------ maintenance

    private string? Maintenance(string t, string request, DateTime now)
    {
        var named = machines.Named(request);
        var word = Regex.IsMatch(t, @"\bmaintenance\b");
        if (word && Finished().IsMatch(t) || named.Count > 0 && DoneThere().IsMatch(t))
        {
            var over = (named.Count > 0 ? named : registry.All).Where(d => incidents.EndMaintenance(d.Id)).ToList();
            incidents.Save();
            return over.Count == 0 ? "No maintenance was going on." : $"Good. I'm watching {string.Join(" and ", over.Select(DeviceDialog.Name))} as usual again.";
        }
        if (word && Asking().IsMatch(t))
        {
            var on = registry.All.Select(d => (d, Until: incidents.MaintenanceUntil(d.Id, now))).Where(x => x.Until is not null).ToList();
            return on.Count == 0 ? "No maintenance is going on." : $"Maintenance: {string.Join(", ", on.Select(x => $"{DeviceDialog.Name(x.d)} until {Clock(x.Until!.Value, now)}"))}.";
        }
        if (!(word && !Asking().IsMatch(t)) && !(named.Count > 0 && Planning().IsMatch(t))) return null;
        if (named.Count == 0) return "On which machine? Say, for example: maintenance on Server One for two hours.";
        var until = now + (Length(t, now) ?? TimeSpan.FromHours(1));
        foreach (var d in named) incidents.Maintain(d.Id, until);
        incidents.Save();
        return $"Understood. I'll write down what happens on {string.Join(" and ", named.Select(DeviceDialog.Name))} without alerting you until {Clock(until, now)}. Tell me when the maintenance is over.";
    }

    private static string Clock(DateTime at, DateTime now) => at.Date == now.Date ? $"{at:H:mm}" : at.Date == now.Date.AddDays(1) ? $"tomorrow at {at:H:mm}" : at.ToString("d MMMM 'at' H:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    /// <summary>"for two hours", "for 30 minutes", "until tomorrow", "tonight". At most a week.</summary>
    internal static TimeSpan? Length(string t, DateTime now)
    {
        if (Regex.IsMatch(t, @"\buntil tomorrow\b|\bovernight\b|\btonight\b|\buntil (?:the )?morning\b")) return now.Date.AddDays(now.Hour < 6 ? 0 : 1).AddHours(8) - now;
        if (Regex.IsMatch(t, @"\b(?:for |the )?(?:today|rest of the day)\b")) return now.Date.AddDays(1) - now;
        if (Regex.IsMatch(t, @"\bhalf an hour\b")) return TimeSpan.FromMinutes(30);
        if (Span().Match(t) is not { Success: true } m) return null;
        var word = m.Groups[1].Value;
        double n = word is "a" or "an" ? 1 : word == "a few" ? 3 : word == "a couple of" ? 2 : double.TryParse(word, out var d) ? d : word switch { "fifteen" => 15, "twenty" => 20, "thirty" => 30, "forty five" => 45, "ninety" => 90, _ => Math.Max(Array.IndexOf(Small, word), 1) };
        var unit = m.Groups[2].Value;
        var span = unit.StartsWith("min", StringComparison.Ordinal) ? TimeSpan.FromMinutes(n) : unit.StartsWith("day", StringComparison.Ordinal) ? TimeSpan.FromDays(n) : TimeSpan.FromHours(n);
        return span < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : span > TimeSpan.FromDays(7) ? TimeSpan.FromDays(7) : span;
    }

    private static DateTime Since(string t, DateTime now) =>
        Regex.IsMatch(t, @"\b(?:month|ever|history)\b") ? now.AddDays(-30) : Regex.IsMatch(t, @"\bweek\b") ? now.AddDays(-7) : Regex.IsMatch(t, @"\byesterday\b") ? now.Date.AddDays(-1)
        : Regex.IsMatch(t, @"\btoday\b") ? now.Date : Regex.IsMatch(t, @"\b(?:last night|overnight|tonight)\b") ? now.Date.AddDays(now.Hour < 12 ? -1 : 0).AddHours(18) : now.AddHours(-24);

    [GeneratedRegex(@"\b(?:for|in|next)?\s*\b(a few|a couple of|an?|\d+|one|two|three|four|five|six|seven|eight|nine|ten|twelve|fifteen|twenty|thirty|forty five|ninety)\s+(minutes?|mins?|hours?|days?)\b")]
    private static partial Regex Span();
    [GeneratedRegex(@"^(?:please |jarvis )*(?:remember|note|forget)\b")]
    private static partial Regex Remember();
    [GeneratedRegex(@"\btest (?:the |my |a )?(?:notifications?|alerts?|push)\b|\b(?:send|give) (?:me |my (?:phone|iphone) )?(?:a |another )?(?:test )?(?:notification|alert)\b|\btest (?:notification|alert)\b")]
    private static partial Regex TestWords();
    [GeneratedRegex(@"\b(?:mute|unmute|silence|pause|stop|resume|turn (?:on|off)|enable|disable|switch (?:on|off)|no more|snooze)\b.*\b(?:alerts?|notifications?|notifying|alerting)\b|\b(?:alerts?|notifications?) (?:on|off)(?: again)?$")]
    private static partial Regex Muting();
    [GeneratedRegex(@"\b(?:unmute|resume|turn on|enable|switch on)\b|\bon(?: again)?$")]
    private static partial Regex Resume();
    [GeneratedRegex(@"\b(?:alerts?|notifications?)\b.*\b(?:working|work|on|set up|arrive|arrived|delivered|get through|reach)\b|\b(?:arrive|arrived|delivered|reach)\b.*\b(?:alerts?|notifications?)\b|\bdid (?:i|my (?:phone|iphone)) (?:get|receive) (?:it|the|that|your)\b.*\b(?:alert|notification)\b")]
    private static partial Regex DeliveryWords();

    [GeneratedRegex(@"\b(?:over|done|finished|complete|completed|end|ended|stop|cancel)\b")]
    private static partial Regex Finished();
    [GeneratedRegex(@"\b(?:i am|i m|im|we are) (?:done|finished) (?:with|on|working)\b")]
    private static partial Regex DoneThere();
    [GeneratedRegex(@"^(?:and |so )*(?:is|are|any|what|which|when|how|does|do)\b")]
    private static partial Regex Asking();
    [GeneratedRegex(@"\b(?:i am|i m|im|i will|i ll|we are|we will)(?: be)?(?: going to| gonna| about to| now| just)?(?: be)? (?:work|working|restart|restarting|reboot|rebooting|update|updating|upgrade|upgrading|shut|shutting|turn|turning|open|opening|add|adding|put|putting|swap|swapping|change|changing|move|moving|clean|cleaning|install|installing|replace|replacing|take|taking|unplug|unplugging)\b")]
    private static partial Regex Planning();

    [GeneratedRegex(@"\bwhat (?:happened|went wrong|broke|failed|did i miss|have i missed)\b|\b(?:did|has|have) (?:anything|something|any\w*)\b.*\b(?:happen(?:ed)?|go wrong|gone wrong|break|broken?|fail(?:ed)?)\b|\bincidents?\b|\b(?:any|recent|last|latest|show|list|what|which|were there)\b.*\b(?:alerts?|notifications?|outages?|failures?)\b|\bwhy did you (?:notify|alert|message|warn)\b|\b(?:any|were there any) problems?\b.*\b(?:today|yesterday|last night|this week|this month|overnight|recently)\b")]
    private static partial Regex History();
    /// <summary>With one of these left in it, "what happened" is about something else.</summary>
    [GeneratedRegex(@"\b(?:in|at|with|to) (?!the (?:first|second|third|night|morning|last|servers?|machines?)|my servers?|server|both|all|this|it)\w+|\b(?:war|news|world|movie|game|show|book|history of|weather|traffic|email|emails|mail)\b")]
    private static partial Regex Other();
    [GeneratedRegex(@"\b(?:incidents?|alerts?|notifications?|outages?|servers?|machines?|problems?|today|yesterday|last night|overnight|this week|miss|missed|notify|warn|message)\b")]
    private static partial Regex Topic();
    [GeneratedRegex(@"\b(?:that|the|your|last|latest) (?:last |latest )?(?:alert|notification|incident)\b|\bwhy did you\b")]
    private static partial Regex LastOne();

    [GeneratedRegex(@"\b(?:happened|happen|seen|had|been) (?:this |it |that )?(?:before|again|earlier)\b|\bhow (?:often|many times)\b|\bfirst time\b|\brecurring\b|\bkeeps? happening\b")]
    private static partial Regex Again();
    [GeneratedRegex(@"^(?:and |so )*(?:is|has) (?:it|that|this)\b(?!.*\b(?:up|running|online|working|on)\b).*\b(?:still|fixed|over|resolved|solved|gone|back|recovered|better)\b")]
    private static partial Regex Still();
    [GeneratedRegex(@"\b(?:serious|bad|dangerous|urgent|critical|severe|worry|worried|worrying|concerned|important)\b")]
    private static partial Regex Serious();
    [GeneratedRegex(@"\bwhat (?:should|can|could|would|do) (?:i|we|you) (?:do|recommend|suggest|advise)\b|\b(?:recommend|recommendation|suggest|suggestion|advice)\b|\bhow (?:do|can|should|would) (?:i|we|you) (?:fix|solve|resolve|stop|free|lower|reduce)\b|\bwhat now\b")]
    private static partial Regex Advice();
    [GeneratedRegex(@"^(?:and |but |so |ok |okay )*(?:why|how come|why is (?:that|it|this)|why did (?:that|it|this) happen|what (?:caused|causes|is causing) (?:it|that|this)|what is (?:the|its) (?:cause|reason)|the reason)$")]
    private static partial Regex BareWhy();
    [GeneratedRegex(@"\bsince when\b|\bwhen did (?:it|that|this)\b|\bhow long (?:has|was) (?:it|that|this) (?:been )?(?:like|going|happening|there|a problem|down)\b")]
    private static partial Regex SinceWhen();
    [GeneratedRegex(@"^(?:please |jarvis |can you |could you |ok |okay |and )*(?:tell me more|more|details?|more details?|go on|explain|elaborate|give me (?:the |more )?details?|in detail|explain (?:it|that|more|in detail).*)$")]
    private static partial Regex MoreWords();
}
