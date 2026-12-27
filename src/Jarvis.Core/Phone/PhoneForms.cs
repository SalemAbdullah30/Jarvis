using System.Globalization;
using System.Text.Json.Nodes;
using Jarvis.Core.Assistant;
using Jarvis.Core.Chat;

namespace Jarvis.Core.Phone;

/// <summary>What the iPhone app's forms send, checked before anything is kept. Times are the server's own clock, without an offset, as in <see cref="Agenda"/>.</summary>
public static class PhoneForms
{
    public const string Clock = "yyyy-MM-dd'T'HH:mm";

    public static string S(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
    public static int N(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
    public static double? D(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) ? n : null;
    public static bool B(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>"at", and how it comes back: "minutes", "days" (0 is Sunday) or "month_day". The first time is never in the past.</summary>
    public static (DateTime Due, Repeat? Every)? When(JsonObject? o, DateTime now, out string problem)
    {
        problem = "";
        if (!DateTime.TryParseExact(S(o, "at"), Clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) { problem = "Choose a date and time."; return null; }
        var minutes = N(o, "minutes");
        var month = N(o, "month_day");
        var days = (o?["days"] as JsonArray ?? []).Select(d => d is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1).Distinct().ToList();
        if (days.Any(d => d is < 0 or > 6) || month is < 0 or > 31 || minutes is < 0 or > 525_600) { problem = "That repetition isn't possible."; return null; }
        if (minutes is > 0 and < 5) { problem = "Every 5 minutes is the most often."; return null; }
        Repeat? every = minutes > 0 ? new(minutes) : days.Count > 0 ? new(Days: [.. days.Select(d => (DayOfWeek)d)]) : month > 0 ? new(MonthDay: month) : null;
        if (every is null) { if (at <= now) { problem = "That time has already passed."; return null; } return (at, null); }
        if (every.Minutes > 0) return (at > now ? at : every.Next(at, now), every);
        return (every.Next(at, at.AddSeconds(-1) > now ? at.AddSeconds(-1) : now), every);
    }

    /// <summary>His own alert on a measurement. Null: why not.</summary>
    public static WatchRule? Rule(JsonObject? o, Func<string, string?> deviceName, out string problem)
    {
        problem = "";
        var (device, metric, minutes) = (S(o, "device"), S(o, "metric"), N(o, "minutes"));
        if (deviceName(device) is not { } name) { problem = "I don't know that machine."; return null; }
        if (!WatchRule.Metrics.ContainsKey(metric)) { problem = "I can't measure that."; return null; }
        if (D(o, "value") is not { } value || value is < 1 or > 120 || WatchRule.Metrics[metric].Unit == "percent" && value > 100) { problem = "That limit isn't possible."; return null; }
        if (minutes is < 1 or > 1440) { problem = "It has to last between 1 minute and a day."; return null; }
        return new() { Device = device, DeviceName = name, Metric = metric, Below = B(o, "below"), Value = value, Minutes = minutes };
    }
}

/// <summary>One conversation in the history: turns with no long pause between them.</summary>
public sealed record PhoneSession(DateTime Started, DateTime Ended, IReadOnlyList<PastTurn> Turns)
{
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);

    /// <summary>The newest first. With words to look for: only the conversations that hold all of them, whole.</summary>
    public static IReadOnlyList<PhoneSession> From(IReadOnlyList<PastTurn> turns, string query, int most, IReadOnlyList<SessionBook.Mark>? marks = null)
    {
        var all = new List<List<PastTurn>>();
        PastTurn? before = null;
        List<PastTurn>? open = null;
        foreach (var t in turns.OrderBy(t => t.At))
        {
            // Where he pressed "new", or went on with an older one, counts for more than the silence between.
            var mark = marks?.LastOrDefault(m => m.At <= t.At && (before is null || m.At > before.At) && t.At - m.At <= Pause);
            if (mark is not null) open = mark.GoesOn is { } g ? all.Find(s => s[0].At.ToString("s") == g.ToString("s")) : null;
            else if (before is null || t.At - before.At > Pause) open = null;
            if (open is null) all.Add(open = [t]); else open.Add(t);
            before = t;
        }
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. all.Where(s => words.All(w => s.Any(t => t.Said.Contains(w, StringComparison.OrdinalIgnoreCase) || t.Reply.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(s => s[^1].At).Take(most).Select(s => new PhoneSession(s[0].At, s[^1].At, s))];
    }
}
