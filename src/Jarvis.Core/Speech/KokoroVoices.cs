namespace Jarvis.Core.Speech;

/// <summary>
/// The English voices in Kokoro v1.0 (kokoro-int8-multi-lang-v1_0) and their speaker numbers,
/// as listed in the model's own metadata. bm_fable (25) is the default.
/// </summary>
public static class KokoroVoices
{
    public const string Prefix = "kokoro:";

    private static readonly (string Name, int Id, string Label)[] Table =
    [
        ("bm_fable", 25, "Fable (British man)"),
        ("bm_george", 26, "George (British man)"),
        ("bm_lewis", 27, "Lewis (British man)"),
        ("bm_daniel", 24, "Daniel (British man)"),
        ("bf_emma", 21, "Emma (British woman)"),
        ("bf_isabella", 22, "Isabella (British woman)"),
        ("bf_alice", 20, "Alice (British woman)"),
        ("bf_lily", 23, "Lily (British woman)"),
        ("am_michael", 16, "Michael (American man)"),
        ("am_adam", 11, "Adam (American man)"),
        ("af_heart", 3, "Heart (American woman)"),
        ("af_bella", 2, "Bella (American woman)"),
    ];

    public static IEnumerable<string> Names => Table.Select(v => v.Name);

    public static bool TryGetId(string? name, out int id)
    {
        var key = (name ?? "").Trim().ToLowerInvariant();
        if (key.StartsWith(Prefix, StringComparison.Ordinal)) key = key[Prefix.Length..];
        foreach (var v in Table)
        {
            if (v.Name != key) continue;
            id = v.Id;
            return true;
        }
        id = -1;
        return false;
    }

    public static string Label(string name) =>
        Table.FirstOrDefault(v => v.Name == name.ToLowerInvariant()).Label ?? name;

    /// <summary>The name the HUD uses in its voice list, e.g. "kokoro:bm_fable".</summary>
    public static string ListName(string name) => Prefix + name.ToLowerInvariant();

    public static bool IsListName(string? value) => value?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;
}
