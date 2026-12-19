namespace Jarvis.Core.Server;

/// <summary>
/// The server's instructions for the model: JARVIS's personality and way of talking from config/persona.md (the
/// same file the PC uses, so he's one character), without the PC tool instructions, plus config/server-persona.md.
/// </summary>
public static class ServerPersona
{
    public static string Build(string pcPersona, string serverNotes)
    {
        var cut = pcPersona.IndexOf("\nUsing the PC:", StringComparison.Ordinal);
        var character = (cut >= 0 ? pcPersona[..cut] : pcPersona).Trim();
        character = character.Replace("personal assistant on his Windows PC", "personal assistant, running on his home server", StringComparison.Ordinal);
        return character + "\n\n" + serverNotes.Trim();
    }

    /// <summary>The situation line for each turn: where the PC stands, so he never claims it's on when it isn't.</summary>
    public static string Situation(bool pcOnline, bool pcLinked, string heardFrom) =>
        $"You are answering {heardFrom}. " +
        (!pcLinked ? "The server isn't linked to the PC yet." : pcOnline ? "The PC is on and JARVIS is running there." : "The PC is off (or JARVIS isn't running on it).") +
        " Requests to do things on the PC are passed to the PC by the server before you see them, so you only get questions and conversation.";
}
