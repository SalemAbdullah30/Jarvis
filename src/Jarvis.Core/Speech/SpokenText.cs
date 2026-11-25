using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>Prepares a reply for the speech engine: one line, nothing it would read out oddly.</summary>
public static partial class SpokenText
{
    public const int MaxCharacters = 600;

    public static string Prepare(string reply)
    {
        var text = Urls().Replace(reply, "the link");
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        text = Spaces().Replace(text, " ").Trim();
        if (text.Length <= MaxCharacters) return text;
        var cut = text.LastIndexOfAny(['.', '!', '?'], MaxCharacters);
        return cut > 100 ? text[..(cut + 1)] : text[..MaxCharacters];
    }

    /// <summary>Piper's arguments. length_scale is the inverse of speed (smaller = faster).</summary>
    public static IReadOnlyList<string> PiperArguments(string model, string outputFile, double speed) =>
    [
        "--model", model,
        "--output_file", outputFile,
        "--length_scale", (1.0 / Math.Clamp(speed, 0.5, 2.0)).ToString("0.###", CultureInfo.InvariantCulture),
        "--sentence_silence", "0.15",
        "--quiet",
    ];

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Urls();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
