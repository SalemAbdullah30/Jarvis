using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Update;

/// <summary>The newest published release of JARVIS, as GitHub describes it, with the files attached to it.</summary>
public sealed record ReleaseInfo(string Version, string Name, string Notes, string Url, DateTime Published, IReadOnlyList<ReleaseAsset>? Assets = null);

/// <summary>A file attached to a release: its name, its download address and its size in bytes.</summary>
public sealed record ReleaseAsset(string Name, string Url, long Size);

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
            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var a in list.EnumerateArray())
                    if (a.ValueKind == JsonValueKind.Object && Text(a, "name") is { Length: > 0 } name && Text(a, "browser_download_url") is { Length: > 0 } link)
                        assets.Add(new ReleaseAsset(name, link, a.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) ? bytes : 0));
            return new ReleaseInfo(version, Text(root, "name"), Text(root, "body"), url.StartsWith("https://", StringComparison.Ordinal) ? url : htmlFallback, published, assets);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The ZIP that updates this kind of copy: the portable one (JARVIS.exe, no source) or the source one (it is built
    /// here), plus SHA256SUMS.txt to check it against. Only files on this repository's own GitHub release download
    /// address count, so a release can't point the update anywhere else. Null when either file is missing.
    /// </summary>
    public static (ReleaseAsset Zip, ReleaseAsset Sums)? UpdateFiles(ReleaseInfo release, string repo, bool portable)
    {
        if (!ValidRepo(repo) || release.Assets is not { Count: > 0 } assets) return null;
        var home = $"https://github.com/{repo}/releases/download/";
        bool Ours(ReleaseAsset a) => a.Url.StartsWith(home, StringComparison.OrdinalIgnoreCase) && !a.Url.Contains("..", StringComparison.Ordinal);
        var want = $"JARVIS-{release.Version}-{(portable ? "win-x64" : "source")}.zip";
        // From 3.3.0 the portable download is just "JARVIS.zip" (one name for friends, whatever the version).
        var zip = assets.FirstOrDefault(a => Ours(a) && string.Equals(a.Name, want, StringComparison.OrdinalIgnoreCase))
                  ?? (portable ? assets.FirstOrDefault(a => Ours(a) && string.Equals(a.Name, "JARVIS.zip", StringComparison.OrdinalIgnoreCase)) : null);
        var sums = assets.FirstOrDefault(a => Ours(a) && string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        return zip is null || sums is null ? null : (zip, sums);
    }

    /// <summary>The SHA-256 for a file in SHA256SUMS.txt ("&lt;64 hex&gt;  name" or "&lt;hex&gt; *name"), lower case; null when it isn't listed.</summary>
    public static string? Checksum(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var m = SumLine().Match(line.Trim());
            if (m.Success && string.Equals(m.Groups[2].Value.Trim(), fileName, StringComparison.OrdinalIgnoreCase)) return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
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

    [GeneratedRegex(@"^([0-9A-Fa-f]{64})\s+\*?(.+)$")]
    private static partial Regex SumLine();
}
