using System.Runtime.InteropServices;
using System.Text;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>
/// Reads the open windows and monitors, and places windows. Moves use SWP_NOACTIVATE so nothing
/// takes focus; only "focus" brings a window forward, and only the one the owner named.
/// </summary>
internal sealed class DesktopControl(string monitorOrder)
{
    private static readonly HashSet<string> IgnoredClasses =
        ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "JarvisV3HiddenWindow"];

    private readonly uint _ownPid = (uint)Environment.ProcessId;

    public IReadOnlyList<MonitorInfo> Monitors()
    {
        var raw = new List<(ScreenRect, ScreenRect, bool, string)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>(), szDevice = "" };
            if (GetMonitorInfoEx(monitor, ref info))
                raw.Add((Rect(info.rcMonitor), Rect(info.rcWork), (info.dwFlags & 1) != 0, info.szDevice ?? ""));
            return true;
        }, IntPtr.Zero);
        return Jarvis.Core.Desktop.Monitors.Number(raw, monitorOrder);
    }

    /// <summary>App windows in front-to-back order (the most recently used first).</summary>
    public IReadOnlyList<WindowInfo> Windows()
    {
        var monitors = Monitors();
        var result = new List<WindowInfo>();
        var title = new StringBuilder(512);
        var cls = new StringBuilder(256);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var owner = GetWindow(hwnd, GW_OWNER);
            var ex = (long)GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            var style = (long)GetWindowLongPtrW(hwnd, GWL_STYLE);
            GetWindowRect(hwnd, out var r);
            var ownerHidden = owner != IntPtr.Zero && HiddenOwner(owner, cls);
            if (!WindowRules.Listed(owner != IntPtr.Zero, ownerHidden, style, ex, r.Right - r.Left, r.Bottom - r.Top, IsIconic(hwnd))) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            title.Clear();
            GetWindowTextW(hwnd, title, title.Capacity);
            if (title.Length == 0) return true;
            cls.Clear();
            GetClassNameW(hwnd, cls, cls.Capacity);
            if (IgnoredClasses.Contains(cls.ToString())) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == _ownPid) return true;
            var process = ProcessPath(pid);
            var state = IsIconic(hwnd) ? WindowState.Minimized : IsZoomed(hwnd) ? WindowState.Maximized : WindowState.Normal;
            var monitor = Jarvis.Core.Desktop.Monitors.NumberAt(monitors, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            result.Add(new WindowInfo(hwnd, title.ToString(), Path.GetFileName(process ?? "unknown"), monitor, state));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>
    /// The dialogs a window has open right now ("Close all tabs?" in Brave), front first. Windows() skips them, so a
    /// button in one couldn't be found (6 Dec: "in Brave, hit Close all" found nothing).
    /// </summary>
    public IReadOnlyList<WindowInfo> DialogsOf(WindowInfo owner)
    {
        var result = new List<WindowInfo>();
        var title = new StringBuilder(512);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != (IntPtr)owner.Handle) return true;
            GetWindowRect(hwnd, out var r);
            if (r.Right - r.Left < 80 || r.Bottom - r.Top < 40) return true; // tooltips and menus' shadows
            title.Clear();
            GetWindowTextW(hwnd, title, title.Capacity);
            result.Add(owner with { Handle = hwnd, Title = title.Length > 0 ? title.ToString() : owner.Title, State = WindowState.Normal });
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>The window in front exactly as Windows has it, dialogs included (they're skipped by Windows()).</summary>
    public (IntPtr Handle, string Title, ScreenRect Rect)? ForegroundRaw(IReadOnlyCollection<int> ignorePids)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownPid || ignorePids.Contains((int)pid)) return null;
        var title = new StringBuilder(512);
        GetWindowTextW(hwnd, title, title.Capacity);
        GetWindowRect(hwnd, out var r);
        return (hwnd, title.ToString(), Rect(r));
    }

    public WindowInfo? Foreground()
    {
        var fg = GetForegroundWindow();
        return Windows().FirstOrDefault(w => w.Handle == fg);
    }

    /// <summary>
    /// Brings the named window to the front. Windows only lets the foreground owner do that, so JARVIS
    /// briefly shares the foreground thread's input state (AttachThreadInput). No keys or clicks are sent.
    /// </summary>
    public bool Focus(WindowInfo window)
    {
        var hwnd = (IntPtr)window.Handle;
        PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE); // gives this thread a message queue
        if (IsIconic(hwnd))
        {
            ShowWindowAsync(hwnd, SW_RESTORE);
            for (var i = 0; i < 10 && IsIconic(hwnd); i++) Thread.Sleep(50);
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (TryForeground(hwnd)) return true;
        }
        return !IsIconic(hwnd) && GetForegroundWindow() == hwnd;
    }

    private static bool TryForeground(IntPtr hwnd)
    {
        var fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var me = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
        Thread.Sleep(150);
        return GetForegroundWindow() == hwnd;
    }

    public (bool Ok, string Message) MoveToMonitor(WindowInfo window, MonitorInfo target)
    {
        var hwnd = (IntPtr)window.Handle;
        var monitors = Monitors();
        var from = monitors.FirstOrDefault(m => m.Number == window.Monitor) ?? monitors[0];
        if (from.Number == target.Number && window.State != WindowState.Minimized)
            return (true, $"{window.App} is already on monitor {target.Number}.");

        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return (false, "Windows wouldn't tell me where that window is.");

        if (window.State == WindowState.Normal)
        {
            GetWindowRect(hwnd, out var r);
            var to = Jarvis.Core.Desktop.Monitors.Move(Rect(r), from.Work, target.Work);
            SetWindowPos(hwnd, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            // Maximized or minimized: move its normal (restored) position to the target, in workspace
            // coordinates. A maximized window is then shown normal there without activation and
            // maximized again, so it maximizes on the new monitor.
            var primary = monitors.First(m => m.Primary);
            var dx = primary.Work.Left - primary.Bounds.Left;
            var dy = primary.Work.Top - primary.Bounds.Top;
            var n = placement.rcNormalPosition;
            var normal = new ScreenRect(n.Left + dx, n.Top + dy, n.Right + dx, n.Bottom + dy);
            var normalFrom = monitors.FirstOrDefault(m => Overlaps(m.Work, normal)) ?? from;
            var to = Jarvis.Core.Desktop.Monitors.Move(normal, normalFrom.Work, target.Work);
            placement.rcNormalPosition = new RECT { Left = to.Left - dx, Top = to.Top - dy, Right = to.Right - dx, Bottom = to.Bottom - dy };
            if (window.State == WindowState.Minimized)
            {
                placement.showCmd = SW_SHOWMINNOACTIVE;
                SetWindowPlacement(hwnd, ref placement);
            }
            else
            {
                placement.showCmd = SW_SHOWNOACTIVATE;
                SetWindowPlacement(hwnd, ref placement);
                Thread.Sleep(80);
                ShowWindowAsync(hwnd, SW_SHOWMAXIMIZED);
            }
        }

        Thread.Sleep(300);
        GetWindowRect(hwnd, out var after);
        var now = Jarvis.Core.Desktop.Monitors.NumberAt(monitors, (after.Left + after.Right) / 2, (after.Top + after.Bottom) / 2);
        if (window.State == WindowState.Minimized || now == target.Number)
            return (true, $"Moved {window.App} to monitor {target.Number}.");
        return (false, $"I asked Windows to move {window.App} to monitor {target.Number}, but it's still on monitor {now} " +
                       $"(it was {window.State.ToString().ToLowerInvariant()}). " + (AdminReason(window, "move") ?? $"If {window.App} runs as administrator, Windows blocks moving it."));
    }

    /// <summary>Puts a window exactly on a screen area (e.g. half a monitor), without activating it.</summary>
    public bool PlaceIn(WindowInfo window, ScreenRect area)
    {
        var hwnd = (IntPtr)window.Handle;
        if (IsIconic(hwnd) || IsZoomed(hwnd))
        {
            ShowWindowAsync(hwnd, SW_SHOWNOACTIVATE);
            Thread.Sleep(150);
        }
        // Windows 10/11 windows have invisible resize borders; widen the target so the visible edge lands on it.
        GetWindowRect(hwnd, out var outer);
        var (l, t, r, b) = (0, 0, 0, 0);
        if (DwmGetWindowRect(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<RECT>()) == 0)
            (l, t, r, b) = (frame.Left - outer.Left, frame.Top - outer.Top, outer.Right - frame.Right, outer.Bottom - frame.Bottom);
        return SetWindowPos(hwnd, IntPtr.Zero, area.Left - l, area.Top - t, area.Width + l + r, area.Height + t + b, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public bool IsHung(WindowInfo window) => IsHungAppWindow((IntPtr)window.Handle);

    /// <summary>
    /// The app runs as administrator (Task Manager always does) and JARVIS doesn't: Windows won't let JARVIS
    /// move, minimize, close or read it. Used to say that plainly instead of guessing.
    /// </summary>
    public static bool IsElevated(WindowInfo window)
    {
        GetWindowThreadProcessId((IntPtr)window.Handle, out var pid);
        return pid != 0 && Elevation.OfProcess(pid) == true && Elevation.OfProcess((uint)Environment.ProcessId) == false;
    }

    /// <summary>"Task Manager runs as administrator, so Windows won't let me minimize it." Or null when that isn't the reason.</summary>
    public static string? AdminReason(WindowInfo window, string verb) =>
        IsElevated(window) ? $"{window.App} runs as administrator, so Windows won't let me {verb} it. You'll need to do that one yourself." : null;

    public static ScreenRect RectOf(long handle)
    {
        GetWindowRect((IntPtr)handle, out var r);
        return Rect(r);
    }

    public (bool Ok, string Message) SetState(WindowInfo window, string action)
    {
        var hwnd = (IntPtr)window.Handle;
        switch (action)
        {
            case "minimize":
                ShowWindowAsync(hwnd, SW_MINIMIZE);
                Thread.Sleep(250);
                return IsIconic(hwnd) ? (true, $"Minimized {window.App}.") : (false, AdminReason(window, "minimize") ?? $"{window.App} didn't minimize.");
            case "maximize":
                ShowWindowAsync(hwnd, SW_SHOWMAXIMIZED);
                Thread.Sleep(250);
                return IsZoomed(hwnd) ? (true, $"Maximized {window.App}.") : (false, AdminReason(window, "maximize") ?? $"{window.App} didn't maximize; some apps don't allow it.");
            case "restore":
                ShowWindowAsync(hwnd, SW_RESTORE);
                Thread.Sleep(250);
                return !IsIconic(hwnd) && !IsZoomed(hwnd) ? (true, $"Restored {window.App}.") : (false, AdminReason(window, "restore") ?? $"{window.App} didn't restore.");
            case "close":
                PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                for (var i = 0; i < 10 && IsWindow(hwnd); i++) Thread.Sleep(150);
                return IsWindow(hwnd)
                    ? AdminReason(window, "close") is { } admin ? (false, admin)
                    : (true, $"Asked {window.App} to close. Its window is still open; it may be asking to save something.")
                    : (true, $"Closed {window.App}.");
            default:
                return (false, $"I can't \"{action}\" a window. I can minimize, maximize, restore or close it.");
        }
    }

    /// <summary>Asks a window to close, the way its X button does, without waiting (an app with unsaved work still asks).</summary>
    public static void AskToClose(WindowInfo window) => PostMessageW((IntPtr)window.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    /// <summary>The window still exists.</summary>
    public static bool IsOpen(WindowInfo window) => IsWindow((IntPtr)window.Handle);

    /// <summary>Why a window couldn't be changed (it runs as administrator), or null when that isn't it.</summary>
    public string? WhyNot(WindowInfo window, string action) => AdminReason(window, action);

    /// <summary>The window's program, read from Windows' process list: no program (a game least of all) is opened to read it.</summary>
    private static string? ProcessPath(uint pid) => ProcessNames.PathOf(pid);

    // MobaXterm and other Delphi programs hang their main window under a hidden or zero-size helper window.
    private static bool HiddenOwner(IntPtr owner, StringBuilder cls)
    {
        GetWindowRect(owner, out var o);
        cls.Clear();
        GetClassNameW(owner, cls, cls.Capacity);
        var hidden = WindowRules.IsHiddenOwner(IsWindowVisible(owner), o.Right - o.Left, o.Bottom - o.Top, cls.ToString());
        cls.Clear();
        return hidden;
    }

    private static bool Overlaps(ScreenRect a, ScreenRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static ScreenRect Rect(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);
}
