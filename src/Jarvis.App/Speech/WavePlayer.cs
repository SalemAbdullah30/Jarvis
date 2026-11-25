using System.Runtime.InteropServices;
using static Jarvis.App.Native;

namespace Jarvis.App.Speech;

/// <summary>
/// Plays JARVIS's voice through the Windows waveOut API. Pieces are queued and play back to back
/// without gaps, so the first sentence can start while the next is still being made. Also knows how
/// loud the voice is right now, for the eyes in the mini HUD.
/// </summary>
internal sealed class WavePlayer : IDisposable
{
    private const uint WhdrDone = 0x00000001;
    private const int BlockSamplesMs = 20;

    private readonly object _lock = new();
    private readonly uint _headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
    private readonly int _flagsOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));
    private readonly List<(IntPtr Header, IntPtr Data)> _queued = [];
    private readonly List<float> _envelope = []; // loudness per 20 ms block, from the start of this run
    private IntPtr _handle;
    private int _rate;
    private long _queuedSamples;

    public string? LastProblem { get; private set; }

    /// <summary>Queues 16-bit mono samples. Opens the speaker output if needed.</summary>
    public bool Enqueue(short[] samples, int sampleRate)
    {
        if (samples.Length == 0) return true;
        lock (_lock)
        {
            Cleanup();
            if (_queued.Count == 0) Restart(); // idle: start counting from zero again
            if (_handle != IntPtr.Zero && _rate != sampleRate) Close();
            if (_handle == IntPtr.Zero && !Open(sampleRate)) return false;

            var bytes = samples.Length * 2;
            var data = Marshal.AllocHGlobal(bytes);
            Marshal.Copy(samples, 0, data, samples.Length);
            var header = Marshal.AllocHGlobal((int)_headerSize);
            Marshal.StructureToPtr(new WAVEHDR { lpData = data, dwBufferLength = (uint)bytes }, header, false);
            if (waveOutPrepareHeader(_handle, header, _headerSize) != 0 || waveOutWrite(_handle, header, _headerSize) != 0)
            {
                waveOutUnprepareHeader(_handle, header, _headerSize);
                Marshal.FreeHGlobal(header);
                Marshal.FreeHGlobal(data);
                LastProblem = "Windows refused to play the voice.";
                return false;
            }
            _queued.Add((header, data));
            _queuedSamples += samples.Length;
            AddEnvelope(samples, sampleRate);
            return true;
        }
    }

    public bool IsPlaying
    {
        get
        {
            lock (_lock)
            {
                Cleanup();
                return _queued.Count > 0;
            }
        }
    }

    /// <summary>0..1, how loud the voice is at this moment (0 when silent).</summary>
    public float Level
    {
        get
        {
            lock (_lock)
            {
                if (_handle == IntPtr.Zero || _queued.Count == 0) return 0;
                var time = new MMTIME { wType = TIME_SAMPLES };
                if (waveOutGetPosition(_handle, ref time, (uint)Marshal.SizeOf<MMTIME>()) != 0 || time.wType != TIME_SAMPLES) return 0.3f;
                var block = (int)(time.value / (uint)Math.Max(1, _rate * BlockSamplesMs / 1000));
                return block >= 0 && block < _envelope.Count ? _envelope[block] : 0;
            }
        }
    }

    /// <summary>Stops at once and drops whatever was queued.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_handle == IntPtr.Zero) return;
            waveOutReset(_handle); // marks every buffer done
            Cleanup();
            Restart();
        }
    }

    private bool Open(int sampleRate)
    {
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 1,
            nSamplesPerSec = (uint)sampleRate,
            nAvgBytesPerSec = (uint)(sampleRate * 2),
            nBlockAlign = 2,
            wBitsPerSample = 16,
            cbSize = 0,
        };
        var result = waveOutOpen(out _handle, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (result != 0)
        {
            _handle = IntPtr.Zero;
            LastProblem = $"the speakers couldn't be opened (waveOut error {result}).";
            return false;
        }
        _rate = sampleRate;
        LastProblem = null;
        return true;
    }

    private void Restart()
    {
        if (_handle != IntPtr.Zero && _queued.Count == 0 && _queuedSamples > 0) waveOutReset(_handle); // position back to 0
        _envelope.Clear();
        _queuedSamples = 0;
    }

    /// <summary>Frees finished buffers.</summary>
    private void Cleanup()
    {
        for (var i = _queued.Count - 1; i >= 0; i--)
        {
            var (header, data) = _queued[i];
            if (((uint)Marshal.ReadInt32(header, _flagsOffset) & WhdrDone) == 0) continue;
            waveOutUnprepareHeader(_handle, header, _headerSize);
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(data);
            _queued.RemoveAt(i);
        }
    }

    private void AddEnvelope(short[] samples, int sampleRate)
    {
        var size = Math.Max(1, sampleRate * BlockSamplesMs / 1000);
        for (var start = 0; start < samples.Length; start += size)
        {
            var end = Math.Min(samples.Length, start + size);
            double sum = 0;
            for (var i = start; i < end; i++) sum += (double)samples[i] * samples[i];
            var rms = Math.Sqrt(sum / Math.Max(1, end - start)) / 32768.0;
            _envelope.Add((float)Math.Clamp(rms * 4, 0, 1));
        }
    }

    private void Close()
    {
        if (_handle == IntPtr.Zero) return;
        waveOutReset(_handle);
        Cleanup();
        waveOutClose(_handle);
        _handle = IntPtr.Zero;
        _envelope.Clear();
        _queuedSamples = 0;
    }

    public void Dispose()
    {
        lock (_lock) Close();
    }
}
