namespace Jarvis.Core.Audio;

/// <summary>
/// Turns the voice detector's yes/no into the loudness the rest of JARVIS already understands, so the
/// silence timer, "no speech heard" and live words all follow real speech instead of noise.
/// speaking: null when there's no detector (the plain loudness is used, as before).
/// </summary>
public static class VoiceGate
{
    public static float Level(float raw, bool? speaking, float threshold) => speaking switch
    {
        null => raw,
        true => Math.Max(raw, threshold),           // quiet speech still counts
        false => Math.Min(raw, threshold * 0.5f),   // a fan, a game or typing doesn't
    };
}
