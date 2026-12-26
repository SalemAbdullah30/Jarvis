using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>Something in the house JARVIS may switch one day: a lamp, the TV, a speaker. config/home.json, see docs/DEVICE_AGENTS.md.</summary>
/// <param name="Kind">light, tv, speaker, climate or plug.</param>
/// <param name="Driver">Which <see cref="IHomeDriver"/> knows how to talk to it.</param>
public sealed record HomeDevice(string Id, string Name, string Kind, string Driver, string Address = "", string Room = "", bool Enabled = false);

/// <param name="Verb">on, off or level.</param>
public sealed record HomeOrder(string Kind, string Said, string Verb, int Level = 0);

/// <summary>One brand or protocol. It answers with what the device itself reported, never with what it hopes.</summary>
public interface IHomeDriver
{
    string Name { get; }
    Task<(bool Ok, string Say)> DoAsync(HomeDevice device, HomeOrder order, CancellationToken ct);
}

/// <summary>Finds the thing he means and hands the order to its driver. Without one he says so, instead of the model pretending.</summary>
public sealed partial class HomeDevices(IReadOnlyList<HomeDevice> devices, IReadOnlyList<IHomeDriver> drivers)
{
    public static IReadOnlyList<HomeDevice> Load(string file, out string? problem)
    {
        problem = null;
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<HomeDevice>>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { problem = ex.Message; return []; }
    }

    public static HomeOrder? Parse(string request)
    {
        if (Order().Match(Regex.Replace(ListenGate.StripName(request).ToLowerInvariant(), @"[^\w\s%]", " ").Trim()) is not { Success: true } m) return null;
        var said = m.Groups["thing"].Value.Trim();
        var kind = Regex.IsMatch(said, @"light|lamp") ? "light" : Regex.IsMatch(said, @"\btv|television") ? "tv" : Regex.IsMatch(said, "speaker") ? "speaker" : Regex.IsMatch(said, @"\bac\b|a c|air con|heat") ? "climate" : "plug";
        return m.Groups["level"].Success ? new(kind, said, "level", Math.Min(100, int.Parse(m.Groups["level"].Value))) : new(kind, said, m.Groups["off"].Success ? "off" : "on");
    }

    public async Task<(bool Ok, string Say)?> HandleAsync(string request, bool his, CancellationToken ct)
    {
        if (Parse(request) is not { } order) return null;
        var of = devices.Where(d => d.Enabled && d.Kind == order.Kind).ToList();
        var named = of.Where(d => order.Said.Contains(d.Name, StringComparison.OrdinalIgnoreCase) || d.Room.Length > 0 && order.Said.Contains(d.Room, StringComparison.OrdinalIgnoreCase)).ToList();
        if (of.Count == 0) return (false, $"No {order.Kind switch { "light" => "lights are", "tv" => "TV is", "speaker" => "speakers are", "climate" => "air conditioning is", _ => "plugs are" }} connected to me yet, so I can't switch {(order.Kind is "light" or "speaker" or "plug" ? "them" : "it")}.");
        if (!his) return (false, "Only the owner can switch things in the house.");
        var say = new List<string>();
        var ok = true;
        foreach (var d in named.Count > 0 ? named : of)
        {
            var (done, words) = drivers.FirstOrDefault(x => x.Name == d.Driver) is { } driver ? await driver.DoAsync(d, order, ct).ConfigureAwait(false) : (false, $"I don't know how to talk to {d.Name} yet.");
            ok &= done;
            say.Add(words);
        }
        return (ok, string.Join(" ", say));
    }

    [GeneratedRegex(@"^(?:please |can you |could you )*(?:(?:turn|switch) (?:(?<on>on)|(?<off>off)) (?<thing>(?:all )?(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug))|(?:turn|switch) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug)) (?:(?<on>on)|(?<off>off))|(?:dim|set|brighten) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?)) to (?<level>\d{1,3})\s*(?:%|percent)?)(?: please)?$")]
    private static partial Regex Order();
}
