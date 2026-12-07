using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// In a conversation he keeps listening after each answer, so he also hears Salem talking to someone else (7 Dec:
/// 21 seconds about a message "he" didn't answer, which got "I see. You're trying to reach someone…"). A long stretch
/// about someone else that asks him nothing and doesn't name him is left alone.
/// </summary>
public static partial class Overheard
{
    public const int MinWords = 30;

    public static bool Likely(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.ToLowerInvariant();
        if (Words().Matches(t).Count < MinWords) return false;
        if (Regex.IsMatch(t, @"\bjarvis\b")) return false;
        if (TalkKind.IsQuestion(text) || TalkKind.AsksToDo(text)) return false;
        return SomeoneElse().IsMatch(t);
    }

    [GeneratedRegex(@"[\w']+")]
    private static partial Regex Words();

    [GeneratedRegex(@"\b(?:he|she|him|her|his|hers|they|them|their)\b")]
    private static partial Regex SomeoneElse();
}
