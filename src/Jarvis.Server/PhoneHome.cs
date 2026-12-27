using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;
using static Jarvis.Core.Phone.PhoneForms;

namespace Jarvis.Server;

/// <summary>His lights, plugs, speakers and hubs in the app: what each one says about itself, and one order for a device, a room's lights or all of them.</summary>
internal sealed partial class PhoneApi
{
    private async Task<JsonObject> HouseAsync(string? say, CancellationToken ct)
    {
        // Cameras are in /phone/cameras with the others.
        var all = p.Home.All.Where(d => d.Kind != "camera").ToList();
        var states = await Task.WhenAll(all.Select(d => p.Home.StateAsync(d, ct))).ConfigureAwait(false);
        x.Setup.Heal([.. all.Zip(states).Where(d => d.Second.Problem is not null && d.First.Enabled).Select(d => d.First)]);
        return new()
        {
            ["say"] = say ?? (all.Count == 0 ? "No lights are connected to me yet." : null), ["rooms"] = new JsonArray([.. all.Select(d => d.Room).Where(r => r.Length > 0).Distinct().Select(r => (JsonNode)r)]),
            ["devices"] = Rows(all.Zip(states, (d, s) => new JsonObject
            {
                ["id"] = d.Id, ["name"] = d.Name, ["kind"] = d.Kind, ["room"] = d.Room, ["on"] = s.On, ["level"] = s.Level, ["color"] = s.Color, ["kelvin"] = s.Kelvin, ["problem"] = s.Problem,
                ["watts"] = s.Watts, ["volume"] = s.Volume, ["muted"] = s.Muted, ["can"] = new JsonArray([.. d.Can.Select(c => (JsonNode)c)]), ["hub"] = d.Hub.Length > 0 ? d.Hub : null,
            })),
        };
    }

    private async Task<Reply> ChangeHouseAsync(JsonObject? json, CancellationToken ct)
    {
        var (id, room, verb, value) = (S(json, "id"), S(json, "room"), S(json, "what"), S(json, "value"));
        var level = json?["level"] is JsonValue v && v.TryGetValue<double>(out var n) ? (int)Math.Clamp(n, -1, 10_000) : 0;
        var which = p.Home.All.Where(d => d.Enabled && d.Kind != "camera" && (id.Length > 0 ? d.Id == id : d.Kind == "light" && (room.Length == 0 || d.Room.Equals(room, StringComparison.OrdinalIgnoreCase)))).ToList();
        var bad = which.Count == 0 ? id.Length > 0 ? "That device isn't registered any more." : "No such light is connected to me." : verb switch
        {
            "on" or "off" or "brighter" or "dimmer" or "warmer" or "cooler" or "louder" or "quieter" or "mute" or "unmute" or "play" or "pause" or "next" => null,
            "level" or "volume" => level is >= 0 and <= 100 ? null : "That goes from 0 to 100.", "warmth" => level is >= 1500 and <= 6500 ? null : "Warmth is 1500 to 6500 kelvin.",
            "color" => Regex.IsMatch(value, "^[0-9a-fA-F]{6}$") ? null : "A colour is six hex digits.", _ => "I can't do that with it.",
        };
        if (bad is not null) return Told(bad, await HouseAsync(bad, ct).ConfigureAwait(false));
        var (ok, say) = await p.Home.DoAsync(which, new(which[0].Kind, "", verb, level, value.ToLowerInvariant()), ct).ConfigureAwait(false);
        p.Brain.Logged($"{verb}{(verb is "level" or "warmth" or "volume" ? $" {level}" : "")} {string.Join(", ", which.Take(6).Select(d => d.Name))}", "house", new(ServerAct.Control, say, ok ? null : "home device"));
        return Told(ok ? null : say, await HouseAsync(say, ct).ConfigureAwait(false));
    }
}
