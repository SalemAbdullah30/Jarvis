namespace Jarvis.Core.Update;

/// <summary>
/// Where this PC's copy of JARVIS stands against GitHub. Only the outcome matters to the owner:
/// up to date, an update he can apply, an update that would overwrite his own edits or conflicts with
/// commits GitHub doesn't have, or no way to check (no network, or GitHub asks for sign-in).
/// </summary>
public enum UpdateState { CantCheck, UpToDate, Available, Blocked }

public sealed record UpdateStatus(UpdateState State, int Behind, string Say);

public static class UpdateCheck
{
    /// <summary>
    /// Works out the state from three git results: whether the fetch from GitHub worked, the output of
    /// "rev-list --left-right --count HEAD...origin/main" (ahead and behind), and the output of
    /// "diff --numstat" for real edits (zero-change lines, such as file-mode noise, are ignored).
    /// </summary>
    public static UpdateStatus Decide(bool fetched, string countsOutput, string numstatOutput)
    {
        if (!fetched) return new UpdateStatus(UpdateState.CantCheck, 0, "I couldn't reach GitHub, so I can't tell whether there's an update.");
        var counts = ParseCounts(countsOutput);
        if (counts is null) return new UpdateStatus(UpdateState.CantCheck, 0, "I couldn't read how this copy compares with GitHub.");
        var (ahead, behind) = counts.Value;
        if (behind == 0) return new UpdateStatus(UpdateState.UpToDate, 0, "JARVIS is up to date.");
        if (ahead > 0)
            return new UpdateStatus(UpdateState.Blocked, behind,
                $"There's an update on GitHub, but this copy has {Changes(ahead)} that GitHub doesn't, so it can't be pulled cleanly. Push those first, then say update yourself.");
        var edits = RealEdits(numstatOutput);
        if (edits.Count > 0)
            return new UpdateStatus(UpdateState.Blocked, behind,
                $"There's an update ({Changes(behind)}), but you have edits in {Names(edits)} that it would overwrite. Commit or stash them, then say update yourself.");
        return new UpdateStatus(UpdateState.Available, behind,
            $"There's a new JARVIS update: {Changes(behind)} on GitHub. Say update yourself, or click Update in Settings.");
    }

    /// <summary>"0\t3" (commits only here, commits only on GitHub) → (0, 3). Null when the text isn't two numbers.</summary>
    public static (int Ahead, int Behind)? ParseCounts(string output)
    {
        var parts = output.Split(['\t', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var ahead) || !int.TryParse(parts[1], out var behind)) return null;
        return (ahead, behind);
    }

    /// <summary>The files with real changes in "git diff --numstat" output ("added\tdeleted\tpath"). Binary files count as changed.</summary>
    public static IReadOnlyList<string> RealEdits(string numstat)
    {
        var files = new List<string>();
        foreach (var line in numstat.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\t');
            if (fields.Length < 3) continue;
            var binary = fields[0] == "-" || fields[1] == "-";
            if (!binary && int.TryParse(fields[0], out var added) && int.TryParse(fields[1], out var deleted) && added + deleted == 0) continue;
            files.Add(fields[2]);
        }
        return files;
    }

    public static string Changes(int count) => count == 1 ? "1 change" : $"{count} changes";

    private static string Names(IReadOnlyList<string> files) =>
        files.Count <= 3 ? string.Join(", ", files) : $"{string.Join(", ", files.Take(3))} and {files.Count - 3} more";
}
