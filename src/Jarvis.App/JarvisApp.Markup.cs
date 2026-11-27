using Jarvis.App.Guide;
using Jarvis.Core.Everyday;
using Jarvis.Core.Hud;
using Jarvis.Core.Screen;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>Screenshot markup: Ctrl+Alt+M, or "mark up my screen". The window itself is in MarkupWindow.cs.</summary>
internal sealed partial class JarvisApp
{
    private const int HotkeyMarkup = 47, HotkeyDraw = 48;
    private MarkupWindow? _markup;

    private void RegisterMarkupTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("screenshot_markup",
            "Show a screenshot of the monitor the mouse is on, so Salem can draw boxes, arrows or freehand lines on it with the mouse. Buttons: Box, Arrow, Pen, Undo, Clear, Save, Copy, Done. Nothing is clicked or typed for him, and the window never takes focus.",
            [], Risk.Read,
            async (_, _) => await OnUi(() => StartMarkup()).ConfigureAwait(false)));
        r.Add(new ToolSpec("draw_on_screen",
            "Draw on the screen: a frozen picture of the monitor the mouse is on, opened with the pen ready, so Salem can sketch on it. It is a still picture, not the live screen. Nothing is clicked or typed for him.",
            [], Risk.Read,
            async (_, _) => await OnUi(() => StartMarkup(MarkupTool.Pen)).ConfigureAwait(false)));
    }

    /// <summary>Opens the markup window over the monitor under the mouse. A second press closes the first.</summary>
    private ToolResult StartMarkup(MarkupTool? tool = null)
    {
        _markup?.Close();
        var monitors = _pc!.Desktop.Monitors();
        if (monitors.Count == 0) return ToolResult.Fail("I couldn't find a screen to mark up.");
        CursorPosition(out var at);
        var monitor = monitors.FirstOrDefault(m => at.X >= m.Bounds.Left && at.X < m.Bounds.Right && at.Y >= m.Bounds.Top && at.Y < m.Bounds.Bottom)
            ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
        if (ScreenTools.Pixels(monitor.Bounds) is not { } shot) return ToolResult.Fail("Windows wouldn't give me the screen image.");
        try
        {
            _markup = new MarkupWindow(monitor.Bounds, shot.Pixels, shot.Width, shot.Height,
                (action, annotated) => _ = FinishMarkupAsync(action, annotated, shot.Width, shot.Height),
                () => _markup = null, tool ?? MarkupTool.Box);
        }
        catch (InvalidOperationException e)
        {
            _log.Write($"Markup: {e.Message}");
            return ToolResult.Fail(e.Message);
        }
        _log.Write($"Markup: open on screen {monitor.Number}.");
        return ToolResult.Done("Markup is open on that screen. Draw with the mouse; Done or a right-click closes it.",
            "Draw on it. Say done when you're finished, or it stays until you close it.");
    }

    /// <summary>Save writes a PNG with the marks baked in; Copy puts it on the clipboard.</summary>
    private async Task FinishMarkupAsync(MarkupAction action, byte[] annotated, int width, int height)
    {
        try
        {
            var png = Png.Encode(annotated, width, height, maxSide: 8192);
            string text;
            if (action == MarkupAction.Copy)
            {
                var copied = await OnUi(() => ScreenTools.SetClipboardImage(_window, annotated, width, height, png)).ConfigureAwait(false);
                text = copied ? "Copied the marked-up screenshot to the clipboard." : "Windows didn't let me use the clipboard just now.";
            }
            else
            {
                var file = await SaveShotAsync(png, CancellationToken.None).ConfigureAwait(false);
                text = file is null ? "I couldn't save the marked-up screenshot." : $"Saved to {file}.";
            }
            _log.Write($"Markup {action}: {text}");
            await OnUi(() => { ShowCard(new IslandCard("Markup", text, []), 6); return true; }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log.Write($"Markup {action} failed: {ex.Message}");
        }
    }
}
