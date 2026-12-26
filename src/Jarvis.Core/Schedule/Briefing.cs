using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core.Schedule;

public sealed record CalendarEvent(string Title, DateTimeOffset? Start, bool AllDay, DateOnly? Day = null);

public sealed record MailItem(string From, string Subject, string Snippet = "");

/// <summary>What goes into a briefing. Null parts were not available (not connected, offline) and are left out.</summary>
public sealed record BriefFacts(
    DateTime Now,
    string? Weather = null,
    IReadOnlyList<CalendarEvent>? Events = null,
    IReadOnlyList<MailItem>? Unread = null,
    IReadOnlyList<DailyReminder>? Reminders = null,
    IReadOnlyList<(DateTime At, string Label)>? Timers = null,
    IReadOnlyList<string>? Warnings = null,
    int Suggestions = 0);

public static class Briefing
{
    /// <summary>A short spoken briefing, a few sentences, in the order he'd want it.</summary>
    public static string Compose(BriefFacts f, string? name = null)
    {
        name ??= Jarvis.Core.Config.Owner.Name;
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var greeting = f.Now.Hour < 12 ? "Good morning" : f.Now.Hour < 18 ? "Good afternoon" : "Good evening";
        sb.Append(c, $"{greeting}, {name}. It's {f.Now.ToString("dddd, MMMM d", c)}, {Time(f.Now)}.");
        if (!string.IsNullOrWhiteSpace(f.Weather)) sb.Append(' ').Append(f.Weather.Trim());

        if (f.Events is { } events)
        {
            var today = events.Where(e => e.AllDay || e.Start is null || e.Start.Value.LocalDateTime >= f.Now.AddMinutes(-30)).Take(5).ToList();
            if (today.Count == 0) sb.Append(" Your calendar is clear today.");
            else
            {
                var parts = today.Select(e => e.AllDay || e.Start is null ? $"{e.Title}, all day" : $"{e.Title} at {Time(e.Start.Value.LocalDateTime)}").ToList();
                sb.Append(c, $" You have {Count(today.Count, "event")} today: {List(parts)}.");
            }
        }

        if (f.Unread is { } unread)
        {
            if (unread.Count == 0) sb.Append(" No new email.");
            else
            {
                var from = unread.Select(m => m.From).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
                sb.Append(c, $" {Count(unread.Count, "new email")}{(from.Count > 0 ? ", from " + List(from) : "")}.");
            }
        }

        var later = new List<(DateTime At, string Label)>();
        if (f.Reminders is { } reminders) later.AddRange(reminders.Select(r => (f.Now.Date.AddHours(r.Hour).AddMinutes(r.Minute), r.Label)));
        if (f.Timers is { } timers) later.AddRange(timers.Where(t => t.At.Date == f.Now.Date && t.At >= f.Now));
        if (later.Count > 0)
            sb.Append(c, $" Reminders today: {List(later.OrderBy(r => r.At).Take(4).Select(r => $"{r.Label} at {Time(r.At)}").ToList())}.");

        if (f.Warnings is { Count: > 0 } warnings) sb.Append(' ').Append(string.Join(" ", warnings.Take(2)));
        if (f.Suggestions > 0)
            sb.Append(c, $" I also noticed {Count(f.Suggestions, "thing")} I could learn; say \"what have you learned\" to go through {(f.Suggestions == 1 ? "it" : "them")}.");
        return sb.ToString();
    }

    /// <summary>The island card for a briefing: a title, one line of counts, and up to three chips (events, reminders).</summary>
    public static Jarvis.Core.Hud.IslandCard Card(BriefFacts f, string? weatherShort)
    {
        var greeting = f.Now.Hour < 12 ? "Good morning" : f.Now.Hour < 18 ? "Good afternoon" : "Good evening";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(weatherShort)) parts.Add(weatherShort);
        var events = f.Events?.Where(e => e.AllDay || e.Start is null || e.Start.Value.LocalDateTime >= f.Now.AddMinutes(-30)).ToList();
        if (events is not null) parts.Add(events.Count == 0 ? "no events" : events.Count == 1 ? "1 event" : $"{events.Count} events");
        if (f.Unread is { } unread) parts.Add(unread.Count == 0 ? "no new email" : unread.Count == 1 ? "1 new email" : $"{unread.Count} new emails");
        if (parts.Count == 0) parts.Add(Time(f.Now));
        var chips = new List<string>();
        if (events is not null)
            chips.AddRange(events.Take(2).Select(e => e.AllDay || e.Start is null ? e.Title : $"{e.Title} {Time(e.Start.Value.LocalDateTime)}"));
        if (f.Reminders is { } reminders)
            chips.AddRange(reminders.Take(3 - chips.Count).Select(r => $"{r.Label} {Time(f.Now.Date.AddHours(r.Hour).AddMinutes(r.Minute))}"));
        return new Jarvis.Core.Hud.IslandCard($"{greeting} · {Jarvis.Core.Hud.IslandCard.Today(f.Now)}",
            string.Join(" · ", parts), chips.Select(c => c.Length > 28 ? c[..27] + "…" : c).ToList(), "info");
    }

    /// <summary>
    /// When to brief by himself: once a day, between the configured times, when the owner is actually at the PC
    /// (input in the last minute), and never in a game, a call, or while JARVIS is talking or listening.
    /// </summary>
    public static bool ShouldAutoRun(DateTime nowLocal, bool briefedToday, TimeSpan after, TimeSpan until, TimeSpan idle, bool blocked) =>
        !briefedToday && !blocked && nowLocal.TimeOfDay >= after && nowLocal.TimeOfDay < until && idle < TimeSpan.FromSeconds(60);

    public static string Time(DateTime t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);

    private static string Count(int n, string thing) => n == 1 ? $"one {thing}" : $"{n} {thing}s";

    private static string List(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + ", and " + items[^1],
    };
}

/// <summary>Today's weather from Open-Meteo (free, no account, no key), turned into one spoken sentence.</summary>
public static class Weather
{
    public static string Url(double latitude, double longitude, string unit) =>
        string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude:0.####}&longitude={longitude:0.####}&current=temperature_2m,weather_code" +
            $"&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=1&temperature_unit={(unit.StartsWith('c') ? "celsius" : "fahrenheit")}");

    public static string? Sentence(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var now = root.GetProperty("current");
            var temp = now.GetProperty("temperature_2m").GetDouble();
            var code = now.GetProperty("weather_code").GetInt32();
            var daily = root.GetProperty("daily");
            var high = daily.GetProperty("temperature_2m_max")[0].GetDouble();
            var low = daily.GetProperty("temperature_2m_min")[0].GetDouble();
            var rain = daily.TryGetProperty("precipitation_probability_max", out var r) && r[0].ValueKind == JsonValueKind.Number ? r[0].GetInt32() : -1;
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"It's {Math.Round(temp):0} degrees and {Sky(code)}, with a high of {Math.Round(high):0} and a low of {Math.Round(low):0}.");
            if (rain >= 30) sb.Append(CultureInfo.InvariantCulture, $" {rain} percent chance of rain.");
            return sb.ToString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>"45° cloudy", for the island card.</summary>
    public static string? Short(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var now = doc.RootElement.GetProperty("current");
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(now.GetProperty("temperature_2m").GetDouble()):0}° {Sky(now.GetProperty("weather_code").GetInt32())}");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>WMO weather codes in plain words.</summary>
    public static string Sky(int code) => code switch
    {
        0 => "clear",
        1 => "mostly clear",
        2 => "partly cloudy",
        3 => "cloudy",
        45 or 48 => "foggy",
        >= 51 and <= 57 => "drizzly",
        >= 61 and <= 67 => "rainy",
        >= 71 and <= 77 => "snowy",
        >= 80 and <= 82 => "showery",
        85 or 86 => "snow showers",
        >= 95 => "stormy",
        _ => "mixed",
    };
}
