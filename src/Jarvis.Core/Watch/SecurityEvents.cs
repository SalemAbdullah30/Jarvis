using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Watch;

/// <summary>
/// What the server's guard noticed (scripts/linux/guard/watch.py, a root program without a network): one line of JSON each, {"n","subject","level","what"}.
/// They become incidents like all others: written down, told once, and sent to his phone from "warning" on.
/// </summary>
public static class SecurityEvents
{
    private const int MostAtOnce = 10;

    /// <summary>The ones since the last time. A line that can't be read is skipped.</summary>
    public static List<Finding> New(string folder, DeviceMemory memory)
    {
        var said = new List<Finding>();
        string[] lines;
        try { lines = File.ReadAllLines(Path.Combine(folder, "events.jsonl")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return said; }
        foreach (var line in lines.TakeLast(200))
        {
            JsonObject? o;
            try { o = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { continue; }
            if (o?["n"] is not JsonValue v || !v.TryGetValue<long>(out var n) || n <= memory.Guard || o["subject"]?.ToString() is not { Length: > 0 } subject || o["what"]?.ToString() is not { Length: > 0 } what) continue;
            if (said.Count == MostAtOnce) break; // the rest next time
            memory.Guard = n;
            said.Add(new(Kinds.Security, Short(subject, 80), Enum.TryParse<Level>(o["level"]?.ToString(), true, out var l) ? l : Level.Warning, 1, Short(what, 200)));
        }
        return said;
    }

    private static string Short(string s, int most) => new([.. s.Where(c => !char.IsControl(c)).Take(most)]);

    /// <summary>Null: there's no guard on this server. Otherwise whether it has stopped looking.</summary>
    public static bool? Asleep(string folder, DateTime now)
    {
        var beat = Path.Combine(folder, "beat");
        try { return File.Exists(beat) ? now - File.GetLastWriteTime(beat) > TimeSpan.FromMinutes(10) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Cause Cause(string subject) => subject.Split(':')[0] switch
    {
        "login" => new("Somebody with a key that's allowed here signed in from a device I hadn't seen do that.", "Serious if it wasn't you: that's full access to your account.", "If it wasn't you, remove that device in Tailscale's admin page and its line in ~/.ssh/authorized_keys."),
        "password" => new("Signing in with a password should be off here.", "Serious: it means the SSH settings were changed.", "Run: sudo ~/jarvis/harden --check"),
        "guess" => new("Several sign-ins failed in a short time.", "SSH takes no passwords and only answers Tailscale, so guessing gets nowhere. It does mean one of your devices is trying.", "See which device that address is in Tailscale's admin page."),
        "sudo" => new("A wrong password was typed several times for administrator rights.", "Serious if it wasn't you.", "If it wasn't you: journalctl -t sudo"),
        "account" => new("An account that can sign in, or its administrator rights, changed.", "Serious if you didn't do that.", "If it wasn't you, look at: getent passwd; getent group sudo docker lxd"),
        "file" => new("A file that decides who gets in, or what starts by itself, changed.", "Expected after an update or a change of yours; serious otherwise.", "If nobody changed it on purpose, compare it with the copy in /var/backups/jarvis-harden."),
        "port" => new("A program now listens for connections from other devices.", "The firewall keeps the home network out; your Tailscale devices can reach it.", "If you don't know the program: sudo ss -tlnp"),
        "scan" => new("One device tried many ports.", "The firewall refused them all.", "Find the device with that address on your network."),
        "firewall" => new("The firewall's rules aren't in force.", "The home network can reach more of this server than it should.", "Run: sudo ~/jarvis/harden --check"),
        "funnel" => new("Tailscale Funnel is on.", "Serious: something here can be opened from the whole internet.", "Unless you did that on purpose: sudo tailscale funnel reset, then set up serve again."),
        "process" => new("A system account runs a program from a folder for temporary files. That's how break-ins often look.", "Serious unless you know it.", "Look at it with: sudo ps -ef, and ask me what's running."),
        "stranger" => new("Requests to me with a wrong signature or pairing code.", "They got nothing. An old pairing on one of your devices does this too.", "If you don't know the device, remove it in Tailscale's admin page."),
        "guard" => new("The program that watches the sign-ins and the firewall hasn't run for ten minutes.", "The firewall itself still works.", "Look at: systemctl status jarvis-guard.timer jarvis-guard"),
        _ => new("The server's security watch noticed it.", "I can't judge it from here.", "Look at: journalctl -u jarvis-guard"),
    };
}

/// <summary>Who keeps knocking with the wrong key: ten times in ten minutes is told, once an hour for each address.</summary>
public sealed class Strangers
{
    private readonly Dictionary<string, List<DateTime>> _tries = [];
    private readonly Dictionary<string, DateTime> _told = [];
    public List<Finding> Told { get; } = [];

    public void Saw(string from, DateTime now)
    {
        if (_tries.Count > 200) _tries.Clear();
        var all = _tries.TryGetValue(from, out var t) ? t : _tries[from] = [];
        all.RemoveAll(x => now - x > TimeSpan.FromMinutes(10));
        all.Add(now);
        if (all.Count < 10 || _told.TryGetValue(from, out var last) && now - last < TimeSpan.FromHours(1)) return;
        _told[from] = now;
        Told.Add(new(Kinds.Security, $"stranger:{from}", Level.Warning, all.Count, $"{from} keeps trying to get in to me with a wrong key"));
    }
}
