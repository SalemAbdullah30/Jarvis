using System.Runtime.InteropServices;
using Jarvis.Core.Audio;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>Start, stop and error chimes, built in memory and played without blocking.</summary>
internal sealed class Sounds : IDisposable
{
    private readonly bool _enabled;
    private readonly IntPtr _start;
    private readonly IntPtr _stop;
    private readonly IntPtr _error;

    public Sounds(bool enabled, float volume)
    {
        _enabled = enabled;
        _start = Pin(ToneGenerator.Start(volume));
        _stop = Pin(ToneGenerator.Stop(volume));
        _error = Pin(ToneGenerator.Error(volume));
    }

    public void Start() => Play(_start);
    public void Stop() => Play(_stop);
    public void Error() => Play(_error);

    private void Play(IntPtr wav)
    {
        if (_enabled) PlaySoundW(wav, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }

    // Async playback reads the memory after the call returns, so each chime lives in fixed memory.
    private static IntPtr Pin(byte[] wav)
    {
        var memory = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, memory, wav.Length);
        return memory;
    }

    public void Dispose()
    {
        PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0); // stop anything still playing before freeing it
        Marshal.FreeHGlobal(_start);
        Marshal.FreeHGlobal(_stop);
        Marshal.FreeHGlobal(_error);
    }
}
