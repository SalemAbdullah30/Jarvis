using System.Globalization;

namespace Jarvis.Core.Server;

/// <summary>Tesseract's table (one word a row, with its place) as lines of text.</summary>
public static class OcrLines
{
    public static IReadOnlyList<UiThing> Read(string tsv)
    {
        var words = new List<(string Line, string Text, Box At)>();
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var c = row.TrimEnd('\r').Split('\t');
            int N(int i) => int.TryParse(c[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;
            // Column 10 is how sure it is: below 50 it's mostly icons read as letters.
            if (c.Length < 12 || c[0] != "5" || c[11].Trim().Length == 0 || !double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var sure) || sure < 50) continue;
            words.Add(($"{c[2]}-{c[3]}-{c[4]}", c[11].Trim(), new(N(6), N(7), N(8), N(9))));
        }
        return words.GroupBy(w => w.Line).Select(l =>
        {
            int x = l.Min(w => w.At.X), y = l.Min(w => w.At.Y);
            return new UiThing("ocr" + l.Key, "text", string.Join(' ', l.Select(w => w.Text)), new(x, y, l.Max(w => w.At.Right) - x, l.Max(w => w.At.Bottom) - y));
        }).ToList();
    }
}
