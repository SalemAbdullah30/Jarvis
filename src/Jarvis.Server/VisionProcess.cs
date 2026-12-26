using System.Diagnostics;
using System.Text;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <summary>
/// The model with eyes, on 127.0.0.1 only: the llama-server that comes with Ollama, started by JARVIS himself when he's asked to look and closed again
/// <c>keep_seconds</c> after the last question. Not through Ollama, which gives every picture at least 1,024 tokens (9 s on this graphics card, where
/// 2.5 s answers the same) and puts the language model out of memory for it; this way both fit side by side.
/// </summary>
internal sealed class VisionProcess : IDisposable
{
    private readonly ServerVisionSettings _settings;
    private readonly string _exe, _model, _eyes;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http;
    private readonly Timer _idle;
    private Process? _process;
    private int _busy;

    public VisionProcess(ServerVisionSettings settings, string folder)
    {
        _settings = settings;
        _exe = Path.Combine(settings.Runtime, "llama-server");
        (_model, _eyes) = (Path.Combine(folder, "model.gguf"), Path.Combine(folder, "eyes.gguf"));
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = TimeSpan.FromSeconds(60) };
        _idle = new Timer(_ => { if (Volatile.Read(ref _busy) == 0) Stop(); });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    public bool Running => _process is { HasExited: false };

    public string? MissingFiles() =>
        !File.Exists(_exe) ? $"the program that runs the vision model is missing ({_exe}); it comes with Ollama."
        : !File.Exists(_model) || !File.Exists(_eyes) ? $"the vision model isn't installed ({Path.GetDirectoryName(_model)})."
        : null;

    /// <summary>Starts it if needed and waits for the model. Null, or the reason it can't.</summary>
    public async Task<string?> EnsureReadyAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Running && await UpAsync(ct).ConfigureAwait(false)) return null;
            if (MissingFiles() is { } missing) return missing;
            Stop();
            var info = new ProcessStartInfo(_exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = "/" };
            var cuda = Directory.GetDirectories(_settings.Runtime, "cuda_v*").Order(StringComparer.Ordinal).LastOrDefault();
            info.Environment["LD_LIBRARY_PATH"] = cuda is null ? _settings.Runtime : $"{_settings.Runtime}:{cuda}";
            if (cuda is not null) info.Environment["GGML_BACKEND_PATH"] = Path.Combine(cuda, "libggml-cuda.so");
            foreach (var a in new[]
                     {
                         "--model", _model, "--mmproj", _eyes, "--host", "127.0.0.1", "--port", _settings.Port.ToString(), "--no-webui", "--no-slots", "--offline",
                         "-c", _settings.ContextTokens.ToString(), "-np", "1", "-ngl", "99", "-b", "512", "-ub", "512", "--no-warmup",
                         "--image-min-tokens", "64", "--image-max-tokens", _settings.PictureTokens.ToString(),
                     })
                info.ArgumentList.Add(a);
            var clock = Stopwatch.StartNew();
            try { _process = Process.Start(info); }
            catch (System.ComponentModel.Win32Exception ex) { return $"the vision model couldn't start: {ex.Message}"; }
            if (_process is null) return "the vision model didn't start.";
            _process.OutputDataReceived += (_, _) => { };
            _process.ErrorDataReceived += (_, _) => { };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            Rest();
            while (clock.Elapsed < TimeSpan.FromSeconds(40))
            {
                if (_process.HasExited) return $"the vision model closed right after starting (exit code {_process.ExitCode}); the graphics card may be full.";
                if (await UpAsync(ct).ConfigureAwait(false)) { Log.Write($"Vision model ready in {clock.Elapsed.TotalSeconds:0.0} s."); return null; }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            Stop();
            return "the vision model didn't get ready within 40 s.";
        }
        finally { _gate.Release(); }
    }

    /// <summary>One question about one picture.</summary>
    public async Task<(string? Text, string? Problem)> AskAsync(string ask, byte[] jpeg, int words, CancellationToken ct)
    {
        Interlocked.Increment(ref _busy);
        try
        {
            if (await EnsureReadyAsync(ct).ConfigureAwait(false) is { } problem) return (null, problem);
            using var content = new StringContent(VisionChat.Request(ask, jpeg, words).ToJsonString(), Encoding.UTF8, "application/json");
            using var reply = await _http.PostAsync("v1/chat/completions", content, ct).ConfigureAwait(false);
            var body = await reply.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode) return (null, $"the vision model answered with error {(int)reply.StatusCode}.");
            return VisionChat.Answer(body) is { } text ? (text, null) : (null, "the vision model gave no answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Stop(); // stuck or gone: the next question starts it afresh
            return (null, "the vision model stopped answering.");
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
            Rest();
        }
    }

    private void Rest() => _idle.Change(TimeSpan.FromSeconds(_settings.KeepSeconds), Timeout.InfiniteTimeSpan);

    private async Task<bool> UpAsync(CancellationToken ct)
    {
        try { using var r = await _http.GetAsync("health", ct).ConfigureAwait(false); return r.IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
    }

    public void Stop()
    {
        try { if (_process is { HasExited: false }) _process.Kill(); } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        _idle.Dispose();
        Stop();
        _process?.Dispose();
        _http.Dispose();
    }
}
