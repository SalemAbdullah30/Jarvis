using Jarvis.Core.Desktop;

namespace Jarvis.Core.Hud;

/// <summary>
/// What the island sees along one edge of his monitor: a strip of the screen (read at half size, with his own window
/// left out of the capture, so it's what is under him) turned into "ink". A pixel is ink when it differs sharply from
/// the pixel beside or above it: the edges of text, icons, buttons and lines. Flat colour (an empty title bar, a plain
/// margin, a smooth wallpaper gradient) has none. Kept as a running sum, so the ink in any box is four reads.
/// </summary>
public sealed class InkMap
{
    /// <summary>How sharp a step in brightness (0-255) has to be to count as ink.</summary>
    public const int Threshold = 28;

    private int[] _sum = [];
    private int[] _row = [], _above = [];

    /// <summary>Map pixels across and down.</summary>
    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Screen pixels per map pixel (2 when the strip was read at half size).</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Where map pixel (0, 0) is on the screen.</summary>
    public int Left { get; private set; }

    public int Top { get; private set; }

    /// <summary>The screen box this map covers.</summary>
    public ScreenRect Area => new(Left, Top, Left + (int)Math.Round(Width * Scale), Top + (int)Math.Round(Height * Scale));

    /// <summary>True once a strip has been read into it.</summary>
    public bool Loaded => Width > 0 && Height > 0;

    /// <summary>Forgets the strip (the screen couldn't be read): every box then has no ink.</summary>
    public void Clear() => Width = Height = 0;

    /// <summary>
    /// Reads a strip: 32-bit pixels (blue, green, red, unused), top row first, <paramref name="stride"/> pixels per row.
    /// The arrays are kept and reused, so looking again costs no new memory.
    /// </summary>
    public void Load(ReadOnlySpan<uint> pixels, int width, int height, int stride, int left, int top, double scale)
    {
        if (width <= 0 || height <= 0 || pixels.Length < (height - 1) * stride + width)
        {
            Width = Height = 0;
            return;
        }
        (Width, Height, Left, Top, Scale) = (width, height, left, top, scale);
        var cells = (width + 1) * (height + 1);
        if (_sum.Length < cells) _sum = new int[cells];
        if (_row.Length < width) (_row, _above) = (new int[width], new int[width]);
        Array.Clear(_sum, 0, width + 1);
        for (var y = 0; y < height; y++)
        {
            var line = pixels.Slice(y * stride, width);
            for (var x = 0; x < width; x++)
            {
                var p = line[x];
                _row[x] = (int)(((p >> 16) & 0xFF) * 3 + ((p >> 8) & 0xFF) * 6 + (p & 0xFF)) / 10;
            }
            var at = (y + 1) * (width + 1);
            _sum[at] = 0;
            var running = 0;
            for (var x = 0; x < width; x++)
            {
                var l = _row[x];
                var step = (x > 0 ? Math.Abs(l - _row[x - 1]) : 0) + (y > 0 ? Math.Abs(l - _above[x]) : 0);
                if (step >= Threshold) running++;
                _sum[at + x + 1] = _sum[at - (width + 1) + x + 1] + running;
            }
            (_row, _above) = (_above, _row);
        }
    }

    /// <summary>
    /// How much of a screen box is ink, as a percentage (0-100) of the part of the box this map covers. 0 when the box
    /// is off the map.
    /// </summary>
    public double Percent(ScreenRect box)
    {
        if (!Loaded) return 0;
        var x0 = Math.Clamp((int)Math.Floor((box.Left - Left) / Scale), 0, Width);
        var x1 = Math.Clamp((int)Math.Ceiling((box.Right - Left) / Scale), 0, Width);
        var y0 = Math.Clamp((int)Math.Floor((box.Top - Top) / Scale), 0, Height);
        var y1 = Math.Clamp((int)Math.Ceiling((box.Bottom - Top) / Scale), 0, Height);
        if (x1 <= x0 || y1 <= y0) return 0;
        var w = Width + 1;
        var ink = _sum[y1 * w + x1] - _sum[y0 * w + x1] - _sum[y1 * w + x0] + _sum[y0 * w + x0];
        return 100.0 * ink / ((x1 - x0) * (y1 - y0));
    }

    /// <summary>True when the map covers the whole box (give or take a pixel).</summary>
    public bool Covers(ScreenRect box)
    {
        var a = Area;
        return Loaded && box.Left >= a.Left - 1 && box.Top >= a.Top - 1 && box.Right <= a.Right + 1 && box.Bottom <= a.Bottom + 1;
    }
}

/// <summary>
/// The three strips he reads on his monitor: the top edge, and the left and right sides. Asked about a box, it answers
/// from the strip that holds it.
/// </summary>
public sealed class EdgeInk
{
    public InkMap Top { get; } = new();
    public InkMap LeftSide { get; } = new();
    public InkMap RightSide { get; } = new();

    private InkMap[] Maps => _maps ??= [Top, LeftSide, RightSide];
    private InkMap[]? _maps;

    /// <summary>When the strips were last read (milliseconds on the island's clock); NaN before the first look.</summary>
    public double ReadAt { get; set; } = double.NaN;

    /// <summary>Which monitor they were read on.</summary>
    public string Device { get; set; } = "";

    /// <summary>Forgets all three strips (the screen couldn't be read this time).</summary>
    public void Clear()
    {
        foreach (var map in Maps) map.Clear();
        ReadAt = double.NaN;
    }

    /// <summary>How deep each strip reaches into the screen, in screen pixels: the bubble plus the air he keeps round him.</summary>
    public static int Depth(int radius) => BubbleShape.CornerFor(radius) + SmartSpot.Air(radius) + 2;

    /// <summary>Ink in a screen box (percent), from whichever strip holds it; the top strip wins in a corner.</summary>
    public double Percent(ScreenRect box)
    {
        foreach (var map in Maps)
            if (map.Covers(box)) return map.Percent(box);
        // Partly off every strip (near an end): the strip holding most of it.
        var best = 0.0;
        var bestArea = 0L;
        foreach (var map in Maps)
        {
            if (!map.Loaded) continue;
            var a = map.Area;
            var w = Math.Min(a.Right, box.Right) - Math.Max(a.Left, box.Left);
            var h = Math.Min(a.Bottom, box.Bottom) - Math.Max(a.Top, box.Top);
            if (w <= 0 || h <= 0 || (long)w * h <= bestArea) continue;
            (bestArea, best) = ((long)w * h, map.Percent(box));
        }
        return best;
    }
}
