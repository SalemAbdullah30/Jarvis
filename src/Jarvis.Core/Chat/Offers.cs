using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// "Yes" to something JARVIS just offered: "Would you like me to check which folders are taking up the most space?"
/// then "Yes." means "Check which folders are taking up the most space." A bare "yes" gave the model nothing to act on
/// (it came back empty), so the offer itself becomes the request.
/// </summary>
public static partial class Offers
{
    /// <summary>The offer in <paramref name="lastReply"/> as a request, when <paramref name="said"/> just accepts it. Null otherwise.</summary>
    public static string? Accept(string? lastReply, string said)
    {
        if (string.IsNullOrWhiteSpace(lastReply) || !Yes().IsMatch(said.Trim())) return null;
        var offers = Offer().Matches(lastReply);
        if (offers.Count == 0) return null;
        var what = offers[^1].Groups["what"].Value.Trim();
        what = Regex.Replace(what, @"\s+(?:for you|now|instead)$", "", RegexOptions.IgnoreCase).Trim();
        if (what.Length < 3) return null;
        return char.ToUpperInvariant(what[0]) + what[1..] + ".";
    }

    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|sure|ok|okay|please|do it|go ahead|yes please|please do|do that|go for it|sounds good)(?:[,\s]+(?:sir|please|do it|go ahead|jarvis|thanks|thank you))*[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Yes();

    [GeneratedRegex(@"(?:would you like me to|do you want me to|want me to|shall i|should i)\s+(?<what>[^?.!]+)\?", RegexOptions.IgnoreCase)]
    private static partial Regex Offer();
}
