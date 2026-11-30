using System.Runtime.Versioning;
using Jarvis.App;
using Jarvis.Core.Hud;
using Jarvis.Core.Infrastructure;

[assembly: SupportedOSPlatform("windows10.0.17763")]

var paths = AppPaths.Find(AppContext.BaseDirectory);
var log = new EventLog(paths.Logs);

using var single = new Mutex(true, @"Local\SalemJarvisV3", out var firstInstance);
if (!firstInstance)
{
    // After "Restart", the old copy is still closing: wait for it instead of giving up.
    var acquired = false;
    if (args.Contains("--after-restart"))
    {
        try
        {
            acquired = single.WaitOne(TimeSpan.FromSeconds(15));
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
    }
    if (!acquired && args.Contains("--doctor"))
    {
        // JARVIS is already running: ask it to run the health check and open the report.
        Directory.CreateDirectory(paths.Data);
        File.WriteAllText(Path.Combine(paths.Data, "run-doctor"), DateTime.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        return 0;
    }
    if (!acquired)
    {
        log.Write("JARVIS V3 is already running; this second copy closed.");
        return 0;
    }
}

try
{
    Native.SetProcessDpiAwarenessContext(-4); // per-monitor v2: crisp tray orb on both monitors
    var moved = LocalFolders.Migrate(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    if (moved.Length > 0) log.Write(moved);

    var config = ConfigLayers.Load(paths.ConfigFile, paths.UserSettingsFile, out var problems);
    problems.AddRange(config.Validate());
    Jarvis.Core.Config.Owner.Name = config.OwnerName;

    log.Write($"JARVIS V3 starting from {paths.Root}{(File.Exists(paths.UserSettingsFile) ? " (with HUD settings from config/user-settings.json)" : "")}");
    using var app = new JarvisApp(config, paths, log, problems);
    return app.Run();
}
catch (Exception ex)
{
    log.Write($"JARVIS V3 crashed: {ex}");
    return 1;
}
finally
{
    try
    {
        single.ReleaseMutex();
    }
    catch (ApplicationException)
    {
    }
}
