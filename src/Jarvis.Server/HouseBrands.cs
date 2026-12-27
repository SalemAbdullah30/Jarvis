using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Home;
using Jarvis.Core.Phone;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>His TVs through the pairing there has always been (TvPlaces), offered like every other device. One of each kind.</summary>
internal sealed class TvBrand(TvPlaces tvs, bool vizio) : Brand
{
    private Jarvis.Core.Tv.TvSettings Its => vizio ? tvs.Vizio.Settings : tvs.Android.Settings;
    public override string Name => vizio ? "vizio" : "androidtv";
    public override string Title => vizio ? "VIZIO" : "Android TV or Google TV";
    public override string Category => "tv";
    public override string Detail => vizio ? "SmartCast TVs" : "Also Sony, Philips, TCL and Hisense with Google's system";
    public override IReadOnlyList<string> Steps => ["Turn the TV on. It will show a code."];
    public override IReadOnlyList<HomeField> Fields => [Where with { Required = false, Hint = "Empty: it's looked for." }];
    public override IReadOnlyList<string> Services => [vizio ? "_viziocast._tcp" : "_androidtvremote2._tcp"];
    public override Found? Recognize(Sighting s) => s.Service == Services[0] ? new(Name, HomeTalk.Clean(s.Name, "TV"), Category, vizio ? "VIZIO SmartCast" : "Android TV", s.Address, s["bt"].ToLowerInvariant()) : null;
    public override bool Knows(Found f) => Its.Address.Length > 0 && (f.Serial.Length > 0 && f.Serial.Equals(Its.Id, StringComparison.OrdinalIgnoreCase) || f.Address == Its.Address);

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var at = fields["address"];
        if (Its.Address.Length > 0 && Its.Address != at && !(found is not null && Knows(found))) return PairStep.No($"{Its.Name} is paired already, and I keep one {(vizio ? "VIZIO" : "Android TV")}. Remove that one first");
        if ((vizio ? await tvs.Vizio.PairAsync(at, ct).ConfigureAwait(false) : await tvs.Android.PairAsync(at, ct).ConfigureAwait(false)) is { } no) return PairStep.No($"The TV didn't show a code: {no}");
        return PairStep.Code(vizio ? "Type the four numbers on the TV." : "Type the six characters on the TV.", async (code, stop) =>
        {
            if ((vizio ? await tvs.Vizio.CodeAsync(code, stop).ConfigureAwait(false) : await tvs.Android.CodeAsync(code, stop).ConfigureAwait(false)) is { } wrong) return PairStep.No(wrong);
            if (found is not null) { Its.Name = found.Name; if (vizio) tvs.Vizio.Save(); else tvs.Android.Save(); }
            return new() { Id = vizio ? "tv:vizio" : "tv:android", Say = "The TV is paired." };
        });
    }
}

/// <summary>
/// His computers. Those in his own Tailscale account that are on and have no agent yet are found; nothing is done to them. He runs one command there, and what's typed there, with the code, is the yes.
/// </summary>
internal sealed class ComputerBrand(ComputerHub hub, PhonePairing codes, int port, bool windows) : Brand
{
    private string Platform => windows ? "windows" : "ubuntu";
    public override string Name => windows ? "windows-agent" : "ubuntu-agent";
    public override string Title => windows ? "Windows computer" : "Ubuntu or Linux computer";
    public override string Category => Platform;
    public override string Detail => windows ? "Windows 10 or 11, with Jarvis's agent" : "With GNOME, the usual Ubuntu desktop, and Jarvis's agent";
    public override IReadOnlyList<string> Steps => ["Turn on Tailscale on that computer, in the same account as Server 2."];
    public override IReadOnlyList<HomeField> Fields => [];
    public override bool Discovers => true;
    public override string? Off => File.Exists(Path.Combine(hub.Packages, windows ? "jarvis-agent-windows.zip" : "jarvis-agent-ubuntu.tar.gz")) ? null : "The agent's package isn't on Server 2. Run sudo ~/jarvis/deploy there once.";
    public override bool Knows(Found f) => hub.Book.All.Any(c => c.At == f.Address);

    private static readonly HttpClient Tailscale = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (_, ct) =>
        {
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await s.ConnectAsync(new UnixDomainSocketEndPoint("/run/tailscale/tailscaled.sock"), ct).ConfigureAwait(false); return new NetworkStream(s, true); } catch { s.Dispose(); throw; }
        },
    }) { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Asked of Tailscale on this machine, reading only.</summary>
    public override async Task<IReadOnlyList<Found>> LookAsync(CancellationToken ct) =>
        Computers(JsonNode.Parse(await Tailscale.GetStringAsync("http://local-tailscaled.sock/localapi/v0/status", ct).ConfigureAwait(false)));

    public IReadOnlyList<Found> Computers(JsonNode? status) => [.. (status?["Peer"] as JsonObject ?? []).Select(x => x.Value)
        .Where(x => x?["Online"].Bool() == true && x["ShareeNode"].Bool() != true && x["UserID"]?.ToJsonString() == status!["Self"]?["UserID"]?.ToJsonString() && x["OS"].Str() == (windows ? "windows" : "linux"))
        .Select(x => new Found(Name, HomeTalk.Clean(x!["HostName"].Str(), "computer"), Platform, "In your Tailscale network", (x["TailscaleIPs"] as JsonArray ?? []).Select(a => a.Str()).FirstOrDefault(a => a.Contains('.')) ?? "", "")).Where(f => f.Address.Length > 0)];

    public override Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        if (ServerApp.Addresses().FirstOrDefault(a => Jarvis.Core.Vision.CameraNetwork.Tailscale(IPAddress.Parse(a))) is not { } at) return Task.FromResult(PairStep.No("Server 2 has no Tailscale address now"));
        var (code, began, url) = (codes.NewCode(DateTime.UtcNow), DateTime.Now, $"http://{at}:{port}/agent/get/{Platform}");
        var there = found is null ? "that computer" : found.Name;
        return Task.FromResult(PairStep.Button(windows
            ? $"On {there}, open {url} in a browser, unpack the zip and double-click Install JARVIS Agent. Type a name and this code there within 3 minutes: {code}"
            : $"On {there}, in a terminal of its own desktop, paste: cd \"$(mktemp -d)\" && curl -fsS {url} | tar xz && bash jarvis-agent/install.sh  Then type this code there within 3 minutes: {code}", (_, _) =>
            Task.FromResult(hub.Book.All.FirstOrDefault(c => c.Seen >= began && (c.Added >= began || found is not null && c.At == found.Address) && (hub.Desk(c.Id) ?? hub.System(c.Id)) is not null) is { } c
                ? new PairStep { Id = $"computer:{c.Id}", Say = $"{c.Name} is connected." } : PairStep.No("It hasn't connected yet. Finish the installer there, then try again"))));
    }
}
