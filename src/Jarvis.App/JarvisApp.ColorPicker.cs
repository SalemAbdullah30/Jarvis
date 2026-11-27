using Jarvis.App.Guide;
using Jarvis.Core.Everyday;
using Jarvis.Core.Hud;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// The colour picker (Ctrl+Alt+P, "pick a colour"): a magnifier over a frozen picture of the screen. Click the colour
/// you want; right-click cancels; it closes by itself after a minute. The window is in ColorLoupeWindow.cs.
/// </summary>
internal sealed partial class JarvisApp
{
    private ColorLoupeWindow? _loupe;

    private ToolResult StartColorPicker()
    {
        _loupe?.Close();
        var monitors = _pc!.Desktop.Monitors();
        if (monitors.Count == 0) return ToolResult.Fail("I couldn't find a screen to pick from.");
        CursorPosition(out var at);
        var monitor = monitors.FirstOrDefault(m => at.X >= m.Bounds.Left && at.X < m.Bounds.Right && at.Y >= m.Bounds.Top && at.Y < m.Bounds.Bottom)
            ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
        if (ScreenTools.Pixels(monitor.Bounds) is not { } shot) return ToolResult.Fail("Windows wouldn't give me the screen image.");
        try
        {
            var loupe = new ColorLoupeWindow(monitor.Bounds, shot.Pixels, shot.Width, shot.Height, PickedColour);
            _loupe = loupe;
            _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => OnUi(() => { if (loupe.IsOpen) loupe.Close(); return true; }));
        }
        catch (InvalidOperationException e)
        {
            _log.Write($"Colour picker: {e.Message}");
            return ToolResult.Fail(e.Message);
        }
        _log.Write($"Colour picker: open on screen {monitor.Number}.");
        return ToolResult.Done("Colour picker is open. Click the colour you want; right-click cancels.", "Click the colour you want. Right-click to cancel.");
    }

    /// <summary>Runs on the UI thread when a colour is clicked, or when the picker is cancelled or times out.</summary>
    private void PickedColour((byte R, byte G, byte B)? colour)
    {
        _loupe = null;
        if (colour is not { } c)
        {
            _log.Write("Colour picker: cancelled.");
            return;
        }
        var hex = ColorPick.Hex(c.R, c.G, c.B);
        var name = ColorPick.Name(c.R, c.G, c.B);
        var copied = ScreenTools.SetClipboardText(_window, hex);
        _log.Write($"Colour picker: {hex} ({name}), copied {copied}.");
        ShowCard(new IslandCard($"Colour {hex}", $"{name}, {ColorPick.Rgb(c.R, c.G, c.B)}, {ColorPick.Hsl(c.R, c.G, c.B)}{(copied ? ". Hex copied." : ".")}", []), 8);
    }
}
