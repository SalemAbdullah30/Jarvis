using System.Diagnostics;
using Jarvis.Core.Server;
using Jarvis.Core.Speech;

namespace Jarvis.Server;

/// <summary>
/// whisper.cpp's server on 127.0.0.1 only (speech-to-text for the room mic and for the Windows JARVIS). On the
/// server nothing competes for memory, so once started it stays up. systemd stops it with JARVIS.
/// </summary>
internal sealed class WhisperProcess : IDisposable
{
    private readonly ServerSpeechSettings _settings;
    private readonly string _exe;
    private readonly string _model;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;

    public WhisperProcess(ServerSpeechSettings settings, string exe, string model)
    {
        _settings = settings;
        _exe = exe;
        _model = model;
        Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = TimeSpan.FromSeconds(120) };
        Client = new WhisperClient(Http);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    public HttpClient Http { get; }
    public WhisperClient Client { get; }
    public bool Running => _process is { HasExited: false };

    public string? MissingFiles() =>
        !File.Exists(_exe) ? $"the speech program is missing ({_exe}). Run the installer again: it adds only what's missing."
        : !File.Exists(_model) ? $"the speech model is missing ({_model}). Run the installer again: it adds only what's missing."
        : null;

    /// <summary>Starts it if needed and waits for its model to load. Null, or the reason it can't run.</summary>
    public async Task<string?> EnsureReadyAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Running)
            {
                if (await Client.IsReadyAsync(ct).ConfigureAwait(false)) return null;
                if (MissingFiles() is { } missing) return missing;
                var info = new ProcessStartInfo(_exe)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(_exe)!,
                };
                foreach (var a in new[]
                         {
                             "-m", _model, "--host", "127.0.0.1", "--port", _settings.Port.ToString(),
                             "-t", _settings.ThreadsFor(Environment.ProcessorCount).ToString(), "-l", _settings.Language, "-nt",
                         })
                    info.ArgumentList.Add(a);
                try
                {
                    _process = Process.Start(info);
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    return $"the speech server couldn't start: {ex.Message}";
                }
                if (_process is null) return "the speech server didn't start.";
                _process.OutputDataReceived += (_, _) => { };
                _process.ErrorDataReceived += (_, _) => { };
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
                Log.Write($"Speech server starting ({Path.GetFileName(_model)}, {_settings.ThreadsFor(Environment.ProcessorCount)} CPU threads).");
            }
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (_process is { HasExited: true }) return $"the speech server closed right after starting (exit code {_process.ExitCode}).";
                if (await Client.IsReadyAsync(ct).ConfigureAwait(false))
                {
                    if (watch.ElapsedMilliseconds > 200) Log.Write($"Speech server ready in {watch.Elapsed.TotalSeconds:0.0} s.");
                    return null;
                }
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
            return "the speech server didn't get ready within 60 s.";
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Stop()
    {
        try { if (_process is { HasExited: false }) _process.Kill(); } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        Stop();
        _process?.Dispose();
        Http.Dispose();
    }
}
