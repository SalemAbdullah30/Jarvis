using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// Whether two replies say the same thing word for word (case, spacing and punctuation aside). Only longer replies count:
/// "You're welcome." twice is fine (9 Dec: it was taken for a stuck reply).
/// </summary>
public static partial class Repeats
{
    public static bool Same(string? a, string? b)
    {
        var x = Plain(a);
        return x.Length >= 30 && x == Plain(b); // short stock replies ("You're welcome.") repeat for good reason
    }

    private static string Plain(string? text) => text is null ? "" : NotWord().Replace(text.ToLowerInvariant(), "");

    [GeneratedRegex(@"[^\w]+")]
    private static partial Regex NotWord();
}
