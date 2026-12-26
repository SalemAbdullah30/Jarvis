using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>Something sound can come out of, as PipeWire lists it.</summary>
public sealed record SoundOutput(string Id, string Name, bool Current)
{
    /// <summary>The TV hangs on the graphics card, and is listed under that name.</summary>
    public string Said => Name.Contains("HDMI", StringComparison.Ordinal) || Name.Contains("DisplayPort", StringComparison.Ordinal) ? "the TV"
        : Name.StartsWith("Built-in", StringComparison.Ordinal) ? "the computer's own output" : Regex.Replace(Name, @"\s+(?:Analog|Digital) (?:Stereo|Surround).*$", "");
}

/// <summary>"Play the sound on the TV", "what can sound come out of?": read from "wpctl status", matched to what he said.</summary>
public static partial class SoundOutputs
{
    public static IReadOnlyList<SoundOutput> Read(string status)
    {
        var from = status.IndexOf("Sinks:", StringComparison.Ordinal);
        if (from < 0) return [];
        var to = status.IndexOf("Sources:", from, StringComparison.Ordinal);
        return [.. Line().Matches(to < 0 ? status[from..] : status[from..to]).Select(m => new SoundOutput(m.Groups["id"].Value, m.Groups["name"].Value.Trim(), m.Groups["now"].Success))];
    }

    /// <summary>Null when nothing, or more than one, can be meant.</summary>
    public static SoundOutput? Find(string spoken, IReadOnlyList<SoundOutput> all)
    {
        var s = Regex.Replace(spoken.Trim().ToLowerInvariant(), @"^(?:the|my)\s+", "");
        IEnumerable<SoundOutput> fit = Tv().IsMatch(s) ? all.Where(o => o.Said == "the TV") : Own().IsMatch(s) ? all.Where(o => o.Said.StartsWith("the computer", StringComparison.Ordinal))
            : Speaker().IsMatch(s) ? all.Where(o => !o.Said.StartsWith("the ", StringComparison.Ordinal)) : all.Where(o => AppMatcher.Best(s, [new DesktopApp(o.Id, o.Said)]) is not null);
        var some = fit.ToList();
        return some.Count == 1 ? some[0] : null;
    }

    public static string List(IReadOnlyList<SoundOutput> all) => all.Count == 0 ? "I don't see anything sound can come out of."
        : $"Sound can go to {string.Join(", ", all.Select(o => o.Said + (o.Current ? " (in use now)" : "")))}.";

    [GeneratedRegex(@"^[^\w*\n]*(?<now>\*)?\s*(?<id>\d+)\.\s+(?<name>.+?)\s+\[vol", RegexOptions.Multiline)] private static partial Regex Line();
    [GeneratedRegex(@"\b(?:tv|television|hdmi|monitor|screen)\b")] private static partial Regex Tv();
    [GeneratedRegex(@"\b(?:built[ -]?in|computer|pc|optical|own)\b")] private static partial Regex Own();
    [GeneratedRegex(@"^(?:the |my )?(?:external |usb |bluetooth )?(?:speakers?|headphones?|headset|earphones)$")] private static partial Regex Speaker();
}
