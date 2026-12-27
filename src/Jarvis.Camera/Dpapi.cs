using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Jarvis.Camera;

/// <summary>Windows' own sealing (DPAPI) for this account, or for this PC: what's before signing in has no account of his.</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptProtectData(ref Blob input, nint name, nint extra, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob input, nint name, nint extra, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);

    public static byte[] Seal(byte[] data, bool forMachine = false) => Run(data, true, forMachine ? 5 : 1);
    public static byte[] Unseal(byte[] data) => Run(data, false, 1);

    private static byte[] Run(byte[] data, bool seal, int flags)
    {
        var at = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, at, data.Length);
            var input = new Blob { Size = data.Length, Data = at };
            if (!(seal ? CryptProtectData(ref input, 0, 0, 0, 0, flags, out var output) : CryptUnprotectData(ref input, 0, 0, 0, 0, flags, out output)))
                throw new CryptographicException($"Windows couldn't {(seal ? "seal" : "open")} the pairing (error {Marshal.GetLastWin32Error()}).");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            LocalFree(output.Data);
            return result;
        }
        finally { Marshal.FreeHGlobal(at); }
    }
}
