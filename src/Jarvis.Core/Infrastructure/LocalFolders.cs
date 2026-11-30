namespace Jarvis.Core.Infrastructure;

/// <summary>
/// JARVIS's own folder in %LOCALAPPDATA% (the browser token, Piper voices copied from an older install).
/// Before 3.1.0 it was called SalemJarvis. <see cref="Migrate"/> brings the old folder across once, and it never
/// overwrites a file: nothing a user has is lost.
/// </summary>
public static class LocalFolders
{
    public const string Name = "JARVIS";
    public const string LegacyName = "SalemJarvis";

    /// <summary>A path (already expanded) written with the old folder name, now written with the new one.</summary>
    public static string Current(string expandedPath) =>
        expandedPath.Replace(@"\" + LegacyName + @"\", @"\" + Name + @"\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Renames the old folder when the new one doesn't exist (a rename on the same drive, so nothing is copied).
    /// When both exist, copies only the files the new folder lacks and keeps the old folder. Returns a sentence for
    /// the log, or "" when there was nothing to do. Never throws: a failure is reported and the old folder stays.
    /// </summary>
    public static string Migrate(string localAppData)
    {
        try
        {
            var from = Path.Combine(localAppData, LegacyName);
            var to = Path.Combine(localAppData, Name);
            if (!Directory.Exists(from)) return "";
            if (!Directory.Exists(to))
            {
                try
                {
                    Directory.Move(from, to);
                    return "Renamed the old SalemJarvis folder to JARVIS. Settings, tokens and voices are unchanged.";
                }
                catch (IOException)
                {
                    // Another drive, or a file in use: copy what is missing instead, and keep the old folder.
                }
            }
            var copied = CopyMissing(from, to);
            return $"Copied {copied} missing file(s) from the old SalemJarvis folder into JARVIS. The old folder is kept.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't move the old SalemJarvis folder ({ex.Message}). It is still in place.";
        }
    }

    /// <summary>Copies each file the target lacks. Existing files are never overwritten. Returns how many were copied.</summary>
    public static int CopyMissing(string from, string to)
    {
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
            copied++;
        }
        return copied;
    }
}
