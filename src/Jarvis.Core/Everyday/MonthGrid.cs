using System.Globalization;

namespace Jarvis.Core.Everyday;

/// <summary>A month as weeks of days, for a calendar view by voice or on the notch. Empty cells are null.</summary>
public static class MonthGrid
{
    public static IReadOnlyList<DateOnly?[]> Weeks(int year, int month, DayOfWeek firstDay = DayOfWeek.Sunday)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)first.DayOfWeek - (int)firstDay + 7) % 7;
        var days = DateTime.DaysInMonth(year, month);
        var weeks = new List<DateOnly?[]>();
        var row = new DateOnly?[7];
        var col = offset;
        for (var d = 1; d <= days; d++)
        {
            row[col] = new DateOnly(year, month, d);
            if (++col == 7)
            {
                weeks.Add(row);
                row = new DateOnly?[7];
                col = 0;
            }
        }
        if (col > 0) weeks.Add(row);
        return weeks;
    }

    public static string Title(int year, int month) =>
        new DateTime(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// Text rows for the month: a header, then one line per week. A day with events gets a "•" after it,
    /// so "12•" means something is on that day. Days come from <paramref name="eventsPerDay"/>.
    /// </summary>
    public static IReadOnlyList<string> Lines(int year, int month, IReadOnlyDictionary<DateOnly, int> eventsPerDay, DayOfWeek firstDay = DayOfWeek.Sunday)
    {
        var names = Enumerable.Range(0, 7)
            .Select(i => CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[((int)firstDay + i) % 7][..2])
            .ToArray();
        var lines = new List<string> { string.Join(" ", names.Select(n => n.PadLeft(2))) };
        foreach (var week in Weeks(year, month, firstDay))
        {
            var cells = week.Select(d => d is { } day
                ? day.Day.ToString(CultureInfo.InvariantCulture).PadLeft(2) + (eventsPerDay.TryGetValue(day, out var n) && n > 0 ? "•" : " ")
                : "   ");
            lines.Add(string.Join(" ", cells).TrimEnd());
        }
        return lines;
    }
}
