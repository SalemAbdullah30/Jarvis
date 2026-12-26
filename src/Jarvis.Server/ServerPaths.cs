using Jarvis.Core.Infrastructure;

namespace Jarvis.Server;

/// <summary>
/// The JARVIS server folder (normally /opt/jarvis): config/server.json, tools/, models/, data/. Found from
/// JARVIS_HOME, then by walking up from the program, then /opt/jarvis.
/// </summary>
internal static class ServerPaths
{
    public const string DefaultRoot = "/opt/jarvis";

    public static AppPaths Find()
    {
        var env = Environment.GetEnvironmentVariable("JARVIS_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return new AppPaths(Path.GetFullPath(env));
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "config", "server.json"))) return new AppPaths(dir.FullName);
        return new AppPaths(DefaultRoot);
    }

    public static string ConfigFile(AppPaths paths) => Path.Combine(paths.Root, "config", "server.json");
    public static string PersonaFile(AppPaths paths) => Path.Combine(paths.Root, "config", "persona.md");
    public static string ServerNotesFile(AppPaths paths) => Path.Combine(paths.Root, "config", "server-persona.md");
    public static string ControlKeyFile(AppPaths paths) => Path.Combine(paths.Data, "control.key");
    /// <summary>The desktop helper's key: owned by the desktop's user, readable by group jarvis (the service), nobody else.</summary>
    public static string DesktopKeyFile(AppPaths paths) => Path.Combine(paths.Root, "desktop.key");

    /// <summary>What JARVIS shows n8n: the same as in n8n's credential "Jarvis Webhook Key". Root's, readable by group jarvis.</summary>
    public static string N8nKeyFile(AppPaths paths) => Path.Combine(paths.Root, "n8n.key");

    /// <summary>The key for n8n, or null: not there, or other accounts can read it (then it isn't a secret any more).</summary>
    public static string? N8nKey(AppPaths paths)
    {
        var file = N8nKeyFile(paths);
        try
        {
            if (!File.Exists(file)) return null;
            if ((File.GetUnixFileMode(file) & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) == 0) return File.ReadAllText(file).Trim();
            Log.Write($"{file} can be read by every account, so it isn't used: chmod 640 it, or make a new key.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Can't read {file}: {ex.GetType().Name}."); }
        return null;
    }

    /// <summary>Writes a file only this account can read (secrets: paired devices, the control key).</summary>
    public static void WritePrivate(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, text);
        File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, file, overwrite: true);
    }
}

/// <summary>Plain lines to standard output; systemd keeps them in the journal (journalctl -u jarvis).</summary>
internal static class Log
{
    private static readonly Lock Gate = new();

    public static void Write(string line)
    {
        lock (Gate) Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
    }
}
