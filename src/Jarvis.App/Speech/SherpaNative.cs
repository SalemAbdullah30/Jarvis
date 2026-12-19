using System.Reflection;
using System.Runtime.InteropServices;

namespace Jarvis.App.Speech;

/// <summary>
/// sherpa-onnx's C API (v2.0.3, tools\sherpa\sherpa-onnx-c-api.dll): the Kokoro voice and the
/// "Jarvis" keyword spotter. Everything runs on this PC's CPU. The structs mirror c-api.h field by
/// field (x64: pointers 8 bytes, int32/float 4), checked against the header's own sizes.
/// </summary>
internal static partial class SherpaNative
{
    public const string Dll = "sherpa-onnx-c-api";
    private static string? _folder;
    private static bool _resolverSet;

    /// <summary>Windows' own reason the DLL didn't load the last time, if it didn't.</summary>
    public static string? LoadError { get; private set; }

    /// <summary>
    /// What to tell him when sherpa-onnx (the voice and the wake word) can't load: Smart App Control blocking it, the
    /// Visual C++ runtime missing, or Windows' own words.
    /// </summary>
    public static string Why(Exception ex)
    {
        var reason = LoadError ?? ex.Message;
        if (!OperatingSystem.IsWindows()) return $"sherpa-onnx couldn't load ({reason}).";
        if (reason.Contains("Application Control", StringComparison.OrdinalIgnoreCase) || reason.Contains("blocked", StringComparison.OrdinalIgnoreCase))
            return "Windows blocked sherpa-onnx (Smart App Control). Turn Smart App Control off in Windows Security, App & browser control, then restart JARVIS.";
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!File.Exists(Path.Combine(system, "msvcp140.dll")) || !File.Exists(Path.Combine(system, "vcruntime140_1.dll")))
            return "the Microsoft Visual C++ runtime is missing. Run Setup JARVIS.cmd again (it installs it), or get it from https://aka.ms/vs/17/release/vc_redist.x64.exe, then restart JARVIS.";
        return $"sherpa-onnx couldn't load ({reason}).";
    }

    /// <summary>How to add a missing file: Setup JARVIS.cmd on Windows, the installer on the home server.</summary>
    public static string Rerun => OperatingSystem.IsWindows() ? "Run Setup JARVIS.cmd again: it adds only what's missing."
        : "Run the installer again: it adds only what's missing.";

    /// <summary>The library files: sherpa-onnx-c-api.dll and onnxruntime.dll on Windows, lib….so on Linux (the home server).</summary>
    private static string LibFile => OperatingSystem.IsWindows() ? Dll + ".dll" : "lib" + Dll + ".so";
    private static string RuntimeFile => OperatingSystem.IsWindows() ? "onnxruntime.dll" : "libonnxruntime.so";

    /// <summary>Points the loader at tools\sherpa. Returns null when the DLLs are there, or a reason.</summary>
    public static string? Prepare(string folder)
    {
        var dll = Path.Combine(folder, LibFile);
        if (!File.Exists(dll))
            return $"{dll} is missing. {Rerun}";
        if (!File.Exists(Path.Combine(folder, RuntimeFile))) return $"{RuntimeFile} is missing from {folder}.";
        lock (typeof(SherpaNative))
        {
            _folder = folder;
            if (_resolverSet) return null;
            _resolverSet = true;
            NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) =>
            {
                if (name != Dll || _folder is null) return IntPtr.Zero;
                // onnxruntime.dll first, by full path, so sherpa's DLL finds it already loaded.
                NativeLibrary.TryLoad(Path.Combine(_folder, RuntimeFile), out _);
                if (NativeLibrary.TryLoad(Path.Combine(_folder, LibFile), out var handle)) return handle;
                // Why it didn't load, in Windows' words (11 Dec: on friends' PCs it was only "unable to load DLL").
                try { NativeLibrary.Free(NativeLibrary.Load(Path.Combine(_folder, LibFile))); }
                catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException) { LoadError = ex.Message; }
                return IntPtr.Zero;
            });
        }
        return null;
    }

    // ------------------------------------------------------------ text to speech (Kokoro)

    [StructLayout(LayoutKind.Sequential)]
    public struct VitsConfig { public IntPtr Model, Lexicon, Tokens, DataDir; public float NoiseScale, NoiseScaleW, LengthScale; public IntPtr DictDir; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MatchaConfig { public IntPtr AcousticModel, Vocoder, Lexicon, Tokens, DataDir; public float NoiseScale, LengthScale; public IntPtr DictDir; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KokoroConfig { public IntPtr Model, Voices, Tokens, DataDir; public float LengthScale; public IntPtr DictDir, Lexicon, Lang; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KittenConfig { public IntPtr Model, Voices, Tokens, DataDir; public float LengthScale; public IntPtr Lexicon; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ZipvoiceConfig { public IntPtr Tokens, Encoder, Decoder, Vocoder, DataDir, Lexicon; public float FeatScale, TShift, TargetRms, GuidanceScale; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PocketConfig { public IntPtr LmFlow, LmMain, Encoder, Decoder, TextConditioner, VocabJson, TokenScoresJson; public int VoiceEmbeddingCacheCapacity; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SupertonicConfig { public IntPtr DurationPredictor, TextEncoder, VectorEstimator, Vocoder, TtsJson, UnicodeIndexer, VoiceStyle; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TtsModelConfig
    {
        public VitsConfig Vits;
        public int NumThreads;
        public int Debug;
        public IntPtr Provider;
        public MatchaConfig Matcha;
        public KokoroConfig Kokoro;
        public KittenConfig Kitten;
        public ZipvoiceConfig Zipvoice;
        public PocketConfig Pocket;
        public SupertonicConfig Supertonic;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TtsConfig { public TtsModelConfig Model; public IntPtr RuleFsts; public int MaxNumSentences; public IntPtr RuleFars; public float SilenceScale; }

    [StructLayout(LayoutKind.Sequential)]
    public struct GenerationConfig
    {
        public float SilenceScale;
        public float Speed;
        public int Sid;
        public IntPtr ReferenceAudio;
        public int ReferenceAudioLen;
        public int ReferenceSampleRate;
        public IntPtr ReferenceText;
        public int NumSteps;
        public IntPtr Extra;
        public IntPtr PhonemeCodepoints;
        public IntPtr PhonemeCodepointsLens;
        public int PhonemeCodepointsNumSentences;
        public IntPtr Tokens;
        public IntPtr TokensLens;
        public int TokensNumSentences;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GeneratedAudio { public IntPtr Samples; public int N; public int SampleRate; }

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxCreateOfflineTts(ref TtsConfig config);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyOfflineTts(IntPtr tts);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxOfflineTtsSampleRate(IntPtr tts);

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxOfflineTtsGenerateWithConfig(IntPtr tts, IntPtr text, ref GenerationConfig config, IntPtr callback, IntPtr arg);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyOfflineTtsGeneratedAudio(IntPtr audio);

    // ------------------------------------------------------------ keyword spotting ("Jarvis")

    [StructLayout(LayoutKind.Sequential)]
    public struct FeatureConfig { public int SampleRate; public int FeatureDim; }

    [StructLayout(LayoutKind.Sequential)]
    public struct OnlineTransducerConfig { public IntPtr Encoder, Decoder, Joiner; }

    [StructLayout(LayoutKind.Sequential)]
    public struct OnlineParaformerConfig { public IntPtr Encoder, Decoder; }

    [StructLayout(LayoutKind.Sequential)]
    public struct OnlineModelConfig
    {
        public OnlineTransducerConfig Transducer;
        public OnlineParaformerConfig Paraformer;
        public IntPtr Zipformer2CtcModel;
        public IntPtr Tokens;
        public int NumThreads;
        public IntPtr Provider;
        public int Debug;
        public IntPtr ModelType;
        public IntPtr ModelingUnit;
        public IntPtr BpeVocab;
        public IntPtr TokensBuf;
        public int TokensBufSize;
        public IntPtr NemoCtcModel;
        public IntPtr ToneCtcModel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeywordSpotterConfig
    {
        public FeatureConfig Feat;
        public OnlineModelConfig Model;
        public int MaxActivePaths;
        public int NumTrailingBlanks;
        public float KeywordsScore;
        public float KeywordsThreshold;
        public IntPtr KeywordsFile;
        public IntPtr KeywordsBuf;
        public int KeywordsBufSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeywordResult
    {
        public IntPtr Keyword;
        public IntPtr Tokens;
        public IntPtr TokensArr;
        public int Count;
        public IntPtr Timestamps;
        public float StartTime;
        public IntPtr Json;
    }

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxCreateKeywordSpotter(ref KeywordSpotterConfig config);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyKeywordSpotter(IntPtr spotter);

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxCreateKeywordStream(IntPtr spotter);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyOnlineStream(IntPtr stream);

    [LibraryImport(Dll)]
    public static unsafe partial void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr stream, int sampleRate, float* samples, int n);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxIsKeywordStreamReady(IntPtr spotter, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDecodeKeywordStream(IntPtr spotter, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxResetKeywordStream(IntPtr spotter, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxGetKeywordResult(IntPtr spotter, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyKeywordResult(IntPtr result);

    // ------------------------------------------------------------ speaker embeddings ("your voice only")

    [StructLayout(LayoutKind.Sequential)]
    public struct SpeakerEmbeddingConfig { public IntPtr Model; public int NumThreads; public int Debug; public IntPtr Provider; }

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxCreateSpeakerEmbeddingExtractor(ref SpeakerEmbeddingConfig config);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroySpeakerEmbeddingExtractor(IntPtr extractor);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxSpeakerEmbeddingExtractorDim(IntPtr extractor);

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxSpeakerEmbeddingExtractorCreateStream(IntPtr extractor);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxSpeakerEmbeddingExtractorIsReady(IntPtr extractor, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxSpeakerEmbeddingExtractorComputeEmbedding(IntPtr extractor, IntPtr stream);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxSpeakerEmbeddingExtractorDestroyEmbedding(IntPtr embedding);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxOnlineStreamInputFinished(IntPtr stream);

    // ------------------------------------------------------------ voice activity detection (Silero VAD)

    [StructLayout(LayoutKind.Sequential)]
    public struct SileroVadConfig { public IntPtr Model; public float Threshold, MinSilenceDuration, MinSpeechDuration; public int WindowSize; public float MaxSpeechDuration; }

    [StructLayout(LayoutKind.Sequential)]
    public struct VadModelConfig
    {
        public SileroVadConfig Silero;
        public int SampleRate;
        public int NumThreads;
        public IntPtr Provider;
        public int Debug;
        public SileroVadConfig TenVad; // same layout as SherpaOnnxTenVadModelConfig; left empty
    }

    [LibraryImport(Dll)]
    public static partial IntPtr SherpaOnnxCreateVoiceActivityDetector(ref VadModelConfig config, float bufferSizeInSeconds);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxDestroyVoiceActivityDetector(IntPtr vad);

    [LibraryImport(Dll)]
    public static unsafe partial void SherpaOnnxVoiceActivityDetectorAcceptWaveform(IntPtr vad, float* samples, int n);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxVoiceActivityDetectorEmpty(IntPtr vad);

    [LibraryImport(Dll)]
    public static partial int SherpaOnnxVoiceActivityDetectorDetected(IntPtr vad);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxVoiceActivityDetectorPop(IntPtr vad);

    [LibraryImport(Dll)]
    public static partial void SherpaOnnxVoiceActivityDetectorReset(IntPtr vad);

    /// <summary>UTF-8 strings that live until disposed (the C side only reads them during a call).</summary>
    public sealed class Utf8Strings : IDisposable
    {
        private readonly List<IntPtr> _owned = [];

        public IntPtr this[string? text]
        {
            get
            {
                if (text is null) return IntPtr.Zero;
                var p = Marshal.StringToCoTaskMemUTF8(text);
                _owned.Add(p);
                return p;
            }
        }

        public void Dispose()
        {
            foreach (var p in _owned) Marshal.FreeCoTaskMem(p);
            _owned.Clear();
        }
    }
}
