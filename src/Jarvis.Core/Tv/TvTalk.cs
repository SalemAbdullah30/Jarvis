using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Tv;

/// <summary>What the TV itself reports. It never says which HDMI input is on the screen, only that its input viewer is in front.</summary>
/// <param name="On">Null: unknown, there's no connection.</param>
/// <param name="App">The package in front: "com.netflix.ninja".</param>
public sealed record TvState(bool Connected, bool? On = null, string App = "", int? Volume = null, int VolumeMax = 100, bool Muted = false, string Address = "", string? Problem = null);

/// <summary>The remote control: sends, and reports what the TV says. Sent isn't done.</summary>
public interface ITv
{
    TvState State { get; }
    /// <summary>Null, or why it couldn't be sent.</summary>
    Task<string?> KeyAsync(string key, CancellationToken ct);
    Task<string?> LinkAsync(string url, CancellationToken ct);
    /// <summary>Waits until the TV reports it; true when it did.</summary>
    Task<bool> UntilAsync(Func<TvState, bool> there, TimeSpan patience, CancellationToken ct);
    /// <summary>For a TV that has gone off the network: a wake-up packet, and another try to connect.</summary>
    Task WakeAsync(CancellationToken ct);
}

/// <summary>An HDMI input and the computer on it.</summary>
/// <param name="Link">What opens it directly, on a TV that ignores the HDMI keys.</param>
public sealed class TvInput
{
    public int Port { get; set; }
    public string Computer { get; set; } = "";
    public string Name { get; set; } = "";
    public string Link { get; set; } = "";
    /// <summary>He has seen that computer's picture come up on it at least once.</summary>
    public bool Seen { get; set; }
}

/// <summary>data/tv/tv.json: the paired TV, its inputs, and which computer he's working on. On the server only, never in the repository.</summary>
public sealed class TvSettings
{
    public string Name { get; set; } = "the TV";
    public string Address { get; set; } = "";
    /// <summary>Its Bluetooth address, which it announces on the network: the same TV after the router gave it another address.</summary>
    public string Id { get; set; } = "";
    /// <summary>SHA-256 of the certificate it showed when it was paired: nothing else at its address gets a command.</summary>
    public string Seen { get; set; } = "";
    /// <summary>The app that shows its HDMI inputs.</summary>
    public string Viewer { get; set; } = "com.mediatek.wwtv.tvcenter";
    public List<TvInput> Inputs { get; set; } = [.. Default()];
    /// <summary>The computer his orders are for.</summary>
    public string Active { get; set; } = Home;
    /// <summary>Where his voice goes while the TV shows something else ("L80"); empty: it stays where it is, and he can't be heard there.</summary>
    public string AwaySound { get; set; } = "";

    public const string Home = "server2", Other = "server1";

    /// <summary>MediaTek's name for its HDMI inputs; found on his TV on 27 December.</summary>
    public static IEnumerable<TvInput> Default() =>
        new[] { (1, Home, "Server 2"), (2, Other, "Server 1") }.Select(i => new TvInput { Port = i.Item1, Computer = i.Item2, Name = i.Item3, Link = $"content://android.media.tv/passthrough/com.mediatek.tvinput%2F.hdmi.HDMIInputService%2FHW{i.Item1 + 4}" });

    public static TvSettings Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<TvSettings>(File.ReadAllText(file), Config.JarvisConfig.JsonOptions) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }
}

public enum TvVerb { Input, On, Off, Louder, Quieter, Volume, Mute, Unmute, Key, App, Status }

/// <param name="Port">For Input: 0 when the computer is meant.</param>
public sealed record TvOrder(TvVerb Verb, string What = "", int Port = 0, int Level = 0);

public sealed record TvReply(string Say, bool Ok = true);

/// <summary>
/// His TV and which computer is on it. Everything is checked against what the TV reports afterwards; what it can't report, which HDMI input is showing, he's
/// asked. The computer he's on decides who his orders for "the computer" are for: with Server 1 on the TV nothing may be opened or closed unseen on Server 2.
/// </summary>
public sealed partial class TvTalk(TvSettings settings, ITv tv, Action save)
{
    private static readonly (string Said, string Name, string Link, string Package)[] Apps =
    [
        ("youtube|you tube", "YouTube", "https://www.youtube.com", "com.google.android.youtube.tv"),
        ("netflix", "Netflix", "https://www.netflix.com/title", "com.netflix.ninja"),
        ("prime video|amazon prime|prime|amazon", "Prime Video", "https://app.primevideo.com", "com.amazon.amazonvideo.livingroom"),
        ("disney plus|disney", "Disney Plus", "https://www.disneyplus.com", "com.disney.disneyplus"),
        ("spotify", "Spotify", "https://open.spotify.com", "com.spotify.tv.android"),
        ("shahid", "Shahid", "https://shahid.mbc.net", "net.mbc.shahidTV"),
        ("plex", "Plex", "https://app.plex.tv", "com.plexapp.android"),
        ("twitch", "Twitch", "https://www.twitch.tv", "tv.twitch.android.app"),
    ];
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["home"] = "HOME", ["back"] = "BACK", ["up"] = "DPAD_UP", ["down"] = "DPAD_DOWN", ["left"] = "DPAD_LEFT", ["right"] = "DPAD_RIGHT", ["ok"] = "DPAD_CENTER", ["okay"] = "DPAD_CENTER", ["enter"] = "DPAD_CENTER", ["select"] = "DPAD_CENTER",
        ["settings"] = "SETTINGS", ["play"] = "MEDIA_PLAY", ["pause"] = "MEDIA_PAUSE", ["inputs"] = "TV_INPUT",
    };

    private readonly SemaphoreSlim _one = new(1, 1);
    private DateTime _steering; // the last arrow or OK for the TV: "down" alone goes on from there
    private (int Port, string Before, DateTime Until)? _asked; // "do you see Server 1?"
    private int _shown; // the input opened last; 0 when that isn't known

    public TvSettings Settings => settings;
    public TvState State => tv.State;
    public bool Paired => settings.Address.Length > 0;
    /// <summary>His orders are for this computer.</summary>
    public bool Here => settings.Active == TvSettings.Home;
    public string ActiveName => settings.Inputs.FirstOrDefault(i => i.Computer == settings.Active)?.Name ?? "Server 2";
    /// <summary>He has said that he sees it.</summary>
    public bool Confirmed { get; private set; }
    /// <summary>Whether this computer's picture and sound can be on the TV: false when it surely shows something else, null when that isn't known.</summary>
    public bool? ShowsMe => !Paired || tv.State is not { Connected: true, On: { } on } s ? null : !on ? false : s.App.Length > 0 && s.App != settings.Viewer ? false : _shown == 0 ? null : InputOf(_shown)?.Computer == TvSettings.Home;
    /// <summary>What's on it, as far as the TV says.</summary>
    public string Front => tv.State.App == settings.Viewer ? InputOf(_shown) is { } i ? $"HDMI {i.Port}, {i.Name}" : "an HDMI input" : Apps.FirstOrDefault(a => a.Package == tv.State.App).Name ?? (tv.State.App.EndsWith("launcher", StringComparison.Ordinal) ? "its home screen" : tv.State.App.EndsWith(".settings", StringComparison.Ordinal) ? "its settings" : tv.State.App);

    /// <summary>Said in the room before something that takes the sound away from him.</summary>
    public Func<string, Task>? Announce { get; set; }

    private TvInput? InputOf(int port) => settings.Inputs.FirstOrDefault(i => i.Port == port);

    // ------------------------------------------------------------ what he means

    public static bool Knows(string said) => Parse(said, true, false) is not null;

    /// <param name="here">Whether the computer his orders are for is this one; when not, plain "volume up" is the TV's.</param>
    /// <param name="steering">Whether he has just moved about on the TV: "down" is enough then.</param>
    public static TvOrder? Parse(string request, bool here, bool steering)
    {
        var s = Clean(request);
        if (Switch().Match(s) is { Success: true } to)
        {
            if (to.Groups["n"].Success) return new(TvVerb.Input, Port: Number(to.Groups["n"].Value));
            return new(TvVerb.Input, to.Groups["one"].Success ? TvSettings.Other : TvSettings.Home);
        }
        if (!here && Regex.IsMatch(s, "^(?:switch|go|change) back$")) return new(TvVerb.Input, TvSettings.Home);
        if (Regex.IsMatch(s, $@"^(?:(?:turn|switch|power) on {Tv}|(?:turn|switch|power) {Tv} on|wake(?: up)? {Tv}|wake {Tv} up|{Tv} on)$")) return new(TvVerb.On);
        if (Regex.IsMatch(s, $@"^(?:(?:turn|switch|power|shut) off {Tv}|(?:turn|switch|power|shut) {Tv} off|{Tv} off)$")) return new(TvVerb.Off);
        if (Asks().IsMatch(s)) return new(TvVerb.Status);

        // Sound: "TV volume up", "turn the TV down", "mute the TV"; without "TV" only while another computer is on it.
        var on = Regex.Match(s, $@"(?:\b(?:on|of|for) )?(?<!live )\b(?:{Tv})(?:'s)?\b ?");
        var rest = on.Success ? Regex.Replace(s.Remove(on.Index, on.Length), @"\s+", " ").Trim() : s;
        if (on.Success || !here)
        {
            if (Regex.IsMatch(rest, @"^(?:turn|make) (?:it |the (?:volume|sound) |volume )?(?:up|louder)(?: a (?:bit|little))?$|^(?:turn up|raise|increase)(?: (?:it|the (?:volume|sound)|volume))?$|^(?:the )?(?:volume|sound) up$|^louder$")) return new(TvVerb.Louder);
            if (Regex.IsMatch(rest, @"^(?:turn|make) (?:it |the (?:volume|sound) |volume )?(?:down|quieter|lower)(?: a (?:bit|little))?$|^(?:turn down|lower|reduce|decrease)(?: (?:it|the (?:volume|sound)|volume))?$|^(?:the )?(?:volume|sound) down$|^quieter$")) return new(TvVerb.Quieter);
            if (Regex.Match(rest, @"^(?:set |put |turn |change )?(?:the )?(?:volume|sound) (?:to |at )?(?<l>\d{1,3})(?: percent)?$") is { Success: true } level) return new(TvVerb.Volume, Level: Math.Min(100, int.Parse(level.Groups["l"].Value)));
            if (Regex.IsMatch(rest, @"^(?:mute|silence)(?: it| the (?:sound|volume))?$")) return new(TvVerb.Mute);
            if (Regex.IsMatch(rest, @"^unmute(?: it| the (?:sound|volume))?$")) return new(TvVerb.Unmute);
        }
        // His phone's buttons are plain words: "tv app netflix".
        if (on.Success && Regex.Match(rest, @"^(?:open|launch|start|run|put|show(?: me)?|go to|switch to|app)(?: the)? (?<a>[a-z ]+?)(?: app)?(?: on| up)?$") is { Success: true } open && Apps.FirstOrDefault(a => Regex.IsMatch(open.Groups["a"].Value, $"^(?:{a.Said})$")) is { Name: { } name }) return new(TvVerb.App, name);
        if ((on.Success || steering) && Steer().Match(rest) is { Success: true } key && (on.Success || key.Groups["k"].Value is not ("play" or "pause" or "settings" or "home" or "inputs" or "input"))) return new(TvVerb.Key, key.Groups["k"].Value switch { "home screen" => "home", "input" or "input list" or "input menu" => "inputs", var k => k });
        return null;
    }

    private const string Tv = "(?:the |my |family room |living room )*(?:tv|t v|television)";

    private static string Clean(string request)
    {
        var s = Regex.Replace(Regex.Replace(ListenGate.StripName(request).ToLowerInvariant().Replace('’', '\''), @"[^\w\s'%]", " "), @"\s+", " ").Trim();
        s = Regex.Replace(s, @"^(?:(?:please|can you|could you|would you|will you|okay|ok|now|and|then) )+(?=\w)|(?: (?:please|now|again|for me|jarvis please))+$", "");
        s = s.Replace("%", " percent").Replace("  ", " ");
        return Regex.Replace(s, @"\bserver won\b", "server one");
    }

    private static int Number(string n) => n switch { "one" or "1" or "won" => 1, "two" or "2" or "to" or "too" => 2, "three" or "3" => 3, _ => 4 };

    [GeneratedRegex(@"^(?:(?:switch|change|go|turn|move|put|take|bring|set|get)(?: (?:the |my )?(?:tv|television|screen|display|input))?(?: input)?(?: me| us)?(?: back)?(?: over)?(?: (?:to|onto))|(?:put|set) (?:the |my )?(?:tv|television|screen) on|(?:go )?back to|return to|control|use)(?: the)?(?: tv)?(?: input)? (?:(?:hdmi|h d m i)(?: input| port)? ?(?<n>one|two|three|four|won|to|too|[1-4])|(?<one>server (?:one|1)|(?:the )?production(?: server| computer)?)|(?<two>server (?:two|2)|jarvis(?:'s)?(?: server| computer| screen)?|your (?:own )?(?:server|screen|computer)|yourself))(?: on (?:the |my )?(?:tv|television|screen))?$|^(?:show(?: me)?|put) (?:(?<one>server (?:one|1))|(?<two>server (?:two|2)|yourself)) on (?:the |my )?(?:tv|television|big screen)$|^hdmi ?(?<n>one|two|three|four|[1-4])$")]
    private static partial Regex Switch();
    [GeneratedRegex(@"^(?:is (?:the |my )?(?:tv|television) (?:on|off|connected|there)|what(?:'s| is) (?:on )?(?:the |my )?(?:tv|television)(?: (?:on|showing|doing|input|status))*|(?:the |my )?(?:tv|television) status|which (?:hdmi |tv )?input (?:is (?:it|the tv) on|are we on)|(?:which|what) (?:computer|server) (?:is (?:active|selected|on the (?:tv|television))|am i (?:on|controlling|using)|are (?:we|you) (?:on|controlling)))$")]
    private static partial Regex Asks();
    [GeneratedRegex(@"^(?:press |push |hit |go |move |scroll )?(?:to )?(?:the )?(?<k>home screen|home|back|up|down|left|right|ok|okay|enter|select|settings|play|pause|inputs|input list|input menu|input)(?: button| key)?$")]
    private static partial Regex Steer();
    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|correct|right|i do|i see it|i can see it|it is|it's (?:there|on|showing|up|working)|it worked|that's it|perfect|good)\b(?! (?:but|not))")]
    private static partial Regex Yes();
    [GeneratedRegex(@"^(?:no|nope|not yet|nothing|i don't|i can't see|it's (?:black|blank|not|still)|it is(?:n't| not)|it(?: did|)(?:n't| didn't)|black|blank|there's (?:no|nothing)|still)\b")]
    private static partial Regex No();

    // ------------------------------------------------------------ doing it

    /// <param name="his">Only he may switch things in the house.</param>
    public async Task<TvReply?> HandleAsync(string request, bool his, DateTime now, CancellationToken ct)
    {
        if (_asked is { } asked)
        {
            _asked = null;
            var said = Clean(request);
            if (now < asked.Until && his && Yes().IsMatch(said)) return Saw(asked.Port);
            if (now < asked.Until && his && No().IsMatch(said)) return NotSeen(asked.Port, asked.Before);
        }
        if (Parse(request, Here || !Paired, now - _steering < TimeSpan.FromSeconds(60)) is not { } order) { if (now - _steering < TimeSpan.FromSeconds(60)) _steering = default; return null; }
        if (!Paired) return new("I'm not paired with the TV yet. Run jarvis tv pair on the server.", false);
        if (!his) return new("Only the owner can switch the TV.", false);
        return await DoAsync(order, now, ct).ConfigureAwait(false);
    }

    /// <summary>For his app's buttons too: the same way as his words, one at a time.</summary>
    public async Task<TvReply> DoAsync(TvOrder order, DateTime now, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (order.Verb == TvVerb.Status) return Status();
            if (!tv.State.Connected)
            {
                await tv.WakeAsync(ct).ConfigureAwait(false);
                if (!await tv.UntilAsync(s => s.Connected, TimeSpan.FromSeconds(order.Verb == TvVerb.On ? 12 : 5), ct).ConfigureAwait(false)) return new($"I can't reach the TV: {tv.State.Problem ?? "it doesn't answer"}.", false);
            }
            return order.Verb switch
            {
                TvVerb.Input => await InputAsync(order, now, ct).ConfigureAwait(false),
                TvVerb.On or TvVerb.Off => await PowerAsync(order.Verb == TvVerb.On, ct).ConfigureAwait(false),
                _ when tv.State.On == false => new("The TV is off. Say \"turn on the TV\" first.", false),
                TvVerb.App => await AppAsync(order.What, ct).ConfigureAwait(false),
                TvVerb.Key => await KeyAsync(order.What, now, ct).ConfigureAwait(false),
                TvVerb.Mute or TvVerb.Unmute => await MuteAsync(order.Verb == TvVerb.Mute, ct).ConfigureAwait(false),
                _ => await VolumeAsync(order, ct).ConfigureAwait(false),
            };
        }
        finally { _one.Release(); }
    }

    private TvReply Status()
    {
        var s = tv.State;
        var computer = $"The computer you're on is {ActiveName}{(!Here && !Confirmed ? ", though you haven't told me that you see it" : "")}.";
        return !s.Connected ? new($"I can't reach the TV: {s.Problem ?? "it doesn't answer"}. {computer}", false)
            : s.On == false ? new($"The TV is off. {computer}")
            : new($"The TV is on, showing {(s.App.Length == 0 ? "something it doesn't name" : Front)}{(s.Muted ? ", muted" : s.Volume is { } v ? $", volume {v}" : "")}. {computer}");
    }

    private async Task<TvReply> InputAsync(TvOrder order, DateTime now, CancellationToken ct)
    {
        if ((order.Port > 0 ? InputOf(order.Port) : settings.Inputs.FirstOrDefault(i => i.Computer == order.What)) is not { } input) return new($"I don't know what's on HDMI {order.Port}. I know {string.Join(" and ", settings.Inputs.Select(i => $"HDMI {i.Port}, {i.Name}"))}.", false);
        if (Announce is { } say && input.Computer != TvSettings.Home && settings.AwaySound.Length == 0) await say($"Switching to {input.Name}. You won't hear me there. Tell me whether you see it.").ConfigureAwait(false);
        if (tv.State.On == false && await PowerAsync(true, ct).ConfigureAwait(false) is { Ok: false } dark) return dark;
        // The TV only reports its input viewer, not which input is in it. From one input to another it would report nothing, so its settings open for a moment in between:
        // its viewer coming back then shows that it did what it was told. (Not its home screen: Android holds back whatever is opened in the five seconds after that.)
        if (tv.State.App == settings.Viewer)
        {
            if (await tv.KeyAsync("SETTINGS", ct).ConfigureAwait(false) is { } lost) return new($"The TV didn't take that: {lost}.", false);
            if (!await tv.UntilAsync(s => s.App != settings.Viewer, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false)) return new($"The TV isn't reacting, so I haven't switched it to HDMI {input.Port}.", false);
        }
        if (await tv.LinkAsync(input.Link, ct).ConfigureAwait(false) is { } refused) return new($"The TV didn't open HDMI {input.Port}: {refused}.", false);
        if (!await tv.UntilAsync(s => s.App == settings.Viewer, TimeSpan.FromSeconds(9), ct).ConfigureAwait(false))
        {
            _shown = 0;
            return new($"The TV didn't open HDMI {input.Port}. It's showing {Front}.", false);
        }
        var before = settings.Active;
        (_shown, settings.Active, Confirmed) = (input.Port, input.Computer, false);
        save();
        _asked = (input.Port, before, now.AddMinutes(2));
        return new($"I told the TV to go to HDMI {input.Port} and it opened its inputs, but it can't tell me which one is showing. Do you see {input.Name}?");
    }

    /// <summary>His answer on the app's buttons: whether he sees the computer that was switched to.</summary>
    public TvReply Answer(bool seen)
    {
        var asked = _asked;
        _asked = null;
        if ((asked?.Port ?? _shown) is not (> 0 and var port)) return new("There's nothing to confirm: I haven't switched the TV.", false);
        return seen ? Saw(port) : NotSeen(port, asked?.Before ?? TvSettings.Home);
    }

    private TvReply Saw(int port)
    {
        var input = InputOf(port)!;
        input.Seen = Confirmed = true;
        save();
        return new(input.Computer == TvSettings.Home ? "Good. I'm back on Server 2, and your orders are for this computer."
            : $"Good. {input.Name} is on the TV and selected. I can't open or click anything on it: its agent isn't installed.");
    }

    private TvReply NotSeen(int port, string before)
    {
        var input = InputOf(port)!;
        (settings.Active, Confirmed) = (before == input.Computer ? TvSettings.Home : before, false);
        save();
        return new(input.Computer == TvSettings.Home ? "Then the TV didn't do it. Choose HDMI 1 with its own remote, or ask me again."
            : $"Then {ActiveName} stays selected. The TV may be on HDMI {port} without a picture: check that {input.Name} is awake and its cable. Say \"switch back to Jarvis\" to leave it.", false);
    }

    private async Task<TvReply> PowerAsync(bool on, CancellationToken ct)
    {
        if (tv.State.On == on) return new($"The TV is already {(on ? "on" : "off")}.");
        if (!on && Announce is { } say) await say("Turning the TV off.").ConfigureAwait(false);
        if (await tv.KeyAsync("POWER", ct).ConfigureAwait(false) is { } lost) return new($"The TV didn't take that: {lost}.", false);
        return await tv.UntilAsync(s => s.On == on, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false) ? new($"The TV is {(on ? "on" : "off")}.") : new($"I pressed the TV's power button, but it doesn't report being {(on ? "on" : "off")}.", false);
    }

    private async Task<TvReply> AppAsync(string name, CancellationToken ct)
    {
        var app = Apps.First(a => a.Name == name);
        if (tv.State.App == app.Package) return new($"{name} is already open on the TV.");
        var inputs = tv.State.App == settings.Viewer ? InputOf(_shown) : null;
        if (await tv.LinkAsync(app.Link, ct).ConfigureAwait(false) is { } refused) return new($"The TV didn't open {name}: {refused}.", false);
        var from = tv.State.App;
        await tv.UntilAsync(s => s.App == app.Package || s.App != from, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        if (await tv.UntilAsync(s => s.App == app.Package, TimeSpan.FromSeconds(tv.State.App == from ? 0 : 2), ct).ConfigureAwait(false)) return new($"{name} is open on the TV.");
        // Without the app the TV hands its address to some other one, or does nothing.
        if (inputs is not null && tv.State.App != settings.Viewer) await tv.LinkAsync(inputs.Link, ct).ConfigureAwait(false);
        return new($"{name} didn't open on the TV. It doesn't seem to be installed there.", false);
    }

    private async Task<TvReply> KeyAsync(string what, DateTime now, CancellationToken ct)
    {
        var before = tv.State.App;
        if (await tv.KeyAsync(Keys[what], ct).ConfigureAwait(false) is { } lost) return new($"The TV didn't take that: {lost}.", false);
        _steering = now;
        if (what is not ("home" or "settings")) return new($"Sent {(what is "ok" or "okay" or "enter" or "select" ? "OK" : what)} to the TV."); // it doesn't report these
        bool There(TvState s) => what == "home" ? s.App.Contains("launcher", StringComparison.Ordinal) : s.App.EndsWith(".settings", StringComparison.Ordinal);
        // Now and then the TV drops a press. Home twice is still home.
        if (what == "home" && !await tv.UntilAsync(There, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false)) await tv.KeyAsync("HOME", ct).ConfigureAwait(false);
        return await tv.UntilAsync(There, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false) ? new(what == "home" ? "The TV is on its home screen." : "The TV's settings are open.") : new($"I pressed {what}, but the TV still reports {(before == settings.Viewer ? "an HDMI input" : Front)}.", false);
    }

    private async Task<TvReply> MuteAsync(bool mute, CancellationToken ct)
    {
        if (tv.State.Muted == mute) return new($"The TV is {(mute ? "already" : "not")} muted.");
        if (await tv.KeyAsync("VOLUME_MUTE", ct).ConfigureAwait(false) is { } lost) return new($"The TV didn't take that: {lost}.", false);
        var took = await tv.UntilAsync(s => s.Muted == mute, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        // Unmuted, it reports volume 0 first and its real one a moment later.
        if (took && !mute) await tv.UntilAsync(s => s.Volume > 0, TimeSpan.FromSeconds(1.5), ct).ConfigureAwait(false);
        return took ? new(mute ? "The TV is muted." : "The TV's sound is back on.") : new("I pressed mute, but the TV doesn't report a change.", false);
    }

    private async Task<TvReply> VolumeAsync(TvOrder order, CancellationToken ct)
    {
        if (tv.State.Muted && await MuteAsync(false, ct).ConfigureAwait(false) is { Ok: false } still) return still;
        if (!await tv.UntilAsync(s => s.Volume is not null, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false)) return new("The TV doesn't tell me its volume, so I left it.", false);
        var (from, max) = (tv.State.Volume!.Value, Math.Max(1, tv.State.VolumeMax));
        var to = Math.Clamp(order.Verb switch { TvVerb.Louder => from + max / 20, TvVerb.Quieter => from - max / 20, _ => order.Level * max / 100 }, 0, max);
        // One press at a time, each reported by the TV before the next: it can't run away.
        for (var (missed, presses) = (0, 0); tv.State.Volume is { } at && at != to && presses < max + 10; presses++)
        {
            if (await tv.KeyAsync(at < to ? "VOLUME_UP" : "VOLUME_DOWN", ct).ConfigureAwait(false) is { } lost) return new($"The TV didn't take that: {lost}.", false);
            if (!await tv.UntilAsync(s => s.Volume != at, TimeSpan.FromSeconds(1.5), ct).ConfigureAwait(false) && ++missed > 2) break; // now and then it drops a press
        }
        return tv.State.Volume == to ? new($"The TV's volume is {to}.") : new($"The TV's volume is {tv.State.Volume}, not {to}: it stopped reacting.", false);
    }

    // ------------------------------------------------------------ orders for "the computer" while another one is on the TV

    /// <summary>"Open Firefox on Server 2": he says which one, so it's done there although another one is on the TV. Null: he didn't say.</summary>
    public static string? ForHome(string request) => Regex.Match(request, @"^(?<x>.{3,}?),? on (?:server (?:two|2)|jarvis(?:'s)?(?: (?:server|computer|desktop))?|your (?:own )?(?:server|computer|desktop|screen))[.!]?$", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups["x"].Value : null;

    public string Refusal => $"{ActiveName} is the computer you're on, and I can't control it: its agent isn't installed. Say \"switch back to Jarvis\", or add \"on Server 2\" to do it here.";
}
