using System.Diagnostics;
using System.Runtime.InteropServices;
using Jarvis.Core.Speech;
using static Jarvis.App.Speech.SherpaNative;

namespace Jarvis.App.Speech;

/// <summary>
/// The Kokoro voice (bm_fable by default), run in-process through sherpa-onnx so it stays loaded
/// between replies and each sentence takes a fraction of a second. Unloaded when JARVIS is idle for
/// a while or a game starts. One sentence at a time (the engine isn't shared between threads).
/// </summary>
internal sealed class KokoroEngine : IDisposable
{
    private readonly string _folder;
    private readonly string _nativeFolder;
    private readonly string _extraLexicon;
    private readonly string _autoLexicon;
    private int _learning;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IntPtr _tts;
    private HashSet<string>? _words;
    private DateTime _lastUsed = DateTime.MinValue;
    // Short replies repeat a lot ("Minimized Steam.", "Scrolled down."): keep the last ones ready to play.
    private readonly Dictionary<string, short[]> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _cacheOrder = new();

    public KokoroEngine(string folder, string nativeFolder, string extraLexicon, Action<string> log, string? autoLexicon = null)
    {
        _folder = folder;
        _nativeFolder = nativeFolder;
        _extraLexicon = extraLexicon;
        _autoLexicon = autoLexicon ?? Path.Combine(Path.GetDirectoryName(extraLexicon) ?? ".", "kokoro-auto.txt");
        _log = log;
    }

    public bool IsLoaded => _tts != IntPtr.Zero;
    public int SampleRate { get; private set; } = 24000;
    public DateTime LastUsed => _lastUsed;

    /// <summary>The full-precision model sounds clearer; the small int8 one is the fallback.</summary>
    private string ModelFile => File.Exists(Path.Combine(_folder, "model.onnx")) ? Path.Combine(_folder, "model.onnx") : Path.Combine(_folder, "model.int8.onnx");
    public bool FullModel => ModelFile.EndsWith("model.onnx", StringComparison.OrdinalIgnoreCase) && !ModelFile.EndsWith(".int8.onnx", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<string> Lexicons()
    {
        yield return Path.Combine(_folder, "lexicon-gb-en.txt");
        var us = Path.Combine(_folder, "lexicon-us-extra.txt"); // words the British list lacks
        if (File.Exists(us)) yield return us;
        if (File.Exists(_extraLexicon)) yield return _extraLexicon; // Jarvis, Ollama, …
        if (File.Exists(_autoLexicon)) yield return _autoLexicon; // forms JARVIS worked out himself ("apps" from "app")
    }

    /// <summary>
    /// Words the voice skipped because its lists lack that form ("apps", "mentions") although they have the
    /// base word ("app", "mention"): writes the missing forms to data\kokoro-auto.txt with the right ending
    /// sound, then reloads the voice when it's free, so they're said from then on.
    /// </summary>
    public void LearnForms(IReadOnlyCollection<string> unknown)
    {
        if (unknown.Count == 0 || Interlocked.Exchange(ref _learning, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var lines = new List<string>();
                foreach (var word in unknown.Select(w => w.ToLowerInvariant()).Distinct())
                    if (KokoroForms.Derive(word, Phonemes) is { } phonemes) lines.Add($"{word} {phonemes}");
                if (lines.Count == 0) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_autoLexicon)!);
                await File.AppendAllLinesAsync(_autoLexicon, lines).ConfigureAwait(false);
                _log($"Voice: learned to say {string.Join(", ", lines.Select(l => $"\"{l[..l.IndexOf(' ')]}\""))}; reloading the voice.");
                for (var i = 0; i < 30 && IsLoaded; i++)
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    Unload("learned new words");
                }
                await WarmAsync().ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                _log($"Voice: couldn't save new words ({ex.Message}).");
            }
            finally
            {
                Interlocked.Exchange(ref _learning, 0);
            }
        });
    }

    /// <summary>A word's sounds as the lexicon files have them (the first match), or null.</summary>
    private string? Phonemes(string word)
    {
        var prefix = word + " ";
        foreach (var file in Lexicons())
            foreach (var line in File.ReadLines(file))
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return line[prefix.Length..].Trim();
        return null;
    }

    public string? MissingFiles()
    {
        if (!File.Exists(ModelFile)) return $"{ModelFile} is missing. Run Setup JARVIS.cmd again: it adds only what's missing.";
        foreach (var name in new[] { "voices.bin", "tokens.txt", "lexicon-gb-en.txt" })
            if (!File.Exists(Path.Combine(_folder, name))) return $"{Path.Combine(_folder, name)} is missing. Run Setup JARVIS.cmd again: it adds only what's missing.";
        return SherpaNative.Prepare(_nativeFolder);
    }

    /// <summary>Makes one piece of speech. Returns 16-bit samples, or null with a reason.</summary>
    /// <summary>Loads the voice now (in the background) instead of on the first reply.</summary>
    public async Task WarmAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_tts == IntPtr.Zero) Load();
            _lastUsed = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(short[]? Samples, string? Problem, IReadOnlyList<string> Unknown)> SynthesizeAsync(string text, int speaker, double speed, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tts == IntPtr.Zero && Load() is { } problem) return (null, problem, []);
            var words = _words!;
            var prepared = KokoroText.Prepare(text, w => words.Contains(w));
            if (prepared.Text.Length == 0) return ([], null, prepared.Unknown);
            ct.ThrowIfCancellationRequested();
            var key = $"{speaker}|{speed:0.00}|{prepared.Text}";
            _lastUsed = DateTime.UtcNow;
            if (_cache.TryGetValue(key, out var cached)) return (cached, null, prepared.Unknown);
            var samples = await Task.Run(() => Generate(prepared.Text, speaker, speed), ct).ConfigureAwait(false);
            if (samples is not null && prepared.Text.Length <= 80)
            {
                _cache[key] = samples;
                _cacheOrder.Enqueue(key);
                while (_cacheOrder.Count > 60) _cache.Remove(_cacheOrder.Dequeue());
            }
            return samples is null ? (null, "the Kokoro voice made no sound.", prepared.Unknown) : (samples, null, prepared.Unknown);
        }
        finally
        {
            _gate.Release();
        }
    }

    private short[]? Generate(string text, int speaker, double speed)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            var config = new GenerationConfig { SilenceScale = 0.2f, Speed = (float)Math.Clamp(speed, 0.5, 2.0), Sid = speaker };
            var audio = SherpaOnnxOfflineTtsGenerateWithConfig(_tts, utf8, ref config, IntPtr.Zero, IntPtr.Zero);
            if (audio == IntPtr.Zero) return null;
            try
            {
                var info = Marshal.PtrToStructure<GeneratedAudio>(audio);
                if (info.N <= 0 || info.Samples == IntPtr.Zero) return null;
                var floats = new float[info.N];
                Marshal.Copy(info.Samples, floats, 0, info.N);
                SampleRate = info.SampleRate > 0 ? info.SampleRate : SampleRate;
                var pcm = new short[floats.Length];
                for (var i = 0; i < floats.Length; i++) pcm[i] = (short)Math.Clamp(floats[i] * 32767f, -32768f, 32767f);
                return pcm;
            }
            finally
            {
                SherpaOnnxDestroyOfflineTtsGeneratedAudio(audio);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    private string? Load()
    {
        if (MissingFiles() is { } missing) return missing;
        var watch = Stopwatch.StartNew();
        try
        {
            using var s = new Utf8Strings();
            var config = new TtsConfig
            {
                Model = new TtsModelConfig
                {
                    NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
                    Provider = s["cpu"],
                    Kokoro = new KokoroConfig
                    {
                        Model = s[ModelFile],
                        Voices = s[Path.Combine(_folder, "voices.bin")],
                        Tokens = s[Path.Combine(_folder, "tokens.txt")],
                        Lexicon = s[string.Join(",", Lexicons())],
                        LengthScale = 1.0f,
                    },
                },
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            _tts = SherpaOnnxCreateOfflineTts(ref config);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return $"sherpa-onnx couldn't load ({ex.Message}). Is the Microsoft Visual C++ 2015-2022 runtime installed?";
        }
        if (_tts == IntPtr.Zero) return "sherpa-onnx couldn't open the Kokoro model (see its files in models\\kokoro).";
        SampleRate = SherpaOnnxOfflineTtsSampleRate(_tts);
        _words = LoadWords();
        _log($"Kokoro voice loaded in {watch.ElapsedMilliseconds} ms ({_words.Count:N0} words it can say, {SampleRate} Hz).");
        return null;
    }

    /// <summary>The words Kokoro can pronounce: the first column of each lexicon file.</summary>
    private HashSet<string> LoadWords()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Lexicons())
        {
            foreach (var line in File.ReadLines(file))
            {
                var space = line.IndexOfAny([' ', '\t']);
                if (space > 0) words.Add(line[..space].ToLowerInvariant());
            }
        }
        return words;
    }

    /// <summary>Frees the model's memory (about 300 MB). It reloads by itself next time.</summary>
    public void Unload(string why)
    {
        if (!_gate.Wait(0)) return; // speaking right now; try again later
        try
        {
            if (_tts == IntPtr.Zero) return;
            SherpaOnnxDestroyOfflineTts(_tts);
            _tts = IntPtr.Zero;
            _words = null;
            _cache.Clear();
            _cacheOrder.Clear();
            _log($"Kokoro voice unloaded ({why}).");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => Unload("JARVIS closing");
}
