using static Jarvis.App.Speech.SherpaNative;

namespace Jarvis.App.Speech;

/// <summary>
/// Silero voice activity detection (sherpa-onnx, about 2 MB, CPU, a millisecond per buffer). It tells
/// speech from fan noise, game sound and keyboard clicks far better than loudness does, so a turn ends
/// when the owner stops talking, not when the room gets quiet, and quiet speech still counts. Audio is
/// judged and dropped; nothing is kept.
/// </summary>
internal sealed class SileroVad : IDisposable
{
    private IntPtr _vad;
    private float[] _samples = new float[1600];

    private SileroVad(IntPtr vad) => _vad = vad;

    /// <summary>Loads the model, or returns null with the reason in <paramref name="problem"/>.</summary>
    public static SileroVad? Create(string model, string nativeFolder, int sampleRate, out string? problem)
    {
        problem = null;
        if (sampleRate != 16000) { problem = "it needs the mic at 16000 Hz"; return null; }
        if (!File.Exists(model)) { problem = $"{model} is missing ({(OperatingSystem.IsWindows() ? "Setup JARVIS.cmd" : "the installer")} adds it)"; return null; }
        if (SherpaNative.Prepare(nativeFolder) is { } missing) { problem = missing; return null; }
        try
        {
            using var s = new Utf8Strings();
            var config = new VadModelConfig
            {
                Silero = new SileroVadConfig
                {
                    Model = s[model],
                    Threshold = 0.5f,
                    MinSilenceDuration = 0.3f,
                    MinSpeechDuration = 0.2f,
                    WindowSize = 512,
                    MaxSpeechDuration = 30f,
                },
                SampleRate = 16000,
                NumThreads = 1,
                Provider = s["cpu"],
            };
            var vad = SherpaOnnxCreateVoiceActivityDetector(ref config, 30f);
            if (vad == IntPtr.Zero) { problem = "the model didn't load"; return null; }
            return new SileroVad(vad);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            problem = $"sherpa-onnx couldn't load ({ex.Message})";
            return null;
        }
    }

    /// <summary>Takes 16-bit mono audio; true while he's talking.</summary>
    public unsafe bool Feed(ReadOnlySpan<byte> pcm16)
    {
        if (_vad == IntPtr.Zero) return false;
        var n = pcm16.Length / 2;
        if (_samples.Length < n) _samples = new float[n];
        for (var i = 0; i < n; i++) _samples[i] = (short)(pcm16[2 * i] | (pcm16[2 * i + 1] << 8)) / 32768f;
        fixed (float* p = _samples) SherpaOnnxVoiceActivityDetectorAcceptWaveform(_vad, p, n);
        while (SherpaOnnxVoiceActivityDetectorEmpty(_vad) == 0) SherpaOnnxVoiceActivityDetectorPop(_vad); // finished segments aren't needed
        return SherpaOnnxVoiceActivityDetectorDetected(_vad) != 0;
    }

    /// <summary>A fresh start for a new turn.</summary>
    public void Reset()
    {
        if (_vad != IntPtr.Zero) SherpaOnnxVoiceActivityDetectorReset(_vad);
    }

    public void Dispose()
    {
        if (_vad != IntPtr.Zero) SherpaOnnxDestroyVoiceActivityDetector(_vad);
        _vad = IntPtr.Zero;
    }
}
