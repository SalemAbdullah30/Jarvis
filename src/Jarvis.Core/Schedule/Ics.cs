using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Schedule;

/// <param name="Course">What's between the last brackets of Canvas's title: "Lab 3 [CS_271_001]".</param>
/// <param name="AllDay">Only a date is given; <paramref name="At"/> is then the beginning of it.</param>
public sealed record CourseItem(string Id, string Title, string Course, DateTime At, bool AllDay, bool Assignment);

/// <summary>
/// Canvas's calendar feed (a private .ics link): assignments and course events, read only by its nature. Nothing can be handed in, changed or marked with it.
/// </summary>
public static class Ics
{
    /// <summary>Whether it's a Canvas calendar feed: HTTPS, that host, that path.</summary>
    public static bool CanvasLink(string link, string host) => Uri.TryCreate(link.Trim(), UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(u.AbsolutePath, @"^/feeds/calendars/[A-Za-z0-9_-]+\.ics$");

    public static IReadOnlyList<CourseItem> Parse(string text)
    {
        var list = new List<CourseItem>();
        foreach (var block in Regex.Replace(text, @"\r?\n[ \t]", "").Split("BEGIN:VEVENT").Skip(1))
        {
            string uid = "", title = "", course = "";
            (DateTime At, bool AllDay)? at = null;
            foreach (var line in block.Split("END:VEVENT")[0].Split('\n').Select(l => l.TrimEnd('\r')))
            {
                var cut = line.IndexOf(':');
                if (cut < 0) continue;
                var (name, value) = (line[..cut], line[(cut + 1)..]);
                switch (name.Split(';')[0])
                {
                    case "UID": uid = value; break;
                    case "SUMMARY":
                        title = Regex.Replace(value.Replace("\\n", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\"), @"[\p{C}\s]+", " ").Trim();
                        if (Regex.Match(title, @"\s*\[([^\[\]]+)\]$") is { Success: true } c) (title, course) = (title[..c.Index], c.Groups[1].Value);
                        break;
                    case "DTSTART": at = When(name, value); break;
                }
            }
            if (title.Length > 0 && at is { } a) list.Add(new(uid, title, course, a.At, a.AllDay, uid.Contains("assignment", StringComparison.OrdinalIgnoreCase)));
        }
        return list.OrderBy(i => i.At).ToList();
    }

    private static (DateTime, bool)? When(string name, string value)
    {
        var c = CultureInfo.InvariantCulture;
        if (DateTime.TryParseExact(value, "yyyyMMdd", c, DateTimeStyles.None, out var day)) return (day, true);
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", c, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) return (utc.ToLocalTime(), false);
        if (!DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", c, DateTimeStyles.None, out var local)) return null;
        if (Regex.Match(name, "TZID=\"?([^;\"]+)") is { Success: true } z && TimeZoneInfo.TryFindSystemTimeZoneById(z.Groups[1].Value, out var zone)) return (TimeZoneInfo.ConvertTime(local, zone, TimeZoneInfo.Local), false);
        return (local, false);
    }
}
