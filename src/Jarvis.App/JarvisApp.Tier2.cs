using System.Runtime.InteropServices;
using Jarvis.Core.Everyday;
using Jarvis.Core.Tools;
using Microsoft.Win32;

namespace Jarvis.App;

/// <summary>
/// Tier 2 of the everyday tools: a calculator, the colour under the mouse (hotkey Ctrl+Alt+P), the Windows
/// accent colour, and this month's calendar. Everything here only reads: the screen pixel, the registry
/// value, the calendar. Nothing is clicked or typed.
/// </summary>
internal sealed partial class JarvisApp
{
    private const int HotkeyColor = 46;

    private void RegisterTier2Tools(ToolRegistry r)
    {
        RegisterMarkupTools(r);
        RegisterQuickLaunchTools(r);
        r.Add(new ToolSpec("calculate",
            "Work out a sum Salem says or types: numbers with + - times divided by, percent of, squared, powers and brackets. No code runs.",
            [new ToolParam("expression", "string", "The sum, e.g. \"15 percent of 80\" or \"(2 + 3) times 4\".")], Risk.Read,
            (a, _) =>
            {
                var expression = a.Text("expression") ?? "";
                var result = Calculator.Evaluate(expression);
                if (!result.Ok) return Task.FromResult(ToolResult.Fail(result.Error ?? "I couldn't work that out."));
                var shown = Calculator.Show(result.Value);
                return Task.FromResult(ToolResult.Done($"{expression} = {shown}", $"That's {shown}."));
            }));

        r.Add(new ToolSpec("color_under_cursor",
            "The colour under the mouse pointer, as a hex code and a plain name. The hex code is copied to the clipboard. Only reads the screen.", [], Risk.Read,
            (_, _) => ColorUnderCursorAsync()));

        r.Add(new ToolSpec("pick_colour",
            "Open a colour picker: a magnifier follows the mouse over a frozen picture of the screen, and Salem clicks the colour he wants (right-click cancels). The hex code is copied. Nothing is clicked for him.",
            [], Risk.Read,
            async (_, _) => await OnUi(() => StartColorPicker()).ConfigureAwait(false)));

        r.Add(new ToolSpec("accent_colour",
            "The Windows accent colour. Windows takes it from the wallpaper when it's set to pick an accent from the background. Read only.", [], Risk.Read,
            (_, _) =>
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "ColorizationColor", null) is not int argb)
                    return Task.FromResult(ToolResult.Fail("Windows didn't give me an accent colour."));
                var (red, green, blue) = ColorPick.FromColorization(unchecked((uint)argb));
                var hex = ColorPick.Hex(red, green, blue);
                var name = ColorPick.Name(red, green, blue);
                return Task.FromResult(ToolResult.Done($"Accent {hex} ({name}).", $"The accent colour is {name}, {hex}."));
            }));

        r.Add(new ToolSpec("calendar_month",
            "This month as a calendar grid, with a dot on each day that has events (Google Calendar, read only).", [], Risk.Read,
            async (_, ct) => await CalendarMonthAsync(ct).ConfigureAwait(false)));
    }

    /// <summary>Reads the pixel under the pointer from the screen and copies its hex code.</summary>
    private Task<ToolResult> ColorUnderCursorAsync()
    {
        if (!CursorPosition(out var at)) return Task.FromResult(ToolResult.Fail("I couldn't find the mouse pointer."));
        var dc = ScreenDc(IntPtr.Zero);
        if (dc == IntPtr.Zero) return Task.FromResult(ToolResult.Fail("Windows wouldn't let me read the screen just now."));
        uint colour;
        try { colour = PixelAt(dc, at.X, at.Y); }
        finally { ReleaseScreenDc(IntPtr.Zero, dc); }
        if (colour == 0xFFFFFFFF) return Task.FromResult(ToolResult.Fail("There's no colour I can read under the pointer."));

        // GDI colours are 0x00BBGGRR.
        var red = (byte)(colour & 0xFF);
        var green = (byte)((colour >> 8) & 0xFF);
        var blue = (byte)((colour >> 16) & 0xFF);
        var hex = ColorPick.Hex(red, green, blue);
        var name = ColorPick.Name(red, green, blue);
        var copied = Jarvis.App.Guide.ScreenTools.SetClipboardText(_window, hex);
        return Task.FromResult(ToolResult.Done(
            $"{hex} ({name}), {ColorPick.Rgb(red, green, blue)}, {ColorPick.Hsl(red, green, blue)}{(copied ? ", copied to the clipboard" : "")}.",
            $"That's {name}, {hex}.{(copied ? " I've copied the code." : "")}"));
    }

    private async Task<ToolResult> CalendarMonthAsync(CancellationToken ct)
    {
        if (!GoogleReady) return ToolResult.Fail("Your Google calendar isn't connected yet.");
        var today = DateTime.Today;
        var counts = new Dictionary<DateOnly, int>();
        var failed = 0;
        using var gate = new SemaphoreSlim(4);
        var days = Enumerable.Range(1, DateTime.DaysInMonth(today.Year, today.Month))
            .Select(d => new DateOnly(today.Year, today.Month, d));
        await Task.WhenAll(days.Select(async day =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var events = await CalendarEventsAsync(day.ToDateTime(TimeOnly.MinValue), ct).ConfigureAwait(false);
                lock (counts)
                {
                    if (events is null) failed++;
                    else counts[day] = events.Count;
                }
            }
            finally { gate.Release(); }
        })).ConfigureAwait(false);

        if (failed > 0 && counts.Count == 0) return ToolResult.Fail("I couldn't reach your calendar just now.");
        var title = MonthGrid.Title(today.Year, today.Month);
        var total = counts.Values.Sum();
        var grid = string.Join("\n", MonthGrid.Lines(today.Year, today.Month, counts));
        var say = $"{title}: {total} event{(total == 1 ? "" : "s")} so far this month.";
        return ToolResult.Done($"{title} (• = events that day)\n{grid}", say);
    }

    // Win32, declared here so this file stands alone. Read only: a pixel and the pointer position.
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X; public int Y; }

    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool CursorPosition(out ScreenPoint point);
    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern IntPtr ScreenDc(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int ReleaseScreenDc(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint PixelAt(IntPtr dc, int x, int y);
}
