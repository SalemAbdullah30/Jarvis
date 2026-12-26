using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

public enum Brief { Morning, Evening, Weekly }

/// <param name="Weather">As n8n's weather workflow said it, null when it couldn't be had.</param>
/// <param name="Reminders">Still to come: today in the morning, tomorrow in the evening.</param>
/// <param name="Wrong">What's wrong on his machines this moment, a few words each. Null: not measured lately, so nothing is claimed.</param>
/// <param name="Happened">What went wrong since the last briefing and is over again.</param>
public sealed record BriefingFacts(DateTime Now, string? Weather, IReadOnlyList<string>? News, IReadOnlyList<(DateTime At, string Text)> Reminders,
    IReadOnlyList<string>? Wrong, IReadOnlyList<string> Happened, IReadOnlyList<string> Advice)
{
    /// <summary>What he wants in it, by the names in <see cref="Prefs.Sections"/>. Null: everything.</summary>
    public IReadOnlyList<string>? Sections { get; init; }
    public string? Tasks { get; init; }
    public string? Prayer { get; init; }
    /// <summary>From his accounts; null when they aren't connected, a sentence saying so when they couldn't be read.</summary>
    public string? Calendar { get; init; }
    public string? Assignments { get; init; }
    public string? Mail { get; init; }
    public bool Has(string section) => Sections is null || Sections.Contains(section);
}

/// <summary>The morning and evening briefing: only what was measured or fetched for it. What couldn't be had is named, not made up.</summary>
public static partial class DayBrief
{
    // By hand: the server runs without the language files of .NET.
    private static readonly string[] Days = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"],
        Months = ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];
    public const string MorningRequest = "morning briefing", EveningRequest = "evening briefing", WeeklyRequest = "weekly briefing";

    public static Brief? Asks(string request, DateTime now)
    {
        var t = Regex.Replace(ListenGate.StripName(request).ToLowerInvariant().Replace('’', '\''), @"[^\w\s']", " ");
        t = Regex.Replace(Regex.Replace(t, @"\b(?:jarvis|sir|please)\b", " "), @"\s+", " ").Trim();
        return Weekly().IsMatch(t) ? Brief.Weekly : Morning().IsMatch(t) ? Brief.Morning : Evening().IsMatch(t) ? Brief.Evening : Any().IsMatch(t) ? now.Hour is >= 17 or < 3 ? Brief.Evening : Brief.Morning : null;
    }

    public static string Compose(Brief kind, BriefingFacts f, string name, bool arabic = false)
    {
        var c = CultureInfo.InvariantCulture;
        var say = new List<string>();
        var evening = kind == Brief.Evening;
        if (arabic)
        {
            say.Add($"{(f.Now.Hour < 12 ? "صباح الخير" : "مساء الخير")}. اليوم {Days[(int)f.Now.DayOfWeek]} {f.Now.Day} {Months[f.Now.Month - 1]}.");
            if (f.Has("weather")) say.Add(f.Weather ?? "ما قدرت أجيب حالة الطقس.");
            foreach (var part in new[] { f.Has("calendar") ? f.Calendar : null, f.Has("tasks") ? f.Tasks : null, f.Has("assignments") ? f.Assignments : null, f.Has("prayer times") ? f.Prayer : null, f.Has("email") ? f.Mail : null }) if (part is not null) say.Add(part);
            if (f.Has("reminders")) say.Add(f.Reminders.Count == 0 ? evening ? "ما عندك شي بكرة." : "ما عندك تذكيرات اليوم." : $"{(evening ? "بكرة" : "اليوم")}: {string.Join("؛ ", f.Reminders.Take(5).Select(r => $"{r.Text} {ArabicRequests.When("at " + TimeWords.Clock(r.At))}"))}.");
            if (f.Has("servers")) say.Add(f.Wrong is null ? "ما عندي قراءة حديثة للسيرفرات." : f.Wrong.Count == 0 ? "السيرفرات كلها تمام." : $"في السيرفرات: {string.Join("؛ ", f.Wrong.Take(3))}.");
            if (f.Has("news") && f.News is { Count: > 0 }) say.Add($"أهم الأخبار: {string.Join("؛ ", f.News.Take(3))}.");
            return string.Join(" ", say);
        }
        var week = kind == Brief.Weekly;
        say.Add(evening ? $"{(f.Now.Hour is < 12 and >= 3 ? "Good morning" : "Good evening")}, {name}. Here's tomorrow." : $"{(f.Now.Hour < 12 ? "Good morning" : f.Now.Hour < 18 ? "Good afternoon" : "Good evening")}, {name}. It's {f.Now.ToString("dddd, MMMM d", c)}.{(week ? " Here's your week." : "")}");
        if (f.Has("weather")) say.Add(f.Weather ?? "I couldn't get the weather.");
        if (f.Has("calendar") && f.Calendar is not null) say.Add(f.Calendar);
        if (f.Has("reminders") && week) say.Add(f.Reminders.Count == 0 ? "No reminders in the next 7 days." : $"Reminders: {string.Join("; ", f.Reminders.Take(6).Select(r => $"{r.Text}, {TimeWords.Say(r.At, f.Now)}"))}{(f.Reminders.Count > 6 ? $"; and {f.Reminders.Count - 6} more" : "")}.");
        else if (f.Has("reminders")) say.Add(f.Reminders.Count == 0 ? evening ? "Nothing on your agenda for tomorrow." : "No reminders today."
            : $"{(evening ? "Tomorrow you have" : "Today you have")} {string.Join("; ", f.Reminders.Take(5).Select(r => $"{r.Text}, at {TimeWords.Clock(r.At)}"))}{(f.Reminders.Count > 5 ? $"; and {f.Reminders.Count - 5} more" : "")}.");
        if (f.Has("tasks") && f.Tasks is not null) say.Add(f.Tasks);
        if (f.Has("assignments") && f.Assignments is not null) say.Add(f.Assignments);
        if (f.Has("prayer times") && f.Prayer is not null) say.Add(f.Prayer);
        if (f.Has("servers")) say.Add(f.Wrong is null ? "I have no fresh readings from your servers." : f.Wrong.Count == 0 ? "Your servers are all fine." : $"On your servers: {string.Join("; ", f.Wrong.Take(3))}.");
        if (f.Has("servers") && f.Happened.Count > 0) say.Add($"{(week ? "This past week" : evening ? "Earlier today" : "Overnight")}, since solved: {string.Join("; ", f.Happened.Take(3))}.");
        if (f.Has("email") && f.Mail is not null) say.Add(f.Mail);
        if (!f.Has("news")) { }
        else if (f.News is { Count: > 0 }) say.Add($"In the news: {string.Join("; ", f.News.Take(3))}.");
        else if (f.News is null && !evening) say.Add("I couldn't get the news.");
        if (f.Has("suggestions")) say.AddRange(f.Advice.Take(week ? 3 : 2));
        return string.Join(" ", say);
    }

    [GeneratedRegex(@"^(?:good morning|(?:(?:give me|read me|start|run|do|play|what's|what is) )?(?:my |the |a )?morning (?:briefing|brief|report|summary|update)|start my day|(?:how|what) (?:does|is|will) my day (?:look(?:ing)?(?: like)?|be(?: like)?)|what's my day (?:like|look like))$")]
    private static partial Regex Morning();
    [GeneratedRegex(@"^(?:good evening|good night|(?:(?:give me|read me|start|run|do|play|what's|what is) )?(?:my |the |a )?(?:evening|night|nightly) (?:briefing|brief|report|summary|update)|(?:wrap up|end|finish) my day|(?:how|what) (?:does|is|will) (?:my )?(?:tomorrow|day tomorrow) (?:look(?:ing)?(?: like)?|be(?: like)?))$")]
    private static partial Regex Evening();
    [GeneratedRegex(@"^(?:(?:give me |read me |what's |send me )?(?:my |the |a )?week(?:ly)? (?:briefing|brief|summary|report|review|overview)|brief me on (?:my|the) week|how (?:was|does|is) my week(?: look(?:ing)?(?: like)?)?)$")]
    private static partial Regex Weekly();
    [GeneratedRegex(@"^(?:brief me|catch me up|(?:give me |read me )?(?:my |the |a )?(?:daily |quick )?(?:briefing|brief)(?: me)?)$")]
    private static partial Regex Any();
}

/// <param name="Backup">When n8n's last backup ended, and whether it worked. Null: can't be told.</param>
public sealed record UpkeepFacts(double DiskFreeGb, double DiskTotalGb, TimeSpan Uptime, bool RestartNeeded, int? Updates, int? Security, (DateTime At, bool Ok)? Backup);

/// <summary>Maintenance worth doing on this server: safe, his to do, each with how. He never does any of it himself.</summary>
public static partial class Upkeep
{
    public static bool Asks(string request) => Asking().IsMatch(Regex.Replace(ListenGate.StripName(request).ToLowerInvariant().Replace('’', '\''), @"[^\w\s']", " ").Trim());

    /// <param name="Urgent">Worth telling him without being asked.</param>
    public static IReadOnlyList<(string Key, string Say, bool Urgent)> Advice(UpkeepFacts f, DateTime now)
    {
        var all = new List<(string, string, bool)>();
        var used = f.DiskTotalGb > 0 ? 100 * (1 - f.DiskFreeGb / f.DiskTotalGb) : 0;
        if (used >= 80) all.Add(("disk", $"This server's disk is {used:0} percent full, {f.DiskFreeGb:0} gigabytes free. Safe to clean: old packages with \"sudo apt autoremove\", and old logs with \"sudo journalctl --vacuum-time=14d\".", used >= 88));
        if (f.RestartNeeded) all.Add(("restart", "This server needs a restart to finish an update. Pick a moment when nobody is watching something, then \"sudo reboot\"; I come back by myself.", true));
        if (f.Security > 0) all.Add(("security", $"{f.Security} security update{(f.Security == 1 ? " is" : "s are")} waiting. Install with \"sudo apt upgrade\".", true));
        else if (f.Updates > 0) all.Add(("updates", $"{f.Updates} update{(f.Updates == 1 ? " is" : "s are")} waiting, none of them for security. When it suits you: \"sudo apt upgrade\".", false));
        if (f.Backup is { Ok: false } bad) all.Add(("backup", $"The n8n backup of {bad.At.ToString("d MMMM", CultureInfo.InvariantCulture)} failed. \"journalctl -u n8n-backup\" says why.", true));
        else if (f.Backup is { } last && now - last.At > TimeSpan.FromDays(3)) all.Add(("backup", $"The last n8n backup is {(now - last.At).TotalDays:0} days old; it should run every night. Look at \"systemctl status n8n-backup.timer\".", true));
        if (f.Uptime > TimeSpan.FromDays(90) && !f.RestartNeeded) all.Add(("uptime", $"This server has been on for {f.Uptime.TotalDays:0} days. A restart now and then puts kernel updates to use.", false));
        return all;
    }

    public static string Say(UpkeepFacts f, DateTime now)
    {
        var advice = Advice(f, now);
        if (advice.Count > 0) return string.Join(" ", advice.Select(a => a.Say)) + " I leave these to you.";
        var known = new List<string> { $"the disk has {f.DiskFreeGb:0} gigabytes free", "no restart is needed" };
        if (f.Updates is 0) known.Add("no updates are waiting");
        if (f.Backup is { Ok: true } b) known.Add($"n8n was backed up {(b.At.Date == now.Date ? $"today at {TimeWords.Clock(b.At)}" : $"on {b.At.ToString("d MMMM", CultureInfo.InvariantCulture)}")}");
        return $"No maintenance needed on this server: {string.Join(", ", known)}.{(f.Updates is null ? " I can't tell whether updates are waiting." : "")}";
    }

    /// <summary>What Ubuntu writes in /var/lib/update-notifier/updates-available.</summary>
    public static (int? Updates, int? Security) Waiting(string? text)
    {
        if (text is null || Count().Match(text) is not { Success: true } all) return (null, null);
        return (int.Parse(all.Groups[1].Value, CultureInfo.InvariantCulture), SecurityCount().Match(text) is { Success: true } s ? int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture) : 0);
    }

    [GeneratedRegex(@"^(?:(?:is|are|do you have|what|which|any|do i need|does|should)\b.*\bmaintenance\b(?!.*\b(?:going on|mode|until|on server)\b).*|(?:is|are) there (?:any )?(?:system |software |security )?updates?(?: (?:waiting|available|to install|for (?:the|my) server))*|(?:any|check for) (?:system |software |security )?updates(?: (?:waiting|available|for (?:the|my) server))*|(?:do i|should i|does (?:the|my|this) server)\b.*\b(?:restart|reboot|update|clean up)\b.*|what should i (?:do|fix|clean|maintain) on (?:the|my|this) server|how (?:can|do) i free up (?:some )?(?:disk )?space.*|(?:recommend|suggest)\b.*\bmaintenance\b.*)$")]
    private static partial Regex Asking();
    [GeneratedRegex(@"(\d+) updates? can be (?:applied|installed) immediately")]
    private static partial Regex Count();
    [GeneratedRegex(@"(\d+) of these updates? (?:is a|are)(?: standard)? security")]
    private static partial Regex SecurityCount();
}
