using System.Runtime.InteropServices;
using System.Text;
using Jarvis.Core.Gaming;

namespace Jarvis.App;

/// <summary>
/// A program's file path from its process id without opening the process. Windows answers this from its own
/// process list (NtQuerySystemInformation, SystemProcessIdInformation), the way Task Manager shows names of
/// protected processes. OpenProcess, the old way, hands JARVIS a handle to every program he looks at, games
/// included, and a kernel anti-cheat sees each one: Call of Duty wouldn't go online while JARVIS was running.
/// </summary>
internal static partial class ProcessNames
{
    private const int SystemProcessIdInformation = 88;

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_PROCESS_ID_INFORMATION
    {
        public IntPtr ProcessId;
        public ushort Length;        // UNICODE_STRING ImageName
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [LibraryImport("ntdll.dll")]
    private static partial uint NtQuerySystemInformation(int infoClass, ref SYSTEM_PROCESS_ID_INFORMATION info, uint length, out uint returnLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string deviceName, StringBuilder target, uint max);

    private static readonly object Gate = new();
    private static IReadOnlyDictionary<string, string>? _devices;
    private static DateTime _devicesAt;
    private static IntPtr _buffer;
    private const int BufferBytes = 32 * 1024 * 2; // the longest path Windows allows

    /// <summary>The full path ("C:\...\cod.exe"), or null for a process that's gone (or the System process).</summary>
    public static string? PathOf(uint pid)
    {
        if (pid is 0 or 4) return null;
        lock (Gate)
        {
            if (_buffer == IntPtr.Zero) _buffer = Marshal.AllocHGlobal(BufferBytes);
            var info = new SYSTEM_PROCESS_ID_INFORMATION
            {
                ProcessId = (IntPtr)pid,
                Length = 0,
                MaximumLength = BufferBytes - 2,
                Buffer = _buffer,
            };
            var status = NtQuerySystemInformation(SystemProcessIdInformation, ref info, (uint)Marshal.SizeOf<SYSTEM_PROCESS_ID_INFORMATION>(), out _);
            if (status != 0 || info.Length == 0) return null; // gone, or a path past 32k
            var nt = Marshal.PtrToStringUni(_buffer, info.Length / 2);
            return DevicePaths.ToDrivePath(nt, Devices(false)) ?? DevicePaths.ToDrivePath(nt, Devices(true)) ?? nt;
        }
    }

    /// <summary>"\Device\HarddiskVolume3" → "C:" for every drive letter; read again when a path doesn't map (a new drive).</summary>
    private static IReadOnlyDictionary<string, string> Devices(bool refresh)
    {
        if (_devices is not null && !(refresh && DateTime.UtcNow - _devicesAt > TimeSpan.FromSeconds(30))) return _devices;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var target = new StringBuilder(1024);
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            var drive = $"{letter}:";
            target.Clear();
            if (QueryDosDeviceW(drive, target, (uint)target.Capacity) == 0) continue;
            var device = target.ToString(); // the first name in the list
            if (device.Length > 0 && !map.ContainsKey(device)) map[device] = drive;
        }
        _devicesAt = DateTime.UtcNow;
        return _devices = map;
    }

    /// <summary>Checks the lookup on JARVIS's own process at startup, so a wrong answer shows in the log, not as "unknown" apps.</summary>
    public static string SelfCheck()
    {
        try
        {
            var mine = PathOf((uint)Environment.ProcessId);
            var expected = Environment.ProcessPath;
            return mine is not null && expected is not null && string.Equals(Path.GetFullPath(mine), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)
                ? "Process names: read from Windows' process list; no program is opened to read its name."
                : $"Process names: the handle-free lookup gave \"{mine ?? "nothing"}\" for JARVIS itself (expected \"{expected}\"). App names may read as unknown; send this line.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return $"Process names: the handle-free lookup failed ({ex.Message}).";
        }
    }
}
