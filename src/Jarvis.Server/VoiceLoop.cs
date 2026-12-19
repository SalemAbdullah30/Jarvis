using System.Threading.Channels;
using Jarvis.App.Speech;
using Jarvis.Core.Audio;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The room mic, always on, no wake word: the voice detector cuts what's said into sentences, whisper turns each
/// one into words, "your voice only" checks who said it, and the listen gate decides whether it was said to JARVIS.
/// Only sentences meant for him reach the brain. Audio lives in memory for the length of one sentence and is never
/// written to disk; sentences that weren't for him are dropped without logging their words.
/// </summary>
internal sealed class VoiceLoop : IDisposable
{
    private const int ChunkMs = 100;
    private readonly ServerConfig _config;
    private readonly ServerBrain _brain;
    private readonly RoomSpeaker _speaker;
    private readonly WhisperProcess _whisper;
    private readonly SpeakerCheck _voiceOnly;
    private readonly SileroVad? _vad;
    private readonly MicStream _mic;
    private readonly Channel<byte[]> _sentences = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Queue<byte[]> _preRoll = new();
    private readonly List<byte[]> _current = [];
    private readonly CancellationTokenSource _stop = new();
    private int _quietChunks;
    private int _speechChunks;
    private TaskCompletionSource<byte[]>? _capture;
    private List<byte[]>? _captured;
    private int _captureChunks;

    public VoiceLoop(ServerConfig config, ServerBrain brain, RoomSpeaker speaker, WhisperProcess whisper, SpeakerCheck voiceOnly, string vadModel, string nativeFolder)
    {
        _config = config;
        _brain = brain;
        _speaker = speaker;
        _whisper = whisper;
        _voiceOnly = voiceOnly;
        _vad = SileroVad.Create(vadModel, nativeFolder, MicStream.SampleRate, out var vadProblem);
        Log.Write(_vad is null ? $"Voice detector off ({vadProblem}); using loudness instead." : "Voice detector: Silero, on the CPU.");
        _mic = new MicStream(config.Listen.Microphone, OnAudio);
    }

    public bool MicRunning => _mic.Running;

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

    private void OnAudio(byte[] chunk)
    {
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
        // His own voice from the speaker isn't a request (no echo cancelling yet: the mic is ignored while he talks).
        if (_brain.ListenMode == "off" || _speaker.RecentlySpoke(DateTime.UtcNow))
        {
            Reset();
            return;
        }
        var speech = _vad is not null ? _vad.Feed(chunk) : AudioLevel.Rms(chunk) >= _config.Listen.SpeechThreshold;
        if (_current.Count == 0)
        {
            _preRoll.Enqueue(chunk);
            while (_preRoll.Count > 3) _preRoll.Dequeue();
            if (!speech) return;
            _current.AddRange(_preRoll);
            _preRoll.Clear();
            _speechChunks = 1;
            _quietChunks = 0;
            return;
        }
        _current.Add(chunk);
        if (speech) { _speechChunks++; _quietChunks = 0; }
        else _quietChunks++;
        var ended = _quietChunks * ChunkMs >= _config.Listen.SilenceStopSeconds * 1000;
        var tooLong = _current.Count * ChunkMs >= _config.Listen.MaxSeconds * 1000;
        if (!ended && !tooLong) return;
        if (_speechChunks * ChunkMs >= 400) _sentences.Writer.TryWrite([.. _current.SelectMany(c => c)]);
        Reset();
    }

    private void Reset()
    {
        _current.Clear();
        _speechChunks = 0;
        _quietChunks = 0;
        _vad?.Reset();
    }

    private async Task Understand()
    {
        await foreach (var pcm in _sentences.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
        {
            try
            {
                await UnderstandOne(pcm).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"Room mic: a sentence failed ({ex.GetType().Name}: {ex.Message}).");
            }
        }
    }

    private async Task UnderstandOne(byte[] pcm)
    {
        if (await _whisper.EnsureReadyAsync(_stop.Token).ConfigureAwait(false) is { } problem)
        {
            Log.Write($"Room mic: can't understand speech: {problem}");
            return;
        }
        var heard = await _whisper.Client.TranscribeAsync(WavFile.Build(pcm, MicStream.SampleRate), _config.Speech.Vocabulary, _stop.Token).ConfigureAwait(false);
        if (!heard.Ok)
        {
            Log.Write($"Room mic: speech-to-text failed: {heard.Error}");
            return;
        }
        var text = Jarvis.Core.Speech.Corrections.Apply(heard.Text, _config.Speech.Corrections);
        if (string.IsNullOrWhiteSpace(text) || IsNoise(text)) return;
        bool? owner = null;
        if (_voiceOnly.Active)
        {
            var (salem, score) = await _voiceOnly.CheckAsync(pcm, MicStream.SampleRate).ConfigureAwait(false);
            owner = salem;
            if (!salem) Log.Write($"Room mic: a voice that isn't {_config.OwnerName}'s (match {score:0.00}); ignored.");
        }
        await _brain.HeardInRoomAsync(text, owner, _stop.Token).ConfigureAwait(false);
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
        _vad?.Dispose();
    }
}
