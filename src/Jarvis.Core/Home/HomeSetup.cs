using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

public sealed record AddReply(bool Ok, string Say, string Step = "", string Pairing = "", string Prompt = "", string Device = "");

/// <summary>
/// Adding, finding again, checking and removing: the same for every brand. Finding adds nothing; what's added was chosen by him, and an address outside his home
/// network or Tailscale is refused before anything is sent to it.
/// </summary>
public sealed class HomeSetup(HomeDevices home, HomeKeys keys, IReadOnlyList<Brand> brands, Action<string> log)
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(15), Pairing = TimeSpan.FromMinutes(5);
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _scanning = new(1, 1);
    private readonly Dictionary<string, (Found What, DateTime Until)> _found = [];
    private readonly Dictionary<string, (Brand Brand, PairStep Step, DateTime Until, int Tries)> _open = [];
    private DateTime _healed;

    public IReadOnlyList<Brand> Brands => brands;
    /// <summary>For tests: what the network says.</summary>
    public Func<IReadOnlyList<Brand>, CancellationToken, Task<IReadOnlyList<Sighting>>> Scan { get; init; } = (b, ct) => HomeScan.RunAsync(b, TimeSpan.FromSeconds(5), ct);

    private Brand? Of(string id) => brands.FirstOrDefault(b => b.Name == id);
    private static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    public static string IdOf(HomeDevice d) => d.Kind == "camera" ? $"camera:{HomeCameras.Prefix}{d.Id}" : $"home:{d.Id}";
    private bool Known(Brand b, Found f) => b.Knows(f) || home.All.Any(d => d.Driver == b.Name && (f.Serial.Length > 0 && d.Serial == f.Serial || d.Address.Contains(f.Address + ":", StringComparison.Ordinal) || d.Address == f.Address));

    private async Task<List<(Found What, bool Known)>> LookAsync(IReadOnlyList<Brand> among, CancellationToken ct)
    {
        await _scanning.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var asked = Task.WhenAll(among.Select(async b => { try { return await b.LookAsync(ct).ConfigureAwait(false); } catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException) { return []; } }));
            var seen = await Scan(among, ct).ConfigureAwait(false);
            return [.. seen.SelectMany(s => among.Select(b => b.Recognize(s))).OfType<Found>().Concat((await asked.ConfigureAwait(false)).SelectMany(f => f)).GroupBy(f => (f.Brand, f.Serial.Length > 0 ? f.Serial : f.Address)).Select(g => (g.First(), Known(Of(g.First().Brand)!, g.First())))];
        }
        finally { _scanning.Release(); }
    }

    /// <summary>What answers on his network now. Null: no such brand.</summary>
    public async Task<(string Say, IReadOnlyList<(Found What, bool Known)> Found)?> DiscoverAsync(string id, CancellationToken ct)
    {
        if (id.Length > 0 && Of(id) is null) return null;
        var all = await LookAsync(id.Length > 0 ? [Of(id)!] : [.. brands.Where(b => b.Off is null && b.Discovers)], ct).ConfigureAwait(false);
        // A TV that also casts is one thing in his house, found as the TV it is.
        all = [.. all.Where(f => f.What.Brand != "cast" || !all.Exists(o => o.What.Category == "tv" && o.What.Address == f.What.Address))];
        lock (_lock)
        {
            foreach (var old in _found.Where(f => f.Value.Until < DateTime.UtcNow).Select(f => f.Key).ToList()) _found.Remove(old);
            all = [.. all.Select(f => (f.What with { Key = New() }, f.Known))];
            foreach (var (f, _) in all) _found[f.Key] = (f, DateTime.UtcNow + Keep);
        }
        var fresh = all.Count(f => !f.Known);
        log($"Devices: looked on the home network, {all.Count} found, {fresh} new.");
        return (fresh == 0 ? all.Count == 0 ? "Nothing answered that I know how to add." : "Only what I have already." : $"Found {fresh}. Nothing is added until you choose it.", all);
    }

    public async Task<AddReply> BeginAsync(string id, IReadOnlyDictionary<string, string> typed, string key, CancellationToken ct)
    {
        Found? found = null;
        if (key.Length > 0)
        {
            lock (_lock) found = _found.TryGetValue(key, out var f) && f.Until > DateTime.UtcNow ? f.What : null;
            if (found is null) return new(false, "That was a while ago. Search again.");
            if (id.Length == 0) id = found.Brand;
            if (found.Brand != id) return new(false, "That belongs to another kind of device.");
        }
        if (Of(id) is not { } brand) return new(false, "I don't know that kind of device.");
        if (brand.Off is { } off) return new(false, off);
        var fields = brand.Fields.ToDictionary(f => f.Key, f => typed.GetValueOrDefault(f.Key, "").Trim());
        if (fields.Values.Any(v => v.Length > 1000 || v.Contains('\n') || v.Contains('\r'))) return new(false, "That's not something I can use.");
        if (fields.TryGetValue("address", out var at))
        {
            if (at.Length == 0 && found is null && !brand.Fields.First(f => f.Key == "address").Required)
            {
                // Nothing typed: the one there is.
                var some = (await LookAsync([brand], ct).ConfigureAwait(false)).Select(f => f.What).ToList();
                if (some.Count != 1) return new(false, some.Count == 0 ? $"I don't see one on the network. Is it on? You can also type its address." : "There are several. Search, and choose one of them.");
                found = some[0];
            }
            if (at.Length > 0)
            {
                if (HomeAddress.Of(at) is not { } good) return new(false, HomeAddress.No);
                (fields["typed"], fields["address"]) = (at, good);
            }
            else if (found is not null) (fields["typed"], fields["address"]) = (found.Address, found.Address);
        }
        foreach (var f in brand.Fields.Where(f => f.Required && fields[f.Key].Length == 0)) return new(false, $"{f.Label} is missing.");
        if (fields.TryGetValue("address", out var host) && host.Length > 0 && HomeAddress.Of(host) is null) return new(false, HomeAddress.No);
        return After(brand, await TryAsync(c => brand.BeginAsync(fields, found, c), ct).ConfigureAwait(false), "", 0);
    }

    public async Task<AddReply> FinishAsync(string pairing, string code, CancellationToken ct)
    {
        (Brand Brand, PairStep Step, DateTime Until, int Tries) open;
        lock (_lock)
        {
            // Taken out while it's tried: one answer at a time, and each good for once.
            if (!_open.Remove(pairing, out open) || open.Until < DateTime.UtcNow) return new(false, "That took too long. Start again.");
        }
        if (open.Step.Wait == "code" && (code.Length is 0 or > 64 || code.Any(char.IsControl))) { lock (_lock) _open[pairing] = open; return new(false, "Type the code it shows."); }
        return After(open.Brand, await TryAsync(c => open.Step.Next!(code, c), ct).ConfigureAwait(false), pairing, open.Tries + 1, open);
    }

    private static async Task<PairStep> TryAsync(Func<CancellationToken, Task<PairStep>> what, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(45));
        try { return await what(within.Token).ConfigureAwait(false); }
        catch (NotAllowedException) { return PairStep.No("It refuses that password"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or InvalidOperationException or System.Text.Json.JsonException or FormatException or KeyNotFoundException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return PairStep.No("It doesn't answer at that address. Is it on, and on the same network as Server 2?"); }
    }

    private AddReply After(Brand brand, PairStep s, string pairing, int tries, (Brand, PairStep Step, DateTime Until, int)? before = null)
    {
        if (s.Problem is { } no)
        {
            // Not pressed yet, or a mistyped code: he can try the same again, but not without end.
            if (before is { } b && tries < 6) lock (_lock) _open[pairing] = (brand, b.Step, b.Until, tries);
            return new(false, HomeSay(no), before?.Step.Wait ?? "", before is null ? "" : pairing, before?.Step.Prompt ?? "");
        }
        if (s.Wait.Length > 0)
        {
            var key = New();
            lock (_lock)
            {
                foreach (var old in _open.Where(o => o.Value.Until < DateTime.UtcNow).Select(o => o.Key).ToList()) _open.Remove(old);
                if (_open.Count > 20) return new(false, "Too many are being added at once. Try again in five minutes.");
                _open[key] = (brand, s, DateTime.UtcNow + Pairing, 0);
            }
            return new(true, s.Prompt, s.Wait, key, s.Prompt);
        }
        if (s.Devices.Count == 0) { log($"Devices: {brand.Title}: added."); return new(true, s.Say.Length > 0 ? s.Say : "Added.", "done", Device: s.Id); }
        // The same one again, found this time where it was typed before: still one device.
        var root = s.Devices[0];
        var same = home.All.FirstOrDefault(d => d.Hub.Length == 0 && d.Driver == root.Driver && d.Part == root.Part && d.Address == root.Address);
        var kept = home.Add(same is null || same.Serial == root.Serial ? s.Devices : [.. s.Devices.Select(d => d with { Serial = same.Serial })]);
        keys.Set(kept[0].Root, s.Key);
        log($"Devices: {brand.Title}: {string.Join(", ", kept.Take(12).Select(d => d.Name))}{(kept.Count > 12 ? $" and {kept.Count - 12} more" : "")} added.");
        return new(true, kept.Count == 1 ? $"{kept[0].Name} is added." : kept[0].Kind == "hub" ? $"{kept[0].Name} is connected, with {(kept.Count == 2 ? "one device" : $"{kept.Count - 1} devices")}." : $"Added: {string.Join(", ", kept.Take(6).Select(d => d.Name))}.", "done", Device: IdOf(kept[0]));
    }

    private static string HomeSay(string s) => char.ToUpperInvariant(s[0]) + s[1..] + (s[^1] is '.' or '?' ? "" : ".");

    // ------------------------------------------------------------ afterwards

    /// <summary>Asked now; and when it isn't where it was, looked for by what it says it is. Null: it answers.</summary>
    public async Task<string?> ReconnectAsync(HomeDevice d, CancellationToken ct)
    {
        var s = await home.StateAsync(d, ct).ConfigureAwait(false);
        if (s.Problem is not null && await FindAgainAsync(d, ct).ConfigureAwait(false) is { } moved) { d = moved; s = await home.StateAsync(d, ct).ConfigureAwait(false); }
        if (s.Problem is { } still) return still;
        // What he added to his hub since. He approved the hub; these are its own.
        if (d.Kind == "hub" && Of(d.Driver) is { } brand)
            try { if (await brand.PartsAsync(d, ct).ConfigureAwait(false) is { } parts) home.Add(parts); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException) { }
        return null;
    }

    private async Task<HomeDevice?> FindAgainAsync(HomeDevice d, CancellationToken ct)
    {
        if (d.Serial.Length == 0 || Of(d.Driver) is not { } brand || !brand.Discovers) return null;
        var here = (await LookAsync([brand], ct).ConfigureAwait(false)).FirstOrDefault(f => f.What.Serial == d.Serial).What;
        if (here is null || HomeAddress.Of(here.Address) is null || d.Address.Contains(here.Address, StringComparison.Ordinal)) return null;
        home.Change(o => o.Driver == d.Driver && o.Serial == d.Serial ? o with { Address = Regex.Replace(o.Address, @"\d{1,3}(?:\.\d{1,3}){3}", here.Address) } : o);
        log($"Devices: {d.Name} has another address on the network now.");
        return home.Find(d.Id);
    }

    /// <summary>By itself, when the app or he met one that doesn't answer: at most every ten minutes, one search for all.</summary>
    public void Heal(IReadOnlyList<HomeDevice> lost)
    {
        lock (_lock) { if (lost.Count == 0 || DateTime.UtcNow - _healed < TimeSpan.FromMinutes(10)) return; _healed = DateTime.UtcNow; }
        _ = Task.Run(async () =>
        {
            foreach (var one in lost.Where(d => d.Serial.Length > 0).DistinctBy(d => (d.Driver, d.Serial)).Take(5))
                try { await FindAgainAsync(one, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or HttpRequestException) { }
        });
    }

    /// <summary>Taken out here, its key erased, and at the brand too where that's possible. A hub goes with everything on it. Says how the key there stands.</summary>
    public async Task<string> RemoveAsync(HomeDevice d, CancellationToken ct)
    {
        var all = home.All.Where(o => o.Id == d.Id || o.Hub == d.Id).ToList();
        // The one that held the key for others goes: the next one holds it.
        var heirs = d.Kind == "hub" ? [] : all.Where(o => o.Id != d.Id).ToList();
        var key = keys.Of(d);
        var there = false;
        if (heirs.Count > 0)
        {
            keys.Set(heirs[0].Id, key);
            home.Change(o => o.Id == d.Id ? null : o.Id == heirs[0].Id ? o with { Hub = "" } : o.Hub == d.Id ? o with { Hub = heirs[0].Id } : o);
        }
        else
        {
            if (d.Hub.Length == 0 && key.Length > 0 && Of(d.Driver) is { } brand)
                try { using var within = CancellationTokenSource.CreateLinkedTokenSource(ct); within.CancelAfter(TimeSpan.FromSeconds(6)); there = await brand.ForgetAsync(d, within.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException) { }
            home.Change(o => o.Id == d.Id || o.Hub == d.Id ? null : o);
        }
        if (d.Hub.Length == 0) keys.Set(d.Id, "");
        log($"Devices: {d.Name} was removed{(heirs.Count == 0 && all.Count > 1 ? $", with {all.Count - 1} on it" : "")}.");
        return key.Length == 0 || d.Hub.Length > 0 || heirs.Count > 0 ? "" : there ? " Its key is erased here and there." : " Its key is erased here; if you made one for Jarvis on the device itself, delete it there too.";
    }
}
