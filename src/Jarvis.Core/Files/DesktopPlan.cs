using Jarvis.Core.Desktop;

namespace Jarvis.Core.Files;

/// <summary>
/// Desktop icons by screen: which icons sit on a monitor, and free grid spots on it for new folders.
/// Every monitor shows the same Desktop folder, so "tidy up monitor 2" has to go by where each icon is drawn.
/// </summary>
public static class DesktopPlan
{
    /// <summary>The icon's top-left point decides its monitor (an icon is drawn inside one screen).</summary>
    public static bool On(ScreenRect bounds, int x, int y) =>
        x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;

    /// <summary>
    /// Free grid spots on a monitor's work area, column by column from the top left (how Windows fills a desktop).
    /// taken: the top-left points of the icons already there. Spots closer than half a cell to one are skipped.
    /// </summary>
    public static IReadOnlyList<(int X, int Y)> FreeSpots(ScreenRect work, IEnumerable<(int X, int Y)> taken, int cellW, int cellH, int count)
    {
        var spots = new List<(int X, int Y)>();
        if (count <= 0 || cellW <= 0 || cellH <= 0) return spots;
        var used = taken.ToList();
        for (var x = work.Left + 2; x + cellW <= work.Right && spots.Count < count; x += cellW)
            for (var y = work.Top + 2; y + cellH <= work.Bottom && spots.Count < count; y += cellH)
            {
                var near = used.Any(u => Math.Abs(u.X - x) < cellW / 2 && Math.Abs(u.Y - y) < cellH / 2);
                if (near) continue;
                spots.Add((x, y));
                used.Add((x, y));
            }
        return spots;
    }

    /// <summary>
    /// A clean grid on a monitor's work area: column by column from the top left, no gaps. The first
    /// count spots, so the icons fill the left-hand columns first and a full column moves on to the next.
    /// </summary>
    public static IReadOnlyList<(int X, int Y)> GridSpots(ScreenRect work, int cellW, int cellH, int count)
    {
        var spots = new List<(int X, int Y)>();
        if (count <= 0 || cellW <= 0 || cellH <= 0) return spots;
        for (var x = work.Left + 2; x + cellW <= work.Right && spots.Count < count; x += cellW)
            for (var y = work.Top + 2; y + cellH <= work.Bottom && spots.Count < count; y += cellH)
                spots.Add((x, y));
        return spots;
    }

    /// <summary>Apps and games on a desktop are shortcuts or programs: what "not a desktop app or a game" leaves out.</summary>
    public static bool IsAppOrGame(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".lnk" or ".url" or ".exe" or ".appref-ms";
}
