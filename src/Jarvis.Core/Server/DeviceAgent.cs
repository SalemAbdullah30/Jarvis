namespace Jarvis.Core.Server;

/// <summary>
/// What a device agent is and can do. JARVIS (home server 2) thinks; an agent is the small program on each computer that looks at
/// its desktop and acts there. Everything above this line of the code is the same for every computer: what "it" means, layouts, undo, checking.
/// The wire protocol is in docs/DEVICE_AGENTS.md.
/// </summary>
/// <param name="Platform">"ubuntu", "windows".</param>
/// <param name="Session">"wayland", "x11", "win32".</param>
public sealed record AgentInfo(string Platform, string Desktop, string Session, IReadOnlySet<string> Abilities, bool Locked = false)
{
    public bool Can(string ability) => Abilities.Contains(ability);
}

/// <summary>The abilities an agent may report. An agent asked for something it can't do answers so, in words he can say.</summary>
public static class AgentAbility
{
    public const string Windows = "windows", Place = "place", Workspaces = "workspaces", Input = "input", ReadScreen = "read_screen", Ocr = "ocr",
        Clipboard = "clipboard", Sound = "sound", Media = "media", Files = "files", Web = "web", Commands = "commands", Halt = "halt", Live = "live", Power = "power", Health = "health", Cameras = "cameras";
}
