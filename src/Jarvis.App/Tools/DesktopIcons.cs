using System.Runtime.InteropServices;

namespace Jarvis.App.Tools;

/// <summary>
/// Where the desktop's icons are, and moving an icon to a spot: through Windows' own desktop view (IFolderView,
/// reached from ShellWindows). No mouse, no keyboard, no focus change; Explorer draws the icon at the new spot.
/// Points are screen pixels (the icon's top-left).
/// </summary>
internal static class DesktopIcons
{
    public sealed record Icon(string Path, int X, int Y);

    /// <summary>Every desktop icon with a file or folder behind it, and where it is on screen. Throws when the desktop can't be read.</summary>
    public static IReadOnlyList<Icon> Read() => OnSta(() =>
    {
        var (view, origin) = View();
        var icons = new List<Icon>();
        Check(view.ItemCount(SVGIO_ALLVIEW, out var count), "count the icons");
        for (var i = 0; i < count; i++)
        {
            if (view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
            try
            {
                var path = PathOf(pidl);
                if (path is null || view.GetItemPosition(pidl, out var p) != 0) continue;
                icons.Add(new Icon(path, p.X + origin.X, p.Y + origin.Y));
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }
        return icons;
    });

    /// <summary>The size of one grid cell, in pixels.</summary>
    public static (int W, int H) Spacing() => OnSta(() =>
    {
        var (view, _) = View();
        var p = new POINT();
        Check(view.GetSpacing(ref p), "read the icon spacing");
        return (Math.Max(40, p.X), Math.Max(40, p.Y));
    });

    /// <summary>Puts each path's icon at its screen spot. Returns a problem in words, or null when they were placed.</summary>
    public static string? Place(IReadOnlyList<(string Path, int X, int Y)> spots) => OnSta(() =>
    {
        var (view, origin) = View();
        if (view.GetAutoArrange() == 0) return "Windows has \"Auto arrange icons\" on, so it places the icons itself.";
        var wanted = spots.ToDictionary(s => s.Path, s => s, StringComparer.OrdinalIgnoreCase);
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Items moved onto the desktop reach Explorer's view a moment late: look again a few times before giving up.
        for (var attempt = 0; attempt < 6 && done.Count < wanted.Count; attempt++)
        {
            if (attempt > 0) Thread.Sleep(400);
            Check(view.ItemCount(SVGIO_ALLVIEW, out var count), "count the icons");
            for (var i = 0; i < count && done.Count < wanted.Count; i++)
            {
                if (view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    if (PathOf(pidl) is not { } path || done.Contains(path) || !wanted.TryGetValue(path, out var spot)) continue;
                    var at = new[] { new POINT { X = spot.X - origin.X, Y = spot.Y - origin.Y } };
                    if (view.SelectAndPositionItems(1, [pidl], at, SVSI_POSITIONITEM) == 0) done.Add(path);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pidl);
                }
            }
        }
        return done.Count == wanted.Count ? null : $"I placed {done.Count} of {wanted.Count}; Windows didn't show the rest yet.";
    });

    // ------------------------------------------------------------ the desktop's view

    private static (IFolderView View, POINT Origin) View()
    {
        var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))
            ?? throw new InvalidOperationException("Windows' shell windows list isn't available.");
        var windows = (IShellWindows)(Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows' shell windows list isn't available."));
        object loc = 0;          // CSIDL_DESKTOP
        object? root = null;
        var disp = windows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH)
            ?? throw new InvalidOperationException("The desktop's window wasn't found.");
        var services = (IShellServiceProvider)disp;
        var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");    // SID_STopLevelBrowser
        var iid = new Guid("000214E2-0000-0000-C000-000000000046");    // IShellBrowser
        Check(services.QueryService(ref sid, ref iid, out var browserPtr), "reach the desktop");
        IShellBrowser browser;
        try { browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPtr); }
        finally { Marshal.Release(browserPtr); }
        Check(browser.QueryActiveShellView(out var viewPtr), "reach the desktop's icons");
        IFolderView view;
        try { view = (IFolderView)Marshal.GetObjectForIUnknown(viewPtr); }
        finally { Marshal.Release(viewPtr); }
        // The view's points start at its list's top-left corner; screen points are that plus the list's place on screen.
        var origin = new POINT();
        var list = ListHandle();
        if (list == IntPtr.Zero) throw new InvalidOperationException("The desktop's icon list wasn't found.");
        ClientToScreen(list, ref origin);
        return (view, origin);
    }

    /// <summary>Explorer's desktop icon list: under Progman, or under a WorkerW window when the wallpaper is split.</summary>
    private static IntPtr ListHandle()
    {
        var view = FindWindowEx(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        var worker = IntPtr.Zero;
        while (view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
        return view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    }

    private static string? PathOf(IntPtr pidl)
    {
        var buffer = new char[1024];
        if (!SHGetPathFromIDListEx(pidl, buffer, buffer.Length, 0)) return null;
        var end = Array.IndexOf(buffer, '\0');
        var path = new string(buffer, 0, end < 0 ? buffer.Length : end);
        return path.Length == 0 ? null : path;
    }

    private static void Check(int hr, string what)
    {
        if (hr != 0) throw new InvalidOperationException($"Windows didn't let me {what} (0x{hr:X8}).");
    }

    /// <summary>The shell's desktop objects want a single-threaded apartment: each call runs on its own short-lived one.</summary>
    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception e) { error = e; }
        }) { IsBackground = true, Name = "Desktop icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(12))) throw new TimeoutException("The desktop didn't answer in time.");
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return result;
    }

    // ------------------------------------------------------------ Windows declarations

    private const int SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 2, SVSI_POSITIONITEM = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(IntPtr pidl, [Out] char[] path, int size, int options);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([In, Optional] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, [In] ref object loc, [In] ref object locRoot, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, [In] ref object loc);
        void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)] object? FindWindowSW([In] ref object loc, [In] ref object? locRoot, int swClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(int enter);
        [PreserveSig] int InsertMenusSB();
        [PreserveSig] int SetMenuSB();
        [PreserveSig] int RemoveMenusSB();
        [PreserveSig] int SetStatusTextSB();
        [PreserveSig] int EnableModelessSB();
        [PreserveSig] int TranslateAcceleratorSB();
        [PreserveSig] int BrowseObject();
        [PreserveSig] int GetViewStateStream();
        [PreserveSig] int GetControlWindow();
        [PreserveSig] int SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out IntPtr view);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid riid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int item);
        [PreserveSig] int GetFocusedItem(out int item);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT point);
        [PreserveSig] int GetSpacing(ref POINT point);
        [PreserveSig] int GetDefaultSpacing(out POINT point);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int item, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, [MarshalAs(UnmanagedType.LPArray)] POINT[] points, uint flags);
    }
}
