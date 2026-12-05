using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Modes;

namespace Jarvis.Core.Speech;

public sealed record SpeechResult(bool Ok, string Text, string? Error = null);

/// <summary>Talks to whisper.cpp's whisper-server running on this PC (127.0.0.1 only).</summary>
public sealed class WhisperClient(HttpClient http)
{
    /// <summary>True once the server has finished loading its model.</summary>
    public async Task<bool> IsReadyAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync("health", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return body.Contains("ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<SpeechResult> TranscribeAsync(byte[] wav, string? vocabulary, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        form.Add(new StringContent("0.0"), "temperature");
        form.Add(new StringContent("0.2"), "temperature_inc");
        form.Add(new StringContent("json"), "response_format");
        if (!string.IsNullOrWhiteSpace(vocabulary)) form.Add(new StringContent(vocabulary), "prompt");
        try
        {
            using var response = await http.PostAsync("inference", form, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new SpeechResult(false, "", $"speech-to-text answered {(int)response.StatusCode}: {Short(body)}");
            var json = JsonNode.Parse(body);
            if (json?["error"] is { } error) return new SpeechResult(false, "", $"speech-to-text error: {error}");
            return new SpeechResult(true, Transcript.Clean(json?["text"]?.GetValue<string>() ?? ""));
        }
        catch (HttpRequestException)
        {
            return new SpeechResult(false, "", "the speech-to-text server isn't running.");
        }
        catch (JsonException)
        {
            return new SpeechResult(false, "", "speech-to-text sent back something that isn't JSON.");
        }
    }

    private static string Short(string text) => text.Length > 200 ? text[..200] + "…" : text;
}

public static partial class Transcript
{
    /// <summary>Removes Whisper's non-speech tags ([BLANK_AUDIO], (music), *sigh*) and extra spaces.</summary>
    public static string Clean(string raw)
    {
        var text = Tags().Replace(raw, " ");
        text = Spaces().Replace(text, " ").Trim();
        return text.Any(char.IsLetterOrDigit) ? text : "";
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>When a helper process (the speech server) should be running, from the mode's model rule.</summary>
public static class SidecarPolicy
{
    /// <summary>
    /// In a game, speech-to-text and the voice stay this long after he last talked, then go: on 5 Dec (Minecraft) they
    /// were unloaded after every answer and loaded again for the next one, two to three seconds each turn.
    /// </summary>
    public static readonly TimeSpan GamingGrace = TimeSpan.FromSeconds(90);

    public static bool ShouldStop(ModelResidency residency, DateTime lastUsed, DateTime now, TimeSpan keepWarm, bool busy) =>
        !busy && residency switch
        {
            ModelResidency.OnDemand => now - lastUsed >= GamingGrace,
            ModelResidency.KeepWarm => now - lastUsed >= keepWarm,
            _ => false,
        };

    public static bool ShouldPreload(ModelResidency residency) => residency == ModelResidency.Preload;
}
