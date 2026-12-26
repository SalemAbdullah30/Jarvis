using System.Text.RegularExpressions;
using Jarvis.App.Speech;
using Jarvis.Core.Server;
using Jarvis.Core.Speech;

namespace Jarvis.Server;

/// <summary>
/// JARVIS's voice on the server: the Kokoro voice (bm_fable by default) made on the server's CPU, played on the room
/// speaker sentence by sentence. Also makes speech for the Windows JARVIS when it uses the server as its voice.
/// </summary>
internal sealed partial class RoomVoice : IDisposable
{
    private readonly ServerVoiceSettings _settings;
    private readonly RoomSpeaker _speaker;
    private readonly KokoroEngine _kokoro;
    private readonly int _speakerId;
    private CancellationTokenSource? _current;

    public RoomVoice(ServerVoiceSettings settings, Jarvis.Core.Infrastructure.AppPaths paths, RoomSpeaker speaker)
    {
        _settings = settings;
        _speaker = speaker;
        _kokoro = new KokoroEngine(paths.Resolve(settings.KokoroFolder), paths.Resolve(settings.NativeFolder),
            Path.Combine(paths.Root, "config", "kokoro-words.txt"), Log.Write, Path.Combine(paths.Data, "kokoro-auto.txt"));
        KokoroVoices.TryGetId(settings.KokoroVoice, out _speakerId);
    }

    public string? MissingFiles() => _settings.Enabled ? _kokoro.MissingFiles() : "the voice is turned off (voice.enabled).";

    public bool Speaking => _speaker.Speaking;

    /// <summary>What he's saying, or said last: to recognise his own voice in the microphone.</summary>
    public string Saying { get; private set; } = "";

    public Task WarmAsync() => _settings.Enabled && _kokoro.MissingFiles() is null ? _kokoro.WarmAsync() : Task.CompletedTask;

    /// <summary>Says it in the room. Returns null, or why it couldn't (the reply is still in the log and on the phone).</summary>
    public async Task<string?> SayAsync(string text, CancellationToken ct = default)
    {
        // The voice only knows English: Arabic words are left to the phone's screen.
        if (Jarvis.Core.Server.ArabicOrders.IsArabic(text)) text = Arabic().Replace(text, " ");
        if (!_settings.Enabled || !text.Any(char.IsAsciiLetterOrDigit)) return null;
        Stop();
        Saying = text;
        var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _current = mine;
        RoomSpeaker.Playback? playback = null;
        try
        {
            foreach (var sentence in Sentences(SpokenText.Prepare(text)))
            {
                var (samples, problem, unknown) = await _kokoro.SynthesizeAsync(sentence, _speakerId, _settings.Speed, mine.Token).ConfigureAwait(false);
                if (unknown.Count > 0) _kokoro.LearnForms(unknown);
                if (problem is not null) return problem;
                if (samples is null || samples.Length == 0) continue;
                playback ??= await _speaker.OpenAsync(_kokoro.SampleRate, mine.Token).ConfigureAwait(false);
                if (playback is null) return "the speaker couldn't be opened.";
                if (!await playback.WriteAsync(samples, mine.Token).ConfigureAwait(false)) break;
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (playback is not null) await playback.DisposeAsync().ConfigureAwait(false);
            if (ReferenceEquals(_current, mine)) _current = null;
            mine.Dispose();
        }
    }

    /// <summary>The whole reply as a 16-bit WAV, for the Windows JARVIS to play on the PC.</summary>
    public async Task<(byte[]? Wav, string? Problem)> RenderAsync(string text, string? voice, double? speed, CancellationToken ct)
    {
        var id = _speakerId;
        if (voice is not null && !KokoroVoices.TryGetId(voice, out id)) return (null, $"\"{voice}\" isn't a Kokoro voice.");
        var all = new List<short>();
        foreach (var sentence in Sentences(SpokenText.Prepare(text)))
        {
            var (samples, problem, _) = await _kokoro.SynthesizeAsync(sentence, id, Math.Clamp(speed ?? _settings.Speed, 0.5, 2.0), ct).ConfigureAwait(false);
            if (problem is not null) return (null, problem);
            if (samples is not null) all.AddRange(samples);
        }
        var bytes = new byte[all.Count * 2];
        Buffer.BlockCopy(all.ToArray(), 0, bytes, 0, bytes.Length);
        return (Jarvis.Core.Audio.WavFile.Build(bytes, _kokoro.SampleRate), null);
    }

    public void Stop()
    {
        try { _current?.Cancel(); } catch (ObjectDisposedException) { }
        _speaker.Stop();
    }

    internal static IEnumerable<string> Sentences(string text) =>
        SentenceBreak().Split(text).Select(s => s.Trim()).Where(s => s.Length > 0);

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceBreak();

    [GeneratedRegex(@"[\p{IsArabic}]+(?:[\s،؛؟:.,\d]+[\p{IsArabic}]+)*")]
    private static partial Regex Arabic();

    public void Dispose()
    {
        Stop();
        _kokoro.Dispose();
    }
}
