using System.Text.RegularExpressions;
using Jarvis.Core.Chat;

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
    /// <summary>Something to do on the PC: passed to the JARVIS running there.</summary>
    ToPc,
    /// <summary>A question or conversation: the model on the server answers.</summary>
    Chat,
}

/// <summary>
/// What a request means on the server. The server does a few things itself (wake the PC, say whether it's on, report
/// on itself) and hands everything that acts on the PC to the JARVIS on the PC, which has the window and app tools.
/// Questions and conversation are answered by the model here. Fixed rules, so "turn on my PC" never depends on the model.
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
        if (PcStatus().IsMatch(t)) return ServerAct.PcStatus;
        if (WakePc().IsMatch(t) && !Off().IsMatch(t)) return ServerAct.WakePc;
        if (ServerStatus().IsMatch(t)) return ServerAct.ServerStatus;
        // The time and date are on the server's own clock (the model is given it), so they don't need the PC.
        if (Clock().IsMatch(t)) return ServerAct.Chat;
        // Talk about the server itself ("you're on my home server, can you see it?") is for the server's model.
        if (AboutServer().IsMatch(t) && !Pc().IsMatch(t)) return ServerAct.Chat;
        // Anything TalkKind doesn't call conversation is work for the PC ("shut down the computer" names no PC word,
        // but starts with an action); a bare "yes" or "no" is an answer in the conversation, not an order.
        if (!TalkKind.IsChat(request) && !BareAnswer().IsMatch(t)) return ServerAct.ToPc;
        return ServerAct.Chat;
    }

    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|no|nope|nah|sure|ok|okay|maybe|right|correct|exactly|both|neither|first|second|third|the (?:first|second|third|last|other) one)(?:\s+(?:please|sir|thanks|thank you))*$")]
    private static partial Regex BareAnswer();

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

    [GeneratedRegex(@"\bservers?\b")]
    private static partial Regex AboutServer();

    [GeneratedRegex(@"\b(?:pc|computer|desktop|monitor|screen|steam|brave|window|windows)\b")]
    private static partial Regex Pc();

    [GeneratedRegex(@"\b(?:server|home server)\b.*\b(?:status|health|doing|running|ram|memory|cpu|processor|disk|storage|space|temperature|temp|hot|uptime|load)\b|\b(?:how(?:'s| is| are)\s+(?:the\s+)?(?:server|you running))\b|\bserver status\b|\bsystem status\b")]
    private static partial Regex ServerStatus();
}
