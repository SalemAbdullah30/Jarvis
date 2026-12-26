using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Assistant;

/// <summary>
/// "Add a task to finish the essay by Friday, high priority", "add a step to it", "what's overdue?", "I finished the essay", "move the essay to
/// Sunday", "how am I doing with my tasks?". By rule: a task is his own words, never the model's.
/// </summary>
/// <param name="reminders">What his agenda has on a day, so "what do I have to do today?" is the whole answer.</param>
public sealed partial class TaskTalk(TaskBook book, Func<DateTime, DateTime, IReadOnlyList<(DateTime At, string Text)>> reminders)
{
    private string? _last, _done;
    private DateTime _lastAt, _askedUntil, _clearUntil;
    private List<string> _listed = [];

    public void Elsewhere() => (_last, _done, _listed) = (null, null, []);
    private void About(string id, DateTime now) => (_last, _lastAt) = (id, now);
    private TaskItem? Last(DateTime now) => _last is not null && now - _lastAt < TimeSpan.FromMinutes(5) ? book.Find(_last) : null;

    /// <summary>Makes a task: never cut into several requests at an "and".</summary>
    public static bool Creates(string request) => Words.Plain(request) is var t && (Create().IsMatch(t) || Onto().IsMatch(t) || StepTo().IsMatch(t));
    /// <summary>Something that may be scheduled or be a step of a routine: a list or a summary.</summary>
    public static bool Reports(string request) => Words.Plain(request) is var t && (Summary().IsMatch(t) || Listing().IsMatch(t) && !NotMine().IsMatch(t));

    private static readonly AgendaReply Only = new("Your tasks are only for you. Ask me from your phone, or record your voice with jarvis enroll.", false);

    public AgendaReply? Handle(string request, bool his, DateTime now)
    {
        var said = Words.Same(request);
        var t = said.ToLowerInvariant();

        if (now < _askedUntil && his)
        {
            _askedUntil = default;
            if (Regex.IsMatch(t, "^(?:never ?mind|forget it|cancel|no|nothing)$")) return new("Very well.");
            if (said.Length > 2 && !t.EndsWith('?') && !Listing().IsMatch(t)) return Make(said, now);
        }
        if (now < _clearUntil && his)
        {
            _clearUntil = default;
            if (Jarvis.Core.Chat.Offers.Accept("Shall I do it?", request) is not null) return new($"Done. {book.Clear()} tasks are gone.");
        }

        if (StepTo().Match(said) is { Success: true } st) return his ? AddStep(st.Groups["s"].Value, st.Groups["x"].Value, now) : Only;
        if (Create().Match(said) is { Success: true } c)
        {
            if (!his) return Only;
            var body = c.Groups["body"].Value.Trim();
            if (body.Length < 2) { _askedUntil = now.AddMinutes(2); return new("What's the task?"); }
            return Make($"{body}{(c.Groups["pri"].Success ? $", {c.Groups["pri"].Value.Trim()}" : "")}{(c.Groups["every"].Success && Deadline(body, now).Every is null ? $" {c.Groups["every"].Value}" : "")}", now);
        }
        if (Onto().Match(said) is { Success: true } on && !Regex.IsMatch(t, @"^add (?:a )?(?:sub ?-?task|step)\b")) return his ? Make(on.Groups["body"].Value + on.Groups["tail"].Value, now) : Only;
        if (Have().Match(said) is { Success: true } have && his && Deadline(have.Groups["body"].Value, now) is { When: not null, Title.Length: >= 4 }) return Make(have.Groups["body"].Value, now);

        if (Summary().Match(t) is { Success: true } sum) return his ? new(Summarize(now, sum.Groups["k"].Value.StartsWith("week", StringComparison.Ordinal) || t.Contains("week"))) : Only;
        if (Clear().Match(t) is { Success: true })
        {
            if (!his) return Only;
            var n = book.Open(now).Count;
            if (n == 0) return new("There are no open tasks.");
            _clearUntil = now.AddSeconds(45);
            return new($"That removes all {n} open tasks. Shall I do it?");
        }
        if (Listing().IsMatch(t) && !NotMine().IsMatch(t)) return his ? List(t, now) : Only;
        if (!his) return null;

        if (StepsOf().Match(t) is { Success: true } so && Match(so.Groups["x"].Value, now, out _) is { } of)
        {
            About(of.Id, now);
            return new(of.Steps.Count == 0 ? $"\"{of.Title}\" has no steps yet. Say: add a step to {of.Title}." : $"{Describe(of, now)}. Done: {Names(of, true)}. Still to do: {Names(of, false)}.");
        }
        if (Undo().Match(t) is { Success: true } u) { if (Reopen(u.Groups["x"].Value, now) is { } back) return back; }
        else if (_done is not null && now - _lastAt < TimeSpan.FromMinutes(2) && Regex.IsMatch(t, "^(?:undo(?: that| it)?|no,? (?:not that one|undo that))$")) return Reopen("", now);

        if (Finish().Match(t) is { Success: true } f && Finished(f, now) is { } done) return done;
        if (Drop().Match(t) is { Success: true } d)
        {
            var x = d.Groups["x"].Value;
            if (Match(x, now, out var which) is { } gone) { book.Remove(gone.Id); _last = null; return new($"Off your list: {gone.Title}."); }
            return which ?? new($"I find no task about {x}.", false);
        }
        if (Rename().Match(said) is { Success: true } r && Match(r.Groups["x"].Value, now, out _) is { } old)
        {
            book.Edit(old.Id, i => i.Title = Up(r.Groups["to"].Value.Trim()));
            About(old.Id, now);
            return new($"It's \"{book.Find(old.Id)!.Title}\" now.");
        }
        if (Prioritize().Match(t) is { Success: true } p && Match(p.Groups["x"].Value, now, out _) is { } rank)
        {
            var level = Level(p.Groups["p"].Value);
            book.Edit(rank.Id, i => i.Priority = level);
            About(rank.Id, now);
            return new($"{rank.Title}: {(level > 0 ? "high" : level < 0 ? "low" : "normal")} priority now.");
        }
        if (Move().Match(t) is { Success: true } m && Match(m.Groups["x"].Value, now, out _) is { } moved && Deadline("x by " + m.Groups["to"].Value, now) is { When: { } to } when)
        {
            book.Edit(moved.Id, i => { i.Due = to; i.AtTime = when.AtTime; if (when.Every is not null) i.Every = when.Every; });
            About(moved.Id, now);
            return new($"Changed: {Describe(book.Find(moved.Id)!, now)}.");
        }
        return null;
    }

    private AgendaReply Make(string body, DateTime now)
    {
        if (Jarvis.Core.Chat.LongTermMemory.HasSecret(body)) return new("I won't keep passwords, keys or codes, not even in a task.", false);
        var steps = new List<string>();
        var listed = false;
        if (Steps().Match(body) is { Success: true } s)
        {
            var list = s.Groups["subs"].Value;
            listed = list.Contains(',');
            steps = (listed || list.Contains(';') ? Regex.Split(list, @"\s*[,;]\s*(?:and\s+|then\s+)*") : Regex.Split(list, @"\s+(?:and then|and|then)\s+")).Select(x => x.Trim(' ', '.')).Where(x => x.Length > 1).ToList();
            body = body[..s.Index];
        }
        var priority = 0;
        if (Rank().Match(body) is { Success: true } p) { priority = Level(p.Groups["p"].Value); body = body.Remove(p.Index, p.Length).Trim(' ', ','); }
        else if (steps.Count > 0 && Rank().Match(steps[^1]) is { Success: true } q) { priority = Level(q.Groups["p"].Value); steps[^1] = steps[^1].Remove(q.Index, q.Length).Trim(' ', ','); steps.RemoveAll(x => x.Length < 2); }
        // "a, b and c": the last two are two.
        if (listed && steps.Count > 1 && Regex.Match(steps[^1], @"^(.+?)\s+and\s+(.+)$") is { Success: true } two) steps = [.. steps.SkipLast(1), two.Groups[1].Value, two.Groups[2].Value];
        var d = Deadline(body, now);
        if (d.When is null && steps.Count > 0 && Deadline(steps[^1], now) is { When: not null, Title.Length: > 1 } late) { d = late with { Title = d.Title }; steps[^1] = late.Title; }
        if (d.Title.Length < 2) { _askedUntil = now.AddMinutes(2); return new("What's the task?"); }
        if (d.Title.Length > 300) return new("That's too long for one task. Say it shorter, and add the parts as steps.", false);
        if (book.Open(now).Count >= 300) return new("Your list is full, three hundred tasks. Finish or remove some first.", false);
        if (book.Open(now).FirstOrDefault(x => x.Title.Equals(d.Title, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            var news = d.When is not null || priority != 0 || steps.Count > 0;
            if (news) book.Edit(same.Id, i => { if (d.When is not null) (i.Due, i.AtTime, i.Every) = (d.When, d.AtTime, d.Every ?? i.Every); if (priority != 0) i.Priority = priority; foreach (var x in steps.Where(x => i.Steps.All(y => !y.Title.Equals(x, StringComparison.OrdinalIgnoreCase)))) i.Steps.Add(new() { Title = Up(x) }); });
            About(same.Id, now);
            return new($"That's already on your list{(news ? ", so I updated it" : "")}: {Describe(book.Find(same.Id)!, now)}.");
        }
        var item = book.Add(new() { Title = d.Title, Priority = priority, Due = d.When, AtTime = d.AtTime, Every = d.Every, Steps = steps.Select(x => new SubTask { Title = Up(x) }).ToList(), Created = now });
        About(item.Id, now);
        return new($"Added: {Describe(item, now)}.");
    }

    public sealed record When_(string Title, DateTime? When, bool AtTime, Repeat? Every);

    /// <summary>The task and its deadline: "by Friday", "due tomorrow at 5", "before the end of the month", "every Sunday".</summary>
    public static When_ Deadline(string body, DateTime now)
    {
        var c = CultureInfo.InvariantCulture;
        const string day = "(?:sun|mon|tues|wednes|thurs|fri|satur)day", month = "(?:january|february|march|april|may|june|july|august|september|october|november|december)";
        const string by = @"\b(?:(?:it's |it is |is |that's )?due(?: date)?|by|before|no later than|(?:with )?(?:a |the )?deadline(?: is| of| on)?)\s+(?:(?:on|by|at|is)\s+)?";
        var o = RegexOptions.IgnoreCase;
        var t = Regex.Replace(body.Trim(), $@"(?:\b(?:by|before|due|at|due by)\s+)?(?:the\s+)?\bend of (?:the |this )?(?<u>day|week|month)\b", m =>
        {
            var u = m.Groups["u"].Value.ToLowerInvariant();
            var last = u == "day" ? now.Date : u == "month" ? new DateTime(now.Year, now.Month, DateTime.DaysInMonth(now.Year, now.Month)) : Enumerable.Range(0, 7).Select(i => now.Date.AddDays(i)).First(d => d.DayOfWeek == TimeWords.Weekend[^1]);
            return last == now.Date ? "today" : $"on {last.ToString("d MMMM", c)}";
        }, o);
        t = Regex.Replace(t, @"(?:\b(?:by|before|due)\s+)?\bnext week\b", _ => $"on {now.AddDays(7).ToString("d MMMM", c)}", o);
        t = Regex.Replace(t, by + $@"(?=(?:next |this )?{day}\b)", "on ", o);
        t = Regex.Replace(t, by + @"(?=(?:tomorrow|today|tonight|the day after|in |every |this (?:morning|afternoon|evening)))", "", o);
        t = Regex.Replace(t, by + $@"(?:the )?(?=\d{{1,2}}(?:st|nd|rd|th)\b)", "on the ", o);
        t = Regex.Replace(t, by + $@"(?=(?:\d{{1,2}} )?{month}\b)", "on ", o);
        t = Regex.Replace(t, by + @"(?=(?:\d|noon|midnight|half|a? ?quarter|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b)", "at ", o);
        t = Regex.Replace(t, $@"(?<!\b(?:on|next|this|every|each|and|,|coming)\s)(?<=\s){day}(?=$|\s+at\b|\s+(?:morning|evening|night|afternoon)\b)", m => "on " + m.Value, o);
        var w = TimeWords.Find(t, now);
        if (w is null || w.Every is { Minutes: > 0 and < 1440 }) return new(Clean(body), null, false, null);
        var at = Regex.IsMatch(t, @"\b\d{1,2}(?::\d\d)?\s*[ap]\.?m\b|\b\d{1,2}:\d\d\b|\b(?:at|half past|quarter)\s+(?:\d|noon|midnight|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)|\b(?:noon|midnight|o'?clock|tonight|(?:in|this|tomorrow) (?:the )?(?:morning|afternoon|evening|night)|\d+ (?:minutes?|hours?)|an hour)\b", o);
        return new(Clean(w.Rest), at ? w.At : w.At.Date, at, w.Every);
    }

    private static string Clean(string s) => Up(Regex.Replace(AgendaTalk.Label(s.Trim(' ', '"', '\'', ',')), @"^(?:a|an|the)\s+(?=(?:task|to-?do)\b)|\s+(?:due|by|before|with|is)$", "", RegexOptions.IgnoreCase).Trim(' ', ',', '"'));
    private static string Up(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    private static int Level(string p) => Regex.IsMatch(p, "high|top|urgent|important|critical", RegexOptions.IgnoreCase) ? 1 : Regex.IsMatch(p, "low|not (?:urgent|important)", RegexOptions.IgnoreCase) ? -1 : 0;
    private static string Names(TaskItem t, bool done) => t.Steps.Where(s => s.Done == done).Select(s => s.Title).ToList() is { Count: > 0 } n ? string.Join(", ", n) : "nothing";

    /// <summary>"Finish the essay, due tomorrow at 5 PM, high priority, 1 of 3 steps done".</summary>
    public static string Describe(TaskItem t, DateTime now)
    {
        var s = t.Title;
        if (t.Every is { } e) s += $", {(t.AtTime ? e.Say(t.Due!.Value) : e.Say(DateTime.Today).Replace(" at 12 AM", ""))}";
        if (t.Due is not null) s += t.Overdue(now) ? $", overdue since {Day(t, now)}" : $", due {Day(t, now)}";
        if (t.Priority != 0) s += t.Priority > 0 ? ", high priority" : ", low priority";
        if (t.Steps.Count > 0) s += t.Steps.Any(x => x.Done) ? $", {t.Steps.Count(x => x.Done)} of {t.Steps.Count} steps done" : $", {t.Steps.Count} step{(t.Steps.Count == 1 ? "" : "s")}";
        return s;
    }

    private static string Day(TaskItem t, DateTime now)
    {
        var d = t.Due!.Value;
        var days = (d.Date - now.Date).Days;
        var day = days switch { 0 => "today", 1 => "tomorrow", -1 => "yesterday", > 1 and < 7 => $"on {d.ToString("dddd", CultureInfo.InvariantCulture)}", _ => $"on {d.ToString(d.Year == now.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture)}" };
        if (t.Overdue(now) && day.StartsWith("on ", StringComparison.Ordinal)) day = day[3..];
        return t.AtTime ? $"{day} at {TimeWords.Clock(d)}" : day;
    }

    private AgendaReply List(string t, DateTime now)
    {
        if (Regex.IsMatch(t, @"\b(?:finish(?:ed)?|complet(?:e|ed)|done)\b") && !Regex.IsMatch(t, @"\b(?:not|unfinished|incomplete|left|haven't|get done|need)\b"))
        {
            var from = t.Contains("yesterday") ? now.Date.AddDays(-1) : t.Contains("week") ? now.Date.AddDays(-7) : t.Contains("month") ? now.Date.AddDays(-30) : t.Contains("today") ? now.Date : now.Date.AddDays(-7);
            var got = book.DoneSince(from).Where(f => !t.Contains("yesterday") || f.At < now.Date).ToList();
            var span = t.Contains("yesterday") ? "yesterday" : t.Contains("month") ? "in the last 30 days" : t.Contains("today") ? "today" : "in the last 7 days";
            return new(got.Count == 0 ? $"No tasks finished {span}." : $"You finished {got.Count} {span}: {string.Join("; ", got.TakeLast(8).Select(f => f.Title))}.");
        }
        var all = book.Open(now);
        var some = t.Contains("overdue") || Regex.IsMatch(t, @"\blate\b") ? all.Where(x => x.Overdue(now)).ToList() : Regex.IsMatch(t, @"\b(?:high|urgent|important|top)\b") ? all.Where(x => x.Priority > 0).ToList()
            : t.Contains("tomorrow") ? all.Where(x => x.DueOn(now.AddDays(1))).ToList() : Regex.IsMatch(t, @"\b(?:today|tonight)\b") ? all.Where(x => x.DueOn(now) || x.Overdue(now)).ToList() : t.Contains("week") ? all.Where(x => x.Deadline < now.Date.AddDays(8)).ToList() : all;
        var which = t.Contains("overdue") ? "overdue" : Regex.IsMatch(t, @"\b(?:high|urgent|important|top)\b") ? "high priority" : "";
        var day = t.Contains("tomorrow") ? now.Date.AddDays(1) : Regex.IsMatch(t, @"\b(?:today|tonight)\b") ? now.Date : (DateTime?)null;
        // "What do I have to do today?" is about the day, reminders too; "my tasks for today" only about tasks.
        var also = day is { } d && !Regex.IsMatch(t, @"\btasks?\b|to-?do list") ? reminders(d, now).Select(r => $"{r.Text}, at {TimeWords.Clock(r.At)}").ToList() : [];
        _listed = some.Take(8).Select(x => x.Id).ToList();
        if (some.Count == 1) About(some[0].Id, now);
        var span2 = day is null ? t.Contains("week") ? " due this week" : "" : day == now.Date ? " for today" : " for tomorrow";
        var tail = also.Count > 0 ? $" On your agenda: {string.Join("; ", also.Take(6))}." : "";
        if (some.Count == 0) return new($"{(also.Count > 0 ? "No tasks" : which.Length > 0 ? $"Nothing {which}" : day is not null && also.Count == 0 && !t.Contains("task") ? "Nothing" : "No open tasks")}{span2}.{tail}{(tail.Length == 0 && all.Count > 0 && (day is not null || which.Length > 0) ? $" You have {all.Count} open task{(all.Count == 1 ? "" : "s")} in all." : "")}");
        var words = some.Count == 1 ? $"One {(which.Length > 0 ? which + " " : "")}task" : $"{some.Count} {(which.Length > 0 ? which + " " : "")}tasks";
        return new($"{words}{span2}: {string.Join("; ", some.Take(8).Select((x, i) => some.Count == 1 ? Describe(x, now) : $"{i + 1}, {Describe(x, now)}"))}{(some.Count > 8 ? $"; and {some.Count - 8} more" : "")}.{tail}");
    }

    /// <summary>For "how am I doing with my tasks?" and the briefings.</summary>
    public string Summarize(DateTime now, bool week)
    {
        var open = book.Open(now);
        var late = open.Where(x => x.Overdue(now)).ToList();
        var next = open.Where(x => !x.Overdue(now) && x.Deadline < now.Date.AddDays(week ? 8 : 2)).ToList();
        var high = open.Where(x => x.Priority > 0 && !late.Contains(x) && !next.Contains(x)).ToList();
        var done = book.DoneSince(week ? now.Date.AddDays(-7) : now.Date);
        if (open.Count == 0) return done.Count == 0 ? "No open tasks." : $"No open tasks. You finished {done.Count} {(week ? "this week" : "today")}.";
        var say = new List<string> { $"{(open.Count == 1 ? "One open task" : $"{open.Count} open tasks")}{(done.Count > 0 ? $", and {done.Count} finished {(week ? "in the last 7 days" : "today")}" : "")}." };
        if (late.Count > 0) say.Add($"Overdue: {Some(late)}.");
        if (next.Count > 0) say.Add($"{(week ? "Due in the next 7 days" : "Due by tomorrow")}: {Some(next)}.");
        if (high.Count > 0) say.Add($"High priority: {Some(high)}.");
        if (late.Count + next.Count + high.Count == 0) say.Add($"First on the list: {Some([.. open])}.");
        return string.Join(" ", say);
        string Some(List<TaskItem> l) => string.Join("; ", l.Take(4).Select(x => $"{x.Title}{(x.Due is null ? "" : $" ({Day(x, now)})")}")) + (l.Count > 4 ? $"; and {l.Count - 4} more" : "");
    }

    /// <summary>For the model, when he talks about his day or his work: what's really on his list.</summary>
    public string? Note(string request, DateTime now)
    {
        if (!Regex.IsMatch(request, @"\b(?:tasks?|to-?dos?|plan(?:ning)?|busy|priorit\w+|focus|productive|my (?:day|week|work)|deadlines?|organi[sz]e|unfinished)\b", RegexOptions.IgnoreCase)) return null;
        var open = book.Open(now);
        return open.Count == 0 ? null : $"His open tasks: {string.Join("; ", open.Take(6).Select(x => Describe(x, now)))}.";
    }

    private AgendaReply? Finished(Match f, DateTime now)
    {
        var x = f.Groups["x"].Value.Trim();
        var sure = f.Groups["mark"].Success || Regex.IsMatch(f.Value, @"\b(?:sub-?)?task\b");
        // One step of something, before whole tasks: its name says which.
        foreach (var t in book.Open(now))
            if (Best(t.Steps.Where(s => !s.Done), s => s.Title, x) is { Count: 1 } step && Best(book.Open(now), o => o.Title, x).Count == 0)
            {
                book.Edit(t.Id, i => i.Steps.First(s => s.Title == step[0].Title).Done = true);
                About(t.Id, now);
                var left = book.Find(t.Id)!.Steps.Count(s => !s.Done);
                return new(left == 0 ? $"Done: {step[0].Title}. That was the last step of {t.Title}. Say \"it's done\" when all of it is." : $"Done: {step[0].Title}. {left} step{(left == 1 ? "" : "s")} of {t.Title} left.");
            }
        if (Match(x, now, out var which) is not { } task) return which is not null && sure ? which : sure && !Pointing().IsMatch(x) ? new($"I find no open task about {x}.", false) : null;
        var open = task.Steps.Count(s => !s.Done);
        book.Complete(task.Id, now);
        About(task.Id, now);
        _done = task.Id;
        var after = book.Find(task.Id);
        var rest = book.Open(now).Count;
        return new(after is { Done: null, Due: not null } ? $"Done: {task.Title}. The next one is {Day(after, now)}." : $"Done: {task.Title}.{(open > 0 ? $" {open} of its steps {(open == 1 ? "was" : "were")} still open." : "")} {(rest == 0 ? "Nothing else on your list." : $"{rest} left.")}");
    }

    private AgendaReply? Reopen(string x, DateTime now)
    {
        var id = x.Length == 0 || Pointing().IsMatch(x) ? _done : Best(book.LatelyDone, t => t.Title, x) is { Count: >= 1 } b ? b[0].Id : null;
        if (id is null || !book.Reopen(id)) return null;
        About(id, now);
        _done = null;
        return new($"Open again: {Describe(book.Find(id)!, now)}.");
    }

    private AgendaReply AddStep(string step, string x, DateTime now)
    {
        var to = x.Length > 0 ? Match(x, now, out _) : null;
        if (to is null && x.Length > 0 && Last(now) is not null) { step = $"{step} to {x}"; }
        to ??= Last(now) ?? (book.Open(now) is [var single] ? single : null);
        if (to is null) return new(x.Length > 0 ? $"I find no task about {x}." : "To which task? Say, for example: add a step call the bank to the taxes task.", false);
        var steps = Regex.Split(step, @"\s*[,;]\s*(?:and\s+)?").Select(s => Up(s.Trim())).Where(s => s.Length > 1).ToList();
        if (steps.Count == 0) return new("What's the step?", false);
        if (Jarvis.Core.Chat.LongTermMemory.HasSecret(step)) return new("I won't keep passwords, keys or codes.", false);
        book.Edit(to.Id, i => i.Steps.AddRange(steps.Select(s => new SubTask { Title = s })));
        About(to.Id, now);
        return new($"Added to {to.Title}: {string.Join(", ", steps)}. That's {book.Find(to.Id)!.Steps.Count(s => !s.Done)} open step{(book.Find(to.Id)!.Steps.Count(s => !s.Done) == 1 ? "" : "s")}.");
    }

    /// <summary>The open task he means: "it", "number 2", "the second one", or words of its title. Two that fit as well: he's asked which.</summary>
    private TaskItem? Match(string x, DateTime now, out AgendaReply? which)
    {
        which = null;
        x = x.Trim();
        if (Pointing().IsMatch(x)) return Last(now) is { Done: null } l ? l : null;
        if (Regex.Match(x, @"^(?:the |task |number )*(?<n>\d{1,2}|first|second|third|fourth|fifth|last|one|two|three|four|five)(?: one| task)?$") is { Success: true } m && _listed.Count > 0)
        {
            var n = m.Groups["n"].Value switch { "first" => 1, "second" => 2, "third" => 3, "fourth" => 4, "fifth" => 5, "last" => _listed.Count, var s => (int)TimeWords.Number(s) };
            return n >= 1 && n <= _listed.Count ? book.Find(_listed[n - 1]) is { Done: null } t ? t : null : null;
        }
        var best = Best(book.Open(now), t => t.Title, x);
        if (best.Count > 1) which = new($"Which one: {string.Join(", or ", best.Take(4).Select(t => t.Title))}?", false);
        return best.Count == 1 ? best[0] : null;
    }

    private static List<T> Best<T>(IEnumerable<T> all, Func<T, string> title, string x)
    {
        static List<string> W(string s) => Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}").Select(m => m.Value).Except(["the", "my", "to", "task", "a", "an", "of", "for", "about", "with", "and", "on", "called", "it", "is", "that"]).ToList();
        var words = W(x);
        if (words.Count == 0) return [];
        var hits = all.Select(t => (t, w: W(title(t)))).Select(p => (p.t, exact: p.w.Count == words.Count && p.w.All(words.Contains), n: words.Count(a => p.w.Any(b => a == b || a.Length > 4 && b.Length > 4 && (a.StartsWith(b[..^1], StringComparison.Ordinal) || b.StartsWith(a[..^1], StringComparison.Ordinal)))))).Where(p => p.n * 3 >= words.Count * 2).ToList();
        if (hits.Any(h => h.exact)) return hits.Where(h => h.exact).Select(h => h.t).Take(1).ToList();
        var top = hits.Count == 0 ? 0 : hits.Max(h => h.n);
        return hits.Where(h => h.n == top).Select(h => h.t).ToList();
    }

    private const string P = @"(?:(?:high|highest|top|medium|normal|low|lowest)(?:[- ]priority)|urgent|important)";
    [GeneratedRegex(@"^(?:add|create|make|new|set up)\s+(?:me )?(?:a |an |another |the )?(?:new )?(?<pri>" + P + @" )?(?:(?<every>daily|weekly|monthly) |recurring |repeating )?(?:tasks?|to-?dos?(?: items?)?)\b(?!\s+(?:list|summary|nudges?|reminders?|deadlines?|to (?:my|the) .*brief))\s*(?:called|named|to|for|:|,|that says|about)?\s*(?<body>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Create();
    [GeneratedRegex(@"^(?:add|put)\s+(?<body>.+?)\s+(?:to|on|in|onto)\s+(?:my|the)\s+(?:task list|tasks|to-?dos?(?: list)?|list of tasks)\b(?<tail>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Onto();
    [GeneratedRegex(@"^(?:i (?:need|have|want|must|'ve got|got)(?: to| got to)?|i've got(?: to)?|i must)\s+(?<body>(?=.*\b(?:by|before|due|no later than)\b).+|(?:a|an|my) (?:\w+ ){0,3}(?:assignment|exam|quiz|paper|essay|project|homework|presentation|midterm|final|report|lab|test)\b.*\b(?:due|on|by|tomorrow)\b.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Have();
    [GeneratedRegex(@"^add\s+(?:a |an |another |the )?(?:new )?(?:sub-?tasks?|steps?)\s*(?:called|named|:|,)?\s*(?:to (?=(?:the |my )?\S+(?: \S+)?:))?(?<s>.+?)(?:\s+(?:to|under)\s+(?:the |my )?(?:task )?(?<x>[^,:]+?)(?: task)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex StepTo();
    [GeneratedRegex(@"[\s,;.:]*(?:\bwith\b|\bit has\b|\bincluding\b|\band\b)?\s*(?:the |these |\w+ )?\b(?:sub-?tasks|sub-?task|steps)\b\s*(?:of|are|called|:|,)?\s*(?<subs>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Steps();
    [GeneratedRegex(@"(?:^|[\s,]+)(?:(?:and |, )?(?:with |as |at |it's |it is |make it |mark it )?(?:a |an )?(?:very )?(?<p>(?:high|highest|top|medium|normal|low|lowest)[- ]priority)\b|(?<=,\s*)(?:and )?(?:it's )?(?:very )?(?<p>urgent|important)\b|(?:it's|and it's|as|very)\s+(?:very )?(?<p>urgent|important)$|priority (?<p>high|low|normal|medium)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Rank();
    [GeneratedRegex(@"^(?:(?:what|which|show|list|tell|read|give|do i have|have i got|how many|are there|any)\b.*\b(?:tasks?|to-?dos?|to-?do list)\b.*|(?:my )?(?:tasks|to-?do list|task list|to-?dos)(?: for (?:today|tomorrow|this week))?|what(?:'s| is) (?:overdue|due(?: (?:today|tomorrow|this week|next|soon))?)|what (?:do|did) i (?:still )?(?:have|need)(?: left)? to do(?: (?:today|tomorrow|tonight|this week))?|what do i have (?:on |for )?(?:today|tomorrow|this week)|what did i (?:finish|complete|get done)(?: .*)?|what have i (?:finished|completed|done)(?: (?:today|yesterday|this week|this month))?)$")]
    private static partial Regex Listing();
    /// <summary>Tasks of a computer, not his.</summary>
    [GeneratedRegex(@"\b(?:scheduled tasks?|running|process(?:es)?|server|cpu|ram|task manager|n8n|steps of|subtasks of)\b")]
    private static partial Regex NotMine();
    [GeneratedRegex(@"^(?:(?:give me |read me |what's |show me |send me )?(?:a |my |the )?(?<k>daily |weekly )?(?:tasks?|to-?dos?) (?:summary|report|overview|review)|summari[sz]e my (?:tasks|to-?do list|to-?dos)(?: (?:for )?(?:the |this )?(?:week|day))?|how am i doing (?:with|on) my (?:tasks|to-?do list|to-?dos)(?: this week)?)$")]
    private static partial Regex Summary();
    [GeneratedRegex(@"^(?:delete|remove|clear|erase) (?:all (?:of )?)?(?:my |the )?(?:open )?(?:tasks|to-?do list|task list|to-?dos)$")]
    private static partial Regex Clear();
    [GeneratedRegex(@"^(?:what are |show me |list |tell me )?(?:the )?(?:steps|sub-?tasks) (?:of|for|in) (?:the )?(?<x>.+?)(?: task)?$|^(?:tell me about|show me|details of) (?:the )?(?:task (?<x>.+)|(?<x>.+) task)$")]
    private static partial Regex StepsOf();
    [GeneratedRegex(@"^(?:(?<mark>mark|set|check|tick|cross)\s+(?:off\s+)?(?:the |my )?(?:(?:sub-?)?task |step )?(?<x>.+?)\s+(?:as )?(?:done|complete|completed|finished|off)|(?<mark>check|tick|cross) off (?:the |my )?(?<x>.+)|i(?:'ve| have)? (?:just |already )?(?:finished|completed|done|did) (?:the |my |with (?:the |my )?)?(?:task )?(?<x>.+)|i'm (?:done|finished) with (?:the |my )?(?:task )?(?<x>.+)|(?:complete|finish) (?:the |my )?(?:task )?(?<x>.+)|(?:the |my )?(?:task )?(?<x>.+?)(?: is|'s| are) (?:all )?(?:done|finished|completed?))$")]
    private static partial Regex Finish();
    [GeneratedRegex(@"^(?:reopen|unmark|uncheck|undo)\s+(?:the )?(?:task )?(?<x>.{3,})$|^(?:the |my )?(?<x>.+?) (?:isn't|is not|'s not) (?:done|finished|complete)(?: yet)?$")]
    private static partial Regex Undo();
    [GeneratedRegex(@"^(?:delete|remove|cancel|drop|take|scratch)\s+(?:the |my )?(?:task\s+(?:called |to |about |number )?(?<x>.+)|(?<x>.+?)\s+(?:task|(?:from|off) (?:my |the )?(?:tasks|to-?do list|task list|list|to-?dos)))$")]
    private static partial Regex Drop();
    [GeneratedRegex(@"^rename (?:the |my )?(?:task )?(?<x>.+?)(?: task)? to (?<to>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Rename();
    [GeneratedRegex(@"^(?:(?:make|mark|set)\s+(?:the |my )?(?:task )?(?<x>.+?)(?: task)?\s+(?:as |to |a )?(?<p>(?:high|top|medium|normal|low)(?:[- ]priority)?|urgent|important|not urgent)|(?:set|change|raise|lower)\s+(?:the )?priority (?:of|for|on) (?:the |my )?(?<x>.+?) to (?<p>high|top|urgent|medium|normal|low))$")]
    private static partial Regex Prioritize();
    [GeneratedRegex(@"^(?:(?:change|move|push|postpone|set|reschedule|extend)\s+(?:the )?(?:deadline|due date)\s+(?:of|for|on)\s+(?:the |my )?(?<x>.+?)\s+(?:to|until)\s+(?<to>.+)|(?:move|push|postpone|reschedule)\s+(?:the |my )?(?:task )?(?<x>.+?)(?: task)?\s+(?:to|until|till)\s+(?<to>.+)|(?:the |my )?(?<x>.+?)(?: is|'s) (?:now )?due (?<to>.+))$")]
    private static partial Regex Move();
    [GeneratedRegex(@"^(?:it|that|this|that one|this one|the task|that task|this task|all of it)$")]
    private static partial Regex Pointing();
}
