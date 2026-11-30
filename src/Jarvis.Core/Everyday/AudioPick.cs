using System.Text.RegularExpressions;

namespace Jarvis.Core.Everyday;

/// <summary>
/// Which sound device he means: "my headset" → "Headset Earphone (Example Headset 7)", "speakers" →
/// "Speakers (Realtek(R) Audio)", "the monitor" → "LG ULTRAGEAR (NVIDIA High Definition Audio)".
/// </summary>
public static partial class AudioPick
{
    private static readonly (string Spoken, string[] Means)[] Kinds =
    [
        ("headset", ["headset", "headphone", "headphones", "earphone", "earphones", "arctis", "hyperx", "steelseries", "logitech", "astro", "corsair", "razer"]),
        ("headphones", ["headphone", "headphones", "headset", "earphone", "earphones", "airpods", "buds"]),
        ("earbuds", ["buds", "airpods", "earbuds", "earphone", "earphones", "galaxy"]),
        ("speakers", ["speaker", "speakers", "realtek", "logitech"]),
        ("monitor", ["nvidia", "amd", "intel", "hdmi", "displayport", "display", "monitor"]),
        ("tv", ["tv", "nvidia", "hdmi", "samsung", "lg", "sony"]),
        ("bluetooth", ["bluetooth", "hands-free", "stereo", "airpods", "buds"]),
        ("mic", ["microphone", "mic"]),
    ];

    /// <summary>The index of the best match in names, or -1.</summary>
    public static int Best(IReadOnlyList<string> names, string spoken)
    {
        var s = Clean(spoken);
        if (s.Length == 0) return -1;
        var words = Words(s);
        var best = (-1, 0);
        for (var i = 0; i < names.Count; i++)
        {
            var name = Clean(names[i]);
            var nameWords = Words(name);
            var score = 0;
            if (name == s) score = 100;
            else if (s.Length >= 3 && name.Contains(s, StringComparison.Ordinal)) score = 80;
            score += words.Count(w => nameWords.Any(n => n == w || (w.Length >= 4 && n.StartsWith(w, StringComparison.Ordinal)))) * 20;
            foreach (var (kind, means) in Kinds)
                if (words.Contains(kind) && means.Any(m => nameWords.Contains(m))) score += 15;
            if (score > best.Item2) best = (i, score);
        }
        return best.Item2 >= 15 ? best.Item1 : -1;
    }

    private static string Clean(string s) => Spaces().Replace(NonWord().Replace(s.ToLowerInvariant().Replace("(r)", ""), " "), " ").Trim()
        .Replace("my ", "").Replace("the ", "");

    private static HashSet<string> Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).ToHashSet();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
