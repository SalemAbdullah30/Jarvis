using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>
/// A microphone, by what stays the same when it's unplugged, moved to another USB port or the machine restarts: PipeWire's device name, which holds the
/// maker, the model and the serial number ("usb-Jieli_Technology_L80_00006F64096B22E7-00"). Never a card or node number.
/// </summary>
public sealed record RoomMic(string Id, string Node, string Name, bool Webcam);

/// <summary>What he chose for the room, in his app, on the dashboard or with "jarvis mic". Kept in data/room.json; it goes before server.json.</summary>
public sealed class RoomSettings
{
    /// <summary>"wake": waits for "Hey Jarvis", then a conversation. "addressed", "name", "off" as in server.json. Empty: as in server.json.</summary>
    public string Mode { get; set; } = "";
    public string Microphone { get; set; } = "";
    public string MicrophoneName { get; set; } = "";
    /// <summary>How sure the wake word must be: "low" (fewer false alarms), "normal" or "high" (hears him from further away).</summary>
    public string Sensitivity { get; set; } = "normal";
    /// <summary>How long he keeps listening without the wake word after the last thing said.</summary>
    public int ConversationSeconds { get; set; } = 45;
    /// <summary>Talking over him stops him. The wake word always does.</summary>
    public bool Interrupt { get; set; } = true;

    public void ApplyTo(ServerListenSettings listen)
    {
        if (Mode is "wake" or "addressed" or "name" or "off") listen.Mode = Mode;
        if (Microphone.Length > 0) (listen.RoomMicrophone, listen.RoomMicrophoneName) = (Microphone, MicrophoneName);
        listen.WakeSensitivity = Sensitivity;
        listen.ConversationSeconds = Math.Clamp(ConversationSeconds, 10, 180);
        listen.Interrupt = Interrupt;
    }

    /// <summary>One change from outside. Null when it's fine, else what's wrong with it.</summary>
    public string? Change(string what, string value)
    {
        switch (what)
        {
            case "mode" when value is "wake" or "addressed" or "name" or "off": Mode = value; return null;
            case "sensitivity" when value is "low" or "normal" or "high": Sensitivity = value; return null;
            case "conversation" when int.TryParse(value, out var s) && s is >= 10 and <= 180: ConversationSeconds = s; return null;
            case "interrupt" when value is "on" or "off": Interrupt = value == "on"; return null;
            default: return what is "mode" or "sensitivity" or "conversation" or "interrupt" ? $"\"{value}\" isn't possible for {what}." : $"There's no setting \"{what}\".";
        }
    }
}

public static partial class RoomAudio
{
    /// <summary>The virtual microphone PipeWire makes for him: the real one without echo and noise.</summary>
    public const string CleanMic = "jarvis.mic";

    /// <summary>openWakeWord's score (0 to 1) that counts as "Hey Jarvis".</summary>
    public static float WakeThreshold(string sensitivity) => sensitivity switch { "low" => 0.7f, "high" => 0.35f, _ => 0.5f };

    /// <summary>The real microphones in what "pw-dump" prints.</summary>
    public static IReadOnlyList<RoomMic> Mics(string dump)
    {
        JsonArray? all;
        try { all = JsonNode.Parse(dump) as JsonArray; }
        catch (JsonException) { return []; }
        var props = (all ?? []).Select(o => (Id: o?["id"]?.ToString(), P: o?["info"]?["props"] as JsonObject)).Where(x => x.P is not null).ToList();
        string S(JsonObject p, string key) => p[key]?.ToString() ?? "";
        var webcams = props.Where(x => S(x.P!, "media.class") == "Audio/Device" && S(x.P!, "device.form-factor") == "webcam").Select(x => x.Id).ToHashSet();
        return [.. props.Where(x => S(x.P!, "media.class") == "Audio/Source" && Node().IsMatch(S(x.P!, "node.name"))).Select(x =>
        {
            var node = S(x.P!, "node.name");
            return new RoomMic(Node().Match(node).Groups["id"].Value, node, Profile().Replace(S(x.P!, "node.description") is { Length: > 0 } d ? d : node, ""), webcams.Contains(S(x.P!, "device.id")));
        })];
    }

    /// <summary>The one he means by "L80"; null when none or several fit.</summary>
    public static RoomMic? Find(string said, IReadOnlyList<RoomMic> all)
    {
        if (all.FirstOrDefault(m => m.Id == said) is { } exact) return exact;
        var some = all.Where(m => said.Trim().Length > 1 && m.Name.Contains(said.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return some.Count == 1 ? some[0] : null;
    }

    public static bool ValidId(string id) => IdForm().IsMatch(id);

    /// <summary>
    /// The settings for PipeWire's own echo canceller (WebRTC's, on the processor), run as a small process of his. It listens to whatever plays on the output in
    /// use, his voice and music alike, and takes that out of the microphone. It never moves to another microphone by itself.
    /// </summary>
    public static string EchoConfig(string micNode) => $$"""
        context.properties = { log.level = 1 }
        context.spa-libs = { audio.convert.* = audioconvert/libspa-audioconvert support.* = support/libspa-support }
        context.modules = [
          { name = libpipewire-module-rt flags = [ ifexists nofail ] }
          { name = libpipewire-module-protocol-native }
          { name = libpipewire-module-client-node }
          { name = libpipewire-module-adapter }
          { name = libpipewire-module-echo-cancel
            args = {
              library.name = aec/libspa-aec-webrtc
              monitor.mode = true
              audio.rate = 48000
              audio.channels = 1
              aec.args = { webrtc.high_pass_filter = true webrtc.noise_suppression = true webrtc.gain_control = true webrtc.transient_suppression = true }
              capture.props = { node.name = "jarvis.mic.raw" target.object = "{{micNode}}" node.dont-fallback = true node.dont-move = true }
              source.props = { node.name = "{{CleanMic}}" node.description = "JARVIS microphone (no echo or noise)" priority.session = 0 }
              sink.props = { node.name = "jarvis.echo" node.description = "JARVIS echo reference" }
            } }
        ]
        """;

    /// <summary>What was said after the wake word. Whisper sometimes writes "Hey Travis" or "Hey, Service": after a real wake word the name goes anyway.</summary>
    public static string AfterWake(string text)
    {
        var t = text.Trim();
        // More than one: he said it again, or some of a call before it is in the sound.
        for (var i = 0; i < 3; i++)
        {
            var rest = Jarvis.Core.Speech.WakeWords.StripLeading(t);
            if (rest.Length == t.Length) break;
            t = rest;
        }
        if (t.Length == text.Trim().Length) t = AnyHey().Replace(t, "", 1);
        t = ListenGate.StripName(t).Trim();
        return t.Any(char.IsLetterOrDigit) ? char.ToUpperInvariant(t[0]) + t[1..] : "";
    }

    /// <summary>Whether what the mic heard while he talked is his own voice coming back: nearly all of its words are in what he was saying.</summary>
    public static bool OwnVoice(string heard, string saying)
    {
        var words = Word().Matches(heard.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (words.Count < 3 || saying.Length == 0) return false;
        var his = Word().Matches(saying.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        return words.Count(his.Contains) >= 0.8 * words.Count;
    }

    [GeneratedRegex(@"^alsa_input\.(?<id>[^\s""]+)\.[^.\s""]+$")] private static partial Regex Node();
    [GeneratedRegex(@"\s+(?:Analog |Digital )?(?:Mono|Stereo|Surround)\b.*$")] private static partial Regex Profile();
    [GeneratedRegex(@"^[\w.:\-]{3,160}$")] private static partial Regex IdForm();
    [GeneratedRegex(@"^(?:hey|hay|hei|hi|heh?)[\s,]+[\w']+(?:[\s,.!?;:-]+|$)", RegexOptions.IgnoreCase)] private static partial Regex AnyHey();
    [GeneratedRegex(@"[\w']+")] private static partial Regex Word();
}

/// <summary>
/// Makes a quiet microphone loud enough for the voice detector and whisper (the L80 gives ordinary speech at about -50 dB). Goes down at once when it
/// would get too loud, and comes back slowly, so a shout isn't cut and a sentence keeps one loudness.
/// </summary>
public sealed class AutoGain
{
    private const float Top = 0.7f * 32768, Most = 8f;
    public float Gain { get; private set; } = Most;

    public void Apply(Span<byte> pcm16)
    {
        var peak = 1;
        for (var i = 0; i + 1 < pcm16.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)(short)(pcm16[i] | (pcm16[i + 1] << 8))));
        Gain = Math.Max(1f, Math.Min(Math.Min(Most, Gain * 1.02f), Top / peak));
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            var v = (short)Math.Clamp((short)(pcm16[i] | (pcm16[i + 1] << 8)) * Gain, short.MinValue, short.MaxValue);
            (pcm16[i], pcm16[i + 1]) = ((byte)v, (byte)(v >> 8));
        }
    }
}

/// <summary>
/// openWakeWord's scores, one each 80 ms, turned into "he said it", once. A clear score counts at once; a lower one needs a second in a row. After that
/// it's quiet for a moment, because the score stays high until the words have left its two-second memory.
/// </summary>
public sealed class WakeGate(float threshold)
{
    private int _near;
    private int _rest;

    public bool Hear(float score)
    {
        if (_rest > 0) { _rest--; return false; }
        _near = score >= threshold ? _near + 1 : 0;
        if (_near < 2 && score < Math.Min(0.95f, threshold + 0.3f)) return false;
        _near = 0;
        _rest = 25; // two seconds
        return true;
    }
}
