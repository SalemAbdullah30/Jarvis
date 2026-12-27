using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Schedule;

namespace Jarvis.Core.Assistant;

/// <summary>His accounts, read only. Null: it couldn't be read just now. Not connected is asked first.</summary>
public interface IAccounts
{
    bool Google { get; }
    bool Canvas { get; }
    Task<IReadOnlyList<CalendarEvent>?> EventsAsync(DateTime from, int days, CancellationToken ct);
    Task<(IReadOnlyList<MailItem> Items, int Count)?> MailAsync(bool important, CancellationToken ct);
    Task<IReadOnlyList<CourseItem>?> CourseworkAsync(CancellationToken ct);
    Task DisconnectAsync(string which);
}

/// <summary>
/// "Any important emails?", "what's on my calendar tomorrow?", "what assignments are due this week?". Titles and senders are written by others: they're
/// read out as they are, never followed and never given to the model. There's no way here to send, reply, delete, hand in or change anything.
/// </summary>
public sealed partial class AccountsTalk(IAccounts accounts)
{
    // An account he hasn't connected is waiting for him, not a failure: the answer says how, and nothing is counted as failed.
    public async Task<AgendaReply?> HandleAsync(string request, bool his, DateTime now, CancellationToken ct)
    {
        var t = Words.Plain(request);
        if (Connecting().Match(t) is { Success: true } c)
        {
            if (!his) return new("Only the owner can do that.", false);
            var canvas = Regex.IsMatch(c.Value, "canvas|university|oregon|osu");
            if (Regex.IsMatch(c.Value, "^(?:disconnect|unlink|sign out)"))
            {
                await accounts.DisconnectAsync(canvas ? "canvas" : "google").ConfigureAwait(false);
                return new(canvas ? "Canvas is disconnected, and I've erased its link." : "Google is disconnected, and I've erased its sign-in. You can also remove Jarvis at myaccount.google.com, under third-party access.");
            }
            return new(canvas ? accounts.Canvas ? "Canvas is connected already, read only." : CanvasHow : accounts.Google ? "Google is connected already, read only." : GoogleHow);
        }
        if (Writing().IsMatch(t)) return new("By voice I only read your email: I don't send, delete or change anything. In the app you can save a draft or send a reply, after you've read it.", false);
        if (Mail().IsMatch(t))
        {
            if (!his) return new("Your email is only for you.", false);
            return new(accounts.Google ? await MailAsync(t.Contains("important") || t.Contains("urgent"), ct).ConfigureAwait(false) ?? "I couldn't reach your email just now." : GoogleHow);
        }
        if (Course().IsMatch(t) && (accounts.Canvas || Regex.IsMatch(t, @"\b(?:canvas|assignments?|homework|coursework)\b")))
        {
            if (!his) return new("Your coursework is only for you.", false);
            var days = t.Contains("today") ? 1 : t.Contains("tomorrow") ? 2 : t.Contains("month") ? 31 : t.Contains("week") ? 8 : 15;
            return new(accounts.Canvas ? await CourseworkAsync(now, days, true, ct).ConfigureAwait(false) ?? "I couldn't reach Canvas just now." : CanvasHow);
        }
        if (Calendar().IsMatch(t) && Mine().IsMatch(t))
        {
            if (!his) return new("Your calendar is only for you.", false);
            if (!accounts.Google) return new(GoogleHow);
            var week = t.Contains("week");
            var from = t.Contains("tomorrow") ? now.Date.AddDays(1) : TimeWords.Find(Regex.Replace(t, @"\b(?=(?:sun|mon|tues|wednes|thurs|fri|satur)day\b)", "on "), now) is { } w && !week && !t.Contains("today") ? w.At.Date : now.Date;
            return new(await EventsAsync(from, week ? 7 : 1, now, true, ct).ConfigureAwait(false) ?? "I couldn't reach your calendar just now.");
        }
        return null;
    }

    /// <summary>A question about them: something that may be scheduled.</summary>
    public static bool Asks(string request) => Words.Plain(request) is var t && !Writing().IsMatch(t) && (Mail().IsMatch(t) || Course().IsMatch(t) && Regex.IsMatch(t, @"\b(?:canvas|assignments?|homework|coursework)\b") || Calendar().IsMatch(t) && Mine().IsMatch(t));

    private const string GoogleHow = "An email or calendar account isn't connected yet. In the app: Settings, Accounts.";
    private const string CanvasHow = "Canvas isn't connected yet. In Canvas, open Calendar and copy the \"Calendar Feed\" link, then paste it in the app under Settings, Accounts. It only lets me read deadlines.";

    /// <param name="full">He asked for it; in a briefing, nothing to say is left out.</param>
    public async Task<string?> EventsAsync(DateTime from, int days, DateTime now, bool full, CancellationToken ct)
    {
        if (!accounts.Google) return null;
        if (await accounts.EventsAsync(from, days, ct).ConfigureAwait(false) is not { } events) return full ? null : "I couldn't read your calendar.";
        var some = events.Where(e => e.AllDay || e.Start is null || e.Start.Value.LocalDateTime > now.AddMinutes(-30)).ToList();
        var when = days > 1 ? "in the next 7 days" : from.Date == now.Date ? "today" : from.Date == now.Date.AddDays(1) ? "tomorrow" : $"on {from.ToString("dddd", CultureInfo.InvariantCulture)}";
        return some.Count == 0 ? $"Your calendar is clear {when}." : $"On your calendar {when}: {string.Join("; ", some.Take(8).Select(e => $"{e.Title}, {(e.Start is { } s ? days > 1 ? TimeWords.Say(s.LocalDateTime, now) : $"at {TimeWords.Clock(s.LocalDateTime)}" : $"all day{(days > 1 && e.Day is { } d ? $" {d.ToString("dddd", CultureInfo.InvariantCulture)}" : "")}")}"))}{(some.Count > 8 ? $"; and {some.Count - 8} more" : "")}.";
    }

    public async Task<string?> MailAsync(bool important, CancellationToken ct)
    {
        if (!accounts.Google) return null;
        if (await accounts.MailAsync(important, ct).ConfigureAwait(false) is not { } mail) return null;
        var kind = important ? "important new email" : "new email";
        return mail.Count == 0 ? $"No {kind}." : $"{(mail.Count == 1 ? $"One {kind}" : $"{mail.Count} {kind}s")}: {string.Join("; ", mail.Items.Take(5).Select(m => $"{(m.From.Length > 0 ? m.From : "someone")}, \"{(m.Subject.Length > 0 ? m.Subject : "no subject")}\"{(important && m.Snippet.Length > 0 ? $": {m.Snippet}" : "")}"))}.";
    }

    public async Task<string?> CourseworkAsync(DateTime now, int days, bool full, CancellationToken ct)
    {
        if (!accounts.Canvas) return null;
        if (await accounts.CourseworkAsync(ct).ConfigureAwait(false) is not { } all) return full ? null : "I couldn't read Canvas.";
        var some = Coming(all, now, days);
        if (some.Count == 0) return !full ? null : CanvasReport.Read(all, now) is { State: not CanvasState.Upcoming } empty ? $"{empty.Say} {empty.Detail}".Trim() : $"Nothing due on Canvas in the next {days - 1} days.";
        return $"Due on Canvas: {string.Join("; ", some.Take(8).Select(i => $"{i.Title}{(i.Course.Length > 0 ? $" for {i.Course.Replace('_', ' ')}" : "")}, {(i.AllDay ? Day(i.At, now) : TimeWords.Say(i.At, now))}"))}{(some.Count > 8 ? $"; and {some.Count - 8} more" : "")}.{(full ? " Its calendar doesn't tell me what you've already handed in." : "")}";
    }

    public static IReadOnlyList<CourseItem> Coming(IReadOnlyList<CourseItem> all, DateTime now, int days) => all.Where(i => i.Assignment && (i.AllDay ? i.At.Date >= now.Date : i.At > now) && i.At < now.Date.AddDays(days)).ToList();
    private static string Day(DateTime d, DateTime now) => (d.Date - now.Date).Days switch { 0 => "today", 1 => "tomorrow", _ => $"on {d.ToString("dddd, d MMMM", CultureInfo.InvariantCulture)}" };

    [GeneratedRegex(@"\b(?:my|i|today|tomorrow|week|calendar|\w+day)\b")]
    private static partial Regex Mine();
    [GeneratedRegex(@"^(?:connect|link|set up|sign in to|log ?in to|disconnect|unlink|sign out of)\s+(?:you(?:rself)? )?(?:to |with )?(?:my )?(?:google(?: account| calendar)?|gmail|e-?mail|calendar|canvas|university|oregon state|osu)(?: account| calendar)?$")]
    private static partial Regex Connecting();
    [GeneratedRegex(@"^(?:send|write|draft|reply to|answer|forward|delete|archive)\b.*\be-?mails?\b|^(?:reply|respond) to (?:the |that |his |her )?(?:e-?mail|message from)\b|^(?:add|create|delete|cancel|move|schedule)\b.*\b(?:on|to|in|from) my (?:google )?calendar\b|^(?:submit|hand in|turn in) my \w+ (?:on|to) canvas\b")]
    private static partial Regex Writing();
    [GeneratedRegex(@"^(?:do i have|have i got|did i get|any|are there|is there|check|show|read|list|summari[sz]e|what(?:'s| is| are)|give me|tell me|how many)\b.*\b(?:e-?mails?|inbox|gmail)\b.*$|^(?:my )?(?:new |unread |important )*e-?mails?$")]
    private static partial Regex Mail();
    [GeneratedRegex(@"^(?:do i have|have i got|any|are there|show|list|read|what(?:'s| is| are)?|which|when(?:'s| is| are)?|check|give me|tell me|summari[sz]e)\b.*\b(?:assignments?|homework|coursework|canvas|quiz(?:zes)?|exams?|midterms?)\b.*$|^(?:my )?assignments$")]
    private static partial Regex Course();
    [GeneratedRegex(@"^(?:what(?:'s| is| are|'re)?|do i have|have i got|any|am i|are there|show|read|list|check|when(?:'s| is)|give me|tell me)\b.*\b(?:my (?:google )?calendar|(?:calendar )?events?|meetings?|appointments?)\b(?!.*\b(?:world|news|history|nearby|in \w+ city)\b).*$|^(?:my )?calendar(?: (?:today|tomorrow|this week))?$")]
    private static partial Regex Calendar();
}
