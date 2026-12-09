namespace Jarvis.Core.Audio;

/// <summary>Turns what the microphone delivered in one turn into a plain explanation when something is wrong.</summary>
public static class MicDiagnosis
{
    public static string? Problem(int buffers, float peak, string micName) =>
        buffers == 0
            ? $"\"{micName}\" sent no audio at all. It may be unplugged, or another app may be holding it exclusively."
            : peak == 0f
                ? $"\"{micName}\" sent pure silence (every sample was zero): it is muted, or it is a virtual mic " +
                  "(Voicemod, Sonar, Steam) that isn't passing sound. Set audio.microphone_name to your real mic, e.g. \"Example Headset 7\"."
                : null;

    /// <summary>
    /// Practically nothing came in (peak under 0.0005: about -66 dB). A headset's noise gate gets this low while he's quiet,
    /// so one turn proves nothing; several turns he started himself in a row do.
    /// </summary>
    public static bool NearSilent(float peak) => peak < 0.0005f;

    /// <summary>After that many silent turns he started himself, he's told once (6 Dec: Mouse 5 pressed eight times into a silent mic).</summary>
    public const int SilentTurnsBeforeNotice = 2;

    /// <summary>
    /// Whether a silent turn is a real try: one he stopped himself within a couple of seconds was a tap by mistake or a
    /// change of mind (9 Dec, in a game: Mouse 5 tapped twice, 1.8 s and 0.2 s, and he was told his mic was silent).
    /// </summary>
    public static bool RealTry(bool stoppedByKey, double seconds) => !stoppedByKey || seconds >= 2.5;

    private static readonly string[] Virtual = ["voicemod", "sonar", "steam streaming", "ivcam", "virtual", "cable", "nvidia broadcast", "vb-audio"];

    /// <summary>What to tell him: the mic sends silence, and which real mic to pick instead, if there is one.</summary>
    public static string SilentNotice(string micName, IReadOnlyList<string> deviceNames)
    {
        var real = deviceNames.FirstOrDefault(d => !Virtual.Any(v => d.Contains(v, StringComparison.OrdinalIgnoreCase))
                                                   && !d.Equals(micName, StringComparison.OrdinalIgnoreCase));
        var pick = real is null ? "pick your real mic" : $"pick \"{Plain(real)}\"";
        return $"I can't hear anything from {Plain(micName)}. If you're talking, it's muted or it's the wrong mic: {pick} in HUD, Settings, Audio.";
    }

    // "Microphone (Arctis Nova 7)" → "Arctis Nova 7"; "Windows default microphone" stays.
    private static string Plain(string name)
    {
        var open = name.IndexOf('(');
        var close = name.LastIndexOf(')');
        return open >= 0 && close > open + 1 ? name[(open + 1)..close].Trim() : name.Trim();
    }

    /// <summary>Picks the first device whose name contains <paramref name="namePart"/>; -1 means the Windows default.</summary>
    public static int Choose(IReadOnlyList<string> deviceNames, string? namePart)
    {
        if (string.IsNullOrWhiteSpace(namePart)) return -1;
        var wanted = namePart.Trim();
        for (var i = 0; i < deviceNames.Count; i++)
            if (deviceNames[i].Contains(wanted, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
