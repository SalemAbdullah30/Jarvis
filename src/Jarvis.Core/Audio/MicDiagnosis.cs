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
