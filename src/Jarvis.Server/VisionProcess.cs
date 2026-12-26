using System.Diagnostics;
using System.Text;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <summary>
/// The model with eyes, on 127.0.0.1 only: the llama-server that comes with Ollama, started by JARVIS himself when he's asked to look and closed again
/// <c>keep_seconds</c> after the last question. Not through Ollama, which gives every picture at least 1,024 tokens (9 s on this graphics card, where
/// 2.5 s answers the same) and puts the language model out of memory for it; this way both fit side by side.
/// The first time after a new driver or Ollama, NVIDIA's driver compiles the program for this card: a minute or more, on the processor. What it makes is
/// kept in <c>cache</c>, which must be writable, or every start would take that long. <see cref="Prepare"/> does it when JARVIS starts, not when he's asked.
/// </summary>
internal sealed class VisionProcess : IDisposable
{
    private readonly ServerVisionSettings _settings;
    private readonly string _exe, _model, _eyes, _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http;
    private readonly Timer _idle;
    private Process? _process;
    private int _busy;
    private Task<string?>? _preparing;
    private static readonly byte[] Practice = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD+f+iiigD/2Q==");

    public VisionProcess(ServerVisionSettings settings, string folder, string cache)
    {
        _cache = cache;
        _settings = settings;
        _exe = Path.Combine(settings.Runtime, "llama-server");
        (_model, _eyes) = (Path.Combine(folder, "model.gguf"), Path.Combine(folder, "eyes.gguf"));
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/"), Timeout = Timeout.InfiniteTimeSpan };
        _idle = new Timer(_ => { if (Volatile.Read(ref _busy) == 0) Stop(); });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    public bool Running => _process is { HasExited: false };

    /// <summary>It has looked at a picture since JARVIS started, so it works.</summary>
    public bool Ready { get; private set; }
    /// <summary>Why it can't look yet, or null.</summary>
    public string? Problem => Ready ? null : MissingFiles() ?? (_preparing is { IsCompletedSuccessfully: true } p ? p.Result : "it's getting ready");

    /// <summary>One practice picture, right after JARVIS starts: whatever has to be compiled is, the files are in memory, and a fault shows in the log and not in an answer.</summary>
    public void Prepare() => _preparing ??= Task.Run(async () =>
    {
        var clock = Stopwatch.StartNew();
        Directory.CreateDirectory(_cache);
        for (var i = 0; i < 90 && CardMissing(); i++) await Task.Delay(1000).ConfigureAwait(false); // just after the server came up
        var (text, problem) = await LookAsync("Name the colour.", Practice, 5, TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
        Log.Write(text is not null ? $"Eyes ready: the vision model answered a practice picture in {clock.Elapsed.TotalSeconds:0.0} s." : $"Eyes NOT ready: {problem}");
        return problem;
    });

    public string? MissingFiles() =>
        !File.Exists(_exe) ? $"the program that runs the vision model is missing ({_exe}); it comes with Ollama."
        : !File.Exists(_model) || !File.Exists(_eyes) ? $"the vision model isn't installed ({Path.GetDirectoryName(_model)})."
        : null;

    /// <summary>Starts it if needed and waits for the model. Null, or the reason it can't.</summary>
    public Task<string?> EnsureReadyAsync(CancellationToken ct) => _preparing is { IsCompleted: false } ? Task.FromResult<string?>(null) : StartAsync(TimeSpan.FromSeconds(40), ct);

    private async Task<string?> StartAsync(TimeSpan patience, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Running && await UpAsync(ct).ConfigureAwait(false)) return null;
            if (MissingFiles() is { } missing) return missing;
            if (CardMissing()) return "the graphics card isn't ready.";
            Stop();
            var info = new ProcessStartInfo(_exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = "/" };
            var cuda = Cuda();
            info.Environment["LD_LIBRARY_PATH"] = cuda is null ? _settings.Runtime : $"{_settings.Runtime}:{cuda}";
            if (cuda is not null) info.Environment["GGML_BACKEND_PATH"] = Path.Combine(cuda, "libggml-cuda.so");
            info.Environment["CUDA_CACHE_PATH"] = _cache;
            info.Environment["CUDA_CACHE_MAXSIZE"] = "2147483648";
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
            while (clock.Elapsed < patience)
            {
                if (_process.HasExited) return $"the vision model closed right after starting (exit code {_process.ExitCode}); the graphics card may be full.";
                if (await UpAsync(ct).ConfigureAwait(false)) { Log.Write($"Vision model ready in {clock.Elapsed.TotalSeconds:0.0} s."); return null; }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            Stop();
            return $"the vision model didn't get ready within {patience.TotalSeconds:0} s.";
        }
        finally { _gate.Release(); }
    }

    /// <summary>One question about one picture.</summary>
    public async Task<(string? Text, string? Problem)> AskAsync(string ask, byte[] jpeg, int words, CancellationToken ct)
    {
        // Compiling can't be hurried: he hears so after a few seconds instead of waiting for it.
        if (_preparing is { IsCompleted: false } p && await Task.WhenAny(p, Task.Delay(TimeSpan.FromSeconds(8), ct)).ConfigureAwait(false) != p)
            return (null, "my eyes are still being set up after a restart or an update. Ask me again in a minute or two.");
        return await LookAsync(ask, jpeg, words, TimeSpan.FromSeconds(40), ct).ConfigureAwait(false);
    }

    /// <summary>Whether a request needs a look at all: yes, no, or null when it can't be asked now. Without a picture, and it warms the model up for the look.</summary>
    public async Task<bool?> JudgeAsync(string request, CancellationToken ct)
    {
        if (_preparing is { IsCompleted: false }) return null;
        var (text, _) = await SendAsync(VisionChat.Words(VisionTalk.Judge(request), 3), TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        return text is null ? null : VisionChat.Yes(text);
    }

    private Task<(string? Text, string? Problem)> LookAsync(string ask, byte[] jpeg, int words, TimeSpan patience, CancellationToken ct) => SendAsync(VisionChat.Request(ask, jpeg, words), patience, ct);

    private async Task<(string? Text, string? Problem)> SendAsync(System.Text.Json.Nodes.JsonObject request, TimeSpan patience, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience + TimeSpan.FromSeconds(20));
        Interlocked.Increment(ref _busy);
        try
        {
            if (await StartAsync(patience, limit.Token).ConfigureAwait(false) is { } problem) return (null, problem);
            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var reply = await _http.PostAsync("v1/chat/completions", content, limit.Token).ConfigureAwait(false);
            var body = await reply.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode) return (null, $"the vision model answered with error {(int)reply.StatusCode}.");
            if (VisionChat.Answer(body) is not { } text) return (null, "the vision model gave no answer.");
            Ready = true;
            return (text, null);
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

    private string? Cuda() => Directory.GetDirectories(_settings.Runtime, "cuda_v*").Order(StringComparer.Ordinal).LastOrDefault();

    /// <summary>There's a card, but the driver's files for it aren't there yet. JARVIS isn't allowed to make them; without them the model would crawl on the processor.</summary>
    private bool CardMissing() => Directory.Exists("/proc/driver/nvidia") && !File.Exists("/dev/nvidia-uvm");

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
