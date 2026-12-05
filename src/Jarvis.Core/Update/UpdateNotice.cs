namespace Jarvis.Core.Update;

/// <summary>
/// What JARVIS says and shows when an update is waiting, like any app that updates itself: a notification by the
/// clock that installs it when clicked, and one spoken line. Nothing is installed until Salem clicks or says so.
/// </summary>
public static class UpdateNotice
{
    /// <summary>The notification's title.</summary>
    public const string Title = "JARVIS update";

    /// <summary>The notification's text. <paramref name="what"/> is "3 changes" or "version 3.2.0".</summary>
    public static string Notification(string what) =>
        $"I have an update ({what}). Click here to install it, or say \"update yourself\".";

    /// <summary>The spoken line, said once per update and never during a game or in quiet mode.</summary>
    public static string Spoken(string owner) =>
        $"{(owner.Length > 0 ? owner + ", " : "")}I think I have an update. Just say update yourself, and I'll update myself.";

    /// <summary>What the update is: "version 3.2.0" for a release, "3 changes" for new commits.</summary>
    public static string What(string? version, int changes) =>
        version is { Length: > 0 } v ? $"version {v}" : UpdateCheck.Changes(Math.Max(1, changes));
}
