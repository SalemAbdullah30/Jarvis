using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

public enum ServerAct
{
    /// <summary>Just his name ("Jarvis?"): "Yes, sir?" and keep listening.</summary>
    Attention,
    /// <summary>"Stand by", "that's all": stop listening without the name.</summary>
    EndConversation,
    /// <summary>"Stop", "quiet": stop talking.</summary>
    Stop,
    WakePc,
    PcStatus,
    ServerStatus,
    /// <summary>Looking into or changing something approved on one of his machines (Control.ControlDialog).</summary>
    Control,
    /// <summary>An approved n8n workflow, or whether n8n answers (Automations.AutomationDialog).</summary>
    Automation,
    /// <summary>His own tasks (Assistant.TaskTalk).</summary>
    Tasks,
    /// <summary>Comparing sources on the web (Assistant.ResearchTalk).</summary>
    Research,
    /// <summary>Reminders, timers, scheduled requests and routines (Assistant.AgendaTalk, RoutineBook).</summary>
    Agenda,
    /// <summary>The morning or evening briefing (Assistant.DayBrief).</summary>
    Briefing,
    /// <summary>"Remember that …", "what do you remember?", "forget …": kept in data/memory.json on this server.</summary>
    Memory,
    /// <summary>Something seen through a camera, just now (Vision.VisionTalk).</summary>
    Look,
    /// <summary>Something to do on the PC (he named it): passed to the JARVIS running there.</summary>
    ToPc,
    /// <summary>A plain order for this Ubuntu desktop ("close this", "open Firefox", "pause"): done at once.</summary>
    Desktop,
    /// <summary>Everything else: the model on the server answers, with tools for this desktop and its commands.</summary>
    Chat,
}

/// <summary>
/// What a request means on the server. The server does a few things itself by fixed rules (wake the PC, say whether
/// it's on, report on itself, plain desktop orders), passes requests that name the PC to the JARVIS on the PC, and
/// gives everything else to the model here, which has tools for this Ubuntu desktop and its commands (owner's request,
/// 22 Dec: "control everything on my Ubuntu home server").
/// </summary>
public static partial class ServerRouter
{
    public static ServerAct Route(string request)
    {
        var t = Regex.Replace(request.Trim().ToLowerInvariant(), @"[^\w\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return ServerAct.Attention;
        if (ListenGate.EndsListening(request)) return ServerAct.EndConversation;
        if (Stop().IsMatch(t)) return ServerAct.Stop;
        // Before the PC: "remember that my PC is upstairs" is a fact, not something to do there.
        if (MemoryOrders.Parse(request) is not null) return ServerAct.Memory;
        if (PcStatus().IsMatch(t)) return ServerAct.PcStatus;
        if (WakePc().IsMatch(t) && !Off().IsMatch(t)) return ServerAct.WakePc;
        if (ServerStatus().IsMatch(t)) return ServerAct.ServerStatus;
        // The time and date are on the server's own clock (the model is given it), so they don't need the PC.
        if (Clock().IsMatch(t)) return ServerAct.Chat;
        if (NamesPc().IsMatch(t)) return ServerAct.ToPc;
        if (DesktopDialog.AsksWhatWasDone(request) || ContextOrders.ParseAll(request).Count > 0) return ServerAct.Desktop;
        return ServerAct.Chat;
    }

    /// <summary>"Run the command df -h /" → "df -h /", exactly as said, or null. He is still asked before it runs.</summary>
    public static string? CommandIn(string request)
    {
        if (RunCommand().Match(request.Trim()) is not { Success: true } m) return null;
        var command = m.Groups["command"].Value.Trim();
        // The full stop speech-to-text adds to a sentence; "ls ." and "ls .." keep theirs.
        if (command.Length > 1 && command[^1] == '.' && char.IsLetterOrDigit(command[^2])) command = command[..^1];
        return command.Length == 0 ? null : command;
    }

    [GeneratedRegex(@"^(?:(?:hey|ok|okay|please|jarvis|can you|could you|would you)[\s,]+)*(?:run|execute)\s+(?:the\s+|this\s+|a\s+)?(?:(?:terminal|shell)\s+)?command\s*[:,]?\s+(?<command>\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex RunCommand();

    [GeneratedRegex(@"^(?:please\s+)?(?:stop|stop talking|quiet|be quiet|shut up|enough|cancel|hush|silence)(?:\s+(?:please|now|sir|jarvis))*$")]
    private static partial Regex Stop();

    [GeneratedRegex(@"\b(?:turn|switch|power|boot|start|fire|wake|bring)\s+(?:it\s+)?(?:up\s+|on\s+)?(?:my|the|our)\s+(?:gaming\s+|main\s+|desktop\s+)?(?:pc|computer|desktop|rig)\b|\b(?:pc|computer)\s+on\b|\bwake\s+(?:up\s+)?(?:my|the)\s+(?:pc|computer)\b")]
    private static partial Regex WakePc();

    [GeneratedRegex(@"\b(?:off|down|shut|sleep|restart|reboot|close|lock)\b")]
    private static partial Regex Off();

    [GeneratedRegex(@"^(?:is|are)\s+(?:my|the)\s+(?:gaming\s+|main\s+)?(?:pc|computer|desktop)\s+(?:on|up|awake|running|off|asleep|still on)\b|^(?:is|are)\s+(?:my|the)\s+(?:pc|computer)\s+on\b")]
    private static partial Regex PcStatus();

    [GeneratedRegex(@"^(?:what(?:'s| is)?\s+(?:the\s+)?(?:time|date)(?:\s+(?:now|today|it is))?|what time is it(?:\s+now)?|what day is (?:it|today)|what(?:'s| is) today(?:'s date)?|what(?:'s| is) the date today)$")]
    private static partial Regex Clock();

    /// <summary>"on my PC", "my gaming PC", "the PC": the Windows PC, not this server.</summary>
    [GeneratedRegex(@"\b(?:my|the|our)\s+(?:main\s+|gaming\s+|windows\s+)?pc\b|\b(?:my|the)\s+(?:main|gaming|windows)\s+(?:computer|machine|desktop)\b|\bon (?:the )?pc\b")]
    private static partial Regex NamesPc();

    [GeneratedRegex(@"\b(?:server|home server)\b.*\b(?:status|health|doing|running|ram|memory|cpu|processor|disk|storage|space|temperature|temp|hot|uptime|load)\b|\b(?:how(?:'s| is| are)\s+(?:the\s+)?(?:server|you running))\b|\bserver status\b|\bsystem status\b")]
    private static partial Regex ServerStatus();
}
