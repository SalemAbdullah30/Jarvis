using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>A rectangle on the desktop, in its own units (GNOME's stage; on Windows, virtual-screen pixels).</summary>
public sealed record Box(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    /// <summary>Terminals snap to whole letters and apps round, so "there" allows a little.</summary>
    public bool Near(Box other, int by = 24) =>
        Math.Abs(X - other.X) <= by && Math.Abs(Y - other.Y) <= by && Math.Abs(Width - other.Width) <= by && Math.Abs(Height - other.Height) <= by;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{Width},{Height}");

    public static Box? Parse(string text)
    {
        var p = text.TrimStart('@').Split(',');
        var n = new int[4];
        if (p.Length != 4) return null;
        for (var i = 0; i < 4; i++) if (!int.TryParse(p[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n[i])) return null;
        return new(n[0], n[1], n[2], n[3]);
    }
}

/// <summary>One screen, and the part of it windows may use (without the top bar and the dock).</summary>
public sealed record ScreenInfo(int Index, bool Primary, Box Full, Box Work, double Scale = 1, bool Virtual = false);

/// <summary>A share of a screen, from 0 to 1, so a layout fits another resolution too.</summary>
public sealed record Part(double X, double Y, double W, double H)
{
    public static readonly Part Whole = new(0, 0, 1, 1);

    public Box On(Box work)
    {
        // Edges are rounded, not sizes: neighbours then meet exactly.
        int x = work.X + (int)Math.Round(work.Width * X), y = work.Y + (int)Math.Round(work.Height * Y);
        return new(x, y, work.X + (int)Math.Round(work.Width * (X + W)) - x, work.Y + (int)Math.Round(work.Height * (Y + H)) - y);
    }

    public static Part Of(Box b, Box work) => new((double)(b.X - work.X) / work.Width, (double)(b.Y - work.Y) / work.Height, (double)b.Width / work.Width, (double)b.Height / work.Height);
}

/// <summary>Where windows go: "the left", "the top right corner", "70 percent on the left", "a bit smaller", and several side by side.</summary>
public static partial class Placement
{
    private const int Least = 200;

    /// <summary>"left 70" → the left 70 percent. Null when the words are about anything else, so a name is never taken for a place.</summary>
    public static Part? Spot(string words)
    {
        var t = Regex.Replace(NumbersToDigits(words.ToLowerInvariant()), @"[^\p{L}\p{N}\s]", " ").Trim();
        if (t.Length == 0 || !SpotWords().IsMatch(t) || OtherScreen().IsMatch(t)) return null;
        bool Has(string w) => Regex.IsMatch(t, $@"\b(?:{w})\b");
        bool left = Has("left"), right = Has("right"), top = Has("top|upper"), bottom = Has("bottom|lower"), middle = Has("center|centre|middle");
        if (!(left || right || top || bottom || middle) || left && right || top && bottom) return null;
        double? share = Regex.Match(t, @"\b(\d{1,2})\b") is { Success: true } n ? int.Parse(n.Value, CultureInfo.InvariantCulture) / 100.0
            : Has("thirds") ? 2 / 3.0 : Has("third") ? 1 / 3.0 : Has("quarters") ? 0.75 : Has("quarter") && !(top || bottom) ? 0.25 : null;
        if (share is < 0.1 or > 0.95) return null;
        var s = share ?? 0.5;
        if ((left || right) && (top || bottom)) return new(left ? 0 : 1 - s, top ? 0 : 0.5, s, 0.5); // a corner
        if (left || right) return new(left ? 0 : 1 - s, 0, s, 1);
        if (top || bottom) return new(0, top ? 0 : 1 - s, 1, s);
        return Has("third") ? new(1 / 3.0, 0, 1 / 3.0, 1) : new((1 - (share ?? 0.6)) / 2, (1 - (share ?? 0.7)) / 2, share ?? 0.6, share ?? 0.7);
    }

    public static string Describe(string words)
    {
        if (Spot(words) is not { } p) return "where it was";
        var side = p switch
        {
            { X: 0, W: < 1, H: 1 } => "the left", { H: 1, W: < 1 } when p.X + p.W > 0.999 => "the right", { W: 1, Y: 0 } => "the top", { W: 1 } => "the bottom",
            { X: 0, Y: 0, H: 0.5 } => "the top left", { X: 0, H: 0.5 } => "the bottom left", { Y: 0, H: 0.5 } => "the top right", { H: 0.5 } => "the bottom right", _ => "the middle",
        };
        var share = Math.Round((side is "the top" or "the bottom" ? p.H : p.W) * 100);
        return share == 50 || side == "the middle" ? $"on {side}" : string.Create(CultureInfo.InvariantCulture, $"on {side}, {share} percent of the screen");
    }

    /// <summary>
    /// Where the window should end up: "@x,y,w,h" exactly there, "~smaller", "~wider 20", "~left" from where it is now, else a spot on
    /// its screen. Null when the desktop didn't say where things are (an older extension) or the words make no sense.
    /// </summary>
    public static Box? Aim(string value, WindowInfo w, DesktopState desk)
    {
        if (value.StartsWith('@')) return Box.Parse(value);
        if (desk.ScreenOf(w) is not { Work: { Width: > 0, Height: > 0 } work }) return null;
        return value.StartsWith('~') ? w.Frame is { } f ? Change(value[1..], f, work) : null : Spot(value)?.On(work);
    }

    private static Box? Change(string how, Box f, Box work)
    {
        var words = how.Split(' ');
        var by = (words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 5, 80) : 20) / 100.0;
        double w = 1, h = 1;
        switch (words[0])
        {
            case "smaller": w = h = 1 - by; break;
            case "bigger": w = h = 1 + by; break;
            case "narrower": w = 1 - by; break;
            case "wider": w = 1 + by; break;
            case "shorter": h = 1 - by; break;
            case "taller": h = 1 + by; break;
            case "left": return f with { X = Math.Max(work.X, f.X - (int)(work.Width * by / 2)) };
            case "right": return f with { X = Math.Max(work.X, Math.Min(work.Right - f.Width, f.X + (int)(work.Width * by / 2))) };
            case "up": return f with { Y = Math.Max(work.Y, f.Y - (int)(work.Height * by / 2)) };
            case "down": return f with { Y = Math.Max(work.Y, Math.Min(work.Bottom - f.Height, f.Y + (int)(work.Height * by / 2))) };
            default: return null;
        }
        // An edge that lies on the screen's edge stays there: a window on the right shrinks towards the right.
        static (int At, int Size) Along(int at, int size, int from, int length, double by)
        {
            var now = Math.Clamp((int)Math.Round(size * by), Math.Min(Least, length), length);
            bool low = Math.Abs(at - from) <= 24, high = Math.Abs(at + size - from - length) <= 24;
            var start = low && !high ? from : high && !low ? from + length - now : at + (size - now) / 2;
            return (Math.Clamp(start, from, from + length - now), now);
        }
        var (x, width) = w == 1 ? (f.X, f.Width) : Along(f.X, f.Width, work.X, work.Width, w);
        var (y, height) = h == 1 ? (f.Y, f.Height) : Along(f.Y, f.Height, work.Y, work.Height, h);
        return new(x, y, width, height);
    }

    /// <summary>The places for several windows: "columns:70,30", "rows", "grid" (three: one big, two beside it).</summary>
    public static IReadOnlyList<Part> Several(string how, int count)
    {
        var shape = how.Split(':')[0];
        if (count == 1) return [Part.Whole];
        if (shape is "columns" or "rows" || count == 2)
        {
            var given = how.Contains(':') ? how.Split(':')[1].Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToList() : [];
            var weights = given.Count == count ? given : Enumerable.Repeat(1.0, count).ToList();
            var (total, at) = (weights.Sum(), 0.0);
            var parts = new List<Part>();
            foreach (var w in weights.Select(w => w / total))
            {
                parts.Add(shape == "rows" ? new(0, at, 1, w) : new(at, 0, w, 1));
                at += w;
            }
            return parts;
        }
        if (count == 3) return [new(0, 0, 0.5, 1), new(0.5, 0, 0.5, 0.5), new(0.5, 0.5, 0.5, 0.5)];
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var rows = (int)Math.Ceiling(count / (double)columns);
        return Enumerable.Range(0, count).Select(i =>
        {
            var row = i / columns;
            var inRow = row == rows - 1 ? count - row * columns : columns; // the last row is shared by what's left
            return new Part(i % columns / (double)inRow, row / (double)rows, 1.0 / inRow, 1.0 / rows);
        }).ToList();
    }

    /// <summary>"seventy thirty" → "70 30", "two thirds" stays.</summary>
    public static string NumbersToDigits(string text) => Regex.Replace(text, @"\b(?:ten|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)(?:[\s-](?:five))?\b",
        m => DesktopCommands.Percent(m.Value)?.ToString(CultureInfo.InvariantCulture) ?? m.Value);

    [GeneratedRegex(@"^(?:(?:the|a|my|of|on|to|in|at|into|onto|over|hand|side|half|corner|part|percent|about|left|right|top|bottom|upper|lower|center|centre|middle|third|thirds|two|three|quarter|quarters|screen|desktop|\d{1,2})(?:\s+|$))+$")]
    private static partial Regex SpotWords();

    /// <summary>"the left screen" is another screen; "the left of the screen" is a place on this one.</summary>
    [GeneratedRegex(@"\b(?:left|right|middle|center|top|bottom)\s+(?:hand\s+)?(?:screen|desktop)\b")]
    private static partial Regex OtherScreen();
}
