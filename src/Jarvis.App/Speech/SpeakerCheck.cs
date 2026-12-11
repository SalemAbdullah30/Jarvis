using System.Runtime.InteropServices;
using Jarvis.Core.Config;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Speech;
using static Jarvis.App.Speech.SherpaNative;

namespace Jarvis.App.Speech;

/// <summary>
/// "Your voice only": turns a stretch of audio into a voice embedding (wespeaker ResNet34, CPU,
/// about 26 MB) and compares it with the owner's voiceprint. The model loads on first use and is freed
/// while gaming. Nothing leaves the PC; the voiceprint is numbers, not a recording.
/// </summary>
internal sealed class SpeakerCheck : IDisposable
{
    private readonly VoiceOnlySettings _settings;
    private readonly string _model;
    private readonly string _nativeFolder;
    private readonly string _printFile;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IntPtr _extractor;

    public SpeakerCheck(VoiceOnlySettings settings, AppPaths paths, string nativeFolder, Action<string> log)
    {
        _settings = settings;
        _model = paths.Resolve(settings.Model);
        _nativeFolder = nativeFolder;
        _printFile = Path.Combine(paths.Data, "voiceprint.json");
        _log = log;
        Print = VoicePrint.Load(_printFile);
    }

    public VoicePrint Print { get; private set; }

    /// <summary>On, set up, and the owner has recorded his voice.</summary>
    public bool Active => _settings.Enabled && Print.Ready && MissingFiles() is null;

    public string? MissingFiles() =>
        !File.Exists(_model) ? $"{_model} is missing. Run Setup JARVIS.cmd again: it adds only what's missing." : SherpaNative.Prepare(_nativeFolder);

    /// <summary>The embedding of 16-bit mono audio, or null (too short, model missing).</summary>
    public async Task<float[]?> EmbedAsync(byte[] pcm16, int sampleRate)
    {
        if (pcm16.Length < sampleRate * 2 * 0.6) return null; // under 0.6 s says too little
        if (MissingFiles() is { } missing)
        {
            _log($"Voice check: {missing}");
            return null;
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Embed(pcm16, sampleRate)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private unsafe float[]? Embed(byte[] pcm16, int sampleRate)
    {
        if (_extractor == IntPtr.Zero)
        {
            using var s = new Utf8Strings();
            var config = new SpeakerEmbeddingConfig { Model = s[_model], NumThreads = 1, Provider = s["cpu"] };
            _extractor = SherpaOnnxCreateSpeakerEmbeddingExtractor(ref config);
            if (_extractor == IntPtr.Zero) { _log("Voice check: the voice model didn't load."); return null; }
        }
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        var stream = SherpaOnnxSpeakerEmbeddingExtractorCreateStream(_extractor);
        if (stream == IntPtr.Zero) return null;
        try
        {
            fixed (float* p = samples) SherpaOnnxOnlineStreamAcceptWaveform(stream, sampleRate, p, samples.Length);
            SherpaOnnxOnlineStreamInputFinished(stream);
            if (SherpaOnnxSpeakerEmbeddingExtractorIsReady(_extractor, stream) == 0) return null;
            var dim = SherpaOnnxSpeakerEmbeddingExtractorDim(_extractor);
            var vector = SherpaOnnxSpeakerEmbeddingExtractorComputeEmbedding(_extractor, stream);
            if (vector == IntPtr.Zero || dim <= 0) return null;
            var result = new float[dim];
            Marshal.Copy(vector, result, 0, dim);
            SherpaOnnxSpeakerEmbeddingExtractorDestroyEmbedding(vector);
            return result;
        }
        finally
        {
            SherpaOnnxDestroyOnlineStream(stream);
        }
    }

    /// <summary>Is this the owner? (true when "your voice only" isn't set up, so nothing is blocked by accident). Also the score, for the log.</summary>
    public async Task<(bool Salem, double Score)> CheckAsync(byte[] pcm16, int sampleRate)
    {
        if (!Active) return (true, 1);
        var embedding = await EmbedAsync(pcm16, sampleRate).ConfigureAwait(false);
        if (embedding is null) return (true, 1); // too short to judge: don't block
        var score = Print.Similarity(embedding);
        return (score >= _settings.Threshold, score);
    }

    /// <summary>Adds a recording of the owner to the voiceprint. Returns how many samples it has.</summary>
    public async Task<(int Samples, string? Problem)> EnrollAsync(byte[] pcm16, int sampleRate)
    {
        var embedding = await EmbedAsync(pcm16, sampleRate).ConfigureAwait(false);
        if (embedding is null) return (Print.Samples, MissingFiles() ?? "That was too short or too quiet to learn from.");
        Print.Add(embedding, DateTime.UtcNow);
        Print.Save(_printFile);
        return (Print.Samples, null);
    }

    public void Reset()
    {
        Print = new VoicePrint();
        try { File.Delete(_printFile); } catch (IOException) { }
    }

    public void Unload()
    {
        if (!_gate.Wait(0)) return;
        try
        {
            if (_extractor != IntPtr.Zero) SherpaOnnxDestroySpeakerEmbeddingExtractor(_extractor);
            _extractor = IntPtr.Zero;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => Unload();
}
