using System.Runtime.Versioning;
using Jarvis.App;
using Jarvis.Core.Config;
using Jarvis.Core.Infrastructure;

[assembly: SupportedOSPlatform("windows10.0.17763")]

var paths = AppPaths.Find(AppContext.BaseDirectory);
var log = new EventLog(paths.Logs);

using var single = new Mutex(true, @"Local\SalemJarvisV3", out var firstInstance);
if (!firstInstance)
{
    log.Write("JARVIS V3 is already running; this second copy closed.");
    return 0;
}

try
{
    Native.SetProcessDpiAwarenessContext(-4); // per-monitor v2: crisp tray orb on both monitors

    var config = JarvisConfig.LoadOrDefault(paths.ConfigFile, out var loadProblem);
    var problems = new List<string>();
    if (loadProblem is not null) problems.Add(loadProblem);
    problems.AddRange(config.Validate());

    log.Write($"JARVIS V3 starting from {paths.Root}");
    using var app = new JarvisApp(config, paths, log, problems);
    return app.Run();
}
catch (Exception ex)
{
    log.Write($"JARVIS V3 crashed: {ex}");
    return 1;
}
