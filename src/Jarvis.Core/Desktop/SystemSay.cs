using System.Globalization;

namespace Jarvis.Core.Desktop;

/// <summary>
/// What he says about the PC's memory and processor, short enough to hear: "You're using 20 of 32 gigabytes, 63
/// percent. Brave and Claude use the most." The full numbers stay in the written answer (the HUD and the log); the
/// voice gets the gist and the apps he'd recognise (9 Dec: he read out "RAM: 20.3 of 32 GB used (63%). CPU: 13% over
/// the last half second. Most memory: Wolskill 2472 MB, Brave 2422 MB, Claude 1860 MB, Svchost 1572 MB…").
/// </summary>
public static class SystemSay
{
    /// <summary>Windows' own background processes: true, but not what anyone means by "what's using my RAM".</summary>
    private static readonly HashSet<string> Background = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "System", "Registry", "Memory Compression", "Idle", "dwm", "csrss", "lsass", "services", "smss", "wininit", "winlogon",
        "fontdrvhost", "conhost", "RuntimeBroker", "SearchHost", "SearchIndexer", "MsMpEng", "Secure System", "vmmem", "vmmemWSL", "WmiPrvSE",
        "audiodg", "spoolsv", "sihost", "taskhostw", "ctfmon", "dllhost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost",
    };

    /// <summary>"You're using 20 of 32 gigabytes of RAM, 63 percent, and the processor is at 13 percent. Brave and Claude use the most."</summary>
    public static string Status(double usedGb, double totalGb, uint loadPercent, double cpuPercent, IEnumerable<(string Name, double Mb)> top)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"You're using {Math.Round(usedGb):0} of {Math.Round(totalGb):0} gigabytes of RAM, {loadPercent} percent, and the processor is at {Math.Round(cpuPercent):0} percent.");
        var names = Apps(top).Take(2).ToList();
        return names.Count switch
        {
            0 => line,
            1 => $"{line} {names[0]} uses the most.",
            _ => $"{line} {names[0]} and {names[1]} use the most.",
        };
    }

    /// <summary>"Brave uses the most, about 2.4 gigabytes, then Claude with 1.9 and Steam with 0.8."</summary>
    public static string Top(IEnumerable<(string Name, double Mb)> top)
    {
        var list = top.Where(p => !Background.Contains(p.Name)).Take(3).ToList();
        if (list.Count == 0) return "Nothing stands out right now.";
        static string Gb(double mb) => (mb / 1024).ToString(mb >= 10240 ? "0" : "0.0", CultureInfo.InvariantCulture);
        var first = $"{AppNames.Display(list[0].Name)} uses the most, about {Gb(list[0].Mb)} gigabytes";
        if (list.Count == 1) return first + ".";
        var rest = list.Skip(1).Select(p => $"{AppNames.Display(p.Name)} with {Gb(p.Mb)}").ToList();
        return $"{first}, then {string.Join(" and ", rest)}.";
    }

    /// <summary>The top users, Windows' own background processes left out.</summary>
    private static IEnumerable<string> Apps(IEnumerable<(string Name, double Mb)> top) =>
        top.Where(p => !Background.Contains(p.Name)).Select(p => AppNames.Display(p.Name));
}
