using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>What sound comes out of on this desktop: one choice for his voice and everything else, kept by PipeWire over restarts and unplugging.</summary>
internal static class Speakers
{
    public static async Task<IReadOnlyList<SoundOutput>> AllAsync(CancellationToken ct) => SoundOutputs.Read((await Tool.RunAsync("wpctl", ["status"], TimeSpan.FromSeconds(5), ct, 64 * 1024)).Output);

    /// <summary>Of the output in use, in percent; null when it can't be read.</summary>
    public static async Task<int?> VolumeAsync(CancellationToken ct) =>
        (await Tool.RunAsync("wpctl", ["get-volume", "@DEFAULT_AUDIO_SINK@"], TimeSpan.FromSeconds(5), ct)).Output.Split(' ') is [_, var v, ..] && double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var x) ? (int)Math.Round(100 * x) : null;

    public static async Task<(bool Ok, string Say)> SetAsync(string to, CancellationToken ct)
    {
        var outputs = await AllAsync(ct);
        if ((outputs.FirstOrDefault(o => o.Said == to) ?? SoundOutputs.Find(to, outputs)) is not { } output) return (false, $"I can't tell which one that is. {SoundOutputs.List(outputs)}");
        await Tool.RunAsync("wpctl", ["set-default", output.Id], TimeSpan.FromSeconds(5), ct);
        await Task.Delay(300, ct);
        return (await AllAsync(ct)).Any(o => o.Id == output.Id && o.Current) ? (true, $"Sound comes out of {output.Said} now.") : (false, $"The sound didn't move to {output.Said}.");
    }
}
