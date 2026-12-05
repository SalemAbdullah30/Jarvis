using Jarvis.Core.Config;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Speech;

namespace Jarvis.App.Speech;

/// <summary>
/// JARVIS's voice. Kokoro (the Fable voice) makes the reply one sentence at a time and the first
/// sentence plays while the rest is still being made; Piper is the fallback if Kokoro is missing
/// or fails. Talking (push-to-talk or "Jarvis") stops him mid-sentence.
/// </summary>
internal sealed class VoiceOut : IDisposable
{
    private readonly VoiceSettings _settings;
    private readonly AppPaths _paths;
    private readonly Action<string> _log;
    private readonly KokoroEngine _kokoro;
    private readonly PiperVoice _piper;
    private readonly WavePlayer _player = new();
    private readonly HashSet<string> _reportedUnknown = new(StringComparer.Ordinal);
    private CancellationTokenSource? _current;
    private volatile bool _making;
    private readonly Random _random = new();
    private short[]? _breath;
    private int _breathRate;

    public VoiceOut(VoiceSettings settings, AppPaths paths, Action<string> log)
    {
        _settings = settings;
        _paths = paths;
        _log = log;
        _kokoro = new KokoroEngine(paths.Resolve(settings.KokoroFolder), paths.Resolve(settings.NativeFolder),
            Path.Combine(paths.Root, "config", "kokoro-words.txt"), log, Path.Combine(paths.Data, "kokoro-auto.txt"));
        _piper = new PiperVoice(settings, paths, log);
    }

    private bool WantsKokoro => _settings.Engine == "kokoro";

    /// <summary>What the HUD shows, e.g. "Fable (British man)" or the Piper voice's name.</summary>
    public string? VoiceName =>
        !_settings.Enabled ? null
        : WantsKokoro && _kokoro.MissingFiles() is null ? KokoroVoices.Label(_settings.KokoroVoice)
        : _piper.VoiceName;

    /// <summary>The setting the HUD's voice list should show as chosen.</summary>
    public string CurrentListName => WantsKokoro ? KokoroVoices.ListName(_settings.KokoroVoice) : _piper.VoiceName ?? "";

    public bool IsSpeaking => _making || _player.IsPlaying;

    /// <summary>0..1 loudness right now, for the eyes.</summary>
    public float Level => _player.Level;

    public string StartupReport()
    {
        if (!_settings.Enabled) return "Voice off (voice.enabled is false). Replies show as text only.";
        if (WantsKokoro)
        {
            if (_kokoro.MissingFiles() is not { } missing) return $"Voice ready: Kokoro {KokoroVoices.Label(_settings.KokoroVoice)} (loads on first reply).";
            return _piper.MissingFiles() is null
                ? $"Kokoro voice not ready: {missing} Using Piper ({_piper.VoiceName}) for now."
                : $"Voice not ready: {missing}";
        }
        return _piper.MissingFiles() is { } noPiper ? $"Voice not ready: {noPiper} Replies will show as text only." : $"Voice ready: {_piper.VoiceName} (Piper).";
    }

    /// <summary>Every voice the HUD can offer: Kokoro voices as "kokoro:bm_fable", Piper voices by file name.</summary>
    public IReadOnlyList<string> AvailableVoices()
    {
        var list = new List<string>();
        if (_kokoro.MissingFiles() is null) list.AddRange(KokoroVoices.Names.Select(KokoroVoices.ListName));
        list.AddRange(_piper.AvailableVoices(_paths));
        return list;
    }

    /// <summary>Starts speaking (replacing anything he was saying). Returns at once.</summary>
    public void Speak(string text, string? voiceOverride = null)
    {
        text = Jarvis.Core.Config.Owner.Fill(text);
        if (!_settings.Enabled && voiceOverride is null) return;
        Stop();
        var cancel = _current = new CancellationTokenSource();
        _making = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await SpeakAsync(text, voiceOverride, cancel.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log($"Voice: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                if (_current == cancel) _making = false;
            }
        });
    }

    public void Stop()
    {
        _current?.Cancel();
        _current = null;
        _making = false;
        _player.Stop();
    }

    /// <summary>The breath recording (data\breath.wav), read once per voice rate. Null when there isn't one, so no breath is played.</summary>
    private short[]? BreathFor(int rate)
    {
        if (_breathRate == rate) return _breath;
        _breathRate = rate;
        _breath = null;
        var path = _paths.Resolve(_settings.Human.BreathFile);
        if (!File.Exists(path)) return null;
        try
        {
            _breath = SpeechSound.LoadWav(File.ReadAllBytes(path), rate);
            if (_breath is null) _log($"Voice: {_settings.Human.BreathFile} isn't a usable 16-bit WAV, so no breaths.");
            else _log($"Voice: breath recording loaded ({_breath.Length / (double)rate:0.00} s).");
        }
        catch (IOException ex)
        {
            _log($"Voice: couldn't read the breath recording: {ex.Message}");
        }
        return _breath;
    }

    private async Task SpeakAsync(string text, string? voiceOverride, CancellationToken ct)
    {
        var spoken = SpokenText.Prepare(text);
        if (spoken.Length == 0) return;
        var useKokoro = voiceOverride is not null ? KokoroVoices.IsListName(voiceOverride) : WantsKokoro;
        if (useKokoro && _kokoro.MissingFiles() is null)
        {
            var name = voiceOverride ?? _settings.KokoroVoice;
            if (!KokoroVoices.TryGetId(name, out var speaker)) KokoroVoices.TryGetId("bm_fable", out speaker);
            var spokeAny = false;
            // Phrases with short pauses and the odd breath between them, so it sounds spoken, not read out.
            foreach (var beat in HumanDelivery.Plan(SpeechChunks.Split(spoken), _settings.Human, _random))
            {
                ct.ThrowIfCancellationRequested();
                if (beat.Kind != BeatKind.Speech)
                {
                    var rate = _kokoro.SampleRate;
                    var gap = beat.Kind == BeatKind.Breath ? BreathFor(rate) : SpeechSound.Silence(beat.Ms, rate);
                    if (gap is not null && !_player.Enqueue(gap, rate)) { _log($"Voice: {_player.LastProblem}"); return; }
                    continue;
                }
                var started = DateTime.UtcNow;
                var (samples, problem, unknown) = await _kokoro.SynthesizeAsync(beat.Text!, speaker, _settings.Speed, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                ReportUnknown(unknown);
                if (samples is null)
                {
                    _log($"Voice (Kokoro): {problem}");
                    if (!spokeAny) break; // fall back to Piper for the whole reply
                    return;
                }
                if (!spokeAny) _log($"Voice: first sentence ready in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms (Kokoro).");
                SpeechSound.Ease(samples, _kokoro.SampleRate);
                if (!_player.Enqueue(samples, _kokoro.SampleRate)) { _log($"Voice: {_player.LastProblem}"); return; }
                spokeAny = true;
            }
            if (spokeAny) return;
        }

        var model = voiceOverride is not null && !KokoroVoices.IsListName(voiceOverride) ? _paths.Resolve($@"models\piper\{voiceOverride}.onnx") : null;
        var (file, piperProblem) = await _piper.SynthesizeAsync(spoken, ct, model).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (file is null)
        {
            if (piperProblem is not null) _log($"Voice: {piperProblem}");
            return;
        }
        if (PiperVoice.ReadPcm(file) is { } pcm)
        {
            if (!_player.Enqueue(pcm.Samples, pcm.Rate)) _log($"Voice: {_player.LastProblem}");
        }
        else
        {
            PiperVoice.Play(file);
        }
    }

    private void ReportUnknown(IReadOnlyList<string> words)
    {
        var fresh = words.Where(_reportedUnknown.Add).ToList();
        if (fresh.Count > 0)
        {
            _log($"Voice: Kokoro can't say {string.Join(", ", fresh.Select(w => $"\"{w}\""))} yet (skipped). Plurals of words it knows are learned automatically; others can go in config\\kokoro-words.txt.");
            _kokoro.LearnForms(fresh);
        }
    }

    /// <summary>Loads the Kokoro voice in the background if it has gone cold, so the first reply isn't 1.5 s late.</summary>
    public void Warm()
    {
        if (!_settings.Enabled || !WantsKokoro || _kokoro.IsLoaded || _kokoro.MissingFiles() is not null) return;
        _ = Task.Run(_kokoro.WarmAsync);
    }

    /// <summary>Frees the Kokoro model when it isn't needed: during games (after speaking) or when unused for a while.</summary>
    public void Maintain(bool lean, TimeSpan keepWarm)
    {
        if (!_kokoro.IsLoaded || IsSpeaking) return;
        if (lean) { if (DateTime.UtcNow - _kokoro.LastUsed > Jarvis.Core.Speech.SidecarPolicy.GamingGrace) _kokoro.Unload("game running or standby"); }
        else if (DateTime.UtcNow - _kokoro.LastUsed > keepWarm) _kokoro.Unload("not used for a while");
    }

    public void Dispose()
    {
        Stop();
        _player.Dispose();
        _kokoro.Dispose();
    }
}
