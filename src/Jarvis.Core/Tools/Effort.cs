using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>How much thought a request needs. Plain actions go fast; questions and planning get time to think.</summary>
public enum Effort
{
    /// <summary>A short command ("open Steam and minimize Claude"): no thinking, a small reply, few rounds.</summary>
    Quick,
    /// <summary>Everything else: no thinking, the usual reply size.</summary>
    Normal,
    /// <summary>Research, reasoning, troubleshooting or a long plan: "one moment", then the model thinks first.</summary>
    Deep,
}

public static partial class EffortGuess
{
    public static Effort For(string request)
    {
        var t = request.Trim().ToLowerInvariant();
        if (t.Length == 0) return Effort.Quick;
        var words = Words().Matches(t).Count;
        if (DeepWords().IsMatch(t) || words > 24 || Then().Matches(t).Count >= 3) return Effort.Deep;
        if (words <= 14 && ActionStart().IsMatch(t) && !t.Contains('?')) return Effort.Quick;
        return Effort.Normal;
    }

    /// <summary>Words that mean "think it through": why, explain, compare, plan, troubleshoot, research.</summary>
    [GeneratedRegex(@"\b(why|how come|explain|research|look into|find out|figure out|work out|compare|comparison|difference between|pros and cons|recommend|should i|which (one )?(is|should)|what('s| is) the best|best way|plan|organi[sz]e|troubleshoot|diagnose|what('s| is) wrong|not working|doesn't work|won't|fix|summari[sz]e|analy[sz]e|investigate|think about|step by step|in detail|detailed)\b")]
    private static partial Regex DeepWords();

    [GeneratedRegex(@"^(?:(?:jarvis|hey|ok|okay|please|now|and|then|can you|could you|would you|just)[\s,]+)*(open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch|go|bring|move|put|make|resize|launch|start|play|pause|resume|stop|skip|next|search|google|look up|scroll|click|tap|press|select|pick|watch|turn|set|mute|unmute|volume|take|grab|paste|show|copy|new tab|snap|split)\b")]
    private static partial Regex ActionStart();

    [GeneratedRegex(@"\b(and then|then|after that|and also)\b|,")]
    private static partial Regex Then();

    [GeneratedRegex(@"[\w'.]+")]
    private static partial Regex Words();
}
