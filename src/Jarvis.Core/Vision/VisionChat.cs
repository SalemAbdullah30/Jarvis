using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

/// <summary>
/// What goes to the vision model and how its words are taken. A small model agrees with whatever a question assumes: asked what "he" is wearing, it dressed
/// an empty carpet in a shirt and tie. So the first question about him is only which parts of a person can be seen, and the rest is asked once somebody is.
/// </summary>
public static partial class VisionChat
{
    /// <summary>The picture comes first, so a second question about it doesn't have to look at it all again.</summary>
    public static JsonObject Request(string ask, byte[] jpeg, int words) => new()
    {
        ["temperature"] = 0, ["max_tokens"] = words,
        ["messages"] = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } },
                new JsonObject { ["type"] = "text", ["text"] = ask }),
        }),
    };

    /// <summary>The model's words, or null when there are none.</summary>
    public static string? Answer(string body)
    {
        try { return JsonNode.Parse(body)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>()?.Trim() is { Length: > 0 } t ? t : null; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>The parts of a person in the answer to <see cref="VisionTalk.WhoIsThere"/>. Anything that isn't a plain list counts as nobody.</summary>
    public static IReadOnlyList<string> Parts(string answer)
    {
        var words = Word().Matches(answer.ToLowerInvariant()).Select(m => m.Value).ToList();
        return words.Contains("none") || words.Count > 12 ? [] : [.. words.Select(w => w == "feet" ? "foot" : w.TrimEnd('s')).Where(w => w is "face" or "body" or "hand" or "arm" or "leg" or "foot").Distinct()];
    }

    /// <summary>"I can only see a foot, not your face", or null when he himself is there.</summary>
    public static string? OnlyPart(IReadOnlyList<string> parts) =>
        parts.Contains("face") || parts.Contains("body") ? null : $"I can only see {string.Join(" and ", parts.Select(p => p == "arm" ? "an arm" : "a " + p))}, not your face.";

    /// <summary>What he's holding, from "yes, the object is a pen", or null for no.</summary>
    public static string? Held(string answer)
    {
        var m = Yes().Match(answer.Trim());
        if (!m.Success || m.Groups["x"].Value.Trim() is not { Length: > 1 } what || HandItself().IsMatch(what)) return null;
        return $"You're holding {(Article().IsMatch(what) ? what : (what[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + what)}.";
    }

    /// <summary>For the ear: at most two sentences, none cut off halfway, "I see" for "This image shows".</summary>
    public static string Spoken(string answer)
    {
        var t = Shows().Replace(Label().Replace(answer.Trim(), ""), "I see ");
        var ends = Sentence().Matches(t).Select(m => m.Index + 1).ToList();
        if (ends.Count > 0) t = t[..ends[Math.Min(ends.Count, 2) - 1]];
        return VisionTalk.Capital(t.Trim());
    }

    [GeneratedRegex(@"^(?:you|jarvis|answer): ", RegexOptions.IgnoreCase)] private static partial Regex Label();
    [GeneratedRegex(@"^(?:this|the) (?:image|picture|photo) shows ", RegexOptions.IgnoreCase)] private static partial Regex Shows();
    [GeneratedRegex(@"[.!?](?=\s|$)")] private static partial Regex Sentence();
    [GeneratedRegex(@"[a-z]+")] private static partial Regex Word();
    [GeneratedRegex(@"^yes\b[\s,.:]*(?:(?:the|a) (?:object|hand|person)(?: (?:in the hand|being held))? is (?:holding )?|it is |it's )?(?<x>[^.\n]+)", RegexOptions.IgnoreCase)] private static partial Regex Yes();
    [GeneratedRegex(@"^(?:(?:a|the) )?(?:hand|foot|nothing|none|no)\b", RegexOptions.IgnoreCase)] private static partial Regex HandItself();
    [GeneratedRegex(@"^(?:a|an|the|some|two|three|your|his|several) ", RegexOptions.IgnoreCase)] private static partial Regex Article();
}
