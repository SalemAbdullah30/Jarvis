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

    /// <summary>The same model without a picture, for a yes or no about his words.</summary>
    public static JsonObject Words(IEnumerable<(string Role, string Text)> said, int words) => new()
    {
        ["temperature"] = 0, ["max_tokens"] = words,
        ["messages"] = new JsonArray([.. said.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Text })]),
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
        var t = Shows().Replace(Echo().Replace(Label().Replace(answer.Trim(), ""), ""), "I see ");
        t = AsMan().Replace(t, "You are ");
        var ends = Sentence().Matches(t).Select(m => m.Index + 1).ToList();
        if (ends.Count > 0) t = t[..ends[Math.Min(ends.Count, 2) - 1]];
        return VisionTalk.Capital(t.Trim());
    }

    // Comparing. Asked "what's different?" about two pictures, the model finds something even in the same one; asked about one thing in one picture, it's right.

    /// <summary>What he was doing, from "You are sitting on a rug, wearing a hoodie and holding a phone": each part by itself.</summary>
    public static IReadOnlyList<string> Doings(string said) =>
        [.. Parted().Split(Regex.Replace(said.Trim().TrimEnd('.'), @"^(?:yes, i can see you\. )", "", RegexOptions.IgnoreCase)).Select(p => Doer().Replace(p.Trim().TrimEnd('.'), "")).Where(p => Doing().IsMatch(p)).Select(p => p.ToLowerInvariant()).Distinct()];

    /// <summary>The list that answers <see cref="VisionTalk.Inventory"/>.</summary>
    public static IReadOnlyList<string> Things(string list) =>
        [.. list.Split([',', '\n', ';']).Select(x => Article().Replace(x.Trim(' ', '.', '-', '*').ToLowerInvariant(), "")).Where(x => x.Length is > 1 and < 40 && x.Split(' ').Length <= 5).Distinct().Take(10)];

    public static bool IsDoing(string claim) => Doing().IsMatch(claim);

    /// <summary>One claim, as a question about one picture.</summary>
    public static string Check(string claim) => IsDoing(claim) ? $"Is the person {claim} in this picture? Answer yes or no." : $"Is there {A(claim)} in this picture? Answer yes or no.";

    public static bool Yes(string answer) => answer.TrimStart().StartsWith("yes", StringComparison.OrdinalIgnoreCase);

    public static string A(string thing) => Article().IsMatch(thing) || thing.EndsWith('s') && !thing.EndsWith("ss", StringComparison.Ordinal) ? thing : (thing[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + thing;
    private static string The(string thing) => "the " + Regex.Replace(thing, "^(?:a|an|the|my|your|his) ", "", RegexOptions.IgnoreCase);
    private static bool Many(string thing) => thing.EndsWith('s') && !thing.EndsWith("ss", StringComparison.Ordinal);
    private static string List(IReadOnlyList<string> x) => x.Count < 2 ? string.Concat(x) : $"{string.Join(", ", x.SkipLast(1))} and {x[^1]}";

    /// <summary>The things, without those that only repeat something he does: "thumb up" beside "giving a thumbs-up".</summary>
    private static List<string> Apart(IReadOnlyList<string> claims) =>
        [.. claims.Where(c => !IsDoing(c) && !Word().Matches(c).Any(w => w.Length > 3 && claims.Any(d => IsDoing(d) && d.Contains(w.Value.TrimEnd('s'), StringComparison.Ordinal))))];

    /// <param name="since">"10:48 PM" or "at 10:48 PM".</param>
    public static string Difference(IReadOnlyList<string> gone, IReadOnlyList<string> added, string since)
    {
        List<string> say = [], goneThings = Apart(gone), newThings = Apart(added);
        if (gone.Where(IsDoing).ToList() is { Count: > 0 } stopped) say.Add($"You're not {string.Join(" or ", stopped)} any more.");
        if (goneThings.Count > 0) say.Add(VisionTalk.Capital($"{List([.. goneThings.Select(The)])} {(goneThings.Count > 1 || Many(goneThings[0]) ? "are" : "is")} gone."));
        if (added.Where(IsDoing).ToList() is { Count: > 0 } began) say.Add($"You're {List(began)} now.");
        if (newThings.Count > 0) say.Add($"There{(newThings.Count > 1 || Many(newThings[0]) ? " are" : "'s")} {List([.. newThings.Select(A)])} now.");
        return say.Count > 0 ? string.Join(" ", say) : $"I can't make out any change since {Regex.Replace(since, "^at ", "")}.";
    }

    /// <summary>"Am I still doing that?", from what holds in the new picture and what doesn't.</summary>
    public static string StillSo(IReadOnlyList<string> yes, IReadOnlyList<string> no)
    {
        string Said(IReadOnlyList<string> of, bool holds)
        {
            var parts = new List<string>();
            if (of.Where(IsDoing).ToList() is { Count: > 0 } d) parts.Add(holds ? $"you're still {List(d)}" : $"you're not {string.Join(" or ", d)} any more");
            if (of.Where(x => !IsDoing(x)).ToList() is { Count: > 0 } t) parts.Add($"{List([.. t.Select(The)])} {(t.Count > 1 || Many(t[0]) ? "are" : "is")}{(holds ? " still there" : "n't there any more")}");
            return string.Join(", and ", parts);
        }
        if (no.Count == 0) return $"Yes, {Said(yes, true)}.";
        return $"No, {Said(no, false)}.{(yes.Count > 0 ? $" {VisionTalk.Capital(Said(yes, true))}." : "")}";
    }

    [GeneratedRegex(@",\s*(?:and\s+)?|\s+and\s+|\s+while\s+", RegexOptions.IgnoreCase)] private static partial Regex Parted();
    [GeneratedRegex(@"^(?:you are|you're|the person is|he is|she is|they are) (?:also |currently )?", RegexOptions.IgnoreCase)] private static partial Regex Doer();
    [GeneratedRegex(@"^(?!ceiling|painting|clothing|building|railing|earring|string|ring|king|thing|wing|spring|awning|lighting|bedding|wiring|drawing|writing|carving|covering)[a-z]+ing\b", RegexOptions.IgnoreCase)] private static partial Regex Doing();
    [GeneratedRegex(@"^(?:you|jarvis|answer): ", RegexOptions.IgnoreCase)] private static partial Regex Label();
    [GeneratedRegex(@"^(?:this|the) (?:image|picture|photo) shows ", RegexOptions.IgnoreCase)] private static partial Regex Shows();
    [GeneratedRegex(@"^You(?:'re| are) asking [^.]*\.\s+(?=\S)", RegexOptions.IgnoreCase)] private static partial Regex Echo();
    [GeneratedRegex(@"^You are an? (?:\w+ ){0,2}(?:man|woman|person|boy|girl)(?: with [^,.]{1,40})?,? (?=\w+ing\b)")] private static partial Regex AsMan();
    [GeneratedRegex(@"[.!?](?=\s|$)")] private static partial Regex Sentence();
    [GeneratedRegex(@"[a-z]+")] private static partial Regex Word();
    [GeneratedRegex(@"^yes\b[\s,.:]*(?:(?:the|a) (?:object|hand|person)(?: (?:in the hand|being held))? is (?:holding )?|it is |it's )?(?<x>[^.\n]+)", RegexOptions.IgnoreCase)] private static partial Regex Yes();
    [GeneratedRegex(@"^(?:(?:a|the) )?(?:hand|foot|nothing|none|no)\b", RegexOptions.IgnoreCase)] private static partial Regex HandItself();
    [GeneratedRegex(@"^(?:a|an|the|some|two|three|your|his|several) ", RegexOptions.IgnoreCase)] private static partial Regex Article();
}
