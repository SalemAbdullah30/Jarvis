using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Tv;

/// <summary>What the TV itself reports. It never says which HDMI input is on the screen, only that its input viewer is in front.</summary>
/// <param name="On">Null: unknown, there's no connection.</param>
/// <param name="App">The package in front: "com.netflix.ninja".</param>
public sealed record TvState(bool Connected, bool? On = null, string App = "", int? Volume = null, int VolumeMax = 100, bool Muted = false, string Address = "", string? Problem = null, int? Input = null);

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
    /// <summary>It says which HDMI input is showing (VIZIO does, Android TV doesn't): then nothing has to be asked.</summary>
    bool ReportsInput => false;
}

/// <summary>An HDMI input, by the number the TV itself shows for it, and the computer plugged into it: two different things.</summary>
public sealed class TvInput
{
    public int Port { get; set; }
    public string Computer { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>What opens it. Only ever learned from what he read on the TV: its maker's numbering is not the socket's (HW5 is HDMI 2 on his). Empty: not known yet.</summary>
    public string Link { get; set; } = "";
    /// <summary>He has said that the TV shows this number for it.</summary>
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
    /// <summary>VIZIO's sign-in, given when it was paired. Never logged or shown.</summary>
    public string Token { get; set; } = "";

    public const string Home = "server2", Other = "server1";

    /// <summary>The links were learned. Files from before 27 December 03:00 hold guesses, which aren't used.</summary>
    public bool Learned { get; set; }

    public static IEnumerable<TvInput> Default() => [new() { Port = 1, Computer = Home, Name = "Server 2" }, new() { Port = 2, Computer = Other, Name = "Server 1" }, new() { Port = 3, Name = "" }];

    /// <summary>MediaTek's inputs, the likely ones first. Which is which socket differs from TV to TV, and it doesn't say.</summary>
    public static IReadOnlyList<string> Candidates { get; } = [.. new[] { 4, 5, 6, 7, 3, 8, 2, 1 }.Select(n => $"content://android.media.tv/passthrough/com.mediatek.tvinput%2F.hdmi.HDMIInputService%2FHW{n}")];

    public static TvSettings Load(string file)
    {
        try
        {
            var all = File.Exists(file) ? JsonSerializer.Deserialize<TvSettings>(File.ReadAllText(file), Config.JarvisConfig.JsonOptions) ?? new() : new();
            foreach (var d in Default()) if (all.Inputs.All(i => i.Port != d.Port)) all.Inputs.Add(d);
            if (!all.Learned) foreach (var i in all.Inputs) (i.Link, i.Seen) = ("", false);
            return all;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }
}

public enum TvVerb { Input, On, Off, Louder, Quieter, Volume, Mute, Unmute, Key, App, Status, Learn, Plugged }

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
        ["settings"] = "SETTINGS", ["play"] = "MEDIA_PLAY", ["pause"] = "MEDIA_PAUSE", ["play pause"] = "MEDIA_PLAY_PAUSE", ["fast forward"] = "MEDIA_FAST_FORWARD", ["rewind"] = "MEDIA_REWIND", ["next"] = "MEDIA_NEXT", ["previous"] = "MEDIA_PREVIOUS", ["stop"] = "MEDIA_STOP", ["inputs"] = "TV_INPUT",
    };

    private readonly SemaphoreSlim _one = new(1, 1);
    private DateTime _steering; // the last arrow or OK for the TV: "down" alone goes on from there
    private (int Port, string Before, DateTime Until)? _asked; // "do you see Server 1?"
    private int _last;
    private int _shown { get => tv.ReportsInput ? tv.State.Input ?? 0 : _last; set => _last = value; } // the input opened last, or what the TV reports; 0 when that isn't known
    private string _opened = ""; // the link opened last, and when: "that's HDMI 3" is about that
    private DateTime _openedAt;
    private List<string>? _learning; // the links still to try; the first is on the TV now

    public TvSettings Settings => settings;
    public TvState State => tv.State;
    public bool Paired => settings.Address.Length > 0;
    /// <summary>His orders are for this computer.</summary>
    public bool Here => settings.Active == TvSettings.Home;
    public const string Pc = "pc";
    /// <summary>What a computer he has added is called (ComputerHub); null: there is no such one.</summary>
    public static Func<string, string?>? Computers { get; set; }
    public string ActiveName => Computers?.Invoke(settings.Active) is { } added ? added : settings.Active == Pc ? "your main PC" : settings.Inputs.FirstOrDefault(i => i.Computer == settings.Active)?.Name ?? (settings.Active == TvSettings.Other ? "Server 1" : "Server 2");
    /// <summary>He has said that he sees it.</summary>
    public bool Confirmed { get; private set; }
    /// <summary>Whether this computer's picture and sound can be on the TV: false when it surely shows something else, null when that isn't known.</summary>
    public bool? ShowsMe => !Paired || tv.State is not { Connected: true, On: { } on } s ? null : !on ? false : s.App.Length > 0 && s.App != settings.Viewer ? false : _shown == 0 ? null : InputOf(_shown)?.Computer == TvSettings.Home;
    /// <summary>What's on it, as far as the TV says.</summary>
    public string Front => tv.State.App == settings.Viewer ? InputOf(_shown) is { } i ? Named(i) : "an HDMI input" : Apps.FirstOrDefault(a => a.Package == tv.State.App).Name ?? (tv.State.App.EndsWith("launcher", StringComparison.Ordinal) ? "its home screen" : tv.State.App.EndsWith(".settings", StringComparison.Ordinal) ? "its settings" : tv.State.App);

    /// <summary>Said in the room before something that takes the sound away from him.</summary>
    public Func<string, Task>? Announce { get; set; }

    private static string Named(TvInput i) => i.Name.Length > 0 ? $"HDMI {i.Port}, {i.Name}" : $"HDMI {i.Port}";
    /// <summary>He's being asked what the TV shows, one input after the other.</summary>
    public bool Learning => _learning is not null;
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
        if (Regex.IsMatch(s, @"^(?:learn|find|check|relearn|set up|test) (?:the |my )?(?:tv's |tv |hdmi )*inputs$")) return new(TvVerb.Learn);
        if (Regex.Match(s, @"^(?:(?<one>server (?:one|1))|(?<two>server (?:two|2)|jarvis)) (?:is|is plugged|is connected)(?: in| into| on| to)* hdmi ?(?<n>one|two|three|four|[1-4])$") is { Success: true } plug) return new(TvVerb.Plugged, plug.Groups["one"].Success ? TvSettings.Other : TvSettings.Home, Number(plug.Groups["n"].Value));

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
        if ((on.Success || steering) && Steer().Match(rest) is { Success: true } key && (on.Success || key.Groups["k"].Value is not ("play" or "pause" or "resume" or "stop" or "next" or "previous" or "skip" or "play pause" or "settings" or "home" or "inputs" or "input"))) return new(TvVerb.Key, key.Groups["k"].Value switch { "home screen" => "home", "resume" => "play", "forward" => "fast forward", "skip" => "next", "input" or "input list" or "input menu" => "inputs", var k => k });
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
    [GeneratedRegex(@"^(?:press |push |hit |go |move |scroll )?(?:to )?(?:the )?(?<k>home screen|home|back|up|down|left|right|ok|okay|enter|select|settings|play pause|play|pause|resume|fast forward|forward|rewind|next|previous|skip|stop|inputs|input list|input menu|input)(?: button| key)?$")]
    private static partial Regex Steer();
    /// <summary>"That's HDMI 3, not 2", "it says HDMI 3", "he goes to HDMI 3": what he reads on the TV.</summary>
    [GeneratedRegex(@"^(?:(?:no|yes|yeah|actually|but|unfortunately|sorry|wrong|now) )*(?:that's|that is|this is|it's|it is|it says|it shows|it said|it went|it goes|it switched|you went|he goes|he went|i see|i got|the tv (?:says|shows|is|went|goes))(?: now)?(?: on| to| at)? ?(?:hdmi|h d m i) ?(?<n>one|two|three|four|[1-4])(?: not .*| instead.*)?$")]
    private static partial Regex Reads();
    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|correct|right|i do|i see it|i can see it|it is|it's (?:there|on|showing|up|working)|it worked|that's it|perfect|good)\b(?! (?:but|not))")]
    private static partial Regex Yes();
    [GeneratedRegex(@"^(?:no|nope|not yet|nothing|i don't|i can't see|it's (?:black|blank|not|still)|it is(?:n't| not)|it(?: did|)(?:n't| didn't)|black|blank|there's (?:no|nothing)|still)\b")]
    private static partial Regex No();

    // ------------------------------------------------------------ doing it

    /// <summary>He turned its control off in the app: why, or null.</summary>
    public Func<string?> Refused { get; set; } = () => null;

    /// <param name="his">Only he may switch things in the house.</param>
    public async Task<TvReply?> HandleAsync(string request, bool his, DateTime now, CancellationToken ct)
    {
        if (_learning is not null && now - _openedAt < TimeSpan.FromMinutes(5) && his)
        {
            var said = Clean(request);
            if (Regex.IsMatch(said, "^(?:stop|cancel|never ?mind|enough|that's enough)(?: it| that| learning)?$")) return LearnEnd("Stopped.");
            if (Regex.Match(said, @"^(?:(?:it's|it is|it says|it shows|that's|that is|this is|now|the tv says|the tv shows|shows|says|i see|number|input|on) )*(?:hdmi ?)?(?<n>one|two|three|four|[1-4])$") is { Success: true } shows) return await LearnedAsync(Number(shows.Groups["n"].Value), now, ct).ConfigureAwait(false);
            if (No().IsMatch(said) || Regex.IsMatch(said, "^(?:none|something else|other|another|not hdmi|an? |the |next|av|usb|component)")) return await LearnedAsync(0, now, ct).ConfigureAwait(false);
        }
        if (his && now - _openedAt < TimeSpan.FromMinutes(5) && _opened.Length > 0 && Reads().Match(Clean(request)) is { Success: true } reads) return Corrected(Number(reads.Groups["n"].Value));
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
            if (Refused() is { } no) return new(no, false);
            if (order.Verb == TvVerb.Plugged) return Plugged(order.What, order.Port);
            if (!tv.State.Connected)
            {
                await tv.WakeAsync(ct).ConfigureAwait(false);
                if (!await tv.UntilAsync(s => s.Connected, TimeSpan.FromSeconds(order.Verb == TvVerb.On ? 12 : 5), ct).ConfigureAwait(false)) return new($"I can't reach the TV: {tv.State.Problem ?? "it doesn't answer"}.", false);
            }
            return order.Verb switch
            {
                TvVerb.Learn => await LearnAsync(now, ct).ConfigureAwait(false),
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
        if ((order.Port > 0 ? InputOf(order.Port) : settings.Inputs.FirstOrDefault(i => i.Computer == order.What)) is not { } input) return new(order.Port > 0 ? $"I don't know an HDMI {order.Port} on this TV." : "I don't know which input that computer is on. Say, for example, \"Server 1 is on HDMI 2\".", false);
        if (input.Link.Length == 0) return new($"I haven't learned which one HDMI {input.Port} is on this TV. Say \"learn the TV inputs\": I open them one by one and you tell me the number the TV shows.", false);
        _learning = null;
        if (Announce is { } say && input.Computer != TvSettings.Home && settings.AwaySound.Length == 0) await say($"Switching to HDMI {input.Port}. You won't hear me there. Tell me whether the TV shows that number.").ConfigureAwait(false);
        if (await OpenAsync(input.Link, now, ct).ConfigureAwait(false) is { } problem) return new($"The TV didn't open HDMI {input.Port}: {problem}.", false);
        if (tv.ReportsInput)
        {
            if (!await tv.UntilAsync(s => s.Input == input.Port, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false)) return new($"I told the TV to go to HDMI {input.Port}, but it reports {(tv.State.Input is { } other ? $"HDMI {other}" : "something else")}.", false);
            if (input.Computer.Length > 0) settings.Active = input.Computer;
            input.Seen = Confirmed = true;
            save();
            return new($"The TV is on {Named(input)}.{(input.Computer.Length > 0 ? " Your orders are for it now." : "")}");
        }
        var before = settings.Active;
        // An input with nothing of his on it doesn't change who his orders are for.
        (_shown, settings.Active, Confirmed) = (input.Port, input.Computer.Length > 0 ? input.Computer : settings.Active, false);
        save();
        _asked = (input.Port, before, now.AddMinutes(2));
        return new($"I told the TV to go to {Named(input)}, and it opened its inputs. It can't tell me which one is showing. Does the TV say HDMI {input.Port}?");
    }

    /// <summary>Opens exactly this input, whatever is on the TV now. Null when the TV reported its inputs after it was told; else why not.</summary>
    private async Task<string?> OpenAsync(string link, DateTime now, CancellationToken ct)
    {
        if (tv.State.On == false && await PowerAsync(true, ct).ConfigureAwait(false) is { Ok: false } dark) return dark.Say.TrimEnd('.');
        // Its screensaver keeps whatever is opened behind it.
        if (tv.State.App.EndsWith(".backdrop", StringComparison.Ordinal) || tv.State.App.Contains("dream", StringComparison.Ordinal))
        {
            var asleep = tv.State.App;
            await tv.KeyAsync("BACK", ct).ConfigureAwait(false);
            await tv.UntilAsync(s => s.App != asleep, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        // The TV only reports its input viewer, not which input is in it. From one input to another it would report nothing, so its settings open for a moment in between:
        // its viewer coming back then shows that it did what it was told.
        if (tv.State.App == settings.Viewer && !tv.ReportsInput)
        {
            if (await tv.KeyAsync("SETTINGS", ct).ConfigureAwait(false) is { } lost) return lost;
            if (!await tv.UntilAsync(s => s.App != settings.Viewer, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false)) return "it isn't reacting";
        }
        // Android holds back whatever is opened in the five seconds after the Home key, his own remote's as well. The link names one input, so sending it again can't go past it.
        (_opened, _openedAt) = (link, now);
        for (var i = 0; i < 2; i++)
        {
            if (await tv.LinkAsync(link, ct).ConfigureAwait(false) is { } refused) { _opened = ""; return refused; }
            if (await tv.UntilAsync(s => s.App == settings.Viewer, TimeSpan.FromSeconds(6), ct).ConfigureAwait(false)) return null;
        }
        (_shown, _opened) = (0, "");
        return $"it's still showing {Front}";
    }

    /// <summary>Another computer for his orders, without touching the TV: it's off, somewhere else, or there's none.</summary>
    public TvReply Choose(string computer)
    {
        if (computer is not (TvSettings.Home or TvSettings.Other or Pc) && Computers?.Invoke(computer) is null) return new("I don't know that computer.", false);
        if (settings.Active != computer) (settings.Active, Confirmed) = (computer, false);
        save();
        return new($"Your orders are for {ActiveName} now.");
    }

    /// <summary>His answer on the app's buttons: whether the TV shows the number that was asked for.</summary>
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
        return new(input.Computer switch
        {
            TvSettings.Home => $"Good. HDMI {port}, Server 2, and your orders are for this computer.",
            "" => $"Good. HDMI {port}. Your orders are still for {ActiveName}.",
            _ => $"Good. HDMI {port}, {input.Name}, is selected.",
        });
    }

    private TvReply NotSeen(int port, string before)
    {
        (settings.Active, Confirmed) = (before, false);
        save();
        return new($"Then your orders stay with {ActiveName}. Which number does the TV show? Tell me, \"that's HDMI 3\" for example, and I'll remember it.", false);
    }

    // ------------------------------------------------------------ which input is which: what he reads on the TV, never a guess

    /// <summary>This link opens that number. It can't open another one as well.</summary>
    private void Remember(string link, int port)
    {
        foreach (var i in settings.Inputs) if (i.Link == link) (i.Link, i.Seen) = ("", false);
        if (InputOf(port) is not { } input) settings.Inputs.Add(input = new() { Port = port });
        (input.Link, input.Seen, settings.Learned) = (link, true, true);
    }

    private TvReply Corrected(int port)
    {
        var (before, asked) = (_asked?.Before ?? settings.Active, _shown);
        _asked = null;
        if (asked == port) return Saw(port);
        Remember(_opened, port);
        var input = InputOf(port)!;
        (_shown, settings.Active, Confirmed) = (port, input.Computer.Length > 0 ? input.Computer : before, true);
        save();
        return new($"Thank you: that one is HDMI {port}, and I'll remember it.{(asked > 0 && InputOf(asked) is { Link.Length: 0 } ? $" I don't know which one HDMI {asked} is yet. Say \"learn the TV inputs\" to find it." : "")}");
    }

    private TvReply Plugged(string computer, int port)
    {
        if (InputOf(port) is not { } input) settings.Inputs.Add(input = new() { Port = port });
        var name = computer == TvSettings.Home ? "Server 2" : "Server 1";
        foreach (var i in settings.Inputs) if (i.Computer == computer) (i.Computer, i.Name) = ("", "");
        (input.Computer, input.Name) = (computer, name);
        save();
        return new($"{name} is on HDMI {port}; I'll remember that.");
    }

    private async Task<TvReply> LearnAsync(DateTime now, CancellationToken ct)
    {
        _asked = null;
        _learning = [.. TvSettings.Candidates];
        foreach (var i in settings.Inputs) (i.Link, i.Seen) = ("", false);
        settings.Learned = true;
        save();
        return await NextAsync("", now, ct).ConfigureAwait(false);
    }

    private async Task<TvReply> LearnedAsync(int port, DateTime now, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_learning is not { Count: > 0 } left) return LearnEnd("");
            // The room's microphone and his phone can both hear one answer: a number that's taken can't be the next input's.
            if (port > 0 && InputOf(port)?.Link.Length > 0) return new($"HDMI {port} is already known. Which number does the TV show now: HDMI 1, 2, 3, or none?");
            if (port > 0) { Remember(left[0], port); _shown = port; save(); }
            left.RemoveAt(0);
            return new[] { 1, 2, 3 }.All(p => InputOf(p)?.Link.Length > 0) ? LearnEnd("") : await NextAsync(port > 0 ? $"HDMI {port}, noted. " : "", now, ct).ConfigureAwait(false);
        }
        finally { _one.Release(); }
    }

    /// <summary>The answer from the app or "jarvis tv learn": the number on the TV, 0 for none of them.</summary>
    public Task<TvReply> LearnedAsync(int port, CancellationToken ct) => LearnedAsync(port, DateTime.Now, ct);

    private async Task<TvReply> NextAsync(string first, DateTime now, CancellationToken ct)
    {
        while (_learning is { Count: > 0 } left)
        {
            if (await OpenAsync(left[0], now, ct).ConfigureAwait(false) is null) return new($"{first}Which number does the TV show now: HDMI 1, 2, 3, or none?");
            left.RemoveAt(0);
            if (!await tv.UntilAsync(s => s.Connected, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false)) break; // it hangs up on a link it refuses
        }
        return LearnEnd(first);
    }

    private TvReply LearnEnd(string first)
    {
        _learning = null;
        var known = settings.Inputs.Where(i => i.Link.Length > 0).OrderBy(i => i.Port).ToList();
        var missing = new[] { 1, 2, 3 }.Where(p => InputOf(p)?.Link.Length is null or 0).ToList();
        return new($"{first}{(first.Length > 0 ? " " : "")}{(known.Count == 0 ? "I haven't learned any input." : $"I know {string.Join("; ", known.Select(Named))}.")}{(missing.Count > 0 ? $" Not known: HDMI {string.Join(" and ", missing)}." : "")}", missing.Count == 0);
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
        var inputs = tv.State.App == settings.Viewer && InputOf(_shown) is { Link.Length: > 0 } shown ? shown : null;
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

    public string Refusal => settings.Active == Pc ? "Your orders are for the main PC now, and that can't be done there. Say \"switch back to Jarvis\", or add \"on Server 2\" to do it here." : $"{ActiveName} is the computer you're on, and I can't control it: its agent isn't installed. Say \"switch back to Jarvis\", or add \"on Server 2\" to do it here.";
}
