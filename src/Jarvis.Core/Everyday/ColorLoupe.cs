namespace Jarvis.Core.Everyday;

/// <summary>
/// The colour picker's arithmetic: the pixel under a point in a frozen screenshot, where the magnifier sits so it
/// stays on screen. Pure; the window only draws and forwards clicks.
/// </summary>
public static class ColorLoupe
{
    /// <summary>The magnifier shows this many pixels square, each drawn <see cref="CellSize"/> pixels wide.</summary>
    public const int Cells = 13;
    public const int CellSize = 10;
    public const int Size = Cells * CellSize;
    public const int LabelHeight = 26;
    public const int Gap = 18;

    /// <summary>The colour of the pixel at (x, y) in a top-down BGRA buffer, or null when the point is off the picture.</summary>
    public static (byte R, byte G, byte B)? Sample(byte[] bgra, int width, int height, int x, int y)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return null;
        var i = (y * width + x) * 4;
        if (i + 2 >= bgra.Length) return null;
        return (bgra[i + 2], bgra[i + 1], bgra[i]);
    }

    /// <summary>
    /// Top-left corner of the magnifier (its label sits under it): beside the pointer, flipped to the other side
    /// near the screen's edges, and kept on the screen.
    /// </summary>
    public static (int X, int Y) Place(int pointerX, int pointerY, int width, int height)
    {
        var x = pointerX + Gap + Size > width ? pointerX - Gap - Size : pointerX + Gap;
        var y = pointerY + Gap + Size + LabelHeight > height ? pointerY - Gap - Size - LabelHeight : pointerY + Gap;
        return (Math.Clamp(x, 0, Math.Max(0, width - Size)), Math.Clamp(y, 0, Math.Max(0, height - Size - LabelHeight)));
    }
}
