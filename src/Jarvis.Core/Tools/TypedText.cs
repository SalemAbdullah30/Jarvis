using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>
/// Cleans what he dictated before it is typed: "get" heard for "git" in a git command, "in lower case" as an
/// instruction rather than text, and "send" as a word meaning "press Send" rather than text to type.
/// </summary>
public static partial class TypedText
{
    private const string GitSubcommands =
        "remote|remove|push|pull|commit|status|clone|add|checkout|branch|log|diff|stash|fetch|merge|rebase|reset|tag|init|config|origin";

    /// <summary>"get remote remove origin" → "git remote remove origin". Lower case when he asked for it.</summary>
    public static string Clean(string text)
    {
        var s = text.Trim();
        var lowered = LowerCaseAsk().Match(s);
        if (lowered.Success)
        {
            s = lowered.Groups["rest"].Value.ToLowerInvariant();
            s = Regex.Replace(s, @"\s+then\s+", " ", RegexOptions.IgnoreCase);
        }
        s = GitWord().Replace(s, "git ");
        // A dictated command shouldn't end in a full stop: the shell would get "origin." (Not for sentences.)
        if (s.StartsWith("git ", StringComparison.Ordinal)) s = s.TrimEnd('.', '!', '?', ' ');
        return s.Trim();
    }

    /// <summary>"send", "send it", "press send": press the app's Send, type nothing.</summary>
    public static bool IsSendWord(string text) =>
        SendWord().IsMatch(text.Trim().TrimEnd('.', '!', '?'));

    [GeneratedRegex(@"\b(?:get|git|GIT|Get|Git)\s+(?=(?:" + GitSubcommands + @")\b)", RegexOptions.IgnoreCase)]
    private static partial Regex GitWord();

    [GeneratedRegex(@"^(?:in\s+|all\s+)?lower\s*case\s+(?<rest>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LowerCaseAsk();

    // Voice hears "send" as "head sent", "had send", "hit send": all of them mean press Send.
    [GeneratedRegex(@"^(?:send|send it|send that|send now|send the message|press send|hit send|head send|head sent|had sent|had send|sent it|send it off)$", RegexOptions.IgnoreCase)]
    private static partial Regex SendWord();
}
