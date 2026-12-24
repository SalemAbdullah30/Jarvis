using System.Text.RegularExpressions;
using Jarvis.Core.Chat;

namespace Jarvis.Core.Server;

/// <summary>
/// Lasting memory as part of the conversation: "forget that" and "no, it's blue" lean on the fact just talked about, and things he
/// says about himself or how he wants things ("I prefer…", "from now on…") are kept without being told to. Facts are always his own
/// words, never the model's, so nothing is made up; passwords and codes are refused by <see cref="LongTermMemory"/>.
/// </summary>
public sealed partial class MemoryTalk(LongTermMemory memory, ActionMemory actions)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(3);

    public (string Say, bool Ok) Remember(string text, string request, DateTime now)
    {
        var (ok, message, fact, replaced) = memory.Put(text, now);
        if (!ok || fact is null) return (message, false);
        Note(fact, replaced?.Text ?? "", request, now);
        return (replaced is null ? "I'll remember that." : $"I'll remember that instead of: {replaced.Text}.", true);
    }

    /// <summary>The fact now being talked about ("what do you remember about my car?" → "forget that").</summary>
    public void Talked(MemoryFact fact, string request, DateTime now) => Note(fact, "", request, now, recalled: true);

    private void Note(MemoryFact fact, string before, string request, DateTime now, bool recalled = false) =>
        actions.Add(new ActionRecord(now, ActionMemory.Remembered, request, true, recalled ? "recalled" : "kept") { FactId = fact.Id, FactBefore = before });

    /// <summary>A correction or a "forget that" about memory. Null when it isn't one.</summary>
    public (string Say, bool Ok)? Handle(string request, DateTime now)
    {
        var t = request.Trim().TrimEnd('.', '!').Trim();
        if (Change().Match(t) is { Success: true } change)
        {
            var subject = change.Groups["what"].Value.Trim();
            var known = memory.All().Where(f => LongTermMemory.SubjectOf(f.Text) is { } s && Same(s, subject)).ToList();
            if (known.Count == 1) return Replace(known[0], change.Groups["to"].Value.Trim(), request, now);
        }
        // The rest only leans on a fact when a fact was the very last thing.
        if (actions.Last is not { Kind: ActionMemory.Remembered, Undone: false } last || now - last.At > Fresh) return null;
        var fact = memory.All().FirstOrDefault(f => f.Id == last.FactId);
        if (fact is null) return null;
        var drop = Drop().IsMatch(t);
        if (drop || last.Result == "kept" && ContextOrders.Parse(request) is { Verb: OrderVerb.Undo })
        {
            memory.Forget(fact.Id);
            actions.MarkUndone(last.Id);
            // "Forget that" is the fact itself; "undo that" is only the change to it.
            if (drop || last.FactBefore.Length == 0) return ($"Forgotten: {fact.Text}.", true);
            memory.Add(last.FactBefore, now);
            return ($"Back to what I had: {last.FactBefore}.", true);
        }
        return Correction().Match(t) is { Success: true } c && ContextOrders.Parse(request) is not { Verb: OrderVerb.Act } && LongTermMemory.SubjectOf(fact.Text) is not null
            ? Replace(fact, c.Groups["to"].Value.Trim(), request, now) : null;
    }

    private (string, bool) Replace(MemoryFact fact, string value, string request, DateTime now)
    {
        var (say, ok) = Remember($"{LongTermMemory.SubjectOf(fact.Text)} {value}", request, now);
        return ok ? ($"Corrected: {memory.All()[^1].Text}.", true) : (say, false);
    }

    private static bool Same(string subject, string said) =>
        string.Equals(Regex.Replace(subject, @"\s+(?:is|are|=)$", ""), said, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A lasting fact, preference or instruction in what he said, in his own words, or null. Only plain statements about himself or
    /// how he wants things done; moods, plans for today and anything asked are not for keeping.
    /// </summary>
    public static string? Lasting(string request)
    {
        var t = Opening().Replace(request.Trim(), "").Trim().TrimEnd('.', '!').Trim();
        if (t.Length is < 8 or > 200 || request.TrimEnd().EndsWith('?') || LongTermMemory.HasSecret(t)) return null;
        if (Passing().IsMatch(t)) return null;
        return Standing().IsMatch(t) || About().IsMatch(t) && !Vague().IsMatch(t) || Mine().IsMatch(t) && !Things().IsMatch(t) ? t : null;
    }

    [GeneratedRegex(@"^(?:please\s+)?(?:change|update|correct|make)\s+(?<what>(?:my|where i)\s+.+?)\s+to\s+(?<to>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Change();

    [GeneratedRegex(@"^(?:(?:no|actually|sorry|wait)[\s,]+)*(?:forget|delete|erase|remove|drop|don't (?:remember|keep))\s+(?:about\s+)?(?:it|that|this|that one|what i (?:just )?said)$", RegexOptions.IgnoreCase)]
    private static partial Regex Drop();

    [GeneratedRegex(@"^(?:(?:(?:no|nope|actually|sorry|wait|that's (?:wrong|not right)|that is wrong|wrong)[\s,.]+)+(?:it's|its|it is|it should be|they're|they are)|(?:(?:no|sorry|wait|actually)[\s,.]+)*(?:make it|i meant?))\s+(?!(?:fine|ok|okay|good|great|all right|alright|right|correct|true|nothing|not)\b)(?<to>\S.{0,120})$", RegexOptions.IgnoreCase)]
    private static partial Regex Correction();

    [GeneratedRegex(@"^(?:(?:by the way|btw|well|so|actually|no|and|also|oh|hey|jarvis|just so you know|for your information|fyi|you should know(?: that)?|i want you to know(?: that)?)[\s,]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Opening();

    // How he wants things, from now on.
    [GeneratedRegex(@"^(?:from now on|in (?:the )?future|always|never|whenever|every time|each time|when i (?:say|ask|tell)|don't ever|call me(?! (?:a|an|back|when|later|if)\b)|address me)\b\s+\S+.*", RegexOptions.IgnoreCase)]
    private static partial Regex Standing();

    // What he likes, is or does, in the present and for good.
    [GeneratedRegex(@"^i(?:\s+(?:really|also|usually|always|never|mostly|only|absolutely|generally))*\s+(?:prefer|like|love|enjoy|hate|dislike|can't stand|don't (?:like|eat|drink|use|want you to)|live|work|study|speak|support|own|drive|use|drink|eat|wear|play|collect|was born|am (?:allergic|from|a|an|vegetarian|vegan|married|diabetic))\b.{2,}|^i'm (?:allergic|from|a|an|vegetarian|vegan|married|diabetic)\b.*", RegexOptions.IgnoreCase)]
    private static partial Regex About();

    [GeneratedRegex(@"^my\s+[\w' -]{2,40}?\s+(?:is|are|was born|lives|works|likes|prefers|hates)\s+\S+.*", RegexOptions.IgnoreCase)]
    private static partial Regex Mine();

    // "I like it", "I like that idea": about this moment's talk.
    [GeneratedRegex(@"\b(?:it|that|this|those|these|you|your|how you|what you)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Vague();

    // How a thing is behaving today isn't a fact about him.
    [GeneratedRegex(@"^my\s+(?:head|back|stomach|eyes?|throat|battery|internet|connection|wi-?fi|screen|phone|pc|computer|laptop|browser|mouse|keyboard|game|app)\s+(?:is|are)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Things();

    [GeneratedRegex(@"\b(?:is|are|am)\s+(?:\w+\s+)?\w+ing\b|(?<!from\s)\bnow\b|\b(?:right now|today|tonight|tomorrow|yesterday|this (?:morning|afternoon|evening|week|weekend)|currently|at the moment|just|gonna|going to|soon|later|earlier|a minute|broken|not working|tired|hungry|late|busy|bored|a bit|a little|not sure|ready|done|here)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Passing();
}
