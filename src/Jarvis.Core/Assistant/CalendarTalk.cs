using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Schedule;

namespace Jarvis.Core.Assistant;

public interface ICalendars
{
    IReadOnlyList<CalSource> Known { get; }
    /// <summary>All his calendars together, oldest first. Null: none could be read.</summary>
    Task<IReadOnlyList<CalItem>?> ItemsAsync(DateTime from, DateTime to, CancellationToken ct);
    /// <summary>Null, or why it wasn't added.</summary>
    Task<string?> AddAsync(string calendar, string title, DateTime start, DateTime end, bool allDay, string place, CancellationToken ct);
}

/// <summary>"When's my next class?", "am I free on Friday at 3?", "add dentist on Tuesday at 4 to my calendar". Which calendar a new event goes in is asked, never assumed.</summary>
public sealed partial class CalendarTalk(ICalendars calendars)
{
    private (string Title, DateTime Start, DateTime End, bool AllDay, DateTime Until)? _adding;
    private CalItem? _this;
    private DateTime _thisAt;

    public async Task<AgendaReply?> HandleAsync(string request, bool his, DateTime now, CancellationToken ct)
    {
        var t = Words.Plain(request);
        if (_adding is { } a)
        {
            _adding = null;
            if (now < a.Until && his)
            {
                if (Regex.IsMatch(t, "^(?:no|none|cancel|never ?mind|stop)$")) return new("Very well, I haven't added it.");
                if (Write().Where(c => t.Contains(Short(c).ToLowerInvariant()) || t.Contains(c.Account.ToLowerInvariant())).ToList() is { Count: > 0 } some) return await AddAsync(some[0], a.Title, a.Start, a.End, a.AllDay, now, ct).ConfigureAwait(false);
                if (Regex.Match(t, @"^(?:number |the )?(?<n>one|two|three|four|five|first|second|third|[1-9])(?: one)?$") is { Success: true } nth && Write() is var all && Number(nth.Groups["n"].Value) is var n && n <= all.Count) return await AddAsync(all[n - 1], a.Title, a.Start, a.End, a.AllDay, now, ct).ConfigureAwait(false);
            }
        }
        var add = Adds().Match(t);
        var next = Next().Match(t);
        var free = Free().Match(t);
        if (!add.Success && !next.Success && !free.Success || calendars.Known.Count == 0) return null;
        if (!his) return new("Your calendar is only for you.", false);
        if (add.Success)
        {
            if (TimeWords.Find($"{add.Groups["what"].Value} {add.Groups["when"].Value}".Trim(), now) is not { } when) return new("When is it? Say the day and the time as well.", false);
            var title = Regex.Replace(when.Rest, @"^(?:a |an |the |my |this )+|(?:\s+(?:on|at|to|for|in))+$", "").Trim();
            if (title.Length < 2) return new("What should it be called?", false);
            title = char.ToUpperInvariant(title[0]) + title[1..];
            var (start, end) = when.Exact ? (when.At, when.At.AddHours(1)) : (when.At.Date, when.At.Date.AddDays(1));
            var into = Write();
            if (into.Count == 0) return new("None of the connected calendars lets me add events. In the app you can add it to the iPhone's own calendar, or allow changes for an account under Settings, Accounts.", false);
            if (add.Groups["cal"].Value.Trim() is { Length: > 0 } named && into.FirstOrDefault(c => $"{c.Name} {c.Account}".Contains(named, StringComparison.OrdinalIgnoreCase)) is { } chosen) return await AddAsync(chosen, title, start, end, !when.Exact, now, ct).ConfigureAwait(false);
            _adding = (title, start, end, !when.Exact, now.AddMinutes(2));
            return new($"{title}, {(when.Exact ? TimeWords.Say(start, now) : Day(start, now))}. Which calendar: {string.Join(", ", into.Take(6).Select(Short))}?");
        }
        if (next.Success)
        {
            if (await calendars.ItemsAsync(now, now.AddDays(21), ct).ConfigureAwait(false) is not { } soon) return new("I couldn't read your calendars just now.", false);
            var kind = next.Groups["k"].Value;
            var some = soon.Where(i => !i.AllDay && !i.Assignment && i.Start > now && (kind is not ("class" or "lecture" or "lab") || i.Calendar.StartsWith("canvas", StringComparison.Ordinal) || Regex.IsMatch(i.Title, @"\b(?:class|lecture|lab|recitation|seminar)\b|\b[A-Z]{2,4} ?\d{3}\b"))).ToList();
            if (some.Count == 0) return new($"There's no {kind} on your calendars in the next three weeks.");
            (_this, _thisAt) = (some[0], now);
            return new($"{some[0].Title}, {TimeWords.Say(some[0].Start, now)}{(some[0].Place.Length > 0 ? $", in {some[0].Place}" : "")}.");
        }
        var asked = TimeWords.Find(free.Groups["when"].Value is { Length: > 0 } w ? Regex.Replace(w, @"^(?=(?:sun|mon|tues|wednes|thurs|fri|satur)day\b)", "on ") : "today", now);
        var (from, to) = asked is { Exact: true } e ? (e.At, e.At.AddHours(1)) : (asked?.At.Date ?? now.Date) is var d ? (d == now.Date ? now : d, d.AddDays(1)) : default;
        if (await calendars.ItemsAsync(from, to, ct).ConfigureAwait(false) is not { } busy) return new("I couldn't read your calendars just now.", false);
        var there = busy.Where(i => !i.Assignment && i.Touches(from, to)).ToList();
        var day = Day(from, now);
        if (asked is { Exact: true }) return new(there.Count == 0 ? $"Yes, nothing is on your calendars {TimeWords.Say(from, now)}." : $"No: {There(there, now)}.");
        return new(there.Count == 0 ? $"You're free {day}: your calendars are empty." : $"{char.ToUpperInvariant(day[0])}{day[1..]} you have {There(there, now)}. Otherwise you're free.");
    }

    /// <summary>"Remind me about this meeting": the one just spoken of, a quarter of an hour before.</summary>
    public string Reminding(string request, DateTime now) => _this is { } i && now - _thisAt < TimeSpan.FromMinutes(10) && About().IsMatch(Words.Plain(request)) && i.Start.AddMinutes(-15) > now
        ? $"remind me about {Regex.Replace(i.Title, @"[^\w\s'-]+", " ").Trim()} on {i.Start.AddMinutes(-15).ToString("MMMM d 'at' h:mm tt", CultureInfo.InvariantCulture)}" : request;

    private List<CalSource> Write() => [.. calendars.Known.Where(c => c.Write)];
    private static string Short(CalSource c) => c.Name.Equals(c.Account, StringComparison.OrdinalIgnoreCase) ? c.Name : $"{c.Name} ({c.Account})";
    private static int Number(string n) => n switch { "one" or "first" => 1, "two" or "second" => 2, "three" or "third" => 3, "four" => 4, "five" => 5, _ => int.TryParse(n, out var x) ? x : 99 };
    private static string There(List<CalItem> some, DateTime now) => string.Join("; ", some.Take(6).Select(i => i.AllDay ? $"{i.Title}, all day" : $"{i.Title}, {TimeWords.Clock(i.Start)} to {TimeWords.Clock(i.End)}")) + (some.Count > 6 ? $"; and {some.Count - 6} more" : "");
    private static string Day(DateTime d, DateTime now) => (d.Date - now.Date).Days switch { 0 => "today", 1 => "tomorrow", < 7 => $"on {d.ToString("dddd", CultureInfo.InvariantCulture)}", _ => $"on {d.ToString("dddd, d MMMM", CultureInfo.InvariantCulture)}" };

    private async Task<AgendaReply> AddAsync(CalSource c, string title, DateTime start, DateTime end, bool allDay, DateTime now, CancellationToken ct) =>
        await calendars.AddAsync(c.Id, title, start, end, allDay, "", ct).ConfigureAwait(false) is { } no ? new($"It wasn't added: {no}", false) : new($"Added to {Short(c)}: {title}, {(allDay ? Day(start, now) : TimeWords.Say(start, now))}.");

    [GeneratedRegex(@"^(?:add|put|schedule|create|make|book)\s+(?<what>.+?)\s+(?:to|on|in|onto|into)\s+(?:my|the)\s+(?<cal>(?:\w+\s+){0,3}?)calendar(?:\s+(?<when>.+))?$")]
    private static partial Regex Adds();
    [GeneratedRegex(@"^(?:what(?:'s| is)|when(?:'s| is)|where(?:'s| is)|do i have a|tell me)\s+(?:my |the )?next\s+(?<k>class|lecture|lab|meeting|event|appointment)$|^(?:my )?next\s+(?<k>class|lecture|lab|meeting|event|appointment)$")]
    private static partial Regex Next();
    [GeneratedRegex(@"^(?:am i|will i be|are my calendars)\s+(?:free|available|busy|clear)(?:\s+(?<when>.+))?$|^do i have time\s+(?<when>.+)$")]
    private static partial Regex Free();
    [GeneratedRegex(@"^remind me (?:about|of|before) (?:this|that|the) (?:meeting|class|event|lecture|lab|appointment)$")]
    private static partial Regex About();
}
