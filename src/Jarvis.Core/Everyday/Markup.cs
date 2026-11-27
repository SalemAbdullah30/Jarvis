namespace Jarvis.Core.Everyday;

/// <summary>What the markup toolbar can do. Boxes and arrows only; no keyboard, so every action is a button.</summary>
public enum MarkupTool { Box, Arrow }

public enum MarkupAction { None, Box, Arrow, Undo, Save, Copy, Done }

public readonly record struct MarkupShape(MarkupTool Tool, int X1, int Y1, int X2, int Y2);

/// <summary>
/// The markup on one screenshot: shapes dragged out with the mouse, undo, and the toolbar layout.
/// Pure logic; the window only draws it and forwards clicks.
/// </summary>
public sealed class MarkupBoard
{
    /// <summary>A drag shorter than this (in pixels) is a stray click, not a shape.</summary>
    public const int MinLength = 8;

    private readonly List<MarkupShape> _shapes = [];
    private MarkupTool _tool = MarkupTool.Box;
    private (int X, int Y)? _start;
    private (int X, int Y)? _at;

    public IReadOnlyList<MarkupShape> Shapes => _shapes;
    public MarkupTool Tool { get => _tool; set => _tool = value; }

    /// <summary>The shape being dragged out right now, if any (drawn while the mouse is down).</summary>
    public MarkupShape? Preview => _start is { } s && _at is { } a ? new MarkupShape(_tool, s.X, s.Y, a.X, a.Y) : null;

    public void Begin(int x, int y)
    {
        _start = (x, y);
        _at = (x, y);
    }

    public void Drag(int x, int y)
    {
        if (_start is not null) _at = (x, y);
    }

    /// <summary>Ends the drag. Returns true when a shape was kept (a long enough drag).</summary>
    public bool Finish(int x, int y)
    {
        if (_start is not { } s) return false;
        _start = null;
        _at = null;
        if (Distance(s.X, s.Y, x, y) < MinLength) return false;
        _shapes.Add(new MarkupShape(_tool, s.X, s.Y, x, y));
        return true;
    }

    public void Cancel()
    {
        _start = null;
        _at = null;
    }

    /// <summary>Removes the newest shape. False when there's nothing to undo.</summary>
    public bool Undo()
    {
        if (_shapes.Count == 0) return false;
        _shapes.RemoveAt(_shapes.Count - 1);
        return true;
    }

    public static double Distance(int x1, int y1, int x2, int y2) => Math.Sqrt((double)(x2 - x1) * (x2 - x1) + (double)(y2 - y1) * (y2 - y1));
}

public static class Markup
{
    /// <summary>Toolbar buttons across the top-left of the screenshot, in client pixels.</summary>
    public static readonly (MarkupAction Action, string Label, int X, int Y, int W, int H)[] Buttons =
    [
        (MarkupAction.Box, "Box", 12, 12, 84, 34),
        (MarkupAction.Arrow, "Arrow", 102, 12, 84, 34),
        (MarkupAction.Undo, "Undo", 192, 12, 84, 34),
        (MarkupAction.Save, "Save", 282, 12, 84, 34),
        (MarkupAction.Copy, "Copy", 372, 12, 84, 34),
        (MarkupAction.Done, "Done", 462, 12, 84, 34),
    ];

    public static MarkupAction HitToolbar(int x, int y)
    {
        foreach (var b in Buttons)
            if (x >= b.X && x < b.X + b.W && y >= b.Y && y < b.Y + b.H) return b.Action;
        return MarkupAction.None;
    }

    /// <summary>The two barbs of an arrow head at (x2, y2), each as a point. The shaft runs from (x1, y1).</summary>
    public static ((double X, double Y) Left, (double X, double Y) Right) ArrowHead(int x1, int y1, int x2, int y2, double length = 18, double spreadDegrees = 28)
    {
        var angle = Math.Atan2(y2 - y1, x2 - x1);
        var spread = spreadDegrees * Math.PI / 180;
        var left = (X: x2 - length * Math.Cos(angle - spread), Y: y2 - length * Math.Sin(angle - spread));
        var right = (X: x2 - length * Math.Cos(angle + spread), Y: y2 - length * Math.Sin(angle + spread));
        return (left, right);
    }

    /// <summary>Red in BGRA byte order, the colour the markup is drawn in.</summary>
    public static readonly byte[] Ink = [0x4D, 0x48, 0xE5, 0xFF];

    /// <summary>
    /// Draws the shapes into a top-down BGRA buffer (the saved file and the clipboard copy get the markup
    /// baked in). Lines are drawn <paramref name="thickness"/> pixels wide.
    /// </summary>
    public static void Draw(byte[] bgra, int width, int height, IEnumerable<MarkupShape> shapes, int thickness = 4)
    {
        foreach (var s in shapes)
        {
            if (s.Tool == MarkupTool.Box)
            {
                Line(bgra, width, height, s.X1, s.Y1, s.X2, s.Y1, thickness);
                Line(bgra, width, height, s.X2, s.Y1, s.X2, s.Y2, thickness);
                Line(bgra, width, height, s.X2, s.Y2, s.X1, s.Y2, thickness);
                Line(bgra, width, height, s.X1, s.Y2, s.X1, s.Y1, thickness);
            }
            else
            {
                Line(bgra, width, height, s.X1, s.Y1, s.X2, s.Y2, thickness);
                var (left, right) = ArrowHead(s.X1, s.Y1, s.X2, s.Y2);
                Line(bgra, width, height, s.X2, s.Y2, (int)Math.Round(left.X), (int)Math.Round(left.Y), thickness);
                Line(bgra, width, height, s.X2, s.Y2, (int)Math.Round(right.X), (int)Math.Round(right.Y), thickness);
            }
        }
    }

    private static void Line(byte[] bgra, int width, int height, int x1, int y1, int x2, int y2, int thickness)
    {
        var steps = Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1));
        for (var i = 0; i <= steps; i++)
        {
            var x = steps == 0 ? x1 : x1 + (int)Math.Round((x2 - x1) * (double)i / steps);
            var y = steps == 0 ? y1 : y1 + (int)Math.Round((y2 - y1) * (double)i / steps);
            for (var dy = -thickness / 2; dy < thickness / 2 + thickness % 2; dy++)
                for (var dx = -thickness / 2; dx < thickness / 2 + thickness % 2; dx++)
                {
                    var px = x + dx;
                    var py = y + dy;
                    if (px < 0 || py < 0 || px >= width || py >= height) continue;
                    var at = (py * width + px) * 4;
                    Array.Copy(Ink, 0, bgra, at, 4);
                }
        }
    }
}
