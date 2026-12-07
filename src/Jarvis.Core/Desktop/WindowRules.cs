namespace Jarvis.Core.Desktop;

/// <summary>
/// Which top-level windows count as app windows (the ones Alt+Tab shows). Most apps own their main window
/// themselves, but some (MobaXterm and other Delphi programs) hang it under a hidden helper window, so
/// "owned" alone isn't a reason to skip it.
/// </summary>
public static class WindowRules
{
    public const long WS_CAPTION = 0x00C00000;
    public const long WS_EX_TOOLWINDOW = 0x00000080;
    public const long WS_EX_APPWINDOW = 0x00040000;

    /// <param name="owned">The window has an owner window.</param>
    /// <param name="ownerHidden">That owner is invisible, zero-sized or a Delphi TApplication window.</param>
    public static bool Listed(bool owned, bool ownerHidden, long style, long exStyle, int width, int height, bool minimized)
    {
        var appWindow = (exStyle & WS_EX_APPWINDOW) != 0;
        if ((exStyle & WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if (!minimized && (width <= 0 || height <= 0)) return false; // a zero-size helper, not something to see or move
        if (!owned) return true;
        return ownerHidden && ((style & WS_CAPTION) == WS_CAPTION || appWindow); // a dialog of a visible window stays out
    }

    /// <summary>Delphi's hidden application window, which owns the real main window in older Delphi programs.</summary>
    public static bool IsHiddenOwner(bool visible, int width, int height, string className) =>
        !visible || width <= 0 || height <= 0 || className == "TApplication";
}
