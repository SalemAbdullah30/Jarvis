using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Update;

/// <summary>The newest published release of JARVIS, as GitHub describes it.</summary>
public sealed record ReleaseInfo(string Version, string Name, string Notes, string Url, DateTime Published);

/// <summary>
/// Reads GitHub's "latest release" answer and decides whether it is newer than the copy running. Only the
/// public GitHub API is read, and only when Salem turns updates on; nothing is downloaded or installed here.
/// </summary>
public static partial class Releases
{
    /// <summary>The API address for a repository written as owner/name, or null when the name is not a valid one.</summary>
    public static string? LatestUrl(string repo)
    {
        if (!ValidRepo(repo)) return null;
        return $"https://api.github.com/repos/{repo}/releases/latest";
    }

    public static bool ValidRepo(string? repo) => repo is not null && OwnerRepo().IsMatch(repo);

    /// <summary>The release, or null for a draft, a pre-release, or an answer that isn't a release.</summary>
    public static ReleaseInfo? Parse(string json, string htmlFallback = "https://github.com")
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            var tag = Text(root, "tag_name");
            var version = Numbers(tag);
            if (version is null) return null;
            var published = DateTime.TryParse(Text(root, "published_at"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var p) ? p : DateTime.MinValue;
            var url = Text(root, "html_url");
            return new ReleaseInfo(version, Text(root, "name"), Text(root, "body"), url.StartsWith("https://", StringComparison.Ordinal) ? url : htmlFallback, published);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the release's version is higher than the running one. Compares major.minor.patch.</summary>
    public static bool IsNewer(string latest, string running)
    {
        var a = Parts(latest);
        var b = Parts(running);
        if (a is null || b is null) return false;
        for (var i = 0; i < 3; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }

    /// <summary>The first few lines of the release notes, as one line for speech: no markdown, no links.</summary>
    public static string Summary(string notes, int max = 280)
    {
        var lines = notes.Split('\n')
            .Select(l => l.Trim().TrimStart('#', '-', '*', '•', ' ').Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("<", StringComparison.Ordinal))
            .Take(3);
        var text = Link().Replace(string.Join(". ", lines), "$1").Replace("`", "").Replace("*", "");
        text = Spaces().Replace(text, " ").Trim();
        return text.Length <= max ? text : text[..max].Trim() + "…";
    }

    private static string? Numbers(string? tag)
    {
        var parts = Parts(tag ?? "");
        return parts is null ? null : $"{parts[0]}.{parts[1]}.{parts[2]}";
    }

    /// <summary>"v3.1.0" → [3, 1, 0]; missing parts count as 0; null when there is no leading number.</summary>
    private static int[]? Parts(string text)
    {
        var m = Version().Match(text);
        if (!m.Success) return null;
        var result = new int[3];
        for (var i = 0; i < 3; i++)
            result[i] = i + 1 < m.Groups.Count && m.Groups[i + 1].Success && int.TryParse(m.Groups[i + 1].Value, out var n) ? n : 0;
        return result;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,39}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex OwnerRepo();

    [GeneratedRegex(@"^v?(\d+)(?:\.(\d+))?(?:\.(\d+))?")]
    private static partial Regex Version();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
