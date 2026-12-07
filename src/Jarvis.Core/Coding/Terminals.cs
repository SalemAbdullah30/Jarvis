using System.Text.RegularExpressions;

namespace Jarvis.Core.Coding;

/// <summary>Which command line he opens: Windows PowerShell, PowerShell 7, Command Prompt or Windows Terminal.</summary>
public enum TerminalKind { PowerShell, Pwsh, Cmd, Terminal }

/// <summary>
/// "Open the Jarvis directory in PowerShell": a new command-line window that starts in that folder (7 Dec: he tried to
/// focus a PowerShell window that wasn't open).
/// </summary>
public static partial class Terminals
{
    /// <summary>The kind he named ("terminal", "command prompt", "PowerShell 7"); PowerShell when he named none.</summary>
    public static TerminalKind Kind(string? spoken)
    {
        var t = (spoken ?? "").ToLowerInvariant();
        if (Regex.IsMatch(t, @"\b(?:cmd|command prompt|command line|dos)\b")) return TerminalKind.Cmd;
        if (Regex.IsMatch(t, @"\bpwsh\b|power ?shell (?:7|seven|core)\b")) return TerminalKind.Pwsh;
        if (Regex.IsMatch(t, @"\bterminal\b")) return TerminalKind.Terminal;
        return TerminalKind.PowerShell;
    }

    /// <summary>What it's called out loud.</summary>
    public static string Name(TerminalKind kind) => kind switch
    {
        TerminalKind.Cmd => "Command Prompt",
        TerminalKind.Pwsh => "PowerShell 7",
        TerminalKind.Terminal => "Windows Terminal",
        _ => "PowerShell",
    };

    /// <summary>
    /// The program and its arguments; it is started with the folder as its working directory too. Windows Terminal
    /// (when installed) gets the folder with -d; PowerShell 7 falls back to Windows PowerShell when it isn't installed.
    /// </summary>
    public static (string File, string Arguments, TerminalKind Used) Launch(TerminalKind kind, string folder, bool hasWindowsTerminal, bool hasPwsh)
    {
        if (kind == TerminalKind.Terminal && !hasWindowsTerminal) kind = TerminalKind.PowerShell;
        if (kind == TerminalKind.Pwsh && !hasPwsh) kind = TerminalKind.PowerShell;
        return kind switch
        {
            TerminalKind.Terminal => ("wt.exe", "-d " + Quoted(folder), kind),
            TerminalKind.Pwsh => ("pwsh.exe", "-NoExit -NoLogo", kind),
            TerminalKind.Cmd => ("cmd.exe", "/K", kind),
            _ => ("powershell.exe", "-NoExit -NoLogo", kind),
        };
    }

    /// <summary>A folder in quotes for a command line: a trailing backslash would escape the closing quote, so "C:\" becomes "C:\.".</summary>
    public static string Quoted(string folder)
    {
        var f = folder.Trim().Trim('"');
        if (f.EndsWith('\\')) f += ".";
        return "\"" + f + "\"";
    }
}
