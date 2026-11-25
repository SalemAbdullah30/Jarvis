namespace Jarvis.Core.Input;

public enum PushToTalkMode { Toggle, Hold }

public static class PushToTalkModes
{
    public static bool TryParse(string? text, out PushToTalkMode mode)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "toggle" or "tap":
                mode = PushToTalkMode.Toggle;
                return true;
            case "hold" or "push":
                mode = PushToTalkMode.Hold;
                return true;
            default:
                mode = PushToTalkMode.Toggle;
                return false;
        }
    }
}

public enum PttState { Idle, Listening }

public enum StopReason { Key, Silence, MaxLength, NoSpeech, Cancelled }

public abstract record PttEvent;

public sealed record ListeningStarted(DateTime At) : PttEvent;

public sealed record ListeningStopped(StopReason Reason, TimeSpan Duration, bool HeardSpeech, float PeakLevel) : PttEvent;

public sealed record PushToTalkOptions(
    PushToTalkMode Mode,
    TimeSpan SilenceStop,
    TimeSpan NoSpeech,
    TimeSpan MaxLength,
    float SpeechThreshold,
    TimeSpan StartGrace);

/// <summary>
/// The push-to-talk state machine. Time is passed in, so there are no timers inside and every
/// rule can be tested. The app feeds it key changes, microphone levels and a tick while listening.
/// </summary>
public sealed class PushToTalkController(PushToTalkOptions options)
{
    private bool _keyDown;
    private bool _heardSpeech;
    private DateTime _start;
    private DateTime _lastSpeech;
    private float _peak;
    private bool _fromButton;

    public PttState State { get; private set; } = PttState.Idle;
    public bool Enabled { get; set; } = true;
    public PushToTalkOptions Options { get; } = options;

    public PttEvent? KeyDown(DateTime now)
    {
        if (_keyDown) return null; // Windows repeats key-down while a key is held
        _keyDown = true;
        if (!Enabled) return null;
        if (State == PttState.Idle) return Start(now);
        return Options.Mode == PushToTalkMode.Toggle ? Stop(StopReason.Key, now) : null;
    }

    public PttEvent? KeyUp(DateTime now)
    {
        var wasDown = _keyDown;
        _keyDown = false;
        if (!wasDown) return null;
        return Options.Mode == PushToTalkMode.Hold && State == PttState.Listening ? Stop(StopReason.Key, now) : null;
    }

    /// <summary>One microphone level reading (RMS, 0..1).</summary>
    public void AudioLevel(float level, DateTime now)
    {
        if (State != PttState.Listening) return;
        if (now - _start < Options.StartGrace) return; // the start tone must not count as speech
        if (level > _peak) _peak = level;
        if (level < Options.SpeechThreshold) return;
        _heardSpeech = true;
        _lastSpeech = now;
    }

    public PttEvent? Tick(DateTime now)
    {
        if (State != PttState.Listening) return null;
        if (now - _start >= Options.MaxLength) return Stop(StopReason.MaxLength, now);
        if (Options.Mode != PushToTalkMode.Toggle && !_fromButton) return null; // in hold mode the key decides
        if (_heardSpeech && now - _lastSpeech >= Options.SilenceStop) return Stop(StopReason.Silence, now);
        if (!_heardSpeech && now - _start >= Options.NoSpeech) return Stop(StopReason.NoSpeech, now);
        return null;
    }

    /// <summary>The HUD's Talk button: starts or stops, and ends by itself on silence even in hold mode.</summary>
    public PttEvent? Toggle(DateTime now)
    {
        if (!Enabled) return null;
        if (State == PttState.Listening) return Stop(StopReason.Key, now);
        var started = Start(now);
        _fromButton = true;
        return started;
    }

    public PttEvent? Cancel(DateTime now) => State == PttState.Listening ? Stop(StopReason.Cancelled, now) : null;

    private ListeningStarted Start(DateTime now)
    {
        State = PttState.Listening;
        _start = now;
        _lastSpeech = now;
        _heardSpeech = false;
        _peak = 0;
        _fromButton = false;
        return new ListeningStarted(now);
    }

    private ListeningStopped Stop(StopReason reason, DateTime now)
    {
        State = PttState.Idle;
        return new ListeningStopped(reason, now - _start, _heardSpeech, _peak);
    }
}
