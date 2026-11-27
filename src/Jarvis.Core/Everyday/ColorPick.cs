namespace Jarvis.Core.Everyday;

/// <summary>
/// The colour under the mouse, said plainly: hex code, a rough name, and the text colour that reads on it.
/// Also turns the Windows accent colour (set from the wallpaper when Windows picks it) into the same form.
/// </summary>
public static class ColorPick
{
    public static string Hex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    /// <summary>Accepts "#1E90FF", "1E90FF" or the short "#1E9".</summary>
    public static bool TryParseHex(string text, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        var s = text.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => $"{c}{c}"));
        if (s.Length != 6 || !s.All(char.IsAsciiHexDigit)) return false;
        rgb = (Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..], 16));
        return true;
    }

    /// <summary>A rough name from hue, with greys for low saturation: "blue", "dark green", "pale pink", "grey".</summary>
    public static string Name(byte r, byte g, byte b)
    {
        int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        int range = max - min;
        if (range < 20)
            return max < 40 ? "black" : max > 215 ? "white" : "grey";

        double hue;
        if (max == r) hue = ((g - b) / (double)range) % 6;
        else if (max == g) hue = (b - r) / (double)range + 2;
        else hue = (r - g) / (double)range + 4;
        hue *= 60;
        if (hue < 0) hue += 360;

        var colour = hue switch
        {
            < 15 or >= 345 => "red",
            < 45 => "orange",
            < 70 => "yellow",
            < 160 => "green",
            < 200 => "teal",
            < 250 => "blue",
            < 290 => "purple",
            < 330 => "pink",
            _ => "red",
        };

        var value = max / 255.0;
        var saturation = range / (double)max;
        if (value < 0.35) return "dark " + colour;
        if (saturation < 0.35 && value > 0.7) return "pale " + colour;
        return colour;
    }

    /// <summary>"rgb(26, 43, 60)".</summary>
    public static string Rgb(byte r, byte g, byte b) => $"rgb({r}, {g}, {b})";

    /// <summary>"hsl(210, 39%, 17%)": hue in degrees, saturation and lightness in per cent.</summary>
    public static string Hsl(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double lightness = (max + min) / 2, hue = 0, saturation = 0;
        if (max != min)
        {
            double d = max - min;
            saturation = lightness > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == rf) hue = (gf - bf) / d + (gf < bf ? 6 : 0);
            else if (max == gf) hue = (bf - rf) / d + 2;
            else hue = (rf - gf) / d + 4;
            hue *= 60;
        }
        return $"hsl({(int)Math.Round(hue) % 360}, {(int)Math.Round(saturation * 100)}%, {(int)Math.Round(lightness * 100)}%)";
    }

    /// <summary>Black or white, whichever reads better on this colour (WCAG-style luminance).</summary>
    public static string TextOn(byte r, byte g, byte b)
    {
        double luminance = 0.299 * r + 0.587 * g + 0.114 * b;
        return luminance > 140 ? "#000000" : "#FFFFFF";
    }

    /// <summary>
    /// Windows keeps its accent colour as 0xAARRGGBB (DWM ColorizationColor). Windows fills it from the wallpaper
    /// when "pick an accent colour from my background" is on. Alpha is ignored.
    /// </summary>
    public static (byte R, byte G, byte B) FromColorization(uint argb) =>
        ((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
