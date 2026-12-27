using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;
using static Jarvis.Core.Phone.PhoneForms;

namespace Jarvis.Server;

/// <summary>His lights in the app: what each one says about itself, and one order for a lamp, a room or all of them.</summary>
internal sealed partial class PhoneApi
{
    private async Task<JsonObject> HouseAsync(string? say, CancellationToken ct)
    {
        var states = await Task.WhenAll(p.Home.All.Select(d => p.Home.StateAsync(d, ct))).ConfigureAwait(false);
        return new()
        {
            ["say"] = say ?? (p.Home.All.Count == 0 ? "No lights are connected to me yet." : null), ["rooms"] = new JsonArray([.. p.Home.All.Select(d => d.Room).Where(r => r.Length > 0).Distinct().Select(r => (JsonNode)r)]),
            ["devices"] = Rows(p.Home.All.Zip(states, (d, s) => new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["kind"] = d.Kind, ["room"] = d.Room, ["on"] = s.On, ["level"] = s.Level, ["color"] = s.Color, ["kelvin"] = s.Kelvin, ["problem"] = s.Problem })),
        };
    }

    private async Task<Reply> ChangeHouseAsync(JsonObject? json, CancellationToken ct)
    {
        var (id, room, verb, value) = (S(json, "id"), S(json, "room"), S(json, "what"), S(json, "value"));
        var level = json?["level"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        var which = p.Home.All.Where(d => d.Enabled && (id.Length > 0 ? d.Id == id : d.Kind == "light" && (room.Length == 0 || d.Room.Equals(room, StringComparison.OrdinalIgnoreCase)))).ToList();
        var bad = which.Count == 0 ? "No such light is connected to me." : verb switch
        {
            "on" or "off" or "brighter" or "dimmer" or "warmer" or "cooler" => null, "level" => level is >= 0 and <= 100 ? null : "Brightness is 0 to 100.", "warmth" => level is >= 1500 and <= 6500 ? null : "Warmth is 1500 to 6500 kelvin.",
            "color" => Regex.IsMatch(value, "^[0-9a-fA-F]{6}$") ? null : "A colour is six hex digits.", _ => "I can't do that with a light.",
        };
        if (bad is not null) return Told(bad, await HouseAsync(bad, ct).ConfigureAwait(false));
        var (ok, say) = await p.Home.DoAsync(which, new("light", "", verb, level, value.ToLowerInvariant()), ct).ConfigureAwait(false);
        return Told(ok ? null : say, await HouseAsync(say, ct).ConfigureAwait(false));
    }
}
