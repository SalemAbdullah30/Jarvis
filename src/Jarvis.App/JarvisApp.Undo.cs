using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Jarvis.App.Guide;
using Jarvis.Core.Browser;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// "Undo" / "actually no": before any tool that moves windows or changes Brave tabs, JARVIS notes how things
/// were (each window's exact placement, which window was in front, the open tabs). "Undo" puts that back:
/// windows return to where they were (minimized, maximized or their old size), a closed tab reopens, a new
/// tab closes, the previous tab comes back. Closing an app can't be undone (it may have unsaved work).
/// Also "swap them" for a side-by-side pair.
/// </summary>
internal sealed partial class JarvisApp
{
    private sealed record WindowSnap(long Handle, string App, UndoNative.Placement Place, ScreenRect Bounds);

    private sealed record TabSnap(int Id, int WindowId, string Url, bool Active);

    private sealed record UndoEntry(string Tool, IReadOnlyList<WindowSnap> Windows, long Foreground, IReadOnlyList<TabSnap>? Tabs)
    {
        public string What { get; set; } = "";
        public DateTime At { get; set; }

        /// <summary>The turn it was done in: "undo" puts back everything one request did (9 Dec: a move and a resize, only the resize went back).</summary>
        public DateTime Turn { get; set; }
    }

    private static readonly HashSet<string> WindowTools =
        ["move_window", "resize_window", "side_by_side", "swap_windows", "window_action", "focus_monitor", "start_preset"];
    // Bringing a window forward isn't a change to take back, so it never shows up as "undo" (it said "It was already like that").

    private static readonly HashSet<string> TabTools = ["brave_close_tab", "brave_switch_tab", "brave_new_tab", "brave_go", "open_website"];

    private readonly Lock _undoLock = new();
    private readonly List<UndoEntry> _undo = [];
    private (long Left, long Right, int Monitor)? _lastPair;

    private void RegisterUndoTools(ToolRegistry r)
    {
        r.Before = BeforeToolAsync;
        r.After = AfterTool;
        r.OnFailure = (tool, ex) => _log.Write($"Tool {tool} threw {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

        // "Undo" after a tidy of the desktop puts the files back; after a window or tab change, it undoes that (AfterTool clears the tidy).
        r.Add(new ToolSpec("undo", "Undo the last change Salem asked to undo (\"undo\", \"put it back\", \"actually no\"). Only when he says undo; never to tidy or organize.", [], Risk.Change,
            async (_, ct) => _lastTidy is not null ? UndoTidy() : await UndoAsync(ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("swap_windows", "Swap the two windows that are side by side (left goes right, right goes left).", [], Risk.Change,
            (_, _) => Task.FromResult(SwapWindows()), QuickAction: true));
    }

    private async Task<object?> BeforeToolAsync(string tool, JsonObject args, CancellationToken ct)
    {
        var windowTool = WindowTools.Contains(tool) && !(tool == "window_action" && args["action"]?.ToString() == "close");
        var tabTool = TabTools.Contains(tool);
        if (!windowTool && !tabTool) return null;
        IReadOnlyList<WindowSnap> windows = [];
        long front = 0;
        if (windowTool && _pc is not null)
        {
            windows = _pc.Desktop.Windows().Where(w => w.Title != "JARVIS")
                .Select(w => UndoNative.Get(w.Handle) is { } p ? new WindowSnap(w.Handle, w.App, p, Jarvis.App.Tools.DesktopControl.RectOf(w.Handle)) : null)
                .OfType<WindowSnap>().ToList();
            front = _pc.Desktop.Foreground()?.Handle ?? 0;
        }
        IReadOnlyList<TabSnap>? tabs = null;
        if (tabTool && _browser is { Connected: true })
        {
            try
            {
                var list = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
                tabs = list.SelectMany(w => w.Tabs.Select(t => new TabSnap(t.Id, w.Id, t.Url, t.Active && w == list[0]))).ToList();
            }
            catch (InvalidOperationException)
            {
            }
        }
        return new UndoEntry(tool, windows, front, tabs);
    }

    private void AfterTool(string tool, JsonObject args, ToolResult result, object? snapshot)
    {
        NoteTurnAction(tool, args, result);
        if (snapshot is not UndoEntry entry || !result.Ok) return;
        entry.What = result.Say ?? result.Message;
        entry.At = DateTime.UtcNow;
        entry.Turn = _turnStartedAt;
        lock (_undoLock)
        {
            _undo.Add(entry);
            if (_undo.Count > 8) _undo.RemoveAt(0);
        }
        _lastTidy = null;   // a window or tab change is now the latest thing to undo
    }

    private async Task<ToolResult> UndoAsync(CancellationToken ct)
    {
        UndoEntry? entry;
        if (_lastKeys is { } keys && DateTime.UtcNow - keys.At < TimeSpan.FromMinutes(10))
        {
            DateTime newestChange;
            lock (_undoLock) newestChange = _undo.Count > 0 ? _undo[^1].At : DateTime.MinValue;
            if (keys.At > newestChange)
                return ToolResult.Fail($"I typed those keys into {keys.App}, and I can't take keystrokes back. Press Control Z there to undo them.");
        }
        if (_lastTyped is { } typed && DateTime.UtcNow - typed.At < TimeSpan.FromMinutes(10))
        {
            DateTime newest;
            lock (_undoLock) newest = _undo.Count > 0 ? _undo[^1].At : DateTime.MinValue;
            if (typed.At > newest) return await ClearTextAsync(ct).ConfigureAwait(false); // the last thing he saw was typing
        }
        var sameTurn = new List<UndoEntry>();
        lock (_undoLock)
        {
            _undo.RemoveAll(e => DateTime.UtcNow - e.At > TimeSpan.FromMinutes(15));
            entry = _undo.Count > 0 ? _undo[^1] : null;
            if (entry is not null) _undo.RemoveAt(_undo.Count - 1);
            // Everything else that one request did ("move Steam and put it on the left half"), newest first.
            while (entry is not null && _undo.Count > 0 && _undo[^1].Turn == entry.Turn && entry.Turn != default)
            {
                sameTurn.Add(_undo[^1]);
                _undo.RemoveAt(_undo.Count - 1);
            }
        }
        if (entry is null) return ToolResult.Fail("There's nothing to undo. I can undo window moves, layouts, minimizing, and tab changes from the last few minutes.");

        var changed = await PutBackAsync(entry, ct).ConfigureAwait(false);
        foreach (var earlier in sameTurn) changed += await PutBackAsync(earlier, ct).ConfigureAwait(false);
        var what = string.Join(" ", sameTurn.AsEnumerable().Reverse().Select(e => e.What).Append(entry.What));
        _log.Write($"Undo: {string.Join(", ", sameTurn.AsEnumerable().Reverse().Select(e => e.Tool).Append(entry.Tool))} ({what}); {changed} change(s) put back.");
        return changed == 0
            ? ToolResult.Done($"Undo of {entry.Tool}: nothing had changed.", "It was already like that.")
            : ToolResult.Done($"Undid: {what}", "Put back.");
    }

    /// <summary>Puts one change back: each window's placement as it was, the window that was in front, the tabs.</summary>
    private async Task<int> PutBackAsync(UndoEntry entry, CancellationToken ct)
    {
        var changed = 0;
        foreach (var w in entry.Windows)
        {
            // A maximized window moved to the other monitor keeps its placement: where it is on screen tells the change.
            if (UndoNative.Get(w.Handle) is not { } now) continue;
            var bounds = Jarvis.App.Tools.DesktopControl.RectOf(w.Handle);
            var moved = Math.Abs(bounds.Left - w.Bounds.Left) > 4 || Math.Abs(bounds.Top - w.Bounds.Top) > 4
                        || Math.Abs(bounds.Width - w.Bounds.Width) > 4 || Math.Abs(bounds.Height - w.Bounds.Height) > 4;
            if (UndoNative.Same(now, w.Place) && !moved) continue;
            if (UndoNative.Set(w.Handle, w.Place)) changed++;
        }
        if (entry.Foreground != 0 && _pc!.Desktop.Foreground()?.Handle != entry.Foreground
            && _pc.Desktop.Windows().FirstOrDefault(w => w.Handle == entry.Foreground) is { } was)
        {
            _pc.Desktop.Focus(was);
            changed++;
        }
        if (entry.Tabs is { } before && _browser is { Connected: true })
            changed += await UndoTabsAsync(entry.Tool, before, ct).ConfigureAwait(false);
        return changed;
    }

    private async Task<int> UndoTabsAsync(string tool, IReadOnlyList<TabSnap> before, CancellationToken ct)
    {
        var changed = 0;
        try
        {
            var now = BrowserProtocol.ParseWindows(await _browser!.SendAsync("list", null, ct).ConfigureAwait(false));
            var nowTabs = now.SelectMany(w => w.Tabs).ToList();
            var ids = nowTabs.Select(t => t.Id).ToHashSet();
            var beforeIds = before.Select(t => t.Id).ToHashSet();
            // a tab that was closed: open it again
            foreach (var gone in before.Where(t => !ids.Contains(t.Id) && t.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
            {
                await _browser.SendAsync("create", new JsonObject { ["url"] = gone.Url, ["windowId"] = gone.WindowId }, ct).ConfigureAwait(false);
                changed++;
            }
            // a tab that was opened: close it
            if (tool is "brave_new_tab" or "open_website")
                foreach (var added in nowTabs.Where(t => !beforeIds.Contains(t.Id)))
                {
                    await _browser.SendAsync("close", new JsonObject { ["tabId"] = added.Id }, ct).ConfigureAwait(false);
                    changed++;
                }
            // a page that was loaded in a tab: go back to the old address
            if (tool == "brave_go")
                foreach (var t in before)
                    if (nowTabs.FirstOrDefault(x => x.Id == t.Id) is { } cur && cur.Url != t.Url && t.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        await _browser.SendAsync("navigate", new JsonObject { ["tabId"] = t.Id, ["url"] = t.Url }, ct).ConfigureAwait(false);
                        changed++;
                    }
            // the tab that was in front
            if (before.FirstOrDefault(t => t.Active) is { } active && ids.Contains(active.Id) && now.FirstOrDefault()?.Tabs.FirstOrDefault(t => t.Active)?.Id != active.Id)
            {
                await _browser.SendAsync("activate", new JsonObject { ["tabId"] = active.Id }, ct).ConfigureAwait(false);
                changed++;
            }
        }
        catch (InvalidOperationException)
        {
        }
        return changed;
    }

    /// <summary>The side-by-side pair JARVIS last made, or two half-screen windows on the monitor in use: left and right swap.</summary>
    private ToolResult SwapWindows()
    {
        var windows = _pc!.Desktop.Windows().Where(w => w.State == WindowState.Normal && w.Title != "JARVIS").ToList();
        WindowInfo? left = null, right = null;
        var monitors = _pc.ListMonitors();
        if (_lastPair is { } pair)
        {
            left = windows.FirstOrDefault(w => w.Handle == pair.Left);
            right = windows.FirstOrDefault(w => w.Handle == pair.Right);
        }
        if (left is null || right is null)
        {
            var front = _pc.Desktop.Foreground();
            var monitor = monitors.FirstOrDefault(m => m.Number == (front?.Monitor ?? 1)) ?? monitors[0];
            var halves = windows.Where(w => w.Monitor == monitor.Number)
                .Select(w => (Window: w, Rect: Jarvis.App.Tools.DesktopControl.RectOf(w.Handle)))
                .Where(x => Math.Abs(x.Rect.Width - monitor.Work.Width / 2) < monitor.Work.Width * 0.12)
                .Take(2).ToList();
            if (halves.Count < 2) return ToolResult.Fail("I don't see two windows side by side. Say \"put Steam and Claude side by side\" first.");
            (left, right) = halves[0].Rect.Left <= halves[1].Rect.Left ? (halves[0].Window, halves[1].Window) : (halves[1].Window, halves[0].Window);
        }
        var leftRect = Jarvis.App.Tools.DesktopControl.RectOf(left.Handle);
        var rightRect = Jarvis.App.Tools.DesktopControl.RectOf(right.Handle);
        var ok = _pc.Desktop.PlaceIn(left, rightRect) & _pc.Desktop.PlaceIn(right, leftRect);
        _lastPair = (right.Handle, left.Handle, left.Monitor);
        var message = $"{right.App} on the left and {left.App} on the right.";
        return ok ? ToolResult.Done(message, message) : ToolResult.Fail($"Windows didn't let me move both windows; {message} may be partly done.");
    }
}

/// <summary>A window's exact placement (Windows' own record: normal size and position, and minimized or maximized).</summary>
internal static partial class UndoNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Placement
    {
        public uint Length;
        public uint Flags;
        public uint ShowCmd;
        public Point MinPosition;
        public Point MaxPosition;
        public Rect NormalPosition;
    }

    private const uint ShowNormal = 1, ShowMinimized = 2, ShowMaximized = 3, ShowNoActivate = 4, ShowMinNoActive = 7, Minimize = 6;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(IntPtr hwnd, ref Placement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(IntPtr hwnd);

    public static Placement? Get(long handle)
    {
        var p = new Placement { Length = (uint)Marshal.SizeOf<Placement>() };
        return IsWindow((IntPtr)handle) && GetWindowPlacement((IntPtr)handle, ref p) ? p : null;
    }

    /// <summary>Puts a window back, without stealing focus for a normal or minimized one.</summary>
    public static bool Set(long handle, Placement place)
    {
        place.Length = (uint)Marshal.SizeOf<Placement>();
        if (Kind(place.ShowCmd) == 2)
        {
            // back to its own monitor first (where its normal size is), then maximized there
            var normal = place;
            normal.ShowCmd = ShowNoActivate;
            SetWindowPlacement((IntPtr)handle, ref normal);
        }
        place.ShowCmd = Kind(place.ShowCmd) switch { 0 => ShowMinNoActive, 2 => ShowMaximized, _ => ShowNoActivate };
        return SetWindowPlacement((IntPtr)handle, ref place);
    }

    public static bool Same(Placement a, Placement b) =>
        Kind(a.ShowCmd) == Kind(b.ShowCmd)
        && (Kind(a.ShowCmd) != 1 || (a.NormalPosition.Left == b.NormalPosition.Left && a.NormalPosition.Top == b.NormalPosition.Top
                                     && a.NormalPosition.Right == b.NormalPosition.Right && a.NormalPosition.Bottom == b.NormalPosition.Bottom));

    /// <summary>0 minimized, 1 normal, 2 maximized.</summary>
    private static int Kind(uint showCmd) => showCmd switch
    {
        ShowMinimized or ShowMinNoActive or Minimize => 0,
        ShowMaximized => 2,
        _ => 1,
    };
}
