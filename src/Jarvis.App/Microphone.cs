using System.Runtime.InteropServices;
using Jarvis.Core.Audio;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Records 16-bit mono audio with the Windows waveIn API. Without the wake word the mic is opened
/// only while push-to-talk is listening. With the wake word on, it stays open and each buffer goes
/// to the "Jarvis" spotter and is then dropped; only a turn's audio (plus the half second before
/// it) is kept. Buffers are allocated once and kept, so late driver messages can never touch freed memory.
/// </summary>
internal sealed class Microphone : IDisposable
{
    private const int BufferCount = 4;
    private const int BufferMs = 100;

    private readonly int _sampleRate;
    private readonly string _namePart;
    private readonly int _bufferBytes;
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _data = new IntPtr[BufferCount];
    private readonly bool[] _queued = new bool[BufferCount];
    private readonly long[] _queueOrder = new long[BufferCount];
    private readonly byte[] _scratch;
    private readonly uint _headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
    private readonly MemoryStream _pcm = new();
    private readonly byte[] _preRoll;
    private int _preRollEnd;
    private bool _preRollFull;
    private IntPtr _handle;
    private bool _open;
    private bool _recording;
    private Action<ReadOnlySpan<byte>>? _wakeSink;
    private long _sequence;
    private int _lastCount;

    public Microphone(int sampleRate, string namePart)
    {
        _sampleRate = sampleRate;
        _namePart = namePart;
        _bufferBytes = sampleRate * 2 * BufferMs / 1000;
        _scratch = new byte[_bufferBytes];
        _preRoll = new byte[sampleRate * 2 * 2]; // the last two seconds (half a second starts a turn; the rest checks the voice)
        for (var i = 0; i < BufferCount; i++)
        {
            _headers[i] = Marshal.AllocHGlobal((int)_headerSize);
            _data[i] = Marshal.AllocHGlobal(_bufferBytes);
        }
    }

    public bool IsOpen => _open;
    public bool Recording => _recording;
    public bool WakeOn => _wakeSink is not null;
    public int SampleRate => _sampleRate;
    /// <summary>The device used for the current or last turn.</summary>
    public string DeviceName { get; private set; } = "";
    /// <summary>Buffers received in the current or last turn (0 = the mic sent nothing).</summary>
    public int Buffers { get; private set; }
    /// <summary>Loudest buffer of the current or last turn, from the very first sample.</summary>
    public float Peak { get; private set; }

    /// <summary>Names of the recording devices, in Windows' order. Index = device id.</summary>
    public static List<string> DeviceNames()
    {
        var names = new List<string>();
        var count = waveInGetNumDevs();
        for (uint i = 0; i < count; i++)
        {
            var ok = waveInGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<WAVEINCAPS>()) == 0;
            names.Add(ok ? caps.szPname : $"device {i}");
        }
        return names;
    }

    /// <summary>
    /// Resolves the configured name to a device each time, because Windows renumbers devices when
    /// one is plugged in or removed.
    /// </summary>
    public (uint Id, string Name) ChooseDevice()
    {
        var names = DeviceNames();
        var index = MicDiagnosis.Choose(names, _namePart);
        return index >= 0 ? ((uint)index, names[index]) : (WAVE_MAPPER, "Windows default microphone");
    }

    /// <summary>Starts a turn's recording. Returns null on success, or a plain reason.</summary>
    public string? Start(IntPtr window)
    {
        if (_recording) return null;
        Buffers = 0;
        Peak = 0;
        _pcm.SetLength(0);
        if (_open)
        {
            // Already listening for "Jarvis": keep the stream and start with the half second before now.
            var before = RecentAudio(0.5);
            _pcm.Write(before, 0, before.Length);
            _recording = true;
            return null;
        }
        var problem = Open(window);
        if (problem is null) _recording = true;
        return problem;
    }

    /// <summary>Keeps the mic open and hands every buffer to the wake word spotter.</summary>
    public string? StartWake(IntPtr window, Action<ReadOnlySpan<byte>> sink)
    {
        _wakeSink = sink;
        if (_open) return null;
        var problem = Open(window);
        if (problem is not null) _wakeSink = null;
        return problem;
    }

    /// <summary>Stops feeding the spotter, and closes the mic unless a turn is recording.</summary>
    public void StopWake()
    {
        _wakeSink = null;
        if (_open && !_recording) CloseNow();
    }

    private string? Open(IntPtr window)
    {
        var (deviceId, deviceName) = ChooseDevice();
        DeviceName = deviceName;
        _preRollEnd = 0;
        _preRollFull = false;
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 1,
            nSamplesPerSec = (uint)_sampleRate,
            nAvgBytesPerSec = (uint)(_sampleRate * 2),
            nBlockAlign = 2,
            wBitsPerSample = 16,
            cbSize = 0,
        };
        var result = waveInOpen(out _handle, deviceId, ref format, window, IntPtr.Zero, CALLBACK_WINDOW);
        if (result != 0)
        {
            _handle = IntPtr.Zero;
            return $"\"{deviceName}\" couldn't be opened (waveIn error {result}). Is it plugged in and allowed in Windows privacy settings?";
        }

        for (var i = 0; i < BufferCount; i++)
        {
            Marshal.StructureToPtr(new WAVEHDR { lpData = _data[i], dwBufferLength = (uint)_bufferBytes }, _headers[i], false);
            waveInPrepareHeader(_handle, _headers[i], _headerSize);
            Queue(i);
        }
        result = waveInStart(_handle);
        if (result != 0)
        {
            Close();
            return $"the microphone didn't start (waveIn error {result}).";
        }
        _open = true;
        return null;
    }

    /// <summary>Handles MM_WIM_DATA. Returns the buffer's loudness, or null if the message isn't ours.</summary>
    public float? OnData(IntPtr device, IntPtr header)
    {
        if (!_open || device != _handle) return null;
        var index = Array.IndexOf(_headers, header);
        if (index < 0 || !_queued[index]) return null;
        const uint WhdrDone = 0x00000001;
        if ((Marshal.PtrToStructure<WAVEHDR>(header).dwFlags & WhdrDone) == 0) return null; // stale message
        var level = Consume(index);
        Queue(index);
        return level;
    }

    /// <summary>Stops the turn's recording and returns everything captured.</summary>
    public byte[] Stop()
    {
        if (!_recording) return [];
        if (_wakeSink is null)
        {
            CloseNow(); // collects the last partial buffer too
        }
        _recording = false;
        return _pcm.ToArray();
    }

    private void CloseNow()
    {
        if (!_open) return;
        waveInReset(_handle); // returns all queued buffers, marked done, with what they hold
        foreach (var index in Enumerable.Range(0, BufferCount).Where(i => _queued[i]).OrderBy(i => _queueOrder[i]))
            Consume(index);
        _open = false;
        Close();
    }

    private float Consume(int index)
    {
        _queued[index] = false;
        var header = Marshal.PtrToStructure<WAVEHDR>(_headers[index]);
        var count = (int)Math.Min(header.dwBytesRecorded, (uint)_bufferBytes);
        if (count == 0) return 0;
        Marshal.Copy(_data[index], _scratch, 0, count);
        _lastCount = count;
        var level = AudioLevel.Rms(_scratch.AsSpan(0, count));
        if (_recording)
        {
            _pcm.Write(_scratch, 0, count);
            Buffers++;
            if (level > Peak) Peak = level;
        }
        else
        {
            KeepPreRoll(_scratch.AsSpan(0, count));
            _wakeSink?.Invoke(_scratch.AsSpan(0, count));
        }
        return level;
    }

    private void KeepPreRoll(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            _preRoll[_preRollEnd++] = b;
            if (_preRollEnd < _preRoll.Length) continue;
            _preRollEnd = 0;
            _preRollFull = true;
        }
    }

    /// <summary>The last few seconds heard while waiting for "Jarvis" (up to two), oldest first.</summary>
    public byte[] RecentAudio(double seconds)
    {
        var all = new MemoryStream();
        if (_preRollFull) all.Write(_preRoll, _preRollEnd, _preRoll.Length - _preRollEnd);
        all.Write(_preRoll, 0, _preRollEnd);
        var bytes = all.ToArray();
        var want = Math.Min(bytes.Length, (int)(seconds * _sampleRate) * 2);
        return bytes[^want..];
    }

    /// <summary>The buffer that just arrived (valid until the next one), for the voice detector.</summary>
    public ReadOnlySpan<byte> LastBuffer => _scratch.AsSpan(0, _lastCount);

    /// <summary>The turn's audio so far (for live words on screen while the owner is still talking).</summary>
    public byte[] Snapshot() => _recording ? _pcm.ToArray() : [];

    private void Queue(int index)
    {
        if (waveInAddBuffer(_handle, _headers[index], _headerSize) == 0)
        {
            _queued[index] = true;
            _queueOrder[index] = ++_sequence;
        }
    }

    private void Close()
    {
        if (_handle == IntPtr.Zero) return;
        for (var i = 0; i < BufferCount; i++)
        {
            waveInUnprepareHeader(_handle, _headers[i], _headerSize);
            _queued[i] = false;
        }
        waveInClose(_handle);
        _handle = IntPtr.Zero;
    }

    public void Dispose()
    {
        _wakeSink = null;
        _recording = false;
        CloseNow();
        Close();
        for (var i = 0; i < BufferCount; i++)
        {
            Marshal.FreeHGlobal(_headers[i]);
            Marshal.FreeHGlobal(_data[i]);
        }
        _pcm.Dispose();
    }
}
