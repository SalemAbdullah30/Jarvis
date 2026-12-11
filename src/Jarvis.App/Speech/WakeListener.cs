using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Jarvis.Core.Config;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Speech;
using static Jarvis.App.Speech.SherpaNative;

namespace Jarvis.App.Speech;

/// <summary>
/// Listens for "Jarvis" with a tiny on-device keyword spotter (sherpa-onnx, about 5 MB, CPU).
/// Audio is checked as it arrives and thrown away; nothing is saved or sent anywhere. Runs on its
/// own thread so the app never waits on it. Turned off while gaming.
/// </summary>
internal sealed class WakeListener : IDisposable
{
    private const string Encoder = "encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx";
    private const string Decoder = "decoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx";
    private const string Joiner = "joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx";

    private readonly WakeWordSettings _settings;
    private readonly string _folder;
    private readonly string _keywordsFile;
    private readonly string _nativeFolder;
    private readonly Action<string> _log;
    private readonly Action<string> _onWake;
    private BlockingCollection<float[]>? _audio;
    private Thread? _thread;
    private IntPtr _spotter;
    private IntPtr _stream;
    private int _sampleRate = 16000;

    public WakeListener(WakeWordSettings settings, AppPaths paths, string nativeFolder, Action<string> log, Action<string> onWake)
    {
        _settings = settings;
        _folder = paths.Resolve(settings.ModelFolder);
        _keywordsFile = paths.Resolve(settings.KeywordsFile);
        _nativeFolder = nativeFolder;
        _log = log;
        _onWake = onWake;
    }

    public bool Running => _thread is not null;

    public string? MissingFiles()
    {
        foreach (var name in new[] { Encoder, Decoder, Joiner, "tokens.txt" })
            if (!File.Exists(Path.Combine(_folder, name))) return $"{Path.Combine(_folder, name)} is missing. Run Setup JARVIS.cmd again: it adds only what's missing.";
        if (!File.Exists(_keywordsFile)) return $"{_keywordsFile} is missing.";
        return SherpaNative.Prepare(_nativeFolder);
    }

    /// <summary>Loads the spotter and starts its thread. Returns null, or a plain reason.</summary>
    public string? Start(int sampleRate)
    {
        if (Running) return null;
        if (MissingFiles() is { } missing) return missing;
        _sampleRate = sampleRate;
        var keywords = WakeWords.Keywords(File.ReadAllText(_keywordsFile));
        if (keywords.Length == 0) return $"{_keywordsFile} has no wake words in it.";
        try
        {
            using var s = new Utf8Strings();
            var keywordBytes = System.Text.Encoding.UTF8.GetByteCount(keywords);
            var config = new KeywordSpotterConfig
            {
                Feat = new FeatureConfig { SampleRate = 16000, FeatureDim = 80 },
                Model = new OnlineModelConfig
                {
                    Transducer = new OnlineTransducerConfig
                    {
                        Encoder = s[Path.Combine(_folder, Encoder)],
                        Decoder = s[Path.Combine(_folder, Decoder)],
                        Joiner = s[Path.Combine(_folder, Joiner)],
                    },
                    Tokens = s[Path.Combine(_folder, "tokens.txt")],
                    NumThreads = 1,
                    Provider = s["cpu"],
                },
                MaxActivePaths = 4,
                NumTrailingBlanks = 1,
                KeywordsScore = 1.0f,
                KeywordsThreshold = (float)_settings.Threshold,
                KeywordsBuf = s[keywords],
                KeywordsBufSize = keywordBytes,
            };
            _spotter = SherpaOnnxCreateKeywordSpotter(ref config);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return $"sherpa-onnx couldn't load ({ex.Message}). Is the Microsoft Visual C++ 2015-2022 runtime installed?";
        }
        if (_spotter == IntPtr.Zero) return "the wake word model didn't load (check models\\kws and config\\wake-words.txt).";
        _stream = SherpaOnnxCreateKeywordStream(_spotter);
        if (_stream == IntPtr.Zero)
        {
            SherpaOnnxDestroyKeywordSpotter(_spotter);
            _spotter = IntPtr.Zero;
            return "the wake word stream didn't start.";
        }
        _audio = new BlockingCollection<float[]>(boundedCapacity: 50);
        _thread = new Thread(Loop) { IsBackground = true, Name = "JARVIS wake word", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        return null;
    }

    /// <summary>Hands over 16-bit mono audio from the mic. Never blocks: if the spotter falls behind, audio is dropped.</summary>
    public void Feed(ReadOnlySpan<byte> pcm16)
    {
        var audio = _audio;
        if (audio is null || audio.IsAddingCompleted) return;
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm16.Slice(i * 2, 2)) / 32768f;
        try { audio.TryAdd(samples); } catch (InvalidOperationException) { }
    }

    private unsafe void Loop()
    {
        try
        {
            foreach (var samples in _audio!.GetConsumingEnumerable())
            {
                fixed (float* p = samples) SherpaOnnxOnlineStreamAcceptWaveform(_stream, _sampleRate, p, samples.Length);
                while (SherpaOnnxIsKeywordStreamReady(_spotter, _stream) != 0)
                {
                    SherpaOnnxDecodeKeywordStream(_spotter, _stream);
                    var result = SherpaOnnxGetKeywordResult(_spotter, _stream);
                    if (result == IntPtr.Zero) continue;
                    string? keyword;
                    try
                    {
                        var r = Marshal.PtrToStructure<KeywordResult>(result);
                        keyword = r.Keyword == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(r.Keyword);
                    }
                    finally
                    {
                        SherpaOnnxDestroyKeywordResult(result);
                    }
                    if (string.IsNullOrWhiteSpace(keyword)) continue;
                    SherpaOnnxResetKeywordStream(_spotter, _stream); // required after each hit
                    _onWake(keyword);
                }
            }
        }
        catch (Exception ex)
        {
            _log($"Wake word stopped: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Stop()
    {
        if (_thread is null) return;
        _audio!.CompleteAdding();
        _thread.Join(2000);
        _thread = null;
        _audio.Dispose();
        _audio = null;
        if (_stream != IntPtr.Zero) SherpaOnnxDestroyOnlineStream(_stream);
        if (_spotter != IntPtr.Zero) SherpaOnnxDestroyKeywordSpotter(_spotter);
        _stream = _spotter = IntPtr.Zero;
    }

    public void Dispose() => Stop();
}
