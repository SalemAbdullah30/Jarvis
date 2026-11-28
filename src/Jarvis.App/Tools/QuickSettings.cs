using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>
/// The settings the owner changes every day, changed for real (not by opening the Settings app):
/// dark mode (the same registry values Settings writes, then the same broadcast), monitor brightness
/// over DDC/CI (the monitor's own control channel), the default speaker or mic (Windows' audio policy,
/// the call the Sound panel makes), and Wi-Fi / Bluetooth radios (Windows.Devices.Radios). No window
/// opens, nothing is clicked, focus stays where it is.
/// </summary>
internal static unsafe class QuickSettings
{
    // ------------------------------------------------------------ dark mode

    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool? DarkMode()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ThemeKey);
        return key?.GetValue("AppsUseLightTheme") is int light ? light == 0 : null;
    }

    public static (bool Ok, string Message) SetDarkMode(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(ThemeKey, writable: true);
            key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return (false, $"Windows didn't let me change the theme ({ex.Message}).");
        }
        // Tell open windows the colours changed (what Settings does); a frozen window can't hold it up.
        SendMessageTimeoutW((IntPtr)0xffff, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 200, out _);
        return (true, dark ? "Dark mode is on." : "Light mode is on.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeoutMs, out IntPtr result);

    // ------------------------------------------------------------ brightness (DDC/CI)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);

    /// <summary>
    /// Sets (or reads, with value null) the brightness of the given monitors, 0..100. "up"/"down" move
    /// by 15. Monitors that don't take DDC/CI (it can be off in the monitor's own menu) are named.
    /// </summary>
    public static (bool Ok, string Message) Brightness(IReadOnlyList<(int Number, ScreenRect Bounds)> monitors, string value)
    {
        var done = new List<string>();
        var failed = new List<int>();
        foreach (var (number, bounds) in monitors)
        {
            var hmon = MonitorFromPoint(new POINT { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 }, 2);
            if (hmon == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out var count) || count == 0) { failed.Add(number); continue; }
            var physical = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hmon, count, physical)) { failed.Add(number); continue; }
            try
            {
                var any = false;
                foreach (var p in physical)
                {
                    if (!GetMonitorBrightness(p.Handle, out var min, out var current, out var max) || max <= min) continue;
                    var percent = (int)Math.Round((current - min) * 100.0 / (max - min));
                    int? target = value switch
                    {
                        "get" => null,
                        "up" => Math.Min(100, percent + 15),
                        "down" => Math.Max(0, percent - 15),
                        _ => int.TryParse(value, out var n) ? Math.Clamp(n, 0, 100) : null,
                    };
                    if (target is null && value != "get") return (false, "Brightness takes a number from 0 to 100, or up or down.");
                    if (target is { } t)
                    {
                        if (!SetMonitorBrightness(p.Handle, (uint)(min + (max - min) * t / 100.0))) continue;
                        percent = t;
                    }
                    done.Add($"monitor {number} {percent}%");
                    any = true;
                }
                if (!any) failed.Add(number);
            }
            finally
            {
                DestroyPhysicalMonitors(count, physical);
            }
        }
        if (done.Count == 0)
            return (false, "Your monitors didn't accept a brightness change. Most monitors allow it once DDC/CI is turned on in the monitor's own menu (its buttons).");
        var message = (value == "get" ? "Brightness: " : "Brightness set: ") + string.Join(", ", done) + ".";
        if (failed.Count > 0) message += $" Monitor {string.Join(" and ", failed)} doesn't allow it (DDC/CI may be off in its menu).";
        return (true, message);
    }

    // ------------------------------------------------------------ Wi-Fi and Bluetooth (Windows.Devices.Radios)

    private static readonly Guid RadioStaticsIid = new("5fb6a12e-67cb-46ae-aae9-65919f86eff4");
    private const int GetRadiosAsync = 6, RequestAccessAsync = 9;
    private const int SetStateAsync = 6, RadioStateSlot = 9, RadioName = 10, RadioKindSlot = 11;

    /// <summary>kind: 1 Wi-Fi, 3 Bluetooth. on null reads the state.</summary>
    public static (bool Ok, string Message) Radio(int kind, bool? on)
    {
        var label = kind == 1 ? "Wi-Fi" : "Bluetooth";
        var result = WinRt.OnMta(() => RadioWork(kind, on, label), 10000);
        return result == default ? (false, $"Windows didn't answer about {label} in time.") : result;
    }

    private static (bool Ok, string Message) RadioWork(int kind, bool? on, string label)
    {
        var statics = WinRt.Factory("Windows.Devices.Radios.Radio", RadioStaticsIid);
        IntPtr access = IntPtr.Zero, listOp = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            if (statics == IntPtr.Zero) return (false, "Windows' radio controls aren't available.");
            if (WinRt.Get(statics, RequestAccessAsync, out access) && WinRt.AwaitInt(access, 5000, out var allowed) && allowed != 1)
                return (false, $"Windows didn't allow changing {label} (Settings > Privacy > Radios lets apps control radios).");
            if (!WinRt.Get(statics, GetRadiosAsync, out listOp) || !WinRt.Await(listOp, 5000, out list)) return (false, "I couldn't list the radios.");
            var found = new List<string>();
            for (uint i = 0; i < WinRt.Size(list); i++)
            {
                if (!WinRt.GetAt(list, i, out var radio)) continue;
                try
                {
                    if (!WinRt.GetInt(radio, RadioKindSlot, out var k) || k != kind) continue;
                    WinRt.GetInt(radio, RadioStateSlot, out var state);
                    var name = WinRt.GetString(radio, RadioName);
                    if (on is null) { found.Add(state == 1 ? "on" : state == 3 ? "disabled in Windows" : "off"); continue; }
                    if (state == 3) { found.Add($"{name} is disabled in Device Manager or by airplane mode"); continue; }
                    IntPtr setOp;
                    var hr = ((delegate* unmanaged<IntPtr, int, IntPtr*, int>)WinRt.Slot(radio, SetStateAsync))(radio, on.Value ? 1 : 2, &setOp);
                    if (hr < 0) { found.Add($"{name} refused"); continue; }
                    var ok = WinRt.AwaitInt(setOp, 5000, out var status) && status == 1;
                    WinRt.Rel(setOp);
                    found.Add(ok ? "ok" : $"{name} refused");
                }
                finally
                {
                    WinRt.Rel(radio);
                }
            }
            if (found.Count == 0) return (false, $"This PC has no {label} radio that Windows can control.");
            if (on is null) return (true, $"{label} is {found[0]}.");
            var refused = found.Where(f => f != "ok").ToList();
            return refused.Count == 0 || refused.Count < found.Count
                ? (true, $"{label} is {(on.Value ? "on" : "off")}.")
                : (false, $"{label} didn't change: {string.Join("; ", refused)}.");
        }
        finally
        {
            WinRt.Rel(list); WinRt.Rel(listOp); WinRt.Rel(access); WinRt.Rel(statics);
        }
    }

    // ------------------------------------------------------------ default speaker / microphone

    public sealed record AudioDevice(string Id, string Name, bool IsDefault);

    /// <summary>Active playback (output) or recording (input) devices, with the current default marked.</summary>
    public static IReadOnlyList<AudioDevice> AudioDevices(bool output)
    {
        var flow = output ? 0 : 1;
        var list = new List<AudioDevice>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(flow, 0, out var def) == 0 && def is not null)
            {
                def.GetId(out defaultId);
                Marshal.ReleaseComObject(def);
            }
            if (enumerator.EnumAudioEndpoints(flow, 1, out var collection) != 0 || collection is null) return list;
            try
            {
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device is null) continue;
                    try
                    {
                        device.GetId(out var id);
                        list.Add(new AudioDevice(id, FriendlyName(device) ?? id, id == defaultId));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
        return list;
    }

    /// <summary>Makes a device the default for everything (apps, communications), as the Sound panel does.</summary>
    public static bool SetDefault(string id)
    {
        IPolicyConfig? policy = null;
        try
        {
            policy = (IPolicyConfig)new PolicyConfigClient();
            var ok = true;
            for (var role = 0; role < 3; role++) ok &= policy.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            if (policy is not null) Marshal.ReleaseComObject(policy);
        }
    }

    private static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0 || store is null) return null;
        try
        {
            var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try
            {
                return value.Type == 31 && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public int Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant { public ushort Type; public ushort R1, R2, R3; public IntPtr Pointer; public IntPtr Extra; }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    // The policy interface behind the Sound panel's "Set as default" (stable since Windows 7).
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, IntPtr period, IntPtr minimum);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
