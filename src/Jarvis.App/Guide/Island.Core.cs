using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>
/// The "Graphite &amp; Ice" look: one ring core in place of the eyes, and the palette every part of the island uses.
/// The core breathes while he's ready, fills with your voice while he listens, orbits while he works, carries his
/// voice as a wave while he speaks, and shows a check or a warning when he's done or something went wrong.
/// </summary>
internal sealed partial class Island
{
    /// <summary>The palette. One accent per meaning; everything else is graphite.</summary>
    internal static class Ice
    {
        public static readonly (byte R, byte G, byte B) Ground = (14, 18, 23);
        public static readonly (byte R, byte G, byte B) Border = (35, 49, 64);
        public static readonly (byte R, byte G, byte B) Tile = (19, 25, 32);
        public static readonly (byte R, byte G, byte B) Line = (26, 34, 43);
        public static readonly (byte R, byte G, byte B) IconTile = (22, 48, 59);
        public static readonly (byte R, byte G, byte B) Chip = (26, 33, 41);
        public static readonly (byte R, byte G, byte B) Cyan = (127, 219, 255);
        public static readonly (byte R, byte G, byte B) Violet = (169, 155, 255);
        public static readonly (byte R, byte G, byte B) White = (234, 247, 255);
        public static readonly (byte R, byte G, byte B) Mint = (91, 227, 168);
        public static readonly (byte R, byte G, byte B) Coral = (255, 138, 115);
        public static readonly (byte R, byte G, byte B) Amber = (255, 210, 122);
        public static readonly (byte R, byte G, byte B) Muted = (110, 120, 134);
        public static readonly (byte R, byte G, byte B) Text = (221, 230, 238);
        public static readonly (byte R, byte G, byte B) Dim = (138, 151, 166);
        public static readonly (byte R, byte G, byte B) Faint = (107, 120, 134);
    }

    // Segoe MDL2 Assets / Fluent icons: Windows' own icon font.
    internal static class Glyph
    {
        public const string Bluetooth = "", Wifi = "", WifiOff = "", Ethernet = "", Offline = "";
        public const string Headphone = "", Check = "", Warning = "";
        public const string Music = "", Lyrics = "", Calendar = "", Timer = "", Connections = "";
        public const string Shelf = "", Clipboard = "", Notes = "";
    }

    private static uint Col((byte R, byte G, byte B) c) => Rgb(c.R, c.G, c.B);

    /// <summary>What the core shows: ready, listening, thinking, speaking, done, alert or paused.</summary>
    private string CoreState(string state)
    {
        if (_view.Alert && _guide is null && _done is null) return "alert";
        if (_done is not null || _cTone is "done" or "instant") return state is "listening" or "thinking" or "speaking" ? state : "done";
        return state;
    }

    /// <summary>The ring core, centred at (cx, cy) with outer radius r, drawn over what's there.</summary>
    private unsafe void DrawCore(uint* px, int w, int h, double cx, double cy, double r, string mode, (byte R, byte G, byte B) c)
    {
        var breathe = 0.72 + 0.28 * Math.Sin(_frame * 0.06);
        var spin = _frame * 0.09 % (Math.PI * 2);
        var fill = Math.Clamp(0.12 + _level * 1.1, 0.12, 1.0) * Math.PI * 2;
        var x0 = Math.Max(0, (int)(cx - r - 2)); var x1 = Math.Min(w, (int)(cx + r + 3));
        var y0 = Math.Max(0, (int)(cy - r - 2)); var y1 = Math.Min(h, (int)(cy + r + 3));
        var outerWidth = r >= 14 ? 2.2 : 1.6;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = y * MaxW + x;
                if (_shape[i] < 255) continue;
                var dx = x + 0.5 - cx;
                var dy = y + 0.5 - cy;
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d > r + 1.5) continue;
                // angle from the top, clockwise, 0..2π
                var a = Math.Atan2(dy, dx) + Math.PI / 2;
                if (a < 0) a += Math.PI * 2;
                var ring = Band(d, r - outerWidth / 2, outerWidth);
                double alpha;
                switch (mode)
                {
                    case "listening":
                        alpha = Math.Max(ring * 0.25, a <= fill ? ring : 0);
                        break;
                    case "thinking":
                        var gap = Math.Abs(a - spin);
                        gap = Math.Min(gap, Math.PI * 2 - gap);
                        alpha = Math.Max(ring * 0.22, gap < 0.85 ? ring : 0);
                        break;
                    case "speaking" or "done" or "alert":
                        alpha = ring * 0.95;
                        break;
                    case "music":
                        alpha = ring * 0.55;
                        break;
                    case "paused":
                        alpha = ring * 0.45;
                        break;
                    default: // ready: a dashed ring that breathes
                        var seg = a / (Math.PI * 2) * 28 % 1;
                        alpha = ring * (seg < 0.58 ? 0.8 : 0) * breathe;
                        break;
                }
                if (mode is "ready" or "listening" or "thinking" or "paused")
                {
                    alpha = Math.Max(alpha, Band(d, r * 0.58, 1.6) * (mode == "ready" ? breathe : mode == "thinking" ? 0.7 : 1));
                    alpha = Math.Max(alpha, Math.Clamp(r * 0.22 + 0.5 - d, 0, 1) * (mode == "ready" ? breathe : 1));
                }
                if (alpha <= 0) continue;
                var (pr, pg, pb) = Unpack(px[i]);
                px[i] = Pack(pr + (c.R - pr) * alpha, pg + (c.G - pg) * alpha, pb + (c.B - pb) * alpha, 255);
            }
        if (mode is "speaking" or "music")
        {
            // his voice as five bars inside the ring
            var span = r * 1.05;
            for (var k = 0; k < 5; k++)
            {
                var wave = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(_frame * 0.35 + k * 1.3));
                var level = mode == "music" ? 0.5 + 0.3 * Math.Sin(_frame * 0.21 + k * 2.1) : _level;
                var bh = Math.Max(2, r * 0.9 * (0.25 + level * 0.75) * wave + 2);
                var bx = cx - span / 2 + k * span / 4;
                FillRound(px, (int)Math.Round(bx - 1), (int)Math.Round(cy - bh / 2), 2, (int)Math.Round(bh), 1, c, w, h);
            }
        }
    }

    /// <summary>The check or the warning sign inside the core, drawn as text (after the pixels).</summary>
    private void CoreGlyph(string mode, double cx, double cy, double r, (byte R, byte G, byte B) c)
    {
        if (mode is not ("done" or "alert")) return;
        EnsureNotchFonts();
        var size = (int)Math.Round(r * 1.1);
        Text(mode == "done" ? Glyph.Check : Glyph.Warning, _iconFont, Col(c), (int)(cx - size), (int)(cy - size / 2.0) - 1, (int)(cx + size), (int)(cy + size / 2.0) + 1, DT_CENTER | DT_VCENTER);
    }

    /// <summary>Coverage of a ring of the given radius and width at distance d: 1 on it, 0 off it, smooth edges.</summary>
    private static double Band(double d, double radius, double width) => Math.Clamp(width / 2 + 0.5 - Math.Abs(d - radius), 0, 1);
}
