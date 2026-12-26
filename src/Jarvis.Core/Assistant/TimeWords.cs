using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Assistant;

/// <summary>How something comes back: every so many minutes, on certain weekdays, or on a day of the month.</summary>
public sealed record Repeat(int Minutes = 0, IReadOnlyList<DayOfWeek>? Days = null, int MonthDay = 0)
{
    /// <summary>The first time after <paramref name="after"/>, at the clock time of <paramref name="due"/>.</summary>
    public DateTime Next(DateTime due, DateTime after)
    {
        if (Minutes > 0)
        {
            var steps = Math.Max(1, (long)Math.Floor((after - due).TotalMinutes / Minutes) + 1);
            return due.AddMinutes(steps * Minutes);
        }
        for (var d = after.Date; ; d = d.AddDays(1))
        {
            var at = d + due.TimeOfDay;
            if (at <= after) continue;
            if (MonthDay > 0 ? d.Day == Math.Min(MonthDay, DateTime.DaysInMonth(d.Year, d.Month)) : Days is null || Days.Count == 0 || Days.Contains(d.DayOfWeek)) return at;
        }
    }

    public string Say(DateTime due)
    {
        if (Minutes > 0) return "every " + (Minutes == 60 ? "hour" : Minutes % 1440 == 0 ? $"{Minutes / 1440} days" : Minutes % 60 == 0 ? $"{Minutes / 60} hours" : Minutes == 1 ? "minute" : $"{Minutes} minutes");
        var at = $" at {TimeWords.Clock(due)}";
        if (MonthDay > 0) return $"every month on day {MonthDay}{at}";
        if (Days is null || Days.Count is 0 or 7) return "every day" + at;
        if (Days.Count == 2 && Days.All(TimeWords.Weekend.Contains)) return "every weekend" + at;
        if (Days.Count == 5 && !Days.Any(TimeWords.Weekend.Contains)) return "every weekday" + at;
        return $"every {string.Join(" and ", Days)}{at}";
    }
}

/// <param name="Rest">What he said without the time.</param>
/// <param name="Exact">A clock time, a length or a repetition, not just a day ("tomorrow").</param>
public sealed record WhenSaid(DateTime At, Repeat? Every, string Rest, bool Exact);

/// <summary>
/// Times as people say them: "in 20 minutes", "tomorrow at half past five", "every weekday at 8", "on Monday evening". A time said without
/// am or pm is the next one that comes; for another day, 1 to 6 is the afternoon. Arabic is put into these words first (ArabicRequests).
/// </summary>
public static partial class TimeWords
{
    private const string N = @"(?:\d+|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty(?:[- ]five)?|thirty|forty(?:[- ]five)?|fifty|ninety|a couple of|a few)";
    private const string DayName = @"(?:sun|mon|tues|wednes|thurs|fri|satur)days?";
    private const string Month = @"(?:january|february|march|april|may|june|july|august|september|october|november|december)";

    /// <summary>Friday and Saturday where he lives now; elsewhere Saturday and Sunday. Follows the server's time zone.</summary>
    public static IReadOnlyList<DayOfWeek> Weekend { get; set; } = WeekendIn(TimeZoneInfo.Local.Id);

    public static IReadOnlyList<DayOfWeek> WeekendIn(string zone) => zone is "Asia/Kuwait" or "Asia/Riyadh" or "Asia/Bahrain" or "Asia/Qatar" or "Asia/Muscat" or "Asia/Baghdad" or "Asia/Amman" or "Africa/Cairo" or "Arab Standard Time" or "Arabian Standard Time"
            ? [DayOfWeek.Friday, DayOfWeek.Saturday] : [DayOfWeek.Saturday, DayOfWeek.Sunday];

    public static string Clock(DateTime t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>"at 5 PM", "tomorrow at 9 AM", "on Monday at 8 AM", "on 5 January at noon".</summary>
    public static string Say(DateTime at, DateTime now)
    {
        if (at - now < TimeSpan.FromMinutes(1) && at > now) return "in a moment";
        var days = (at.Date - now.Date).Days;
        var c = CultureInfo.InvariantCulture;
        return (days switch { 0 => "", 1 => "tomorrow ", > 1 and < 7 => $"on {at.ToString("dddd", c)} ", _ => $"on {at.ToString(at.Year == now.Year ? "d MMMM" : "d MMMM yyyy", c)} " }) + "at " + Clock(at);
    }

    public static double Number(string s)
    {
        s = Regex.Replace(s.Trim().ToLowerInvariant(), @"[\s-]+", " ");
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return n;
        return s switch
        {
            "a" or "an" or "one" => 1, "two" or "a couple of" => 2, "three" or "a few" => 3, "four" => 4, "five" => 5, "six" => 6, "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10,
            "eleven" => 11, "twelve" => 12, "fifteen" => 15, "twenty" => 20, "twenty five" => 25, "thirty" => 30, "forty" => 40, "forty five" => 45, "fifty" => 50, "ninety" => 90, _ => 0,
        };
    }

    /// <summary>The time in what he said, and the rest of it. Null when there's none.</summary>
    /// <param name="alarm">"Set an alarm for 7": a bare "for 7" is a time then.</param>
    public static WhenSaid? Find(string text, DateTime now, bool alarm = false)
    {
        var t = Regex.Replace(text.Replace('’', '\''), @"\b([ap])\.\s?m\b\.?", "$1m", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+", " ").Trim();

        if (Relative().Match(t) is { Success: true } r)
        {
            var span = Length(r);
            if (span < TimeSpan.FromSeconds(1) || span > TimeSpan.FromDays(400)) return null;
            var at = now + span;
            return new(span >= TimeSpan.FromMinutes(10) ? at.AddSeconds(-at.Second) : at, null, Cut(t, r), true);
        }

        Repeat? every = null;
        var part = "";
        if (EveryWords().Match(t) is { Success: true } e)
        {
            var n = e.Groups["n"].Success ? (int)Number(e.Groups["n"].Value) : 1;
            var unit = (e.Groups["unit"].Success ? e.Groups["unit"].Value : e.Groups["on"].Success ? e.Groups["on"].Value : e.Groups["ly"].Value).ToLowerInvariant();
            var week = Enum.GetValues<DayOfWeek>();
            if (n < 1) return null;
            if (unit.StartsWith("min", StringComparison.Ordinal)) every = new(n);
            else if (unit.StartsWith("hour", StringComparison.Ordinal)) every = new(n * 60);
            else if (unit is "daily" or "day" or "days") every = n == 1 ? new(Days: week) : new(n * 1440);
            else if (unit is "morning" or "afternoon" or "evening" or "night") (every, part) = (new(Days: week), unit);
            else if (unit.Replace(" ", "").StartsWith("weekday", StringComparison.Ordinal) || unit.Replace(" ", "").StartsWith("workday", StringComparison.Ordinal) || unit.StartsWith("working", StringComparison.Ordinal)) every = new(Days: week.Except(Weekend).ToList());
            else if (unit.StartsWith("weekend", StringComparison.Ordinal)) every = new(Days: Weekend);
            else if (unit is "week" or "weekly" or "weeks") every = n == 1 ? new(Days: [now.DayOfWeek]) : new(n * 7 * 1440);
            else if (unit is "month" or "monthly") every = new(MonthDay: now.Day);
            else every = new(Days: OneDay().Matches(unit).Select(m => DayOf(m.Value)).Distinct().ToList());
            t = Cut(t, e);
        }

        DateTime? day = null;
        if (DayWords().Match(t) is { Success: true } d)
        {
            day = DayFor(d, now);
            if (day is null) return null;
            if (d.Value.Contains("tonight", StringComparison.OrdinalIgnoreCase)) part = "night";
            if (every is { MonthDay: > 0 }) { every = every with { MonthDay = day.Value.Day }; day = null; }
            else if (every is { Days.Count: 1 } && d.Groups["day"].Success) { every = new(Days: [DayOf(d.Groups["day"].Value)]); day = null; }
            t = Cut(t, d);
        }

        int hour = -1, minute = 0;
        var fixedHalf = false;
        var clock = ClockWords().Match(t);
        if (!clock.Success) clock = (alarm ? BareFor() : BareAt()).Match(t);
        if (clock.Success)
        {
            var word = clock.Groups["word"].Value.ToLowerInvariant();
            if (word is "noon" or "midday") (hour, fixedHalf) = (12, true);
            else if (word == "midnight") (hour, fixedHalf) = (0, true);
            else
            {
                hour = (int)Number(clock.Groups["h"].Value);
                minute = clock.Groups["m"].Success ? int.Parse(clock.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
                var rel = clock.Groups["rel"].Value.ToLowerInvariant();
                if (rel.StartsWith("half", StringComparison.Ordinal)) minute = 30;
                else if (rel.EndsWith("past", StringComparison.Ordinal)) minute = rel.StartsWith("quarter", StringComparison.Ordinal) || rel.StartsWith("a quarter", StringComparison.Ordinal) ? 15 : (int)Number(clock.Groups["off"].Value);
                else if (rel.EndsWith("to", StringComparison.Ordinal)) (hour, minute) = (hour == 1 ? 12 : hour - 1, 60 - (rel.Contains("quarter", StringComparison.Ordinal) ? 15 : (int)Number(clock.Groups["off"].Value)));
                if (hour > 23 || minute is > 59 or < 0) return null;
                var half = clock.Groups["ap"].Value.ToLowerInvariant();
                if (half.Length > 0)
                {
                    if (hour is 0 or > 12) return null;
                    hour = hour % 12 + (half == "pm" ? 12 : 0);
                    fixedHalf = true;
                }
                else if (hour is 0 or > 12 || clock.Groups["h"].Value.StartsWith('0')) fixedHalf = true;
            }
            t = Cut(t, clock);
        }
        if (PartWords().Match(t) is { Success: true } p && (clock.Success || day is not null || every is not null || p.Groups["in"].Success)) { part = p.Groups["part"].Value.ToLowerInvariant(); t = Cut(t, p); }

        if (hour < 0 && day is null && every is null && part.Length == 0) return null;
        var exact = hour >= 0 || every is not null || part.Length > 0;
        if (every is { Minutes: > 0 and < 1440 } && hour < 0) return new(now.AddMinutes(every.Minutes), every, t, true);

        if (hour < 0) (hour, fixedHalf) = (part switch { "morning" => 8, "afternoon" => 15, "evening" => 19, "night" => 21, _ => 9 }, true);
        var tomorrowEarly = false;
        if (!fixedHalf)
        {
            if (part == "morning") hour %= 12;
            else if (part == "night" && hour is 12 or <= 4 && part == "night") (hour, tomorrowEarly) = (hour % 12, true);
            else if (part.Length > 0) hour = hour % 12 + 12;
            else if (day is not null && day != now.Date || every is not null) hour = hour == 12 ? 12 : hour <= 6 ? hour + 12 : hour;
            else
            {
                var early = now.Date.AddHours(hour % 12).AddMinutes(minute);
                hour = early > now ? hour % 12 : early.AddHours(12) > now ? hour % 12 + 12 : hour == 12 ? 12 : hour <= 6 ? hour + 12 : hour;
            }
        }
        var time = new TimeSpan(hour, minute, 0);
        if (every is { Minutes: > 0 }) { var first = (day ?? now.Date) + time; return new(first > now ? first : first.AddMinutes(every.Minutes), every, t, true); }
        if (every is not null) return new(every.Next(now.Date + time, day is { } from && from > now ? from.AddSeconds(-1) : now), every, t, true);
        var due = (day ?? now.Date) + time;
        if (tomorrowEarly && (day is null || due <= now || day == now.Date)) { if (due <= now) due = due.AddDays(1); }
        else if (due <= now) due = day is null || day == now.Date && !DayIsToday(text) ? due.AddDays(1) : due;
        return due <= now ? null : new(due, null, t, exact);
    }

    private static bool DayIsToday(string text) => Regex.IsMatch(text, @"\btoday\b", RegexOptions.IgnoreCase);

    /// <summary>A length on its own: "10 minutes", "an hour and a half".</summary>
    public static TimeSpan? Span(string text) => Bare().Match(text) is { Success: true } m && Length(m) is { TotalSeconds: >= 1 } s ? s : null;
    public static string WithoutSpan(string text) => Bare().Match(text) is { Success: true } m ? Cut(text, m) : text;

    private static TimeSpan Length(Match m)
    {
        if (m.Groups["halfhour"].Success) return TimeSpan.FromMinutes(30);
        var n = Number(m.Groups["n"].Value) + (m.Groups["half"].Success ? 0.5 : 0);
        var unit = m.Groups["unit"].Value.ToLowerInvariant();
        var span = unit[0] == 's' ? TimeSpan.FromSeconds(n) : unit[0] == 'm' ? TimeSpan.FromMinutes(n) : unit[0] == 'h' ? TimeSpan.FromHours(n) : unit[0] == 'd' ? TimeSpan.FromDays(n) : TimeSpan.FromDays(7 * n);
        return m.Groups["more"].Success ? span + TimeSpan.FromMinutes(Number(m.Groups["more"].Value)) : span;
    }

    private static DayOfWeek DayOf(string s) => Enum.GetValues<DayOfWeek>().First(d => d.ToString().StartsWith(s.TrimEnd('s', 'S')[..3], StringComparison.OrdinalIgnoreCase));

    private static DateTime? DayFor(Match m, DateTime now)
    {
        var s = m.Value.ToLowerInvariant();
        if (s.Contains("after tomorrow")) return now.Date.AddDays(2);
        if (s.Contains("tomorrow")) return now.Date.AddDays(1);
        if (s.Contains("today") || s.Contains("tonight")) return now.Date;
        if (m.Groups["day"].Success)
        {
            var ahead = ((int)DayOf(m.Groups["day"].Value) - (int)now.DayOfWeek + 7) % 7;
            return now.Date.AddDays(ahead == 0 ? 7 : ahead);
        }
        var n = int.Parse(m.Groups["dom"].Value, CultureInfo.InvariantCulture);
        var month = m.Groups["month"].Success ? DateTime.ParseExact(m.Groups["month"].Value, "MMMM", CultureInfo.InvariantCulture).Month : now.Month;
        for (var y = now.Year; y <= now.Year + 1; y++)
            for (var k = month; k <= (m.Groups["month"].Success ? month : 12); k++)
                if (n >= 1 && n <= DateTime.DaysInMonth(y, k) && new DateTime(y, k, n) is var date && date >= now.Date) return date;
        return m.Groups["month"].Success || n is < 1 or > 28 ? null : new DateTime(now.Year + 1, 1, n);
    }

    private static string Cut(string t, Match m) => Regex.Replace(t.Remove(m.Index, m.Length), @"\s+", " ").Trim(' ', ',');

    [GeneratedRegex(@"\b(?:in|after)\s+(?:(?<halfhour>half an hour)|(?<n>" + N + @")(?<half> and a half)?\s*(?<unit>seconds?|secs?|minutes?|mins?|hours?|hrs?|days?|weeks?)(?<half> and a half)?(?: and (?<more>" + N + @") minutes?)?)\b(?!\s+(?:ago|old))|\b(?:(?<halfhour>half an hour)|(?<n>" + N + @")\s*(?<unit>seconds?|minutes?|mins?|hours?|days?|weeks?)(?<half> and a half)?)\s+from now\b", RegexOptions.IgnoreCase)]
    private static partial Regex Relative();
    [GeneratedRegex(@"\b(?:(?<halfhour>half an hour)|(?<n>" + N + @")(?<half> and a half)?[\s-]*(?<unit>seconds?|secs?|minutes?|mins?|hours?|hrs?)(?<half> and a half)?(?: and (?<more>" + N + @") minutes?)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bare();
    [GeneratedRegex(@"\b(?:every|each)\s+(?:(?<n>" + N + @")\s+)?(?<unit>minutes?|hours?|days?|mornings?|afternoon|evening|night|weekdays?|work ?days?|working days?|weekends?|weeks?|month|" + DayName + @"(?:(?:,| and|, and) (?:every )?" + DayName + @")*)\b|\bon\s+(?<on>weekdays|weekends|work ?days|(?:sun|mon|tues|wednes|thurs|fri|satur)days(?:(?:,| and|, and) (?:sun|mon|tues|wednes|thurs|fri|satur)days)*)\b|\b(?<ly>daily|weekly|monthly|hourly)\b(?!\s+(?:report|briefing|summary|digest|brief))", RegexOptions.IgnoreCase)]
    private static partial Regex EveryWords();
    [GeneratedRegex(@"\b(?:sun|mon|tues|wednes|thurs|fri|satur)day", RegexOptions.IgnoreCase)]
    private static partial Regex OneDay();
    [GeneratedRegex(@"\b(?:(?:the )?day after tomorrow|tomorrow|today|tonight|(?:on |next |this |coming )+(?<day>" + DayName + @")|on the (?<dom>\d{1,2})(?:st|nd|rd|th)?(?: of (?<month>" + Month + @"))?|(?:on )?(?<dom>\d{1,2})(?:st|nd|rd|th)?(?: of)? (?<month>" + Month + @")|(?:on )?(?<month>" + Month + @") (?<dom>\d{1,2})(?:st|nd|rd|th)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DayWords();
    [GeneratedRegex(@"(?<!\b(?:until|till|since|before)\s)\b(?:(?:at|by|for|around|about)\s+)?(?:(?<h>\d{1,2})[:.](?<m>\d{2})\s*(?<ap>am|pm)?|(?<h>\d{1,2})\s*(?<ap>am|pm)|(?<h>" + N + @")\s*o'?clock(?:\s*(?<ap>am|pm))?|(?<rel>half past)\s+(?<h>" + N + @")(?:\s*(?<ap>am|pm))?|(?<rel>(?:a )?quarter (?:past|to))\s+(?<h>" + N + @")(?:\s*(?<ap>am|pm))?|(?<off>" + N + @")\s+(?:minutes?\s+)?(?<rel>past|to)\s+(?<h>" + N + @")(?:\s*(?<ap>am|pm)|(?=\s*$))|(?<h>one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(?<ap>am|pm)|(?<word>noon|midday|midnight))\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClockWords();
    [GeneratedRegex(@"\b(?:at|by)\s+(?<h>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b(?!\s*(?:percent|%|gb|minutes?|hours?|degrees|/))(?<ap>)(?<rel>)", RegexOptions.IgnoreCase)]
    private static partial Regex BareAt();
    [GeneratedRegex(@"\b(?:at|for|to|by)\s+(?<h>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b(?!\s*(?:percent|%|gb|minutes?|hours?|seconds?|degrees|/))(?<ap>)(?<rel>)", RegexOptions.IgnoreCase)]
    private static partial Regex BareFor();
    [GeneratedRegex(@"\b(?:(?<in>in the|this|at)\s+)?(?<part>morning|afternoon|evening|night)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartWords();
}
