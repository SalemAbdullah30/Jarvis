using System.Text;
using Jarvis.Core.Audio;
using Jarvis.Core.Everyday;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Voice memos: "start a voice memo" records from the mic (its own stream, so talking to JARVIS
/// still works) until "stop the memo", Ctrl+Alt+R, or the time limit. The recording is saved as a .wav
/// in JARVIS Notes\Memos, Whisper writes it out as text next to it, and a line goes into Notes.
/// </summary>
internal sealed partial class JarvisApp
{
    private Microphone? _memoMic;
    private DateTime? _memoStarted;

    private void RegisterMemoTools(ToolRegistry r) =>
        r.Add(new ToolSpec("voice_memo", "Record a voice memo (start), or stop and save it with a written transcript (stop).",
            [new ToolParam("action", "string", "start or stop.", Choices: ["start", "stop"])], Risk.Change,
            async (a, ct) => await MemoAsync(a.Text("action") ?? "start", ct).ConfigureAwait(false), QuickAction: true));

    private async Task<ToolResult> MemoAsync(string action, CancellationToken ct)
    {
        if (action == "start")
        {
            if (_memoMic is not null) return ToolResult.Done("A memo is already recording.", "I'm already recording. Say \"stop the memo\" when you're done.");
            var mic = new Microphone(_config.Audio.SampleRate, _config.Audio.MicrophoneName);
            var problem = await OnUi(() => mic.Start(_window)).ConfigureAwait(false);
            if (problem is not null)
            {
                mic.Dispose();
                return ToolResult.Fail("The memo couldn't start: " + problem);
            }
            _memoMic = mic;
            _memoStarted = DateTime.UtcNow;
            _log.Write($"Voice memo: recording from \"{mic.DeviceName}\".");
            return ToolResult.Done("Recording a voice memo.", "Recording. Say \"stop the memo\" when you're done.");
        }
        return await StopMemoAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Called every second: a memo stops by itself at the time limit.</summary>
    private void MemoTick()
    {
        if (_memoMic is not null && _memoStarted is { } s && DateTime.UtcNow - s > TimeSpan.FromMinutes(Math.Max(1, _config.Notes.MemoMaxMinutes)))
            _ = Task.Run(async () =>
            {
                var r = await StopMemoAsync(CancellationToken.None).ConfigureAwait(false);
                _log.Write("Voice memo: reached its time limit. " + r.Message);
            });
    }

    private async Task<ToolResult> StopMemoAsync(CancellationToken ct)
    {
        var mic = _memoMic;
        var started = _memoStarted;
        if (mic is null || started is null) return ToolResult.Fail("No memo is recording.");
        _memoMic = null;
        _memoStarted = null;
        var pcm = await OnUi(() => mic.Stop()).ConfigureAwait(false);
        await OnUi(() => { mic.Dispose(); return true; }).ConfigureAwait(false);
        var rate = _config.Audio.SampleRate;
        var length = TimeSpan.FromSeconds(pcm.Length / 2.0 / rate);
        if (length < TimeSpan.FromSeconds(1)) return ToolResult.Fail("The memo was empty, so I didn't save it.");

        var folder = Path.Combine(_notes!.Folder, "Memos");
        Directory.CreateDirectory(folder);
        var startedLocal = started.Value.ToLocalTime();
        var name = Memo.FileName(startedLocal, n => File.Exists(Path.Combine(folder, n + ".wav")));
        var wavPath = Path.Combine(folder, name + ".wav");
        await File.WriteAllBytesAsync(wavPath, WavFile.Build(pcm, rate), ct).ConfigureAwait(false);
        _log.Write($"Voice memo: saved {Memo.Length(length)} to {wavPath}; writing it out as text.");
        _ = Task.Run(() => TranscribeMemoAsync(pcm, rate, folder, name, startedLocal, length));
        return ToolResult.Done($"Memo saved ({Memo.Length(length)}): {wavPath}. The transcript follows in a moment.",
            $"Saved your {Memo.Length(length)} memo. I'll write it out as text.");
    }

    private async Task TranscribeMemoAsync(byte[] pcm, int rate, string folder, string name, DateTime startedLocal, TimeSpan length)
    {
        var text = new StringBuilder();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(20));
            if (await _whisper.EnsureReadyAsync(limit.Token).ConfigureAwait(false) is { } problem)
            {
                _log.Write($"Voice memo: no transcript ({problem}). The recording is saved.");
                return;
            }
            foreach (var (start, count) in Memo.Chunks(pcm, rate))
            {
                var part = await _whisper.Client.TranscribeAsync(WavFile.Build(pcm.AsSpan(start, count), rate), _config.Speech.Vocabulary, limit.Token).ConfigureAwait(false);
                if (part.Ok && part.Text.Trim() is { Length: > 0 } words) text.Append(words).Append(' ');
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _log.Write($"Voice memo: transcript stopped ({ex.Message}).");
        }
        var transcript = text.ToString().Trim();
        var md = Path.Combine(folder, name + ".md");
        var title = $"# Voice memo, {startedLocal:ddd d MMM yyyy, h:mm tt} ({Memo.Length(length)})";
        await File.WriteAllTextAsync(md, $"{title}\n\nRecording: {name}.wav\n\n{(transcript.Length > 0 ? transcript : "(no words recognised)")}\n").ConfigureAwait(false);
        var preview = transcript.Length > 90 ? transcript[..89] + "…" : transcript;
        _notes!.Add($"Voice memo ({Memo.Length(length)}): {(preview.Length > 0 ? preview : "no words recognised")} [Memos/{name}.md]", null, DateTime.Now);
        _log.Write($"Voice memo: transcript written ({transcript.Length} characters) to {md}.");
        await OnUi(() => { ShowCard(new Jarvis.Core.Hud.IslandCard("Voice memo saved", preview.Length > 0 ? preview : "Saved (no words recognised).", []), 10); return true; }).ConfigureAwait(false);
    }
}
