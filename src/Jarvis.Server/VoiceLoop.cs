using System.Threading.Channels;
using Jarvis.App.Speech;
using Jarvis.Core.Audio;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The room mic, always on. In "wake" mode only the wake word model listens until he says "Hey Jarvis"; from then on it's a conversation. The voice
/// detector cuts what's said into sentences, whisper turns each one into words, "your voice only" checks who said it, and the listen gate decides whether
/// it was said to JARVIS. Only sentences meant for him reach the brain. When echo is taken out of the microphone he also listens while he talks: the wake
/// word, or in a conversation just talking over him, stops him. Audio lives in memory for the length of one sentence and is never written to disk;
/// sentences that weren't for him are dropped without logging their words.
/// </summary>
internal sealed class VoiceLoop : IDisposable
{
    private const int ChunkMs = 100;
    /// <summary>Kept from before the wake word was recognised: "Hey Jarvis" itself and what ran on from it.</summary>
    private const int WakeChunks = 15;
    /// <summary>Talking over him: this many tenths of a second of speech in a row, at least this loud. A cough or a bit of echo doesn't cut him off.</summary>
    private const int InterruptChunks = 5;
    private const float InterruptLevel = 0.006f;
    private sealed record Sentence(byte[] Pcm, bool Open, bool Woke, bool OverHim);

    private readonly ServerConfig _config;
    private readonly ServerBrain _brain;
    private readonly RoomVoice _voice;
    private readonly RoomSpeaker _speaker;
    private readonly WhisperProcess _whisper;
    private readonly SpeakerCheck _voiceOnly;
    private readonly SileroVad? _vad;
    private readonly WakeWord? _wake; // on the sound as it came in: best from far away
    private readonly WakeWord? _wakeClean; // without his own voice and music: best while something plays
    private readonly AutoGain _cleanGain = new();
    private readonly AutoGain _plainGain = new();
    private readonly WakeGate _wakeGate;
    private readonly MicStream _mic;
    private readonly Channel<Sentence> _sentences = Channel.CreateBounded<Sentence>(new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Queue<byte[]> _preRoll = new();
    private readonly List<byte[]> _current = [];
    private readonly CancellationTokenSource _stop = new();
    private int _quietChunks;
    private int _speechChunks;
    private int _overHim; // tenths of a second he has been talking while JARVIS does
    private bool _isOpen, _isWoken, _isOver; // how the sentence being heard began
    private TaskCompletionSource<byte[]>? _capture;
    private List<byte[]>? _captured;
    private int _captureChunks;

    public VoiceLoop(ServerConfig config, ServerBrain brain, RoomVoice voice, RoomSpeaker speaker, SoundLink sound, WhisperProcess whisper, SpeakerCheck voiceOnly, string vadModel, string wakeFolder, string nativeFolder)
    {
        _config = config;
        _brain = brain;
        _voice = voice;
        _speaker = speaker;
        _whisper = whisper;
        _voiceOnly = voiceOnly;
        _vad = SileroVad.Create(vadModel, nativeFolder, MicStream.SampleRate, out var vadProblem);
        Log.Write(_vad is null ? $"Voice detector off ({vadProblem}); using loudness instead." : "Voice detector: Silero, on the CPU.");
        _wakeGate = new WakeGate(RoomAudio.WakeThreshold(config.Listen.WakeSensitivity));
        if (config.Listen.Mode == "wake")
        {
            _wake = WakeWord.Create(wakeFolder, nativeFolder, out var wakeProblem);
            if (_wake is not null) _wakeClean = WakeWord.Create(wakeFolder, nativeFolder, out _);
            WakeProblem = wakeProblem;
            Log.Write(_wake is null ? $"Wake word NOT working: {wakeProblem}." : "Wake word: openWakeWord's \"Hey Jarvis\", on the CPU.");
        }
        _mic = new MicStream(config.Listen, sound, OnAudio);
    }

    public bool MicRunning => _mic.Running;
    public bool EchoCancelled => _mic.EchoCancelled;
    public string MicName => _mic.Name;
    public string? MicProblem => _mic.Problem;
    public string? WakeProblem { get; }
    public bool WakeReady => _wake is not null;
    public DateTime? LastWake { get; private set; }
    /// <summary>How loud the room is now, 0 to 1. For the settings screens.</summary>
    public float Level { get; private set; }

    public void Start()
    {
        _mic.Start();
        _ = Task.Run(Understand);
    }

    /// <summary>Records the next few seconds from the room mic (for "jarvis enroll"), whatever is said.</summary>
    public Task<byte[]> CaptureAsync(TimeSpan length)
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_preRoll)
        {
            _captured = [];
            _captureChunks = (int)(length.TotalMilliseconds / ChunkMs);
            _capture = done;
        }
        return done.Task;
    }

    private void OnAudio(byte[] chunk, byte[] plain)
    {
        _cleanGain.Apply(chunk);
        _plainGain.Apply(plain);
        lock (_preRoll)
        {
            if (_capture is not null)
            {
                _captured!.Add(chunk);
                if (_captured.Count >= _captureChunks)
                {
                    _capture.TrySetResult([.. _captured.SelectMany(c => c)]);
                    _capture = null;
                    _captured = null;
                }
                return;
            }
        }
        var now = DateTime.UtcNow;
        Level = AudioLevel.Rms(chunk);
        // Without the echo canceller his own voice from the speaker would count as a request, so the mic is ignored while he talks.
        if (_brain.ListenMode == "off" || (!_mic.EchoCancelled && _speaker.RecentlySpoke(now)))
        {
            Reset();
            _preRoll.Clear();
            _wake?.Reset();
            _wakeClean?.Reset();
            return;
        }
        _preRoll.Enqueue(chunk);
        while (_preRoll.Count > WakeChunks) _preRoll.Dequeue();

        var talking = _speaker.Speaking;
        if (talking || _brain.Busy) _brain.StayOpen(); // his long answer doesn't use up the time to reply to it
        if (_wake is not null)
        {
            var called = false;
            var clean = _wakeClean?.Feed(chunk);
            var scores = _wake.Feed(plain);
            for (var i = 0; i < scores.Count; i++) called |= _wakeGate.Hear(clean?.Count > i ? Math.Max(scores[i], clean[i]) : scores[i]);
            if (called)
            {
                Called(now);
                return;
            }
        }
        var speech = _vad is not null ? _vad.Feed(chunk) : Level >= _config.Listen.SpeechThreshold;
        var open = _brain.Open;
        if (_current.Count == 0)
        {
            if (_brain.ListenMode == "wake" && !open) return; // only the wake word counts
            if (talking)
            {
                _overHim = speech && Level >= InterruptLevel && _config.Listen.Interrupt && open ? _overHim + 1 : 0;
                if (_overHim < InterruptChunks) return;
                Log.Write("Room mic: he's talking over the answer; stopping it.");
                _voice.Stop();
                Begin(_preRoll.TakeLast(InterruptChunks + 3), InterruptChunks, open, over: true);
                return;
            }
            _overHim = 0;
            if (speech) Begin(_preRoll.TakeLast(4), 1, open);
            return;
        }
        _current.Add(chunk);
        if (speech) { _speechChunks++; _quietChunks = 0; }
        else _quietChunks++;
        var ended = _quietChunks * ChunkMs >= _config.Listen.SilenceStopSeconds * 1000;
        var tooLong = _current.Count * ChunkMs >= _config.Listen.MaxSeconds * 1000;
        if (!ended && !tooLong) return;
        // After only "Hey Jarvis" there's nothing to understand: the tone has answered, and he waits for the request.
        if (_speechChunks * ChunkMs >= 400) _sentences.Writer.TryWrite(new([.. _current.SelectMany(c => c)], _isOpen, _isWoken, _isOver));
        Reset();
    }

    private void Begin(IEnumerable<byte[]> from, int speech, bool open, bool woken = false, bool over = false)
    {
        _current.Clear();
        _current.AddRange(from);
        (_speechChunks, _quietChunks, _overHim, _isOpen, _isWoken, _isOver) = (speech, 0, 0, open, woken, over);
    }

    /// <summary>"Hey Jarvis": whatever he was saying stops, a short tone, and a conversation is open.</summary>
    private void Called(DateTime now)
    {
        LastWake = DateTime.Now;
        Log.Write("Wake word heard; listening.");
        _voice.Stop();
        _vad?.Reset();
        _brain.Called();
        Begin(_preRoll, 0, open: true, woken: true);
    }

    private void Reset()
    {
        _current.Clear();
        (_speechChunks, _quietChunks, _overHim) = (0, 0, 0);
        _vad?.Reset();
    }

    private async Task Understand()
    {
        var before = Task.CompletedTask;
        await foreach (var sentence in _sentences.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
        {
            try
            {
                if (await UnderstandOne(sentence).ConfigureAwait(false) is not { } words) continue;
                // Not waited for: "stop" and a new question must reach him while he's thinking or talking. In order otherwise.
                var turn = before;
                before = Task.Run(async () =>
                {
                    if (!ServerBrain.EmergencyStop(RoomAudio.AfterWake(words.Text))) await turn.ConfigureAwait(false);
                    try { await _brain.HeardInRoomAsync(words.Text, words.Owner, _stop.Token, sentence.Open, sentence.Woke).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Log.Write($"Room mic: a request failed ({ex.GetType().Name}: {ex.Message})."); }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"Room mic: a sentence failed ({ex.GetType().Name}: {ex.Message}).");
            }
        }
    }

    private async Task<(string Text, bool? Owner)?> UnderstandOne(Sentence sentence)
    {
        if (await _whisper.EnsureReadyAsync(_stop.Token).ConfigureAwait(false) is { } problem)
        {
            Log.Write($"Room mic: can't understand speech: {problem}");
            return null;
        }
        var saying = _voice.Saying;
        var heard = await _whisper.Client.TranscribeAsync(WavFile.Build(sentence.Pcm, MicStream.SampleRate), _config.Speech.Vocabulary, _stop.Token).ConfigureAwait(false);
        if (!heard.Ok)
        {
            Log.Write($"Room mic: speech-to-text failed: {heard.Error}");
            return null;
        }
        var text = Jarvis.Core.Speech.Corrections.Apply(heard.Text, _config.Speech.Corrections);
        if (string.IsNullOrWhiteSpace(text) || IsNoise(text)) return null;
        if (sentence.OverHim && RoomAudio.OwnVoice(text, saying))
        {
            Log.Write("Room mic: that was his own voice coming back; ignored.");
            return null;
        }
        bool? owner = null;
        if (_voiceOnly.Active)
        {
            var (salem, score) = await _voiceOnly.CheckAsync(sentence.Pcm, MicStream.SampleRate).ConfigureAwait(false);
            owner = salem;
            if (!salem) Log.Write($"Room mic: a voice that isn't {_config.OwnerName}'s (match {score:0.00}); ignored.");
        }
        return (text, owner);
    }

    /// <summary>What whisper writes for non-speech: "[Music]", "(coughs)", "Thank you." from silence, and so on.</summary>
    internal static bool IsNoise(string text)
    {
        var t = text.Trim();
        if (t.Length < 2) return true;
        if ((t.StartsWith('[') && t.EndsWith(']')) || (t.StartsWith('(') && t.EndsWith(')')) || (t.StartsWith('*') && t.EndsWith('*'))) return true;
        return t.TrimEnd('.', '!').ToLowerInvariant() is "thank you" or "thanks for watching" or "you" or "bye";
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mic.Dispose();
        Thread.Sleep(50); // a piece of sound may still be on its way through the models
        _vad?.Dispose();
        _wake?.Dispose();
        _wakeClean?.Dispose();
    }
}
