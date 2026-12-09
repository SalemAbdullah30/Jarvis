using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>Whether two replies say the same thing word for word (case, spacing and punctuation aside).</summary>
public static partial class Repeats
{
    public static bool Same(string? a, string? b)
    {
        var x = Plain(a);
        return x.Length >= 12 && x == Plain(b);
    }

    private static string Plain(string? text) => text is null ? "" : NotWord().Replace(text.ToLowerInvariant(), "");

    [GeneratedRegex(@"[^\w]+")]
    private static partial Regex NotWord();
}
