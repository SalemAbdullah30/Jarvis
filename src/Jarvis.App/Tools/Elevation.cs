using System.Runtime.InteropServices;

namespace Jarvis.App.Tools;

/// <summary>Whether a process runs as administrator (read-only check of its token).</summary>
internal static partial class Elevation
{
    private const uint QueryLimitedInformation = 0x1000, TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr token, int infoClass, out int elevated, int length, out int returned);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    /// <summary>True: elevated. False: not. Null: couldn't tell. A token JARVIS isn't allowed to open counts as elevated.</summary>
    public static bool? OfProcess(uint pid)
    {
        var process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return Marshal.GetLastPInvokeError() == 5; // access denied: an admin process
            try
            {
                return GetTokenInformation(token, TokenElevationClass, out var elevated, sizeof(int), out _) ? elevated != 0 : null;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
