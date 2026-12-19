using System.Diagnostics;
using System.Runtime.InteropServices;
using Jarvis.Core.Config;
using Jarvis.Core.Speech;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Runs whisper.cpp's server as a hidden helper on 127.0.0.1, only while it's useful. It's placed in
/// a Windows job object, so it closes with JARVIS even if JARVIS crashes. No window, no focus.
/// </summary>
internal sealed class WhisperSidecar : IDisposable
{
    private readonly SpeechSettings _settings;
    private readonly string _exe;
    private readonly string _model;
    private readonly Action<string> _log;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IntPtr _job;
    private readonly bool _remote;
    private Process? _process;

    /// <param name="remote">The home server's speech-to-text (brain): nothing is started on this PC, its whisper is used.</param>
    public WhisperSidecar(SpeechSettings settings, string exe, string model, Action<string> log, HttpClient? remote = null)
    {
        _settings = settings;
        _exe = exe;
        _model = model;
        _log = log;
        _remote = remote is not null;
        _http = remote ?? new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = TimeSpan.FromSeconds(60) };
        Client = new WhisperClient(_http);
        _job = _remote ? IntPtr.Zero : CreateKillOnCloseJob();
    }

    public WhisperClient Client { get; }
    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Plain reason if speech-to-text can't run at all, otherwise null.</summary>
    public string? MissingFiles() =>
        _remote ? null
        : !File.Exists(_exe) ? $"the speech program is missing ({_exe})."
        : !File.Exists(_model) ? "the speech model isn't downloaded yet. Run Setup JARVIS.cmd again: it adds only what's missing."
        : null;

    /// <summary>Starts the server if needed and waits until its model is loaded. Returns null or a reason.</summary>
    public async Task<string?> EnsureReadyAsync(CancellationToken ct)
    {
        if (_remote)
            return await Client.IsReadyAsync(ct).ConfigureAwait(false) ? null
                : "the home server's speech-to-text isn't answering (is the server on? jarvis status there says more).";
        if (MissingFiles() is { } missing) return missing;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsRunning)
            {
                if (await Client.IsReadyAsync(ct).ConfigureAwait(false)) return null; // a speech server is already up on this PC
                var started = Start();
                if (started is not null) return started;
            }
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(30))
            {
                if (_process is { HasExited: true })
                    return $"the speech server closed right after starting (exit code {_process.ExitCode}).";
                if (await Client.IsReadyAsync(ct).ConfigureAwait(false))
                {
                    if (watch.ElapsedMilliseconds > 50) _log($"Speech server ready in {watch.Elapsed.TotalSeconds:0.0} s.");
                    return null;
                }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            return "the speech server didn't get ready within 30 s.";
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Start()
    {
        var info = new ProcessStartInfo(_exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(_exe)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[]
                 {
                     "-m", _model, "--host", "127.0.0.1", "--port", _settings.Port.ToString(),
                     "-t", _settings.ThreadsFor(Environment.ProcessorCount).ToString(), "-l", _settings.Language, "-nt",
                 })
            info.ArgumentList.Add(arg);
        try
        {
            _process = Process.Start(info);
            if (_process is null) return "the speech server didn't start.";
            // Drain its console output so it never blocks on a full pipe; keep it out of the log.
            _process.OutputDataReceived += (_, _) => { };
            _process.ErrorDataReceived += (_, _) => { };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            if (_job != IntPtr.Zero) AssignProcessToJobObject(_job, _process.Handle);
            _log($"Speech server starting (pid {_process.Id}, {Path.GetFileName(_model)}, {_settings.ThreadsFor(Environment.ProcessorCount)} CPU threads).");
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return $"the speech server couldn't start: {ex.Message}";
        }
    }

    public void Stop(string why)
    {
        if (!_gate.Wait(0)) return; // busy starting or in use; try again on the next check
        try
        {
            if (!IsRunning) return;
            _process!.Kill();
            _process.WaitForExit(2000);
            _log($"Speech server stopped ({why}).");
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _process?.Dispose();
            _process = null;
            _gate.Release();
        }
    }

    internal static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
        };
        SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
        return job;
    }

    public void Dispose()
    {
        Stop("JARVIS closing");
        _http.Dispose();
        if (_job != IntPtr.Zero) CloseHandle(_job);
    }
}
