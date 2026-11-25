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
    public IReadOnlyList<string> AvailableVoices(AppPaths paths)
    {
        var folder = paths.Resolve(@"models\piper");
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.onnx").Where(f => File.Exists(f + ".json")).Select(Path.GetFileNameWithoutExtension).OfType<string>().OrderBy(n => n).ToList()
            : [];
    }

    public async Task<(string? File, string? Problem)> SynthesizeAsync(string reply, CancellationToken ct, string? modelOverride = null)
    {
        if (modelOverride is null && MissingFiles() is { } missing) return (null, missing);
        var model = modelOverride ?? _model!;
        if (!File.Exists(model) || !File.Exists(model + ".json")) return (null, $"voice file {Path.GetFileName(model)} not found.");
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
        foreach (var arg in SpokenText.PiperArguments(model, file, _settings.Speed)) info.ArgumentList.Add(arg);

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
        _log($"Voice ready in {watch.ElapsedMilliseconds} ms ({Path.GetFileNameWithoutExtension(model)}).");
        return (file, null);
    }

    /// <summary>How long a .wav lasts, from its header (for the HUD's "speaking" state).</summary>
    public static TimeSpan Duration(string file)
    {
        try
        {
            using var f = File.OpenRead(file);
            var header = new byte[44];
            if (f.Read(header, 0, 44) < 44) return TimeSpan.Zero;
            var byteRate = BitConverter.ToInt32(header, 28);
            return byteRate > 0 ? TimeSpan.FromSeconds((f.Length - 44) / (double)byteRate) : TimeSpan.Zero;
        }
        catch (IOException)
        {
            return TimeSpan.Zero;
        }
    }

    /// <summary>The 16-bit mono samples and rate of a .wav Piper made (null if it isn't one).</summary>
    public static (short[] Samples, int Rate)? ReadPcm(string file)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF") return null;
            var rate = BitConverter.ToInt32(bytes, 24);
            var channels = BitConverter.ToInt16(bytes, 22);
            var bits = BitConverter.ToInt16(bytes, 34);
            if (channels != 1 || bits != 16) return null;
            var at = 12;
            while (at + 8 <= bytes.Length)
            {
                var id = Encoding.ASCII.GetString(bytes, at, 4);
                var size = BitConverter.ToInt32(bytes, at + 4);
                if (id == "data")
                {
                    var count = Math.Min(size, bytes.Length - at - 8) / 2;
                    var samples = new short[count];
                    Buffer.BlockCopy(bytes, at + 8, samples, 0, count * 2);
                    return (samples, rate);
                }
                at += 8 + size + (size & 1);
            }
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Plays without blocking. A new turn stops it.</summary>
    public static bool Play(string file) => PlaySoundFile(file, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);

    public static void StopSpeaking() => PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0);

    private static string Short(string text) => text.Length > 200 ? text[^200..] : text;
}
