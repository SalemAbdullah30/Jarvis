using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

public sealed record AgendaReply(string Say, bool Ok = true);

/// <summary>
/// Talking about what's to come: "remind me …", "set a timer", "wake me at 7", "every day at 9 open Firefox", "what's on my agenda?", "make
/// that 8 instead", "cancel it", "snooze". By rule, never by the model: a reminder at a made-up time is worse than a question.
/// </summary>
/// <param name="runnable">Whether something is a request JARVIS carries out by rule, so it can be scheduled.</param>
public sealed partial class AgendaTalk(Agenda agenda, Func<string, bool> runnable)
{
    public const string Alarm = "Your alarm", Wake = "Time to wake up";
    private string? _lastId;
    private DateTime _lastAt;
    private (string Kind, string Text, DateTime Until)? _asked; // "When should I remind you?"
    private AgendaItem? _fired;
    private DateTime _firedAt;

    /// <summary>Whether it sets a reminder, timer or alarm.</summary>
    public static bool Sets(string request) => Regex.IsMatch(ListenGate.StripName(request).Trim(), @"^(?:please )?(?:remind me|set (?:me )?(?:a|an|the|my) (?:\w+ ){0,3}(?:timer|alarm|reminder)|wake me|start a (?:\w+ ){0,3}timer)\b", RegexOptions.IgnoreCase);

    /// <summary>One of these just went off: "snooze" and "remind me again in an hour" are about it.</summary>
    public void Fired(AgendaItem item, DateTime now) => (_fired, _firedAt) = (item, now);

    /// <summary>Something else was the subject since: "make it 8" and "cancel that" aren't about the agenda any more.</summary>
    public void Elsewhere() => _lastId = null;

    /// <summary>What was just talked about, for "pause it" and "make it every four hours".</summary>
    public AgendaItem? Last(DateTime now) => _lastId is not null && now - _lastAt < TimeSpan.FromMinutes(5) ? agenda.Find(_lastId) : null;
    public AgendaItem? JustFired(DateTime now) => _fired is not null && now - _firedAt < TimeSpan.FromHours(24) ? agenda.Find(_fired.Id) : null;
    public void About(AgendaItem i, DateTime now) => (_lastId, _lastAt) = (i.Id, now);

    public AgendaReply? Handle(string request, bool his, DateTime now)
    {
        var said = Regex.Replace(ListenGate.StripName(request).Replace('’', '\''), @"\s+", " ").Trim().TrimEnd('.', '!', '?').Trim();
        said = Polite().Replace(said, "");
        var t = said.ToLowerInvariant();

        if (_asked is { } open)
        {
            _asked = null;
            if (now < open.Until && his)
            {
                if (Regex.IsMatch(t, @"^(?:never ?mind|forget it|cancel|no)$")) return new("Very well.");
                var answer = Regex.IsMatch(t, @"^(?:\d{1,2}|" + Hours + ")$") ? "at " + said : said;
                if (TimeWords.Find(answer, now) is { } w && Label(w.Rest).Length < 12) return Added(open.Kind, open.Text, w, now);
            }
        }

        // The words are to be written, translated or looked up, whatever time is in them.
        if (Regex.IsMatch(t, @"^(?:type|write|translate|say|convert|look up|search)\b|\b(?:volume|brightness|zoom)\b.*\b(?:at|to|by) \d{1,3}$")) return null;

        if (Listing().IsMatch(t)) return new(List(t, now));
        if (Aloud().Match(t) is { Success: true } loud) { if (!his) return Only; agenda.Aloud = !loud.Groups["off"].Success; return new(agenda.Aloud ? "I'll say reminders out loud again." : "Reminders will only go to your phone from now on."); }
        if (Alone().Match(t) is { Success: true } alone) { if (!his) return Only; agenda.Proactive = !alone.Groups["off"].Success; return new(agenda.Proactive ? "I'll speak up by myself when something is worth it." : "I'll only speak when spoken to. Reminders and outages still reach you."); }

        if (Snooze().Match(t) is { Success: true } && _fired is { } last && now - _firedAt < TimeSpan.FromMinutes(30))
        {
            var span = TimeWords.Span(t) ?? TimeSpan.FromMinutes(10);
            var again = agenda.Add(last.Kind == AgendaItem.Do ? AgendaItem.Do : AgendaItem.Remind, last.Text, now + span);
            About(again, now);
            return new($"I'll remind you again {TimeWords.Say(again.Due, now)}: {last.Text}.");
        }

        if (Briefings(said, t, his, now) is { } briefing) return briefing;

        if (Cancel().Match(t) is { Success: true } c) return his ? CancelIt(c, now) : Only;
        if (Change().Match(said) is { Success: true } ch && ChangeIt(ch, now) is { } changed) return his ? changed : Only;

        if (TimerWords().IsMatch(t) && TimeWords.Span(t) is { } length)
        {
            var name = Regex.Match(t, @"\b(?:for|called|named)\s+(?:the |my )?(?!\d|an?\b|half|one|two|three|four|five|six|seven|eight|nine|ten|fifteen|twenty|thirty)(?<x>[a-z ]{2,30})$|\b(?<x>[a-z]+) timer\b").Groups["x"].Value;
            name = Regex.IsMatch(name, @"^(?:a|an|the|another|new|minutes?|hours?|seconds?|my|)$") ? "" : name.Trim();
            var item = agenda.Add(AgendaItem.Timer, $"Your {(name.Length > 0 ? name : Words(length))} timer is done", now + length);
            About(item, now);
            return new($"{Up(Words(length))}, starting now.");
        }
        if (TimerWords().IsMatch(t) && !t.Contains("alarm")) return Regex.IsMatch(t, @"^(?:set|start)\b") ? new("For how long?", false) : null;

        if (AlarmWords().IsMatch(t))
        {
            if (!his) return Only;
            if (TimeWords.Find(said, now, alarm: true) is { } wake) return Added(AgendaItem.Remind, t.Contains("wake") ? Wake : Alarm, wake, now);
            _asked = (AgendaItem.Remind, Alarm, now.AddMinutes(2));
            return new("For what time?");
        }

        if (Reminding().Match(said) is { Success: true } rm)
        {
            if (!his) return Only;
            var body = said.Remove(rm.Index, rm.Length).Trim();
            if (LongSecret(body)) return new("I won't keep passwords, keys or codes, not even in a reminder.", false);
            var when = TimeWords.Find(body, now);
            var label = Label(when?.Rest ?? body);
            if (when is null)
            {
                if (label.Length < 2) return new("What should I remind you of, and when?", false);
                _asked = (AgendaItem.Remind, label, now.AddMinutes(2));
                return new("When should I remind you?");
            }
            // "Remind me at 8 to give me the news": telling him to ask for it would be silly.
            if (label.Length < 2) return new("Remind you of what? Say it again with what it's about.", false);
            return Added(AgendaItem.Remind, label, when, now);
        }

        // "Every day at 9 open Firefox", "in ten minutes close the browser": a request with a time in it that he'd otherwise do now.
        if (Until().IsMatch(t) || Asks().IsMatch(t) && !Regex.IsMatch(t, @"\b(?:every|each|daily)\b")) return null;
        if (TimeWords.Find(said, now) is not { Exact: true } later) return null;
        var what = Label(later.Rest);
        if (what.Length < 3 || !runnable(what)) return null;
        if (!his) return Only;
        return Added(AgendaItem.Do, what, later, now);
    }

    private static readonly AgendaReply Only = new("Only the owner can change my schedule. Ask me from your phone, or record your voice with jarvis enroll.", false);

    private AgendaReply Added(string kind, string text, WhenSaid when, DateTime now)
    {
        if (agenda.Items.Count >= 200) return new("My agenda is full, two hundred entries. Cancel some first.", false);
        if (when.Every is { Minutes: > 0 and < 5 }) return new("Every five minutes is the most often I'll do something by myself.", false);
        // A check that comes several times a day is only worth a notification when it finds something.
        var quietly = kind == AgendaItem.Do && when.Every is { Minutes: > 0 and < 1440 } && AutomationTalk.Judges(text);
        // The same thing again is a change of its time, not a second one.
        if (when.Every is not null && agenda.Items.FirstOrDefault(i => i.Kind == kind && i.Every is not null && i.Text.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)) is { } same) agenda.Remove(same.Id);
        else if (agenda.Items.FirstOrDefault(i => i.Kind == kind && i.Every is null && i.Due == when.At && i.Text.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)) is { } twice) { About(twice, now); return new($"That's on my agenda already, {TimeWords.Say(twice.Due, now)}."); }
        var item = agenda.Add(kind, text, when.At, when.Every);
        if (quietly) agenda.Edit(item.Id, i => i.OnlyProblems = true);
        About(item, now);
        var time = when.Every?.Say(when.At) ?? TimeWords.Say(when.At, now);
        var first = when.Every is not null && when.At.Date != now.Date && when.Every.Minutes == 0 ? $", starting {TimeWords.Say(when.At, now).Split(" at ")[0]}" : "";
        return new(kind == AgendaItem.Do ? $"Scheduled {time}{first}: {text}.{(quietly ? " I'll only notify you when something is wrong. Say \"tell me every time\" to hear each result." : "")}" : text is Alarm or Wake ? $"Alarm set {time}{first}." : $"I'll remind you {time}{first}: {text}.");
    }

    /// <summary>
    /// "Set my morning briefing to 7:30", "evening briefing every weekday at 9", "turn off my briefings", "when is my morning briefing?". By
    /// themselves they only come once he has chosen a time. "Morning briefing" alone is asking for it now, and isn't for here.
    /// </summary>
    private AgendaReply? Briefings(string said, string t, bool his, DateTime now)
    {
        if (BriefingWords().Match(t) is not { Success: true } b) return null;
        string[] every_ = [DayBrief.MorningRequest, DayBrief.EveningRequest, DayBrief.WeeklyRequest];
        var one = b.Groups["which"].Success ? b.Groups["which"].Value : Regex.Match(t, @"\b(?:morning|evening|night)\b").Value;
        var kinds = one is "week" or "weekly" ? [DayBrief.WeeklyRequest] : one == "morning" ? [DayBrief.MorningRequest] : one is "evening" or "night" or "nightly" ? new[] { DayBrief.EveningRequest } : every_;
        // "Change my briefing to 9" with only one switched on, "a daily briefing at 8 am": it's plain which.
        if (kinds.Length > 1 && agenda.Items.Where(i => i.Kind == AgendaItem.Do && every_.Contains(i.Text)).ToList() is [var only] && Regex.IsMatch(t, @"^(?:change|move|make|set|pause|turn off|cancel|stop|delete)\b")) kinds = [only.Text];
        else if (kinds.Length > 1 && TimeWords.Find(said, now, alarm: true) is { } daily) kinds = [daily.At.Hour < 12 ? DayBrief.MorningRequest : DayBrief.EveningRequest];
        var there = agenda.Items.Where(i => i.Kind == AgendaItem.Do && kinds.Contains(i.Text)).ToList();
        if (Regex.IsMatch(t, @"^(?:turn off|switch off|cancel|stop|disable|delete|remove|no more)\b"))
        {
            if (!his) return Only;
            foreach (var i in there) agenda.Remove(i.Id);
            return new(there.Count == 0 ? "That isn't switched on: it only comes when you ask for it." : $"Switched off: {string.Join(" and ", there.Select(i => i.Text))}. You can still ask for it any time.");
        }
        if (Regex.IsMatch(t, @"^(?:when|what time|at what time|is|are)\b"))
            return new(there.Count == 0 ? "No automatic briefing is set. Say, for example: set my morning briefing to 7:30." : string.Join(" ", there.Select(i => $"Your {i.Text} comes {i.Every?.Say(i.Due) ?? TimeWords.Say(i.Due, now)}.")));
        var ordered = Regex.IsMatch(t, @"\b(?:set|make|move|change|schedule|turn on|switch on|enable|send|put|start|every|each|daily)\b");
        var when = TimeWords.Find(Regex.Replace(Regex.Replace(said, @"\b(?:morning|evening|night|nightly|weekly|daily)(?= (?:summary )?brief)", "", RegexOptions.IgnoreCase), @"\b(?:to|for) (?=(?:sun|mon|tues|wednes|thurs|fri|satur)day)", "on ", RegexOptions.IgnoreCase), now, alarm: true);
        if (when is null) return ordered && Regex.IsMatch(t, @"\b(?:set|schedule|turn on|switch on|enable|change|move)\b") ? new("At what time? Say, for example: set my morning briefing to 7:30.", false) : null;
        if (!ordered && !when.Exact) return null;
        if (!his) return Only;
        if (kinds.Length > 1) return new("Which one, the morning, the evening or the weekly briefing?", false);
        // "Morning briefing at 7:30", said in the afternoon, still means half past seven in the morning.
        var clock = when.At.TimeOfDay;
        if (!Regex.IsMatch(t, @"\d\s*[ap]\.?m\b|\b(?:noon|midnight|1[3-9]|2[0-3]):?\b")) clock = new TimeSpan(clock.Hours % 12 + (kinds[0] == DayBrief.EveningRequest ? 12 : 0), clock.Minutes, 0);
        var weekly = kinds[0] == DayBrief.WeeklyRequest;
        // A week begins on the day after the weekend, unless he names another.
        var day = Regex.IsMatch(t, @"\b(?:sun|mon|tues|wednes|thurs|fri|satur)days?\b") ? when.At.DayOfWeek : there.FirstOrDefault()?.Every?.Days is [var had] ? had : (DayOfWeek)(((int)TimeWords.Weekend[^1] + 1) % 7);
        if (TimeWords.Weekend.Contains(DayOfWeek.Sunday) && !Regex.IsMatch(t, @"\b(?:sun|mon|tues|wednes|thurs|fri|satur)days?\b") && there.Count == 0) day = DayOfWeek.Monday;
        var every = weekly ? new Repeat(Days: [day]) : when.Every is { Minutes: 0 } e ? e : new Repeat(Days: Enum.GetValues<DayOfWeek>());
        foreach (var i in there) agenda.Remove(i.Id);
        var item = agenda.Add(AgendaItem.Do, kinds[0], every.Next(now.Date + clock, now), every);
        About(item, now);
        return new($"Your {item.Text} will come {every.Say(item.Due)}. The first one is {TimeWords.Say(item.Due, now)}.");
    }

    private AgendaReply? CancelIt(Match c, DateTime now)
    {
        var what = c.Groups["what"].Value.Trim();
        if (c.Value.StartsWith("stop", StringComparison.Ordinal) && !c.Groups["noun"].Success && !c.Groups["all"].Success) return null; // "stop it" means stop
        var kinds = Regex.IsMatch(c.Value, @"\btimers?\b") ? [AgendaItem.Timer] : new[] { AgendaItem.Remind, AgendaItem.Do, AgendaItem.Timer };
        var all = agenda.Items.Where(i => kinds.Contains(i.Kind)).ToList(); // his alerts are AutomationTalk's
        if (c.Groups["all"].Success)
        {
            var some = Regex.IsMatch(c.Value, @"\breminders?\b") ? all.Where(i => i.Kind == AgendaItem.Remind).ToList() : all;
            foreach (var i in some) agenda.Remove(i.Id);
            return new(some.Count == 0 ? "There was nothing to cancel." : $"Cancelled: {string.Join("; ", some.Take(4).Select(Name))}{(some.Count > 4 ? $"; and {some.Count - 4} more" : "")}.");
        }
        AgendaItem? found;
        if (what.Length == 0 || Regex.IsMatch(what, @"^(?:it|that|this|the last one|that one)$"))
        {
            // "Cancel that" is about the agenda only right after the agenda was the subject; otherwise it means stop.
            found = _lastId is not null && now - _lastAt < TimeSpan.FromMinutes(5) ? all.Find(i => i.Id == _lastId) : null;
            if (found is null && c.Groups["noun"].Success && all.Count == 1) found = all[0];
            if (found is null) return c.Groups["noun"].Success ? new(all.Count == 0 ? "There's nothing on my agenda to cancel." : $"Which one? {List("", now)}", false) : null;
        }
        else found = Match_(all, what, now);
        if (found is null) return c.Groups["noun"].Success ? new($"I found nothing on my agenda about {what}.", false) : null;
        agenda.Remove(found.Id);
        _lastId = null;
        return new($"Cancelled: {Name(found)}.");
    }

    private AgendaReply? ChangeIt(Match m, DateTime now)
    {
        var what = m.Groups["what"].Value.Trim().ToLowerInvariant();
        var to = Regex.Replace(m.Groups["to"].Value.Trim(), @"\s*\binstead$", "", RegexOptions.IgnoreCase);
        var item = Regex.IsMatch(what, @"^(?:it|that|this|the (?:reminder|alarm|timer)|)$") ? now - _lastAt < TimeSpan.FromMinutes(5) ? agenda.Items.FirstOrDefault(i => i.Id == _lastId) : null : Match_(agenda.Items.Where(i => i.Kind != AgendaItem.Watch).ToList(), what, now);
        if (item is null or { Kind: AgendaItem.Watch }) return null;
        if (Regex.IsMatch(to, @"^(?:\d{1,2}|" + Hours + ")$", RegexOptions.IgnoreCase)) to = "at " + to;
        if (TimeWords.Find(to, now, alarm: true) is not { } when || Label(when.Rest).Length > 3) return null;
        // "Make it 8": the day stays, and what repeats keeps repeating.
        var day = Regex.IsMatch(to, @"day|tomorrow|tonight|\bin\b|every|" + "january|february|march|april|may|june|july|august|september|october|november|december", RegexOptions.IgnoreCase);
        var every = when.Every ?? item.Every;
        var clock = when.At.TimeOfDay;
        if (!day && item.Every is { Minutes: 0 } && !Regex.IsMatch(to, @"am|pm|morning|evening|night|noon", RegexOptions.IgnoreCase) && clock.Hours % 12 is var h) // a morning thing stays in the morning
            clock = new TimeSpan(item.Due.Hour < 12 ? h : h + 12, clock.Minutes, 0);
        var at = day || item.Kind == AgendaItem.Timer ? when.At : item.Every is null ? item.Due.Date + clock is var same && same > now ? same : when.At : item.Every.Next(now.Date + clock, now);
        agenda.Move(item.Id, at, every);
        About(item, now);
        return new($"Moved: {Name(item)}, {every?.Say(at) ?? TimeWords.Say(at, now)}.");
    }

    private static AgendaItem? Match_(IReadOnlyList<AgendaItem> all, string what, DateTime now)
    {
        if (TimeWords.Find(what, now) is { Exact: true } w && Label(w.Rest).Length < 3) return all.FirstOrDefault(i => i.Due.TimeOfDay == w.At.TimeOfDay);
        var words = Regex.Matches(what.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}").Select(x => x.Value).Except(["the", "my", "about", "to", "reminder", "of", "for", "that", "scheduled", "task", "alarm"]).ToList();
        return words.Count == 0 ? null : all.Select(i => (i, Hits: words.Count(x => i.Text.Contains(x, StringComparison.OrdinalIgnoreCase)))).Where(x => x.Hits * 2 > words.Count).OrderByDescending(x => x.Hits).Select(x => x.i).FirstOrDefault();
    }

    /// <summary>What's to come today (or tomorrow), without the briefings themselves.</summary>
    public IReadOnlyList<(DateTime At, string Text)> On(DateTime day, DateTime now) =>
        agenda.Items.Where(i => i.Kind == AgendaItem.Remind && !i.Paused).Select(i => (At: i.Due.Date >= day.Date || i.Every is null ? i.Due : i.Every.Next(i.Due, day.Date.AddSeconds(-1)), i.Text)).Where(x => x.At.Date == day.Date && x.At > now).OrderBy(x => x.At).ToList();

    private string List(string t, DateTime now)
    {
        var all = (IReadOnlyList<AgendaItem>)agenda.Items.Where(i => i.Kind != AgendaItem.Watch && !i.Paused).ToList();
        if (Regex.IsMatch(t, @"\btimers?\b")) all = all.Where(i => i.Kind == AgendaItem.Timer).ToList();
        else if (Regex.IsMatch(t, @"\breminders?\b")) all = all.Where(i => i.Kind == AgendaItem.Remind).ToList();
        else if (Regex.IsMatch(t, @"\balarms?\b")) all = all.Where(i => i.Text is Alarm or Wake).ToList();
        var day = t.Contains("tomorrow") ? now.Date.AddDays(1) : t.Contains("today") ? now.Date : (DateTime?)null;
        if (day is { } d) all = all.Where(i => i.Due.Date == d || i.Every is { Minutes: 0 } e && e.Next(i.Due, d.AddSeconds(-1)).Date == d).ToList();
        if (all.Count == 0) return $"Nothing{(day is null ? " on my agenda" : t.Contains("tomorrow") ? " for tomorrow" : " more for today")}.";
        About(all[0], now);
        return $"{(all.Count == 1 ? "One thing" : $"{all.Count} things")}: {string.Join("; ", all.Take(6).Select(i => $"{(i.Kind == AgendaItem.Timer ? $"{i.Text.Replace("Your ", "a ").Replace(" is done", "")}, {Words(i.Due - now)} left" : $"{i.Text}, {i.Every?.Say(i.Due) ?? TimeWords.Say(i.Due, now)}")}"))}{(all.Count > 6 ? $"; and {all.Count - 6} more" : "")}.";
    }

    private static string Name(AgendaItem i) => i.Kind == AgendaItem.Timer ? i.Text.Replace("Your ", "the ").Replace(" is done", "") : i.Text;

    internal static string Words(TimeSpan s)
    {
        static string U(int n, string u) => $"{n} {u}{(n == 1 ? "" : "s")}";
        s = TimeSpan.FromSeconds(Math.Max(1, Math.Round(s.TotalSeconds)));
        if (s.TotalMinutes < 1) return U(s.Seconds, "second");
        if (s.TotalHours < 1) return U(s.Minutes, "minute") + (s.Seconds > 0 && s.Minutes < 5 ? $" and {U(s.Seconds, "second")}" : "");
        return U((int)s.TotalHours, "hour") + (s.Minutes > 0 ? $" and {U(s.Minutes, "minute")}" : "");
    }

    private static string Up(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"to call mum" → "call mum"; the joining words a time leaves behind go.</summary>
    public static string Label(string rest)
    {
        var s = rest.Trim(' ', ',', '.', ':', ';');
        for (var before = ""; before != s;)
        {
            before = s;
            s = Regex.Replace(s, @"^(?:to|that|about|of|at|on|please|and|then|also|,|:)\s+|\s+(?:at|on|by|and|in|please|the)$|^(?:to|that|about|at|on|and|in)$", "", RegexOptions.IgnoreCase).Trim(' ', ',', ':');
        }
        return s;
    }

    private static bool LongSecret(string s) => Jarvis.Core.Chat.LongTermMemory.HasSecret(s);

    private const string Hours = "one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|noon|midnight";
    [GeneratedRegex(@"^(?:(?:please|can you|could you|would you|will you|i want you to|i need you to|i'd like you to|hey|ok|okay)[\s,]+)+|\s+please$", RegexOptions.IgnoreCase)]
    private static partial Regex Polite();
    [GeneratedRegex(@"\b(?:remind me|give me a reminder|set (?:me )?(?:up )?a (?:\w+ )?reminder|create a reminder|make a reminder|add a reminder|don't let me forget|remember to remind me|tell me it's time|(?<=^)remember(?= to\b)|let me know(?= (?:at|in|every|when it's)\b)|notify me(?= (?:at|in|every|to|tomorrow|on)\b))\b(?:\s+again)?", RegexOptions.IgnoreCase)]
    private static partial Regex Reminding();
    [GeneratedRegex(@"\b(?:(?<which>morning|evening|night|nightly|weekly|week) )?(?:summary )?brief(?:ing|ings)\b")]
    private static partial Regex BriefingWords();
    [GeneratedRegex(@"\b(?:timer|count ?down)\b")]
    private static partial Regex TimerWords();
    [GeneratedRegex(@"^(?:set (?:me )?(?:an |my |the |another )?alarm|wake me|alarm (?:at|for|in)|get me up)\b")]
    private static partial Regex AlarmWords();
    [GeneratedRegex(@"^(?:snooze|remind me (?:again|later|about (?:it|that) (?:again )?)|again (?:later|in))\b(?!.*\bto\b)")]
    private static partial Regex Snooze();
    [GeneratedRegex(@"^(?:(?:what(?:'s| is| are)?|show me|list|tell me|read me|do i have|are there|which|how many)\b.*\b(?:reminders?|timers?|alarms?|agenda|scheduled|schedule|coming up)\b.*|how (?:much|long)(?: time)?(?: is)? (?:is )?(?:left|remaining)(?: on (?:the|my) timer)?|what do i have (?:to do )?(?:today|tomorrow)|my (?:reminders|agenda))$")]
    private static partial Regex Listing();
    [GeneratedRegex(@"^(?:cancel|delete|remove|stop|clear|drop|turn off)\s+(?:(?<all>all(?: of)?(?: my| the)?(?: reminders?| timers?| alarms?| scheduled (?:tasks|things)| agenda)|(?:my|the) (?:whole )?agenda|every(?:thing on (?:my|the) agenda| reminder))|(?:the |my |that |this )?(?<noun>reminder|timer|alarm|scheduled task|schedule|scheduled)(?:\s+(?:about|to|for|of|at)?\s*(?<what>.+))?|(?:the |my )?(?<what>.+?)\s+(?<noun>reminder|timer|alarm|schedule)|(?<what>it|that))$")]
    private static partial Regex Cancel();
    [GeneratedRegex(@"^(?:no[, ]+)?(?:make|change|move|push|reschedule|postpone|shift)\s+(?<what>it|that|this|(?:the |my )?.+?)(?:\s+(?:reminder|alarm|timer|schedule))?\s+(?:to |for |until |at )?(?<to>(?:at |to |in |by )?(?:\d|" + Hours + @"|half|a? ?quarter|tomorrow|tonight|today|next|on |every|monday|tuesday|wednesday|thursday|friday|saturday|sunday).*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Change();
    [GeneratedRegex(@"\b(?<off>don't|do not|stop|no longer|never)?\s*(?:say|saying|read|reading|speak|speaking|announce|announcing)\b.*\breminders?\b(?:.*\b(?:out loud|aloud|in the room|on the (?:tv|speaker)))?")]
    private static partial Regex Aloud();
    [GeneratedRegex(@"^(?<off>stop|don't|turn off|disable|no more)?\s*(?:be |being |turn on |enable |the )?(?:proactive|suggestions|suggesting(?: things)?|proactive (?:help|mode|assistance|suggestions))(?: (?:mode|help|again))?(?: (?<off>off)| on)?$")]
    private static partial Regex Alone();
    [GeneratedRegex(@"\b(?:until|till|since|for the next|last|ago|between|yesterday)\b")]
    private static partial Regex Until();
    [GeneratedRegex(@"^(?:what|when|where|who|why|how|which|is|are|was|were|did|does|do|will|has|have)\b")]
    private static partial Regex Asks();
}
