namespace Jarvis.Core.Devices;

/// <summary>On Windows: whether a real monitor is connected, from the monitors Windows has now and what each one hangs on.</summary>
public static class MonitorCheck
{
    /// <param name="id">The monitor's device id, like DISPLAY\SAM7346\5&amp;1a2b&amp;0&amp;UID4352.</param>
    /// <param name="parent">The device id of its adapter. A program's own (SWD) or a made-up one (ROOT) isn't a graphics card.</param>
    public static bool Real(string id, string parent) =>
        !id.StartsWith(@"DISPLAY\DEFAULT_MONITOR", StringComparison.OrdinalIgnoreCase)
        && !parent.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase) && !parent.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase);

    /// <summary>What to do now. A change counts once it's been seen twice, so a monitor that's waking up doesn't throw the windows about.</summary>
    /// <param name="same">How many looks in a row have said the same.</param>
    public static bool Virtual(bool now, bool real, int same) => same >= 2 ? !real : now;
}
