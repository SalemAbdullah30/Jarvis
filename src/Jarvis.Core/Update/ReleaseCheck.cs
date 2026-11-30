namespace Jarvis.Core.Update;

/// <summary>
/// For a copy that is not a Git checkout (a portable folder or a ZIP): compares GitHub's newest published release
/// with the version running. It only reads an answer; nothing is downloaded or installed.
/// </summary>
public static class ReleaseCheck
{
    /// <param name="fetched">Whether GitHub answered.</param>
    /// <param name="latest">The newest published release, or null when there is none.</param>
    /// <param name="running">The version of this copy, such as 3.1.0.</param>
    public static UpdateStatus Decide(bool fetched, ReleaseInfo? latest, string running)
    {
        if (!fetched)
            return new UpdateStatus(UpdateState.CantCheck, 0, "I couldn't reach GitHub to look for a new release, so I can't say yet.");
        if (latest is null)
            return new UpdateStatus(UpdateState.CantCheck, 0, "GitHub has no published JARVIS release to compare with yet.");
        if (Releases.IsNewer(latest.Version, running))
            return new UpdateStatus(UpdateState.Available, 1,
                $"JARVIS {latest.Version} is out, and this copy is {running}. Get it from the release page. I won't install it myself.");
        return new UpdateStatus(UpdateState.UpToDate, 0, $"You have the latest JARVIS ({running}).");
    }
}
