using System.Runtime.InteropServices;
using Jarvis.Core.Devices;
using static Jarvis.Agent.Native;

namespace Jarvis.Agent;

/// <summary>
/// The service JarvisScreen: while no monitor is connected, the Virtual Display Driver's screen (1920x1080, set in its own settings file by the installer) is there, so Windows
/// has a desktop to show, click on and stream. The screen's device is there only as long as this holds it; with a monitor, or without this service, there's none. It has the
/// rights for that and does nothing else: no network, no orders. The driver itself is a separate program, put in by the installer after a yes.
/// </summary>
internal static class VirtualScreen
{
    private const string Hardware = "MttVDD"; // the driver's own name for a device a program makes (MttVDD.inf)
    private const uint Present = 0x100, OfClass = 0x200;
    private const string Monitors = "{4d36e96e-e325-11ce-bfc1-08002be10318}";

    [StructLayout(LayoutKind.Sequential)]
    private struct CreateInfo { public uint Size; public nint Instance, Hardware, Compatible, Container; public uint Can; public nint Text, Place, Security; }
    private delegate void Made(nint device, int result, nint context, nint id);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int SwDeviceCreate(string enumerator, string parent, ref CreateInfo info, uint count, nint properties, Made made, nint context, out nint device);
    [DllImport("cfgmgr32.dll")] private static extern void SwDeviceClose(nint device);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_List_SizeW(out int length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] list, int length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_IDW(uint node, [Out] char[] id, int length, uint flags);

    /// <summary>Whether that screen (\\.\DISPLAY1) is the driver's.</summary>
    public static bool Is(string device)
    {
        var d = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref d, 0); i++) if (d.Name == device) return d.Text.Contains("Virtual Display Driver", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    /// <returns>Null when Windows doesn't say; then nothing is changed.</returns>
    private static bool? Real()
    {
        if (CM_Get_Device_ID_List_SizeW(out var length, Monitors, Present | OfClass) != 0) return null;
        var list = new char[length + 1];
        if (CM_Get_Device_ID_ListW(Monitors, list, length, Present | OfClass) != 0) return null;
        foreach (var id in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = new char[201];
            if (CM_Locate_DevNodeW(out var node, id, 0) != 0 || CM_Get_Parent(out var parent, node, 0) != 0 || CM_Get_Device_IDW(parent, name, 200, 0) != 0) continue;
            if (MonitorCheck.Real(id, new string(name).TrimEnd('\0'))) return true;
        }
        return false;
    }

    private static readonly Made Answer = (_, result, _, _) => _result = result; // kept: Windows calls it later
    private static volatile int _result;

    private static nint Make(Action<string> log)
    {
        var texts = new[] { "Screen", Hardware + "\0", "JARVIS virtual screen" }.Select(Marshal.StringToHGlobalUni).ToArray();
        try
        {
            // It may be taken away (1), says nothing on the screen (2), and is nothing without its driver (8).
            var info = new CreateInfo { Size = (uint)Marshal.SizeOf<CreateInfo>(), Instance = texts[0], Hardware = texts[1], Text = texts[2], Can = 1 | 2 | 8 };
            _result = 0;
            var r = SwDeviceCreate("JarvisScreen", @"HTREE\ROOT\0", ref info, 0, 0, Answer, 0, out var device);
            if (r == 0) return device;
            log($"Windows didn't make the virtual screen (0x{r:X8}).");
            return 0;
        }
        finally { foreach (var t in texts) Marshal.FreeHGlobal(t); }
    }

    public static async Task RunAsync(Action<string> log, CancellationToken ct)
    {
        nint device = 0;
        var (before, same, failed) = ((bool?)null, 0, DateTime.MinValue);
        try
        {
            while (true)
            {
                if (Real() is { } real)
                {
                    same = real == before ? same + 1 : 1;
                    before = real;
                    var wanted = MonitorCheck.Virtual(device != 0, real, same);
                    if (device != 0 && _result < 0) { log($"The virtual screen didn't start (0x{_result:X8})."); SwDeviceClose(device); (device, failed) = (0, DateTime.UtcNow); }
                    else if (wanted && device == 0 && DateTime.UtcNow - failed > TimeSpan.FromMinutes(5))
                    {
                        device = Make(log);
                        if (device == 0) failed = DateTime.UtcNow; else log("No monitor is connected: the virtual screen is on.");
                    }
                    else if (!wanted && device != 0) { SwDeviceClose(device); device = 0; log("A monitor is connected: the virtual screen is off."); }
                }
                await Task.Delay(2000, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (device != 0) SwDeviceClose(device); }
    }
}
