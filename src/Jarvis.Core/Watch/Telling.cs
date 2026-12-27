using Jarvis.Core.Devices;

namespace Jarvis.Core.Watch;

/// <summary>Incidents as words: short on the phone's lock screen, a sentence or two out loud, the rest when he asks.</summary>
public static class Telling
{
    private static string Up(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"Server One: swap is 87 percent full", "WCS is down on Server One".</summary>
    public static string Title(Incident i, string device) => i.Kind switch
    {
        Kinds.Service => $"{i.What} on {device}",
        Kinds.Unreachable or Kinds.Restart or Kinds.Hardware => $"{Up(device)} {i.What}",
        _ => $"{Up(device)}: {i.What}",
    };

    public static string Times(int before) => before switch { 0 => "", 1 => " It's the second time in 30 days.", _ => $" It's happened {before + 1} times in 30 days." };

    /// <summary>One notification for everything that changed on a machine in one round: the gravest in the title, the rest counted.</summary>
    public static Notice Message(IReadOnlyList<Change> changes, string device, Func<Incident, int> before, DateTime now)
    {
        // A machine that's out of reach explains the rest of what's wrong on it.
        var order = changes.OrderBy(c => c.Kind == ChangeKind.Over).ThenByDescending(c => c.Incident.Kind == Kinds.Unreachable).ThenByDescending(c => c.Incident.Level).ToList();
        var (kind, first) = (order[0].Kind, order[0].Incident);
        var rest = order.Skip(1).Select(c => c.Incident.What).Distinct().ToList();
        var n = new Notice { Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant(), Made = now, Topic = first.Id, Category = "servers" };
        if (kind == ChangeKind.Over)
        {
            n.Title = rest.Count == 0 ? $"Resolved: {Over(first, device)}" : $"Resolved on {device}: {order.Count} problems";
            n.Body = $"{(rest.Count == 0 ? "" : $"{Up(Over(first, device))}, and {rest.Count} more. ")}It lasted {Lasted(first, now)}.";
        }
        else
        {
            n.Title = (kind switch { ChangeKind.Still => "Still: ", ChangeKind.Worse => "Worse: ", _ => "" }) + Title(first, device);
            n.Body = $"{first.Why} {first.Do}{Times(before(first))}{(rest.Count == 0 ? "" : $" Also: {string.Join("; ", rest.Take(3))}{(rest.Count > 3 ? $" and {rest.Count - 3} more" : "")}.")}";
            n.Details = string.Join("\n\n", order.Take(4).Select(c => $"{Title(c.Incident, device)}\nWhy: {c.Incident.Why}\nHow serious: {c.Incident.Serious}\nWhat I'd do: {c.Incident.Do}\n{c.Incident.Details}".TrimEnd()));
            n.Urgent = order.Any(c => c.Incident.Level == Level.Critical);
        }
        return n;
    }

    /// <summary>What's good again.</summary>
    private static string Over(Incident i, string device) => i.Kind switch
    {
        Kinds.Service => $"{i.Subject} is up again",
        Kinds.Unreachable => $"{device} answers again",
        Kinds.Container => $"container {i.Subject} is fine again",
        Kinds.Unit => $"{i.Subject} runs again on {device}",
        Kinds.Memory or Kinds.Pressure => $"{device} has enough memory again",
        Kinds.Swap => $"{device}'s swap has room again",
        Kinds.Disk => $"{device}'s disk has room again",
        Kinds.Temperature or Kinds.GpuTemperature => $"{device} has cooled down",
        Kinds.Cpu => $"{device}'s processor is calm again",
        _ => $"{device}'s {i.Kind.Replace('_', ' ')} is normal again",
    };

    public static string Lasted(Incident i, DateTime now) => Causes.Ago((i.Ended ?? now) - i.Started) is "minute" ? "a minute" : Causes.Ago((i.Ended ?? now) - i.Started);

    public static string When(DateTime at, DateTime now) => at.Date == now.Date ? $"at {at:H:mm}" : at.Date == now.Date.AddDays(-1) ? $"yesterday at {at:H:mm}" : $"on {at.ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture)} at {at:H:mm}";

    /// <summary>One incident out loud: what and when, why, and whether it's over.</summary>
    public static string Say(Incident i, string device, DateTime now) =>
        $"{Title(i, device)}{(i.Open ? $", since {When(i.Started, now).Replace("at ", "")}" : $" {When(i.Started, now)}")}. {i.Why}{(i.Open || i.Kind is Kinds.Restart or Kinds.Hardware ? "" : $" It was over after {Lasted(i, now)}.")}";
}
