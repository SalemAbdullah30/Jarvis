using System.Diagnostics;
using System.Text;
using Jarvis.Core.Config;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Speech;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// JARVIS's voice: Piper turns the reply into a .wav (hidden process, CPU only), then Windows plays
/// it. Piper only runs while it speaks, so it costs nothing the rest of the time.
/// </summary>
internal sealed class PiperVoice
{
    private const uint SND_FILENAME = 0x00020000;

    private readonly VoiceSettings _settings;
    private readonly string _exe;
    private readonly string? _model;
    private readonly string _outputFolder;
    private readonly Action<string> _log;
    private int _counter;

    public PiperVoice(VoiceSettings settings, AppPaths paths, Action<string> log)
    {
        _settings = settings;
        _log = log;
        _exe = paths.Resolve(settings.EngineExe);
        _model = settings.Voices.Select(paths.Resolve).FirstOrDefault(File.Exists);
        _outputFolder = Path.Combine(paths.Data, "speech");
    }

    public string? VoiceName => _model is null ? null : Path.GetFileNameWithoutExtension(_model);

    public string? MissingFiles() =>
        !_settings.Enabled ? "the voice is turned off in jarvis.json."
        : !File.Exists(_exe) ? $"the voice program is missing ({_exe})."
        : _model is null ? "no voice file found yet. Run scripts\\setup-voice.ps1 once."
        : !File.Exists(_model + ".json") ? $"{Path.GetFileName(_model)}.json is missing next to the voice file."
        : null;

    /// <summary>Makes the .wav for a reply. Returns the file, or null with a reason.</summary>
    public async Task<(string? File, string? Problem)> SynthesizeAsync(string reply, CancellationToken ct)
    {
        if (MissingFiles() is { } missing) return (null, missing);
        var text = SpokenText.Prepare(reply);
        if (text.Length == 0) return (null, null);

        Directory.CreateDirectory(_outputFolder);
        var file = Path.Combine(_outputFolder, $"reply-{Interlocked.Increment(ref _counter) % 4}.wav");
        var info = new ProcessStartInfo(_exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(_exe)!,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in SpokenText.PiperArguments(_model!, file, _settings.Speed)) info.ArgumentList.Add(arg);

        var watch = Stopwatch.StartNew();
        using var process = Process.Start(info);
        if (process is null) return (null, "the voice program didn't start.");
        var errors = process.StandardError.ReadToEndAsync(ct);
        _ = process.StandardOutput.ReadToEndAsync(ct);
        await process.StandardInput.WriteLineAsync(text.AsMemory(), ct).ConfigureAwait(false);
        process.StandardInput.Close();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            return (null, "the voice took longer than 30 s.");
        }
        if (process.ExitCode != 0 || !File.Exists(file))
        {
            var detail = (await errors.ConfigureAwait(false)).Trim();
            return (null, $"the voice program failed (exit {process.ExitCode}){(detail.Length > 0 ? ": " + Short(detail) : ".")}");
        }
        _log($"Voice ready in {watch.ElapsedMilliseconds} ms ({VoiceName}).");
        return (file, null);
    }

    /// <summary>Plays without blocking. A new turn stops it.</summary>
    public static bool Play(string file) => PlaySoundFile(file, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);

    public static void StopSpeaking() => PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0);

    private static string Short(string text) => text.Length > 200 ? text[^200..] : text;
}
