using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Schedule;

/// <summary>One thing on one of his calendars, on the server's own clock.</summary>
/// <param name="Calendar">"account/calendar": what he shows or hides, and what a new event is put in.</param>
/// <param name="End">Of an all-day event: the first day it's no longer on.</param>
public sealed record CalItem(string Id, string Calendar, string CalendarName, string Title, DateTime Start, DateTime End, bool AllDay, string Place = "", bool Assignment = false)
{
    public bool Touches(DateTime from, DateTime to) => Start < to && (End > from || Start >= from);
}

/// <summary>A calendar he has: "microsoft-1/AAMk…", "Work". New events only go to one he can write in, and that he chose.</summary>
public sealed record CalSource(string Id, string Name, string Account, bool Write);

/// <summary>Any calendar feed (iCal): events with their repetitions, moved and left-out dates, in the time zone they were made in.</summary>
public static partial class IcsCalendar
{
    private sealed record Raw(string Uid, string Title, string Place, DateTime Start, DateTime? End, bool AllDay, TimeZoneInfo? Zone, string Rule, IReadOnlyList<DateTime> Except, DateTime? Instead, bool Cancelled);

    public static IReadOnlyList<CalItem> Between(string text, string calendar, string name, DateTime from, DateTime to)
    {
        var raws = Regex.Replace(text, @"\r?\n[ \t]", "").Split("BEGIN:VEVENT").Skip(1).Select(Read).OfType<Raw>().ToList();
        var moved = raws.Where(r => r.Instead is not null).Select(r => (r.Uid, r.Instead!.Value)).ToHashSet();
        var list = new List<CalItem>();
        foreach (var r in raws)
        {
            if (r.Cancelled) continue;
            var length = (r.End ?? (r.AllDay ? r.Start.AddDays(1) : r.Start)) - r.Start;
            foreach (var start in r.Rule.Length == 0 || r.Instead is not null ? [r.Start] : Repeats(r, to.AddDays(2)))
            {
                if (r.Instead is null && (r.Except.Contains(start) || moved.Contains((r.Uid, start)))) continue;
                var item = new CalItem($"{r.Uid}@{start:yyyyMMddHHmm}", calendar, name, r.Title, Here(start, r), Here(start + length, r), r.AllDay, r.Place);
                if (item.Touches(from, to)) list.Add(item);
            }
        }
        return [.. list.DistinctBy(i => i.Id).OrderBy(i => i.Start)];
    }

    private static DateTime Here(DateTime t, Raw r) => r.AllDay || r.Zone is null ? t : DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(Valid(t, r.Zone), r.Zone, TimeZoneInfo.Local), DateTimeKind.Unspecified);
    /// <summary>A time the clocks jump over is an hour later that day.</summary>
    private static DateTime Valid(DateTime t, TimeZoneInfo zone) => zone.IsInvalidTime(t) ? t.AddHours(1) : t;

    private static Raw? Read(string block)
    {
        string uid = "", title = "", place = "", rule = "";
        (DateTime At, bool AllDay, TimeZoneInfo? Zone)? start = null, end = null, instead = null;
        var except = new List<DateTime>();
        var cancelled = false;
        foreach (var line in block.Split("END:VEVENT")[0].Split("BEGIN:VALARM")[0].Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var cut = line.IndexOf(':');
            if (Quoted().Match(line) is { Success: true } q) cut = q.Length - 1;
            if (cut < 0) continue;
            var (name, value) = (line[..cut], line[(cut + 1)..]);
            switch (name.Split(';')[0].ToUpperInvariant())
            {
                case "UID": uid = value; break;
                case "SUMMARY": title = Plain(value); break;
                case "LOCATION": place = Plain(value); break;
                case "DTSTART": start = When(name, value); break;
                case "DTEND": end = When(name, value); break;
                case "RECURRENCE-ID": instead = When(name, value); break;
                case "RRULE": rule = value; break;
                case "STATUS": cancelled = value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "EXDATE": except.AddRange(value.Split(',').Select(v => When(name, v)?.At).OfType<DateTime>()); break;
            }
        }
        return start is not { } s ? null : new(uid, title.Length > 0 ? title : "An event with no title", place, s.At, end?.At, s.AllDay, s.Zone, rule, except, instead?.At, cancelled);
    }

    private static string Plain(string s) => Regex.Replace(s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\"), @"[\p{C}\s]+", " ").Trim();

    private static (DateTime At, bool AllDay, TimeZoneInfo? Zone)? When(string name, string value)
    {
        var c = CultureInfo.InvariantCulture;
        if (DateTime.TryParseExact(value, "yyyyMMdd", c, DateTimeStyles.None, out var day)) return (day, true, null);
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", c, DateTimeStyles.None, out var utc)) return (utc, false, TimeZoneInfo.Utc);
        if (!DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", c, DateTimeStyles.None, out var local)) return null;
        return (local, false, Regex.Match(name, "TZID=\"?([^;\":]+)") is { Success: true } z && TimeZoneInfo.TryFindSystemTimeZoneById(z.Groups[1].Value, out var zone) ? zone : null);
    }

    private static readonly string[] Days = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>Daily, weekly, monthly and yearly, with BYDAY, BYMONTHDAY, INTERVAL, COUNT and UNTIL: what calendars really write. At most 2,000 of one event.</summary>
    private static IEnumerable<DateTime> Repeats(Raw r, DateTime to)
    {
        var rule = r.Rule.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0].ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First()[1]);
        var every = int.TryParse(rule.GetValueOrDefault("INTERVAL"), out var n) && n > 0 ? n : 1;
        var most = int.TryParse(rule.GetValueOrDefault("COUNT"), out var count) ? count : int.MaxValue;
        var until = When("", rule.GetValueOrDefault("UNTIL") ?? "") is { } u && u is var (at, whole, zone) ? whole ? at.AddDays(1).AddTicks(-1) : zone is not null && r.Zone is not null ? TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Utc, r.Zone) : at : DateTime.MaxValue;
        var days = (rule.GetValueOrDefault("BYDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => (Day: Array.IndexOf(Days, d[^2..].ToUpperInvariant()), Nth: int.TryParse(d[..^2], out var k) ? k : 0)).Where(d => d.Day >= 0).ToList();
        var dates = (rule.GetValueOrDefault("BYMONTHDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => int.TryParse(d, out var k) ? k : 0).Where(d => d != 0).ToList();
        var clock = r.Start.TimeOfDay;
        var given = 0;
        for (var step = 0; step < 4000; step += 1)
        {
            IEnumerable<DateTime> these;
            DateTime period;
            switch (rule.GetValueOrDefault("FREQ")?.ToUpperInvariant())
            {
                case "DAILY":
                    period = r.Start.Date.AddDays((double)step * every);
                    these = days.Count == 0 || days.Any(d => d.Day == (int)period.DayOfWeek) ? [period] : [];
                    break;
                case "WEEKLY":
                    period = r.Start.Date.AddDays(-(((int)r.Start.DayOfWeek + 6) % 7) + 7.0 * step * every); // the Monday of it
                    these = days.Count == 0 ? [period.AddDays(((int)r.Start.DayOfWeek + 6) % 7)] : days.Select(d => period.AddDays((d.Day + 6) % 7)).Order();
                    break;
                case "MONTHLY":
                    period = new DateTime(r.Start.Year, r.Start.Month, 1).AddMonths(step * every);
                    these = InMonth(period, days, dates.Count > 0 ? dates : days.Count > 0 ? [] : [r.Start.Day]);
                    break;
                case "YEARLY":
                    period = new DateTime(r.Start.Year, int.TryParse(rule.GetValueOrDefault("BYMONTH"), out var m) && m is > 0 and < 13 ? m : r.Start.Month, 1).AddYears(step * every);
                    these = InMonth(period, days, dates.Count > 0 ? dates : days.Count > 0 ? [] : [r.Start.Day]);
                    break;
                default: yield return r.Start; yield break;
            }
            if (period > to || period > until) yield break;
            foreach (var d in these)
            {
                var start = d.Date + clock;
                if (start < r.Start) continue;
                if (start > until || start > to || given >= most || given >= 2000) yield break;
                given++;
                yield return start;
            }
        }
    }

    private static IEnumerable<DateTime> InMonth(DateTime first, List<(int Day, int Nth)> days, IReadOnlyList<int> dates)
    {
        var length = DateTime.DaysInMonth(first.Year, first.Month);
        var all = Enumerable.Range(0, length).Select(i => first.AddDays(i)).ToList();
        var some = dates.Select(d => d > 0 ? d : length + d + 1).Where(d => d >= 1 && d <= length).Select(d => first.AddDays(d - 1));
        foreach (var (day, nth) in days)
        {
            var those = all.Where(d => (int)d.DayOfWeek == day).ToList();
            some = some.Concat(nth == 0 ? those : nth > 0 ? those.Skip(nth - 1).Take(1) : those.SkipLast(-nth - 1).TakeLast(1));
        }
        return some.Distinct().Order();
    }

    /// <summary>A feed may only be a public https address: never something inside his network.</summary>
    public static bool Address(string link, out string tidy)
    {
        tidy = link.Trim();
        if (tidy.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) tidy = "https://" + tidy[9..];
        return Uri.TryCreate(tidy, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.HostNameType == UriHostNameType.Dns && u.Host.Contains('.')
            && !u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !u.Host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase) && !u.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("^[^:\"]*(?:\"[^\"]*\"[^:\"]*)+:")]
    private static partial Regex Quoted();
}

/// <summary>How his Canvas feed is. An empty calendar is a connected one.</summary>
public enum CanvasState { NotConnected, Upcoming, Nothing, NoCourses, Break, Invalid, Revoked, Network, Failed }

public sealed record CanvasReport(CanvasState State, string Say, string Detail, int Upcoming = 0, int Classes = 0)
{
    public const string Empty = "Canvas connected successfully. No upcoming assignments.";
    public bool Connected => State is CanvasState.Upcoming or CanvasState.Nothing or CanvasState.NoCourses or CanvasState.Break;

    /// <summary>A feed that was read. A calendar feed doesn't say that it's a holiday; that's only concluded from the dates in it.</summary>
    public static CanvasReport Read(IReadOnlyList<CourseItem> items, DateTime now)
    {
        var due = items.Count(i => i.Assignment && (i.AllDay ? i.At.Date >= now.Date : i.At > now));
        var classes = items.Count(i => !i.Assignment && i.At >= now.Date);
        if (due > 0) return new(CanvasState.Upcoming, $"Canvas connected successfully. {due} upcoming assignment{(due == 1 ? "" : "s")}.", "", due, classes);
        if (items.Count == 0) return new(CanvasState.NoCourses, Empty, "The feed is valid but holds nothing at all, which is normal when you have no active courses. It fills by itself when your courses open.");
        var last = items.Max(i => i.At);
        return classes == 0 && now - last > TimeSpan.FromDays(4)
            ? new(CanvasState.Break, Empty, $"The last thing in it was on {last.ToString("d MMMM", CultureInfo.InvariantCulture)}, so this looks like a break between terms. New assignments appear by themselves.", 0, classes)
            : new(CanvasState.Nothing, Empty, classes > 0 ? $"{classes} course event{(classes == 1 ? "" : "s")} coming up." : "", 0, classes);
    }

    /// <param name="worked">This link has given a calendar before.</param>
    public static CanvasReport Refused(int status, bool worked) => status switch
    {
        401 or 403 or 404 or 410 when worked => new(CanvasState.Revoked, "Canvas no longer accepts this feed link.", "It was reset or has expired. Copy the Calendar Feed link again in Canvas and replace it here."),
        401 or 403 or 404 or 410 => new(CanvasState.Invalid, "Canvas doesn't know this feed link.", "Copy it again: in Canvas open Calendar, then Calendar Feed at the bottom right."),
        >= 500 or 429 => new(CanvasState.Failed, "Canvas had a problem and gave no calendar.", $"It answered {status}. The link is kept, and it's tried again by itself."),
        _ => new(CanvasState.Failed, "Canvas answered, but not with a calendar.", "The link is kept, and it's tried again by itself."),
    };

    public static readonly CanvasReport Off = new(CanvasState.NotConnected, "Canvas isn't connected yet.", ""),
        NotALink = new(CanvasState.Invalid, "That isn't a Canvas calendar feed link.", "It begins with https://canvas.oregonstate.edu/feeds/calendars/ and ends with .ics."),
        Offline = new(CanvasState.Network, "Canvas can't be reached right now.", "The server's internet connection or Canvas is down. The link is kept, and it's tried again by itself.");
}

/// <summary>Microsoft Graph: Outlook.com, Hotmail and Microsoft 365. The sign-in (PKCE, no secret), and reading its answers.</summary>
public static class GraphApi
{
    public const string TokenUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/token", Root = "https://graph.microsoft.com/v1.0/me";
    public const string Read = "offline_access User.Read Mail.Read Calendars.Read", Write = "offline_access User.Read Mail.ReadWrite Mail.Send Calendars.ReadWrite";

    public static string AuthUrl(string client, string redirect, string challenge, string state, bool write) =>
        $"https://login.microsoftonline.com/common/oauth2/v2.0/authorize?response_type=code&response_mode=query&client_id={Uri.EscapeDataString(client)}&redirect_uri={Uri.EscapeDataString(redirect)}" +
        $"&scope={Uri.EscapeDataString(write ? Write : Read)}&code_challenge={challenge}&code_challenge_method=S256&state={state}&prompt=select_account";

    public static string ViewUrl(string calendar, DateTime from, DateTime to) =>
        $"{Root}/calendars/{Uri.EscapeDataString(calendar)}/calendarView?startDateTime={Utc(from)}&endDateTime={Utc(to)}&$top=250&$orderby=start/dateTime&$select=id,subject,start,end,isAllDay,isCancelled,location";
    public static string Utc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Asked for in UTC ("Prefer: outlook.timezone"), so what comes back is UTC. An all-day event keeps its date.</summary>
    public static IReadOnlyList<CalItem> Events(string json, string calendar, string name)
    {
        var list = new List<CalItem>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.GetProperty("value").EnumerateArray())
            {
                if (e.TryGetProperty("isCancelled", out var c) && c.ValueKind == JsonValueKind.True) continue;
                var whole = e.TryGetProperty("isAllDay", out var a) && a.ValueKind == JsonValueKind.True;
                if (At(e, "start", whole) is not { } start) continue;
                var title = Text(e, "subject");
                list.Add(new(Text(e, "id"), calendar, name, title.Length > 0 ? title : "An event with no title", start, At(e, "end", whole) ?? start, whole, e.TryGetProperty("location", out var l) ? Text(l, "displayName") : ""));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return list;
    }

    private static DateTime? At(JsonElement e, string name, bool whole) => e.TryGetProperty(name, out var t) && DateTime.TryParse(Text(t, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
        ? whole ? at.Date : DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), TimeZoneInfo.Local), DateTimeKind.Unspecified) : null;

    public static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
