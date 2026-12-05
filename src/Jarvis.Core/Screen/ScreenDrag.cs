using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Screen;

/// <summary>
/// Drag-and-drop homework ("drag the labels to their targets"): the vision model works out which label goes on which
/// target and where that target is; JARVIS drags each label there with the mouse, the way a hand would.
/// </summary>
public static partial class ScreenDrag
{
    /// <summary>"Move the boxes to the right places", "drag the labels", "put them in the right spots", "match them".</summary>
    public static bool Asks(string said)
    {
        var t = Regex.Replace(Regex.Replace(said.ToLowerInvariant(), @"[^a-z ]", " "), @"\s+", " ").Trim();
        if (t.Length == 0 || NotThis().IsMatch(t)) return false;
        if (!Verb().IsMatch(t)) return false;
        return Places().IsMatch(t) || Things().IsMatch(t) || Regex.IsMatch(t, @"^(?:please\s+)?(?:match|sort|arrange) (?:them|these|it|everything)\b");
    }

    /// <summary>
    /// The empty targets on a drag-and-drop page, found in the pixels: blank boxes (solid or dashed border, nothing in them),
    /// 30 to 600 pixels wide and 16 to 120 tall, in reading order. Image pixels.
    /// </summary>
    public static IReadOnlyList<Jarvis.Core.Desktop.ScreenRect> Targets(Func<int, int, bool> dark, Func<int, int, bool> light, int width, int height, int top, int bottom) =>
        ScreenFill.FindBoxes(dark, light, width, height, top, bottom, null, border: 0.45, minInside: 0.93, maxWidth: 600, maxHeight: 120, minRun: 20, gap: 7)
            .Where(b => b.Width >= 30).ToList();

    /// <summary>
    /// The targets that are really empty: a label tile with a short word can look blank in the pixels, so any box with words
    /// Windows read inside it is dropped. Screen pixels.
    /// </summary>
    public static List<Jarvis.Core.Desktop.ScreenRect> Empty(IEnumerable<Jarvis.Core.Desktop.ScreenRect> targets, IReadOnlyList<OcrLine> lines) =>
        targets.Where(t => !lines.SelectMany(l => l.Words).Any(w => Within(w.Rect, t, 0))).ToList();

    /// <summary>Whether a label (its words' rectangle) sits in a target: its middle inside the target, give or take <paramref name="slack"/> pixels.</summary>
    public static bool Within(Jarvis.Core.Desktop.ScreenRect label, Jarvis.Core.Desktop.ScreenRect target, int slack = 25)
    {
        var (x, y) = (label.Left + label.Width / 2, label.Top + label.Height / 2);
        return x >= target.Left - slack && x <= target.Right + slack && y >= target.Top - slack && y <= target.Bottom + slack;
    }

    /// <summary>What the vision model is asked when the targets were found: which label goes in each numbered target.</summary>
    public static string TargetsPrompt(IReadOnlyList<(int X, int Y)> targets) =>
        $"This is a drag-and-drop homework question. Labels (tiles, terms) must be dragged into the {targets.Count} empty target box{(targets.Count == 1 ? "" : "es")} " +
        $"({string.Join("; ", targets.Select((t, i) => $"target {i + 1} near x={t.X}, y={t.Y}"))}; 0 to 1000 across and down the image). " +
        "Read what each target is next to (its description, its place in the picture or the list) and work out the correct label for it with your own knowledge.\n" +
        "Reply in exactly this form, one line per target, nothing else, each label copied exactly as written on its tile:\n" +
        string.Join("\n", targets.Select((_, i) => $"TARGET {i + 1}: <label>"));

    /// <summary>Which label goes in which target, from "TARGET 2: nonsense" lines. Target numbers from 1.</summary>
    public static IReadOnlyDictionary<int, string> Assignments(string? reply)
    {
        var result = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(reply)) return result;
        foreach (Match m in TargetLine().Matches(Regex.Replace(reply, @"<think>[\s\S]*?</think>", "")))
        {
            var label = m.Groups[2].Value.Trim('"', '“', '”', '*', '`', ' ', '\t').TrimEnd('.').Trim('"', '“', '”', '*', '`', ' ');
            if (label.Length > 0 && !label.StartsWith('<') && int.TryParse(m.Groups[1].Value, out var n)) result[n] = label;
        }
        return result;
    }

    /// <summary>
    /// Where a label's tile is: the label's words on a short line of their own (a tile holds just the label), so the same
    /// word in the question's sentence isn't picked. Falls back to the best match anywhere. Screen pixels, as OCR gives them.
    /// </summary>
    public static Jarvis.Core.Desktop.ScreenRect? FindLabel(IReadOnlyList<OcrLine> lines, string label)
    {
        var want = Regex.Replace(label.ToLowerInvariant(), @"[^a-z0-9]", "");
        if (want.Length == 0) return null;
        var labelWords = label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        foreach (var line in lines.OrderBy(l => l.Words.Count))
        {
            if (line.Words.Count > labelWords + 2) continue;
            for (var start = 0; start < line.Words.Count; start++)
                for (var count = 1; count <= Math.Min(labelWords + 1, line.Words.Count - start); count++)
                {
                    var run = line.Words.Skip(start).Take(count).ToList();
                    var said = Regex.Replace(string.Join("", run.Select(w => w.Text)).ToLowerInvariant(), @"[^a-z0-9]", "");
                    if (said == want) return OcrText.Union(run.Select(w => w.Rect));
                }
        }
        return OcrText.Find(lines, label)?.Rect;
    }

    /// <summary>What the vision model is asked when no targets could be found: each label, and where its target is.</summary>
    public const string Prompt =
        "This is a drag-and-drop homework question: labels (tiles, terms, answers) must be dragged onto targets (blank spots, boxes, places in a list or a picture). " +
        "Work out the correct target for each label with your own knowledge. Only labels that need to move.\n" +
        "Reply with ONLY this JSON: {\"moves\": [{\"label\": \"<the label's text exactly as shown>\", \"x\": <number>, \"y\": <number>}]} " +
        "where x and y are where the TARGET the label goes onto really is on this image, measured from 0 to 1000 across and down (0,0 top-left, 1000,1000 bottom-right). " +
        "Look carefully at where each target is; don't make the numbers up.";

    /// <summary>The moves from the model's reply: the label's words and the target's middle (0 to 1000).</summary>
    public static IReadOnlyList<(string Label, int X, int Y)> Moves(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return [];
        var text = Regex.Replace(reply, @"<think>[\s\S]*?</think>", "");
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return [];
        try
        {
            if (JsonNode.Parse(text[start..(end + 1)])?["moves"] is not JsonArray moves) return [];
            var list = new List<(string, int, int)>();
            foreach (var m in moves.OfType<JsonObject>())
                if (m["label"] is JsonValue lv && lv.TryGetValue<string>(out var label) && label.Trim().Length > 0
                    && Number(m["x"]) is { } x && Number(m["y"]) is { } y && x is >= 0 and <= 1000 && y is >= 0 and <= 1000)
                    list.Add((label.Trim(), (int)x, (int)y));
            return list;
        }
        catch (global::System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static double? Number(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<double>(out var d) ? d
        : n is JsonValue s && s.TryGetValue<string>(out var t) && double.TryParse(t, global::System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : null;

    [GeneratedRegex(@"(?im)^\s*\**\s*target\s*(\d{1,2})\s*\**\s*[:：.)-]\s*(.+)$")]
    private static partial Regex TargetLine();

    [GeneratedRegex(@"\b(?:move|drag|put|place|match|sort|arrange|drop|order)\b")]
    private static partial Regex Verb();

    [GeneratedRegex(@"\b(?:right|correct|proper) (?:place|places|spot|spots|target|targets|order|position|positions|box|boxes)\b|\b(?:where they belong|in order)\b")]
    private static partial Regex Places();

    [GeneratedRegex(@"\b(?:labels?|tiles?|cards?|terms|pieces|chips)\b")]
    private static partial Regex Things();

    // moving windows, tabs and files is something else
    [GeneratedRegex(@"\b(?:window|windows|monitor|screen to|tab|tabs|file|files|folder|folders|desktop icons?|steam|brave|claude|chrome|app|apps)\b")]
    private static partial Regex NotThis();
}
