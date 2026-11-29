using System.Runtime.InteropServices;

namespace Jarvis.App.Tools;

/// <summary>
/// The Bluetooth devices connected right now (headsets, controllers, keyboards), by friendly name. Read straight
/// from Windows' device list (SetupAPI), so it needs no PowerShell and answers in milliseconds.
/// </summary>
internal static unsafe class BluetoothDevices
{
    private static readonly Guid BluetoothClass = new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974");
    // "Is connected" for Bluetooth device nodes (the key Settings > Bluetooth reads).
    private static readonly DevPropKey IsConnected = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 15);
    private static readonly DevPropKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly DevPropKey DeviceDesc = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    private const uint DigcfPresent = 0x2;
    private const uint DevpropTypeBoolean = 0x11, DevpropTypeString = 0x12;

    public static Task<IReadOnlyList<string>> ConnectedAsync(CancellationToken ct) => Task.Run(Connected, ct);

    /// <summary>Connected device names; empty when none (or when the PC has no Bluetooth).</summary>
    public static IReadOnlyList<string> Connected()
    {
        var names = new List<string>();
        var cls = BluetoothClass;
        var set = SetupDiGetClassDevsW(&cls, null, IntPtr.Zero, DigcfPresent);
        if (set == new IntPtr(-1)) return names;
        try
        {
            var info = new SpDevinfoData { CbSize = (uint)sizeof(SpDevinfoData) };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, &info); i++)
            {
                var id = InstanceId(set, &info);
                // Only the devices themselves: classic (BTHENUM\DEV_…) and Low Energy (BTHLE\DEV_…), not the adapter or its services.
                if (id is null || !(id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase))) continue;
                if (BoolProperty(set, &info, IsConnected) != true) continue;
                var name = StringProperty(set, &info, FriendlyName) ?? StringProperty(set, &info, DeviceDesc);
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name.Trim());
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return names.Take(6).ToList();
    }

    private static string? InstanceId(IntPtr set, SpDevinfoData* info)
    {
        var buffer = stackalloc char[400];
        return SetupDiGetDeviceInstanceIdW(set, info, buffer, 400, out _) ? new string(buffer) : null;
    }

    private static bool? BoolProperty(IntPtr set, SpDevinfoData* info, DevPropKey key)
    {
        byte value = 0;
        return SetupDiGetDevicePropertyW(set, info, &key, out var type, &value, 1, out _, 0) && type == DevpropTypeBoolean ? value != 0 : null;
    }

    private static string? StringProperty(IntPtr set, SpDevinfoData* info, DevPropKey key)
    {
        var buffer = stackalloc byte[1024];
        if (!SetupDiGetDevicePropertyW(set, info, &key, out var type, buffer, 1024, out var size, 0) || type != DevpropTypeString || size < 2) return null;
        return new string((char*)buffer, 0, (int)(size / 2)).TrimEnd('\0');
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public uint CbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DevPropKey(Guid fmtid, uint pid)
    {
        public readonly Guid Fmtid = fmtid;
        public readonly uint Pid = pid;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(Guid* classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, SpDevinfoData* info);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, SpDevinfoData* info, char* id, uint size, out uint required);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, SpDevinfoData* info, DevPropKey* key, out uint type, byte* buffer, uint size, out uint required, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
