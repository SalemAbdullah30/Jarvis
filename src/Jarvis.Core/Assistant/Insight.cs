using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Devices;
using Jarvis.Core.Watch;

namespace Jarvis.Core.Assistant;

/// <summary>Something worth saying without being asked.</summary>
/// <param name="Key">The same thing has the same key: told once in <paramref name="Again"/>.</param>
/// <param name="Kind">Which of <see cref="Prefs.Kinds"/> it is, so he can turn that off.</param>
/// <param name="Urgent">Also during quiet hours, and past the day's limit.</param>
public sealed record Nudge(string Key, string Kind, string Title, string Say, TimeSpan Again, bool Urgent = false);

/// <summary>Whether a notification he didn't ask for goes out now, waits, or doesn't come at all.</summary>
public static class Tact
{
    public static bool Now(Nudge n, Prefs p, Agenda agenda, bool muted, DateTime now)
    {
        if (!agenda.Proactive || !p.Wants(n.Kind) || muted || p.Quiet(now) && !n.Urgent || agenda.WasTold(n.Key, n.Again, now)) return false;
        // Asked last: it counts.
        if (!n.Urgent && !agenda.Another(p.MostPerDay, now)) return false;
        return agenda.FirstIn(n.Key, n.Again, now);
    }
}

/// <summary>Deadlines, reminders that matter, and unfinished work: each told once, at a moment it still helps.</summary>
public static partial class Heads
{
    private static readonly TimeSpan Once = TimeSpan.FromDays(59);

    /// <param name="assignments">From Canvas, when it's connected: name, course, due.</param>
    public static IEnumerable<Nudge> Due(TaskBook tasks, Agenda agenda, IReadOnlyList<(string Id, string Title, DateTime Due)> assignments, DateTime now)
    {
        var day = now.TimeOfDay >= TimeSpan.FromHours(9);
        foreach (var t in tasks.Open(now).Where(t => t.Due is not null))
        {
            var due = t.Due!.Value;
            var mark = $"{t.Id}-{due:yyyyMMddHHmm}";
            var steps = t.Steps.Count(s => !s.Done) is > 0 and var n ? $" {n} step{(n == 1 ? " is" : "s are")} still open." : "";
            if (t.Overdue(now)) { if (t.AtTime || day) yield return new($"late-{mark}", Prefs.Deadlines, "Overdue", $"{t.Title} was due {When(t, now)}.{steps} Say \"{Short(t.Title)} is done\", or give it a new date.", Once); }
            else if (t.AtTime && due - now <= TimeSpan.FromHours(2) && now - t.Created > TimeSpan.FromMinutes(30)) yield return new($"due-{mark}", Prefs.Deadlines, "Due soon", $"{t.Title} is due {TimeWords.Say(due, now)}.{steps}", Once, Urgent: t.Priority > 0);
            else if (!t.AtTime && due.Date == now.Date && day && t.Created.Date < now.Date) yield return new($"due-{mark}", Prefs.Deadlines, "Due today", $"{t.Title} is due today.{steps}", Once);
            else if (t.Priority > 0 && due - now <= TimeSpan.FromHours(24) && due - now > TimeSpan.FromHours(3) && now - t.Created > TimeSpan.FromHours(6)) yield return new($"day-{mark}", Prefs.Deadlines, "Due within a day", $"{t.Title}, high priority, is due {When(t, now)}.{steps}", Once);
        }
        foreach (var (id, title, due) in assignments.Where(a => a.Due > now && a.Due - now <= TimeSpan.FromHours(24)))
            yield return new($"canvas-{id}-{due:yyyyMMddHHmm}", Prefs.Deadlines, "Assignment due", $"{title} is due {TimeWords.Say(due, now)}. Canvas's calendar doesn't tell me whether you've handed it in.", Once);
        foreach (var i in agenda.Items.Where(i => i is { Kind: AgendaItem.Remind, Paused: false } && i.Text is not (AgendaTalk.Alarm or AgendaTalk.Wake) && i.Every is not { Minutes: > 0 } && Matters().IsMatch(i.Text) && i.Due - now <= TimeSpan.FromHours(1) && i.Due - now > TimeSpan.FromMinutes(20)))
            yield return new($"soon-{i.Id}-{i.Due:yyyyMMddHHmm}", Prefs.HeadsUp, "Coming up", $"{i.Text}, {TimeWords.Say(i.Due, now)}.", Once, Urgent: true);
        if (now.Hour == 18)
        {
            var open = tasks.Open(now).Where(t => t.Overdue(now) || t.Priority > 0).ToList();
            if (open.Count > 0) yield return new("nudge", Prefs.Nudges, "Still open", string.Join("; ", open.Take(5).Select(t => TaskTalk.Describe(t, now))) + (open.Count > 5 ? $"; and {open.Count - 5} more." : "."), TimeSpan.FromHours(20));
        }
    }

    private static string When(TaskItem t, DateTime now) => t.AtTime ? t.Due > now ? TimeWords.Say(t.Due!.Value, now) : Telling.When(t.Due!.Value, now) : (t.Due!.Value.Date - now.Date).Days switch { 0 => "today", 1 => "tomorrow", -1 => "yesterday", _ => $"on {t.Due.Value.ToString("d MMMM", CultureInfo.InvariantCulture)}" };
    private static string Short(string s) => char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>The same thing broke three times in a week, or an automation fails every time.</summary>
    public static IEnumerable<Nudge> Failing(IReadOnlyList<Incident> all, RunLog runs, Func<string, string> name, IReadOnlyList<string> hushed, DateTime now)
    {
        foreach (var g in all.Where(i => !i.Maintenance && i.Known.Length == 0 && i.Level > Level.Notice && i.Kind is Kinds.Service or Kinds.Container or Kinds.Unit or Kinds.Unreachable or Kinds.Restart && now - i.Started < TimeSpan.FromDays(7) && !hushed.Contains(i.Key)).GroupBy(i => i.Key))
            if (g.Count() >= 3 && g.Max(i => i.Started) is var last && now - last < TimeSpan.FromDays(1) && g.MaxBy(i => i.Started) is { } i)
                yield return new($"often-{g.Key}", Prefs.Failures, "Keeps happening", $"{Telling.Title(i, name(i.Device))}: {g.Count()} times in 7 days, the last {Telling.When(last, now)}. {i.Why} {i.Do}".TrimEnd(), TimeSpan.FromDays(3));
        foreach (var (what, times, said) in runs.Failing(now))
            yield return new($"fails-{what}", Prefs.Failures, "An automation keeps failing", $"\"{what}\" has failed {times} times in a row. The last time: {said}", TimeSpan.FromDays(3));
    }

    [GeneratedRegex(@"\b(?:important|urgent|exam|midterm|final|quiz|test|flight|airport|interview|doctor|dentist|hospital|appointment|meeting|class|lecture|presentation|deadline|submit|visa|passport|court|bank)\b|امتحان|اختبار|طيار|مقابل|دكتور|موعد|اجتماع|مهم", RegexOptions.IgnoreCase)]
    private static partial Regex Matters();
}

/// <summary>
/// What's normal on each machine, learned from the readings (data/usual.json), and what's far from it. A slow average per measurement: it needs
/// two days before it says anything, and what's unusual doesn't become normal at once.
/// </summary>
public sealed class Usual
{
    public sealed class Level_ { public double Mean { get; set; } public double Spread { get; set; } public int Count { get; set; } }

    private const int Enough = 2 * 24 * 60;
    private readonly string? _file;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Level_> _all;
    private readonly Dictionary<string, List<(DateTime At, double Value)>> _lately = [];
    private DateTime _saved;

    public Usual(string? file = null) => (_file, _all) = (file, Stored.Read<Dictionary<string, Level_>>(file) ?? []);

    public IReadOnlyList<Nudge> Look(DeviceAnswer a, bool excused, DateTime now)
    {
        var found = new List<Nudge>();
        if (a.Reading is not { } r) return found;
        lock (_lock)
        {
            foreach (var metric in new[] { "memory", "cpu", "temperature" })
            {
                if (WatchRule.Read(metric, r) is not { } v) continue;
                var key = $"{a.Device.Id}/{metric}";
                if (!_lately.TryGetValue(key, out var last)) _lately[key] = last = [];
                last.RemoveAll(x => now - x.At > TimeSpan.FromMinutes(20));
                last.Add((now, v));
                if (!_all.TryGetValue(key, out var u)) _all[key] = u = new() { Mean = v, Spread = 5 };
                var least = metric == "temperature" ? 12 : 25;
                var far = Math.Max(least, 4 * u.Spread);
                // Every reading of the last quarter of an hour: a peak isn't unusual.
                var odd = u.Count >= Enough && now - last[0].At >= TimeSpan.FromMinutes(15) && last.All(x => x.Value > u.Mean + far);
                if (odd && !excused)
                {
                    var (name, unit, _) = WatchRule.Metrics[metric];
                    var top = metric == "temperature" ? null : metric == "cpu" ? r.Processes?.MaxBy(p => p.CpuPercent) : r.Processes?.MaxBy(p => p.MemMb);
                    var c = CultureInfo.InvariantCulture;
                    found.Add(new($"unusual-{key}", Prefs.Unusual, "Unusual on " + a.Device.Name, string.Create(c, $"{char.ToUpperInvariant(name[0])}{name[1..]} on {a.Device.Name} has been far above normal for 15 minutes: {v:0} {unit}, usually about {u.Mean:0}.") + (top is null ? "" : string.Create(c, $" The most goes to {top.Name}{(metric == "memory" ? $", {(top.MemMb >= 1000 ? $"{top.MemMb / 1024:0.0} gigabytes" : $"{top.MemMb:0} megabytes")}" : "")}.")), TimeSpan.FromHours(12)));
                }
                // About three days to forget; ten times slower while something is odd.
                var weight = Math.Max(1.0 / (u.Count + 1), 1.0 / (3 * 24 * 60)) * (u.Count >= Enough && v > u.Mean + far ? 0.1 : 1);
                u.Spread += weight * (Math.Abs(v - u.Mean) - u.Spread);
                u.Mean += weight * (v - u.Mean);
                u.Count = Math.Min(u.Count + 1, 1_000_000);
            }
            if (now - _saved > TimeSpan.FromMinutes(30)) { _saved = now; try { Stored.Write(_file, _all); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
        return found;
    }
}

/// <summary>"What's unfinished?", "where did we leave off?", "any suggestions?".</summary>
public static partial class Asking
{
    public static bool Unfinished(string request) => Open().IsMatch(Words.Plain(request));
    public static bool Suggestions(string request) => Ideas().IsMatch(Words.Plain(request));

    /// <summary>A thing he said he likes or follows, as something to look up: "I like football" → "football". Only his own remembered words.</summary>
    public static IReadOnlyList<string> Interests(IEnumerable<string> facts) => facts.Select(f => Likes().Match(f)).Where(m => m.Success).Select(m => m.Groups["x"].Value.Trim()).Where(x => x.Split(' ').Length <= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"^(?:what(?:'s| is| do i (?:still )?have| did i leave| have i left| am i leaving) (?:still )?(?:unfinished|left (?:undone|unfinished|open|to finish)|pending|open)|where (?:did|were|are) we(?: (?:leave off|stop|left off))?|what (?:were|was) (?:we|i) (?:doing|working on|talking about)(?: (?:before|last time|earlier))?|what am i forgetting|what (?:should|do) i (?:finish|follow up on)|(?:show me |list )?(?:my )?unfinished (?:things|activities|business|work)|continue where we (?:left off|stopped))$")]
    private static partial Regex Open();
    [GeneratedRegex(@"^(?:(?:do you have |have you got |give me |got )?(?:any|some|your|a few) (?:suggestions?|recommendations|ideas for me|advice for me)(?: for (?:me|today|now))?|what (?:do|would) you (?:suggest|recommend)(?: (?:now|today|i do(?: now| today| next)?|for (?:me|today)))?|what should i (?:do|work on|focus on) (?:now|next|today|first)|suggest something(?: useful)?)$")]
    private static partial Regex Ideas();
    [GeneratedRegex(@"^(?:i(?: really| also)? (?:like|love|enjoy|follow|support|am interested in|am into)|i'm (?:interested in|into|a fan of)|my (?:favou?rite|main) (?:team|sport|game|show|club|hobby|topic|subject) is)\s+(?<x>[\p{L}\p{N}][\p{L}\p{N} '-]{2,40})$", RegexOptions.IgnoreCase)]
    private static partial Regex Likes();
}
