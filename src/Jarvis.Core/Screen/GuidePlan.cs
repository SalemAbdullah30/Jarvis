using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Screen;

/// <summary>The model's answer to "which control is next?": one control, or done.</summary>
public sealed record GuideChoice(int? Number, string Caption, string? Detail, bool Done, string? Say, string? Open = null, string? Name = null)
{
    /// <summary>
    /// The chosen control. Small models sometimes give the wrong number with the right name, so when the
    /// name they wrote doesn't match the number's control, the name wins.
    /// </summary>
    public UiElement? Pick(IReadOnlyList<UiElement> elements)
    {
        var byNumber = elements.FirstOrDefault(e => e.Number == Number);
        if (Name is null) return byNumber;
        if (byNumber is not null && Jarvis.Core.Desktop.AppNames.Normalize(byNumber.Name) == Jarvis.Core.Desktop.AppNames.Normalize(Name)) return byNumber;
        return UiElements.Find(elements, Name) ?? byNumber;
    }
}

/// <summary>
/// One narrow question per step, so a small model doesn't have to chain tools: the goal, what was
/// already shown, and the numbered controls on screen now; the answer is a single JSON object.
/// </summary>
public static partial class GuidePlan
{
    public static string Prompt(string goal, IReadOnlyList<string> shown, string controls) =>
        $"""
        {Config.Owner.Name} wants to: {goal}
        Steps already shown to him: {(shown.Count == 0 ? "none yet" : string.Join("; ", shown))}
        {controls}

        Which ONE control should he click next for that goal? Reply with ONLY a JSON object:
        {"{"}"number": <the control's number>, "name": "<that control's name exactly as listed>", "caption": "<a few words, e.g. Click Don't save>", "detail": "<one short line>"{"}"}
        If what he needs isn't in this window but opening an app, a website or a Windows Settings page gets him there, reply
        {"{"}"open": "<app name, website, or ms-settings: page such as ms-settings:personalization-background>", "caption": "<e.g. Open Settings>"{"}"}.
        Never repeat a step already shown unless the screen changed. If the goal is already reached, reply {"{"}"done": true, "say": "<one short sentence for Salem>"{"}"}.
        """;

    public static GuideChoice? Parse(string reply)
    {
        var m = Json().Match(reply);
        if (!m.Success) return null;
        try
        {
            if (JsonNode.Parse(m.Value) is not JsonObject o) return null;
            if (o["done"] is JsonValue d && d.TryGetValue<bool>(out var done) && done)
                return new GuideChoice(null, "", null, true, Text(o["say"]) ?? "That's it.");
            if (Text(o["open"]) is { } open && open.Length > 1)
                return new GuideChoice(null, Trim(Text(o["caption"]) ?? $"Opening {open}", 60), null, false, null, Trim(open, 120));
            var number = o["number"] is JsonValue n && n.TryGetValue<int>(out var i) ? i
                : int.TryParse(Text(o["number"]), out var j) ? j : (int?)null;
            var caption = Text(o["caption"]);
            if (number is null || string.IsNullOrWhiteSpace(caption)) return null;
            return new GuideChoice(number, Trim(caption, 60), Text(o["detail"]) is { } detail ? Trim(detail, 90) : null, false, null, Name: Text(o["name"]));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : n is JsonValue x ? x.ToString() : null;

    private static string Trim(string s, int max) => s.Length > max ? s[..max] : s;

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.Singleline)]
    private static partial Regex Json();
}
