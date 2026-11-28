using Jarvis.App.Speech;

namespace Jarvis.App;

/// <summary>
/// The Silero voice detector, used while a turn records. If it ever stops hearing the owner (three turns
/// in a row where the mic was clearly loud and it heard no speech), it's switched off and plain
/// loudness takes over again, so a bad model can never make JARVIS deaf.
/// </summary>
internal sealed partial class JarvisApp
{
    private SileroVad? _vad;
    private bool _vadTried;
    private bool _vadRecording;
    private bool _vadHeard;
    private int _vadLoudBuffers;
    private int _vadMisses;

    private bool? VoiceDetected(float raw)
    {
        var mic = _mic;
        var recording = mic is { Recording: true };
        if (!recording)
        {
            if (_vadRecording) EndVadTurn();
            return null;
        }
        if (!_config.Audio.Vad) return null;
        if (!_vadTried)
        {
            _vadTried = true;
            _vad = SileroVad.Create(_paths.Resolve(_config.Audio.VadModel), _paths.Resolve(_config.Voice.NativeFolder), mic!.SampleRate, out var problem);
            _log.Write(_vad is null ? $"Voice detector off ({problem}); turns end on loudness." : "Voice detector (Silero VAD) on: a turn ends when you stop talking, not when the room goes quiet.");
        }
        if (_vad is null) return null;
        if (!_vadRecording)
        {
            _vad.Reset();
            _vadRecording = true;
            _vadHeard = false;
            _vadLoudBuffers = 0;
        }
        var speaking = _vad.Feed(mic!.LastBuffer);
        if (speaking) _vadHeard = true;
        else if (raw >= _config.Audio.SpeechThreshold * 4) _vadLoudBuffers++;
        return speaking;
    }

    private void EndVadTurn()
    {
        _vadRecording = false;
        if (_vadHeard) { _vadMisses = 0; return; }
        if (_vadLoudBuffers < 8) return; // a quiet turn: nothing to learn
        if (++_vadMisses < 3) return;
        _log.Write("Voice detector: three loud turns in a row with no speech found, so it's off now and loudness decides again. Say \"run a health check\" if this keeps happening.");
        _vad?.Dispose();
        _vad = null;
    }
}
