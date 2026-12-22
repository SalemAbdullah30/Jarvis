using System.Diagnostics;

namespace Jarvis.Server;

/// <summary>
/// The room mic through ALSA's own recorder (arecord, from alsa-utils): 16 kHz, 16-bit mono, read in 100 ms
/// pieces. If the mic is unplugged or missing it says so once and tries again every 15 seconds; the rest of JARVIS
/// (the phone, the PC's brain) keeps working without it.
/// </summary>
internal sealed class MicStream(string device, Action<byte[]> onAudio) : IDisposable
{
    public const int SampleRate = 16000;
    public const int ChunkBytes = SampleRate * 2 / 10;
    private readonly CancellationTokenSource _stop = new();
    private Process? _process;
    private string? _lastProblem;
    private string? _lastAudioError;

    public bool Running
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public void Start() => _ = Task.Run(Loop);

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var problem = await RecordOnce().ConfigureAwait(false);
            if (_stop.IsCancellationRequested) return;
            if (problem != _lastProblem) Log.Write($"Room mic: {problem} Trying again every 15 seconds.");
            _lastProblem = problem;
            try { await Task.Delay(TimeSpan.FromSeconds(15), _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<string> RecordOnce()
    {
        var info = new ProcessStartInfo("arecord") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-q", "-D", device, "-f", "S16_LE", "-r", SampleRate.ToString(), "-c", "1", "-t", "raw" }) info.ArgumentList.Add(a);
        try
        {
            _process = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "arecord isn't installed (sudo apt install alsa-utils).";
        }
        if (_process is null) return "arecord didn't start.";
        var errors = _process.StandardError.ReadToEndAsync();
        var stream = _process.StandardOutput.BaseStream;
        var buffer = new byte[ChunkBytes];
        var got = 0;
        var started = false;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(got), _stop.Token).ConfigureAwait(false);
                if (read == 0) break;
                got += read;
                if (got < buffer.Length) continue;
                if (!started)
                {
                    started = true;
                    Log.Write($"Room mic on ({device}).");
                    _lastProblem = null;
                }
                try
                {
                    onAudio((byte[])buffer.Clone());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var what = $"{ex.GetType().Name}: {ex.Message}";
                    if (what != _lastAudioError) Log.Write($"Room mic: a piece of audio failed ({what}); still listening.");
                    _lastAudioError = what;
                }
                got = 0;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        Kill();
        var why = (await errors.ConfigureAwait(false)).Trim();
        _process.Dispose();
        _process = null;
        return why.Length > 0 ? $"the mic \"{device}\" stopped: {why.Split('\n')[0]}." : $"the mic \"{device}\" stopped.";
    }

    private void Kill()
    {
        try { if (_process is { HasExited: false }) _process.Kill(); } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        Kill();
        _process?.Dispose();
    }
}

/// <summary>
/// The room speaker through ALSA's player (aplay). One reply is one aplay, fed sentence by sentence, so the first
/// sentence plays while the next is still being made. Stop() cuts it off.
/// </summary>
internal sealed class RoomSpeaker(string device)
{
    private readonly Lock _gate = new();
    private Process? _playing;
    private DateTime _quietSince = DateTime.MinValue;

    public bool Speaking
    {
        get
        {
            lock (_gate)
            {
                try { return _playing is { HasExited: false }; }
                catch (InvalidOperationException) { return false; } // a player that's already been cleaned up
            }
        }
    }

    /// <summary>True while he's talking and for a moment after, so the mic doesn't take his own voice for a request.</summary>
    public bool RecentlySpoke(DateTime now) => Speaking || now - _quietSince < TimeSpan.FromMilliseconds(600);

    /// <summary>Opens the speaker for raw 16-bit mono audio at <paramref name="sampleRate"/>; write to it, then dispose.</summary>
    public Playback? Open(int sampleRate)
    {
        Stop();
        var info = new ProcessStartInfo("aplay") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-q", "-D", device, "-t", "raw", "-f", "S16_LE", "-r", sampleRate.ToString(), "-c", "1" }) info.ArgumentList.Add(a);
        try
        {
            var process = Process.Start(info);
            if (process is null) return null;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            lock (_gate) _playing = process;
            return new Playback(process, () =>
            {
                lock (_gate)
                {
                    // Forget it before it's cleaned up (22 Dec on salem-1: asking a cleaned-up player whether it had
                    // finished threw, which broke the phone link and the room mic after his first spoken reply).
                    if (ReferenceEquals(_playing, process)) _playing = null;
                    _quietSince = DateTime.UtcNow;
                }
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Log.Write("Room speaker: aplay isn't installed (sudo apt install alsa-utils).");
            return null;
        }
    }

    /// <summary>Plays a whole WAV file's bytes (the short tones).</summary>
    public async Task PlayWavAsync(byte[] wav)
    {
        if (Speaking) return;
        var info = new ProcessStartInfo("aplay") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-q", "-D", device, "-" }) info.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(info);
            if (process is null) return;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            await process.StandardInput.BaseStream.WriteAsync(wav).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { if (_playing is { HasExited: false }) _playing.Kill(); } catch (InvalidOperationException) { }
            _playing = null;
            _quietSince = DateTime.UtcNow;
        }
    }

    internal sealed class Playback(Process process, Action finished) : IAsyncDisposable
    {
        public async Task<bool> WriteAsync(short[] samples, CancellationToken ct)
        {
            if (process.HasExited) return false;
            var bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
            }
            finally
            {
                finished();
                process.Dispose();
            }
        }
    }
}
