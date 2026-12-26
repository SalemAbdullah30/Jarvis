using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// The room mic through ALSA's own recorder (arecord, from alsa-utils): 16 kHz, 16-bit mono, read in 100 ms
/// pieces. If the mic is unplugged or missing it says so once and tries again every 15 seconds; the rest of JARVIS
/// (the phone, the PC's brain) keeps working without it. With listen.room_microphone set, the sound comes from the signed-in desktop
/// instead (SoundDoor): that one microphone, by its lasting name, looked for every 2 seconds. Each piece comes twice: without echo and noise, and as it
/// came in, which the wake word model understands best from far away. From ALSA both are the same.
/// </summary>
internal sealed class MicStream(ServerListenSettings settings, SoundLink sound, Action<byte[], byte[]> onAudio) : IDisposable
{
    public const int SampleRate = 16000;
    public const int ChunkBytes = SampleRate * 2 / 10;
    private readonly CancellationTokenSource _stop = new();
    private Process? _process;
    private string? _lastProblem;
    private string? _lastAudioError;

    private readonly string device = settings.Microphone;
    private readonly string _room = settings.RoomMicrophone;
    private readonly string _name = settings.RoomMicrophoneName;
    private volatile bool _hearing;

    /// <summary>His own voice is taken out of what's heard, so he can listen while he talks.</summary>
    public bool EchoCancelled { get; private set; }
    public string Name => _room.Length > 0 ? _name : device;
    /// <summary>Why there's no sound now; null while there is.</summary>
    public string? Problem => Running ? null : _lastProblem;

    public bool Running
    {
        get
        {
            if (_room.Length > 0) return _hearing;
            try { return _process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public void Start() => _ = Task.Run(Loop);

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var wait = TimeSpan.FromSeconds(_room.Length > 0 ? 2 : 15);
            string problem;
            try { problem = _room.Length > 0 ? await RoomOnce().ConfigureAwait(false) : await RecordOnce().ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (_stop.IsCancellationRequested) return;
            if (problem != _lastProblem) Log.Write($"Room mic: {problem} Trying again every {wait.TotalSeconds:0} seconds.");
            _lastProblem = problem;
            try { await Task.Delay(wait, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<string> RoomOnce()
    {
        if (await sound.AskAsync(new JsonObject { ["do"] = "listen", ["mic"] = _room }, _stop.Token).ConfigureAwait(false) is not { } got) return $"{_name}: the desktop isn't there yet (nobody signed in to Ubuntu, or its helper is restarting).";
        using var line = got.Line;
        if (got.Answer["ok"]?.GetValue<bool>() != true) return $"{_name}: {got.Answer["problem"]}.";
        EchoCancelled = got.Answer["echo"]?.GetValue<bool>() == true;
        var stream = line.GetStream();
        var buffer = new byte[2 * ChunkBytes];
        try
        {
            while (true)
            {
                // The sound never pauses, not even in a silent room: ten seconds without any means it broke somewhere.
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                soon.CancelAfter(TimeSpan.FromSeconds(10));
                await stream.ReadExactlyAsync(buffer, soon.Token).ConfigureAwait(false);
                if (!_hearing) Log.Write($"Room mic on: {_name}{(EchoCancelled ? ", echo and noise removed" : ", without the echo canceller: he doesn't listen while he talks")}.");
                (_hearing, _lastProblem) = (true, null);
                Heard(buffer[..ChunkBytes], buffer[ChunkBytes..]);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException) { return $"{_name}: the sound stopped (unplugged?)."; }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { return $"{_name}: no sound for 10 seconds."; }
        finally { _hearing = false; }
    }

    private void Heard(byte[] clean, byte[] plain)
    {
        try
        {
            onAudio(clean, plain);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var what = $"{ex.GetType().Name}: {ex.Message}";
            if (what != _lastAudioError) Log.Write($"Room mic: a piece of audio failed ({what}); still listening.");
            _lastAudioError = what;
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
                Heard((byte[])buffer.Clone(), (byte[])buffer.Clone());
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
/// The room speaker: the output in use on the signed-in desktop (SoundDoor; the TV or the L80, his choice), or ALSA's player (aplay) while nobody is
/// signed in. One reply is one playback, fed sentence by sentence, so the first sentence plays while the next is still being made. Stop() cuts it off.
/// </summary>
internal sealed class RoomSpeaker(string device, SoundLink sound)
{
    private readonly Lock _gate = new();
    private Playback? _playing;
    private DateTime _quietSince = DateTime.MinValue;

    public bool Speaking { get { lock (_gate) return _playing is not null; } }

    /// <summary>True while he's talking and for a moment after, so the mic doesn't take his own voice for a request.</summary>
    public bool RecentlySpoke(DateTime now) => Speaking || now - _quietSince < TimeSpan.FromMilliseconds(600);

    /// <summary>Opens the speaker for raw 16-bit mono audio at <paramref name="sampleRate"/>; write to it, then dispose.</summary>
    public async Task<Playback?> OpenAsync(int sampleRate, CancellationToken ct)
    {
        Stop();
        if (await StartAsync(sampleRate, ct).ConfigureAwait(false) is not { } playback) return null;
        playback.Finished = () =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(_playing, playback)) _playing = null;
                _quietSince = DateTime.UtcNow;
            }
        };
        lock (_gate) _playing = playback;
        return playback;
    }

    private async Task<Playback?> StartAsync(int rate, CancellationToken ct)
    {
        if (await sound.AskAsync(new JsonObject { ["do"] = "play", ["rate"] = rate }, ct).ConfigureAwait(false) is { } got)
        {
            if (got.Answer["ok"]?.GetValue<bool>() == true) return new Playback(got.Line, null);
            got.Line.Dispose();
        }
        var info = new ProcessStartInfo("aplay") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-q", "-D", device, "-t", "raw", "-f", "S16_LE", "-r", rate.ToString(), "-c", "1" }) info.ArgumentList.Add(a);
        try
        {
            if (Process.Start(info) is not { } process) return null;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            return new Playback(null, process);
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
        if (Speaking || await StartAsync(BitConverter.ToInt32(wav, 24), CancellationToken.None).ConfigureAwait(false) is not { } tone) return;
        await tone.WriteAsync(wav.AsMemory(Jarvis.Core.Audio.WavFile.HeaderSize), CancellationToken.None).ConfigureAwait(false);
        await tone.DisposeAsync().ConfigureAwait(false);
    }

    public void Stop()
    {
        Playback? now;
        lock (_gate)
        {
            now = _playing;
            _playing = null;
            _quietSince = DateTime.UtcNow;
        }
        now?.Cut();
    }

    internal sealed class Playback(TcpClient? line, Process? process) : IAsyncDisposable
    {
        private bool _cut;
        public Action? Finished { get; set; }

        public Task<bool> WriteAsync(short[] samples, CancellationToken ct)
        {
            var bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            return WriteAsync(bytes, ct);
        }

        public async Task<bool> WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
        {
            if (_cut) return false;
            try
            {
                Stream to = line is not null ? line.GetStream() : process!.StandardInput.BaseStream;
                await to.WriteAsync(bytes, ct).ConfigureAwait(false);
                await to.FlushAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { return false; } // cut off, or the player ended
        }

        /// <summary>Quiet, now.</summary>
        public void Cut()
        {
            _cut = true;
            try
            {
                // Closed the hard way: what was sent but not played yet is thrown away.
                if (line is not null) { line.LingerState = new LingerOption(true, 0); line.Close(); }
                else if (process is { HasExited: false }) process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or SocketException or ObjectDisposedException) { }
        }

        /// <summary>Waits until the last word has been played.</summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_cut) return;
                if (line is not null)
                {
                    var back = line.GetStream(); // before the shutdown: after it, it isn't given out any more
                    line.Client.Shutdown(SocketShutdown.Send);
                    var end = new byte[1];
                    using var most = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                    while (await back.ReadAsync(end, most.Token).ConfigureAwait(false) > 0) { }
                }
                else
                {
                    process!.StandardInput.Close();
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or SocketException or OperationCanceledException)
            {
            }
            finally
            {
                Finished?.Invoke();
                line?.Dispose();
                process?.Dispose();
            }
        }
    }
}
