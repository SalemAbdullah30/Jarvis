using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>
/// His own last words caught at the start of what the owner said ("Done, sir. Go to YouTube tab on Brave." while the
/// "Done, sir." was still in the air): dropped, so only the owner's request is acted on (7 Dec: the echo set off an
/// extra step).
/// </summary>
public static partial class OwnWords
{
    public static string Strip(string heard, string? lastReply)
    {
        if (string.IsNullOrWhiteSpace(heard) || string.IsNullOrWhiteSpace(lastReply)) return heard;
        var said = " " + Plain(lastReply) + " ";
        var sentences = Sentence().Matches(heard).Select(m => m.Value).Where(s => s.Trim().Length > 0).ToList();
        var drop = 0;
        while (drop < sentences.Count - 1)
        {
            var first = Plain(sentences[drop]);
            if (first.Length == 0 || !said.Contains(" " + first + " ", StringComparison.Ordinal)) break;
            drop++;
        }
        return drop == 0 ? heard : string.Concat(sentences.Skip(drop)).Trim();
    }

    private static string Plain(string text) => Spaces().Replace(NotWord().Replace(text.ToLowerInvariant(), " "), " ").Trim();

    [GeneratedRegex(@"[^.!?]+[.!?]*")]
    private static partial Regex Sentence();

    [GeneratedRegex(@"[^\w\s']")]
    private static partial Regex NotWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
