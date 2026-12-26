using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

/// <summary>
/// "What did I ask you yesterday?", "what did you tell me about the router?", "forget our conversations": from what was really said, kept in
/// data/history.jsonl, never the model's idea of it. Also finds what he asks for again and again at the same hour.
/// </summary>
public sealed partial class RecallTalk(ConversationHistory history)
{
    private DateTime _forgetUntil;

    public AgendaReply? Handle(string request, bool his, DateTime now)
    {
        var t = Regex.Replace(ListenGate.StripName(request).ToLowerInvariant().Replace('’', '\''), @"[^\p{L}\p{N}\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (now < _forgetUntil && his)
        {
            _forgetUntil = default;
            if (Offers.Accept("Shall I do it?", request) is not null) return new($"Done. {history.Forget()} exchanges are gone.");
        }
        if (Wipe().Match(t) is { Success: true } wipe)
        {
            if (!his) return new("Only the owner can do that.", false);
            if (wipe.Groups["today"].Success) return new($"Done. I've dropped the {history.Forget(now)} things we said today.");
            _forgetUntil = now.AddSeconds(45);
            return new($"That erases all {history.Count} exchanges I've kept. Shall I do it?");
        }
        if (Asks().Match(t) is not { Success: true } ask) return null;
        if (!his) return new("I only talk about past conversations with the owner.", false);
        var about = ask.Groups["topic"].Value.Trim();
        var time = Regex.Match(t, @"\b(?:yesterday|today|this morning|last night|last week|this week|earlier)\b").Value;
        about = Regex.Replace(about, @"\b(?:yesterday|today|this morning|last night|last week|this week|earlier)\b", "").Trim();
        // The question itself isn't an answer to it.
        var found = history.Search($"{about} {time}", null, now, 8).Where(p => !Asks().IsMatch(Regex.Replace(p.Said.ToLowerInvariant(), @"[^\p{L}\p{N}\s']", " ").Trim())).ToList();
        if (about.Length > 0 && !found.Any(p => Hit(p, about))) found.Clear();
        if (found.Count == 0) return new($"I find nothing{(about.Length > 0 ? $" about {about}" : "")}{(time.Length > 0 ? $" from {time}" : "")} in what I've kept.");
        if (ask.Groups["when"].Success) return new($"{Up(When(found[^1].At, now))}: you said \"{found[^1].Said}\".");
        var some = about.Length > 0 ? found.TakeLast(2) : found.TakeLast(4);
        return new(about.Length > 0
            ? string.Join(" ", some.Select(p => $"{Up(When(p.At, now))} you said \"{p.Said}\", and I answered: {Short(p.Reply, 260)}"))
            : $"{(time.Length > 0 ? Up(time) : "Lately")} you asked me: {string.Join("; ", some.Select(p => $"\"{Short(p.Said, 80).TrimEnd('.')}\""))}.");
    }

    /// <summary>Something said before that this leans on ("as you told me yesterday, …"), for the model. Only real conversation, no news or web text.</summary>
    public string? Note(string request, DateTime now)
    {
        if (!Leans().IsMatch(request)) return null;
        var time = Regex.Match(request, @"\b(?:yesterday|today|this morning|last night|last week)\b", RegexOptions.IgnoreCase).Value;
        var words = Regex.Matches(Leans().Replace(request, " "), @"[\p{L}\p{N}]{4,}").Select(m => m.Value).Where(w => !Empty().IsMatch(w)).ToList();
        var past = history.Search(time, null, now, ConversationHistory.MaxTurns).Where(p => p.Talk && words.Any(w => (p.Said + " " + p.Reply).Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(2).ToList();
        return past.Count == 0 ? null : string.Join(" ", past.Select(p => $"{Up(When(p.At, now))} he said: \"{Short(p.Said, 160)}\" and you answered: \"{Short(p.Reply, 200)}\""));
    }

    /// <summary>What he asked for around the same hour on at least four of the last ten days.</summary>
    public (string Request, DateTime At, int Days)? Habit(DateTime now, Func<string, bool> runnable)
    {
        var lately = history.Search("", null, now, ConversationHistory.MaxTurns).Where(p => now - p.At < TimeSpan.FromDays(10));
        foreach (var g in lately.GroupBy(p => ListenGate.StripName(p.Said).Trim().TrimEnd('.', '!', '?').ToLowerInvariant()))
        {
            var minutes = g.Select(p => p.At.TimeOfDay.TotalMinutes).Order().ToList();
            var middle = minutes[minutes.Count / 2];
            var days = g.Where(p => Math.Abs(p.At.TimeOfDay.TotalMinutes - middle) <= 60).Select(p => p.At.Date).Distinct().Count();
            if (days >= 4 && runnable(g.Key)) return (g.Key, now.Date.AddMinutes(Math.Round(middle / 30) * 30 % 1440), days);
        }
        return null;
    }

    [GeneratedRegex("^(?:about|does|that|this|what|when|with|from|have|then|still|your|work|there|they|would|could|should|know|like|just)$", RegexOptions.IgnoreCase)]
    private static partial Regex Empty();

    private static bool Hit(PastTurn p, string about) => Regex.Matches(about, @"[\p{L}\p{N}]{3,}").Any(w => (p.Said + " " + p.Reply).Contains(w.Value, StringComparison.OrdinalIgnoreCase));
    private static string Short(string s, int n) => s.Length <= n ? s : s[..n].TrimEnd() + "…";
    private static string Up(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    private static string When(DateTime at, DateTime now) => (now.Date - at.Date).Days switch
    {
        0 => "today", 1 => "yesterday", < 7 => $"on {at.ToString("dddd", CultureInfo.InvariantCulture)}", _ => $"on {at.ToString("d MMMM", CultureInfo.InvariantCulture)}",
    } + $" at {TimeWords.Clock(at)}";

    [GeneratedRegex(@"^(?:what (?:did|have) (?:i|we|you) (?:just |last )?(?:ask|asked|say|said|tell|told|talk|talked|discuss|discussed|answer|answered)(?: (?:you|me|to you|to me))?(?: (?:for|to do))?(?: (?:about|on|regarding))?(?<topic>.*)|(?<when>when) did (?:i|we) (?:last )?(?:ask|say|tell|talk|discuss|mention)(?: (?:you|to you))?(?: about)?(?<topic>.+)|do you remember (?:what|when) (?:i|we|you) (?:said|talked|asked|told you|told me|discussed)(?: about)?(?<topic>.*)|what was (?:my last question|the last thing i (?:asked|said)))$")]
    private static partial Regex Asks();
    [GeneratedRegex(@"^(?:please )?(?:forget|delete|erase|clear|wipe) (?:(?:all )?(?:of )?(?:our|my|the) (?:conversations?|chats?|conversation history|chat history)(?<today> (?:from |of )?today)?|what we (?:said|talked about) (?<today>today))$")]
    private static partial Regex Wipe();
    [GeneratedRegex(@"\b(?:last time|earlier|yesterday|the other day|last week|(?:you|i|we) (?:said|told|mentioned|talked|discussed)|as before|we were (?:talking|discussing))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Leans();
}
