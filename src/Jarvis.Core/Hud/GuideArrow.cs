namespace Jarvis.Core.Hud;

/// <summary>Where the guide's arrow leaves the island.</summary>
public static class GuideArrow
{
    /// <summary>
    /// Across from the target, kept 30 px inside the island's ends; the small bubble is narrower than that, so it
    /// starts from the middle (7 Dec: "point at Final Exam" failed with a min greater than its max).
    /// </summary>
    public static double StartX(double targetX, double left, double right)
    {
        var inset = Math.Min(30, Math.Max(0, (right - left) / 2));
        return Math.Clamp(targetX, left + inset, Math.Max(left + inset, right - inset));
    }
}
