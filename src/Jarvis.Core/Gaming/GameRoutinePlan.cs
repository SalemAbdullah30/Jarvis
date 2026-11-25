using Jarvis.Core.Config;

namespace Jarvis.Core.Gaming;

/// <summary>What the game routine does for one game: the general settings plus that game's own rule.</summary>
public sealed record GameRoutinePlan(bool PauseMedia, int? VolumePercent, IReadOnlyList<string> CloseApps)
{
    public static GameRoutinePlan For(GameRoutine routine, string gamePath)
    {
        var name = gamePath.ToLowerInvariant();
        var rules = routine.PerGame.Where(r => r.Match.Length > 1 &&
            r.Match.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(name.Contains)).ToList();
        var volume = rules.Select(r => r.VolumePercent).LastOrDefault(v => v is not null) ?? routine.VolumePercent;
        var close = routine.CloseApps.Concat(rules.SelectMany(r => r.CloseApps))
            .Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new GameRoutinePlan(routine.PauseMedia, volume, close);
    }

    public bool DoesAnything => PauseMedia || VolumePercent is not null || CloseApps.Count > 0;
}
