using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Screen;

public sealed record OcrWord(string Text, ScreenRect Rect);

public sealed record OcrLine(string Text, IReadOnlyList<OcrWord> Words)
{
    public ScreenRect Rect => Words.Count == 0 ? new ScreenRect(0, 0, 0, 0) : OcrText.Union(Words.Select(w => w.Rect));
}

/// <summary>
/// Text Windows' own OCR read off the screen (built into Windows, no model to download). It's how
/// JARVIS reads and points in apps that share nothing with accessibility: game launchers, video, a
/// picture of an error. Reading and pointing only: nothing is clicked.
/// </summary>
public static partial class OcrText
{
    /// <summary>The lines, top to bottom, one per line (for the model to read).</summary>
    public static string Join(IReadOnlyList<OcrLine> lines) =>
        string.Join("\n", lines.OrderBy(l => l.Rect.Top / 12).ThenBy(l => l.Rect.Left).Select(l => l.Text.Trim()).Where(t => t.Length > 0));

    /// <summary>
    /// Where a thing he named is written on screen: the best run of words that reads like it
    /// ("the Library tab" finds "LIBRARY"). Null when nothing fits well enough to point at.
    /// </summary>
    public static (ScreenRect Rect, string Text)? Find(IReadOnlyList<OcrLine> lines, string spoken)
    {
        var key = UiElements.NameKey(Filler().Replace(spoken, " "));
        if (key.Length < 2) return null;
        (ScreenRect Rect, string Text, int Score)? best = null;
        foreach (var line in lines)
        {
            var words = line.Words;
            for (var start = 0; start < words.Count; start++)
                for (var count = 1; count <= Math.Min(6, words.Count - start); count++)
                {
                    var run = words.Skip(start).Take(count).ToList();
                    var text = string.Join(" ", run.Select(w => w.Text));
                    var score = UiElements.NameScore(key, text);
                    if (score == 0) continue;
                    score -= Math.Max(0, UiElements.NameKey(text).Length - key.Length) / 4; // a tighter run wins
                    if (best is null || score > best.Value.Score)
                        best = (Union(run.Select(w => w.Rect)), text, score);
                }
        }
        return best is { Score: >= 72 } b ? (b.Rect, b.Text) : null;
    }

    public static ScreenRect Union(IEnumerable<ScreenRect> rects)
    {
        var list = rects.ToList();
        return new ScreenRect(list.Min(r => r.Left), list.Min(r => r.Top), list.Max(r => r.Right), list.Max(r => r.Bottom));
    }

    /// <summary>Moves OCR boxes (relative to the captured image) onto the screen.</summary>
    public static IReadOnlyList<OcrLine> Offset(IReadOnlyList<OcrLine> lines, int dx, int dy) =>
        lines.Select(l => l with { Words = l.Words.Select(w => w with { Rect = new ScreenRect(w.Rect.Left + dx, w.Rect.Top + dy, w.Rect.Right + dx, w.Rect.Bottom + dy) }).ToList() }).ToList();

    [GeneratedRegex(@"\b(the|a|an|button|link|tab|menu|item|option|icon|word|text|that says|says|labell?ed|called|on screen|there)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();
}
