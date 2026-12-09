namespace Jarvis.Core.Screen;

/// <summary>
/// Where the mouse wheel goes in a window that only scrolls under the wheel (Steam draws its own page). "On the left
/// side, scroll up" is the list down the left (Steam's games), not the middle of the window (9 Dec).
/// </summary>
public static class ScrollSpot
{
    /// <summary>The x to turn the wheel at: an eighth of the way in from that side, or the middle.</summary>
    public static int X(int left, int width, string? area) => area switch
    {
        "left" => left + Math.Max(40, width / 8),
        "right" => left + width - Math.Max(40, width / 8),
        _ => left + width / 2,
    };
}
