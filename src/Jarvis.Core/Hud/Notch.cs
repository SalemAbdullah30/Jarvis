using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Hud;

// The island as a notch, like Nusa: pages you hover (Now playing, Today, Timers, Shelf), a volume slider,
// synced lyrics in the album's colours, and a file shelf. These are the parts that don't need Windows,
// so they're tested; the App reads the media session, decodes the art and draws.

/// <summary>What's playing, as Windows' media session reports it (any app: Spotify, YouTube in Brave, a player).</summary>
public sealed record NowPlaying(
    string Title, string Artist, string Album, string App,
    bool Playing, TimeSpan Position, TimeSpan Length, DateTime PositionAtUtc)
{
    /// <summary>Where the track is now: the last reported position, moved on by the time since, while it plays.</summary>
    public TimeSpan PositionAt(DateTime nowUtc)
    {
        var p = Playing ? Position + (nowUtc - PositionAtUtc) : Position;
        if (p < TimeSpan.Zero) p = TimeSpan.Zero;
        return Length > TimeSpan.Zero && p > Length ? Length : p;
    }

    /// <summary>0..1 along the track, for the progress bar.</summary>
    public double Progress(DateTime nowUtc) =>
        Length > TimeSpan.Zero ? Math.Clamp(PositionAt(nowUtc).TotalSeconds / Length.TotalSeconds, 0, 1) : 0;

    /// <summary>"2:59" and "-1:17", as the notch shows them.</summary>
    public (string Elapsed, string Left) Times(DateTime nowUtc)
    {
        var at = PositionAt(nowUtc);
        return (Clock(at), Length > TimeSpan.Zero ? "-" + Clock(Length - at) : "");
    }

    /// <summary>How the app is named on screen: "Spotify", "Brave", from its app id ("Spotify.exe", "Brave.ABC123").</summary>
    public static string AppName(string appUserModelId)
    {
        var id = appUserModelId.Trim();
        if (id.Length == 0) return "";
        var bang = id.IndexOf('!');
        if (bang > 0) id = id[(bang + 1)..];
        id = Regex.Replace(id, @"\.exe$", "", RegexOptions.IgnoreCase);
        var dot = id.IndexOf('.');
        if (dot > 0) id = id[..dot];
        id = Regex.Replace(id, @"^(spotifyab|microsoft)", "", RegexOptions.IgnoreCase);
        var known = id.ToLowerInvariant() switch
        {
            "spotify" or "spotifymusic" => "Spotify",
            "brave" => "Brave",
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "firefox" => "Firefox",
            "zunemusic" => "Media Player",
            "vlc" => "VLC",
            "applemusic" or "itunes" => "Apple Music",
            "tidal" => "TIDAL",
            "deezer" => "Deezer",
            _ => null,
        };
        return known ?? (id.Length > 0 ? char.ToUpperInvariant(id[0]) + id[1..] : "");
    }

    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}

/// <summary>Synced lyrics (LRC): "[01:14.20] we fold the summer light", one timed line at a time.</summary>
public sealed partial class Lyrics
{
    public IReadOnlyList<(TimeSpan At, string Text)> Lines { get; }
    public bool Synced { get; }

    private Lyrics(IReadOnlyList<(TimeSpan, string)> lines, bool synced) => (Lines, Synced) = (lines, synced);

    /// <summary>Synced lines from LRC text; plain text becomes unsynced lines; null when there's nothing usable.</summary>
    public static Lyrics? Parse(string? synced, string? plain = null)
    {
        var lines = new List<(TimeSpan, string)>();
        foreach (var raw in (synced ?? "").Split('\n'))
        {
            var matches = Stamp().Matches(raw);
            if (matches.Count == 0) continue;
            var text = Stamp().Replace(raw, "").Trim();
            foreach (Match m in matches)
            {
                var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                lines.Add((TimeSpan.FromSeconds(min * 60 + sec), text));
            }
        }
        if (lines.Count > 0) return new Lyrics(lines.OrderBy(l => l.Item1).ToList(), true);
        var plainLines = (plain ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => (TimeSpan.Zero, l)).ToList();
        return plainLines.Count > 0 ? new Lyrics(plainLines, false) : null;
    }

    /// <summary>The line being sung at this point of the track (the last one that has started), or -1 before the first.</summary>
    public int IndexAt(TimeSpan position)
    {
        if (!Synced) return -1;
        var found = -1;
        for (var i = 0; i < Lines.Count; i++)
        {
            if (Lines[i].At <= position) found = i;
            else break;
        }
        return found;
    }

    /// <summary>The line now and the next two (for the lyrics page); empty lines (instrumental gaps) show as "♪".</summary>
    public IReadOnlyList<string> Around(TimeSpan position, int count = 3)
    {
        var i = Math.Max(0, IndexAt(position));
        return Lines.Skip(i).Take(count).Select(l => l.Text.Length == 0 ? "♪" : l.Text).ToList();
    }

    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]")]
    private static partial Regex Stamp();
}

/// <summary>The album's colour, picked from its art: the strongest colourful tone, not grey or near-black.</summary>
public static class AlbumColor
{
    /// <summary>
    /// From BGRA pixels (4 bytes each). Pixels are grouped into coarse colour buckets; colourful, mid-bright
    /// ones count for more. Null when the art is all grey (then the island keeps its own colours).
    /// </summary>
    public static (byte R, byte G, byte B)? From(ReadOnlySpan<byte> bgra)
    {
        var buckets = new Dictionary<int, (double Weight, double R, double G, double B)>();
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            double b = bgra[i], g = bgra[i + 1], r = bgra[i + 2], a = bgra[i + 3];
            if (a < 128) continue;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var saturation = max <= 0 ? 0 : (max - min) / max;
            var value = max / 255.0;
            if (saturation < 0.2 || value < 0.18 || value > 0.98) continue;
            var weight = saturation * (1 - Math.Abs(value - 0.62));
            var key = ((int)r >> 5) << 6 | ((int)g >> 5) << 3 | (int)b >> 5;
            buckets.TryGetValue(key, out var s);
            buckets[key] = (s.Weight + weight, s.R + r * weight, s.G + g * weight, s.B + b * weight);
        }
        if (buckets.Count == 0) return null;
        var best = buckets.Values.MaxBy(v => v.Weight);
        if (best.Weight <= 0) return null;
        return ((byte)(best.R / best.Weight), (byte)(best.G / best.Weight), (byte)(best.B / best.Weight));
    }

    /// <summary>A deep version of the colour for the panel's gradient (keeps white text readable).</summary>
    public static (byte R, byte G, byte B) Deep((byte R, byte G, byte B) c) =>
        ((byte)(c.R * 0.42), (byte)(c.G * 0.42), (byte)(c.B * 0.42));
}

/// <summary>Files the owner dropped on the island, to act on by voice ("send these to ChatGPT", "move these to Project files").</summary>
public sealed class Shelf
{
    private readonly List<string> _items = [];

    public IReadOnlyList<string> Items => _items;

    /// <summary>Adds paths (files or folders), skipping ones already there. Returns how many were new.</summary>
    public int Add(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var p in paths.Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            if (_items.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) continue;
            _items.Add(p);
            added++;
        }
        while (_items.Count > 24) _items.RemoveAt(0);
        return added;
    }

    public void Clear() => _items.Clear();

    public bool Remove(string path) => _items.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>"2.4 MB", "860 KB", "Folder".</summary>
    public static string Size(long? bytes) => bytes switch
    {
        null => "Folder",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024:0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024 / 1024:0.#} GB"),
    };
}

/// <summary>The notch's pages, flipped by hovering the dots or by voice ("show my timers").</summary>
public enum NotchPage { NowPlaying, Lyrics, Today, Timers, Shelf, Clipboard, Notes, Connections }

/// <summary>
/// Network and Bluetooth as Windows reports them, for the pill and the Connections page. Wired is the wired
/// adapter's label ("Ethernet") when a cable is in and online. Loaded is false until Windows has answered once.
/// </summary>
public sealed record LinkStatus(bool? WifiOn, string? WifiName, bool? BluetoothOn, IReadOnlyList<string> BluetoothDevices, string? Wired = null, bool Loaded = true)
{
    public static readonly LinkStatus Unknown = new(null, null, null, [], null, Loaded: false);

    /// <summary>
    /// Reads `netsh wlan show interfaces`: whether the Wi-Fi radio is on, and the network's name when connected.
    /// Null when the PC has no wireless adapter at all.
    /// </summary>
    public static (bool? On, string? Name) ParseWifi(string netsh)
    {
        if (string.IsNullOrWhiteSpace(netsh) || Regex.IsMatch(netsh, @"no wireless interface", RegexOptions.IgnoreCase)) return (null, null);
        var software = Regex.Match(netsh, @"^\s*Software State\s*:\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var state = Regex.Match(netsh, @"^\s*State\s*:\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!state.Success && !software.Success) return (null, null);
        var on = software.Success ? software.Groups[1].Value.Equals("On", StringComparison.OrdinalIgnoreCase) : state.Groups[1].Value.Length > 0;
        string? name = null;
        if (state.Success && state.Groups[1].Value.Equals("connected", StringComparison.OrdinalIgnoreCase))
        {
            var ssid = Regex.Match(netsh, @"^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
            if (ssid.Success && ssid.Groups[1].Value.Length > 0) name = ssid.Groups[1].Value;
        }
        return (on, name);
    }

    /// <summary>The radio from QuickSettings' message ("Bluetooth is on." / "Bluetooth is off."); null when it's unclear.</summary>
    public static bool? ParseRadio(string message)
    {
        if (message.Contains(" is on", StringComparison.OrdinalIgnoreCase)) return true;
        if (message.Contains(" is off", StringComparison.OrdinalIgnoreCase) || message.Contains("disabled", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    /// <summary>What the network part of the pill says: the Wi-Fi name, else "Ethernet", else "Wi-Fi off" or "Offline".</summary>
    public string? NetworkShort =>
        WifiName is { Length: > 0 } ssid ? ssid
        : Wired is { Length: > 0 } wired ? wired
        : !Loaded ? null
        : WifiOn == false ? "Wi-Fi off" : "Offline";

    /// <summary>What the Bluetooth part of the pill says: the first device, else "Bluetooth on" or "Bluetooth off".</summary>
    public string? BluetoothShort =>
        BluetoothDevices.Count > 0 ? BluetoothDevices[0]
        : BluetoothOn == true ? "Bluetooth on"
        : BluetoothOn == false ? "Bluetooth off"
        : null;

    /// <summary>The idle pill's line: Bluetooth first, then the network. Null until Windows has answered.</summary>
    public string? PillText
    {
        get
        {
            if (!Loaded) return null;
            var parts = new[] { BluetoothShort, NetworkShort }.Where(part => part is not null).ToList();
            return parts.Count == 0 ? null : string.Join("  ·  ", parts);
        }
    }

    /// <summary>The network tile: its title and the line under it ("Ethernet" / "Online · Wi-Fi off").</summary>
    public (string Title, string Detail) NetworkTile =>
        !Loaded ? ("Network", "Looking…")
        : WifiName is { Length: > 0 } ssid ? (ssid, "Wi-Fi · connected")
        : Wired is { Length: > 0 } wired ? (wired, WifiOn == true ? "Online · Wi-Fi on" : WifiOn == false ? "Online · Wi-Fi off" : "Online")
        : WifiOn == true ? ("Wi-Fi", "On · not connected")
        : WifiOn == false ? ("Wi-Fi", "Off · no cable")
        : ("Offline", "No network");

    /// <summary>The Bluetooth tile: its title and the line under it ("On · 1 connected").</summary>
    public (string Title, string Detail) BluetoothTile =>
        !Loaded ? ("Bluetooth", "Looking…")
        : BluetoothOn == false ? ("Bluetooth", "Off")
        : BluetoothDevices.Count > 0 ? ("Bluetooth", $"On · {BluetoothDevices.Count} connected")
        : BluetoothOn == true ? ("Bluetooth", "On · nothing connected")
        : ("Bluetooth", "No adapter found");

    // The old one-line forms, still used by tests and the voice answer.
    public string WifiLine => "Network: " + NetworkTile.Title + " (" + NetworkTile.Detail + ")";
    public string BluetoothLine => "Bluetooth: " + BluetoothTile.Detail;
    public string DevicesLine => BluetoothDevices.Count > 0 ? "Connected: " + string.Join(", ", BluetoothDevices) : "Connected: nothing over Bluetooth";
}

public static class NotchPages
{
    /// <summary>The pages worth showing now: Now playing and Lyrics only with something playing (and lyrics on).</summary>
    public static IReadOnlyList<NotchPage> Available(bool media, bool lyrics)
    {
        var pages = new List<NotchPage>();
        if (media) pages.Add(NotchPage.NowPlaying);
        if (media && lyrics) pages.Add(NotchPage.Lyrics);
        pages.AddRange([NotchPage.Today, NotchPage.Timers, NotchPage.Connections, NotchPage.Shelf, NotchPage.Clipboard, NotchPage.Notes]);
        return pages;
    }

    /// <summary>The next or previous page, wrapping around.</summary>
    public static NotchPage Step(IReadOnlyList<NotchPage> pages, NotchPage current, int by)
    {
        var i = pages.ToList().IndexOf(current);
        if (i < 0) return pages[0];
        return pages[((i + by) % pages.Count + pages.Count) % pages.Count];
    }

    /// <summary>A page by its spoken name ("music", "lyrics", "today", "calendar", "timers", "shelf").</summary>
    public static NotchPage? Named(string spoken) => spoken.Trim().ToLowerInvariant() switch
    {
        "music" or "now playing" or "song" or "player" or "media" => NotchPage.NowPlaying,
        "lyrics" or "the lyrics" or "words" => NotchPage.Lyrics,
        "today" or "calendar" or "schedule" or "my day" or "agenda" or "reminders" => NotchPage.Today,
        "timers" or "timer" or "my timers" or "alarms" => NotchPage.Timers,
        "shelf" or "the shelf" or "files" or "my files" => NotchPage.Shelf,
        "clipboard" or "the clipboard" or "clipboard history" or "copies" or "what i copied" => NotchPage.Clipboard,
        "notes" or "my notes" or "note" => NotchPage.Notes,
        "connections" or "connection" or "wi-fi" or "wifi" or "the wifi" or "bluetooth" or "network" or "my connections" => NotchPage.Connections,
        _ => null,
    };
}

/// <summary>
/// Where things are on the expanded notch, in island pixels, so a click lands on the right button.
/// One layout for every page: a body area, the dots under it, and page arrows at the sides.
/// </summary>
public static class NotchLayout
{
    // The page area on top, then a row of icon tabs under a hairline.
    public const int Width = 560, ContentHeight = 142, Height = 190, TabTop = 148, TabW = 52, TabH = 36, TabGap = 4;

    // Connections: two tiles, the Bluetooth switch on the second, device rows under them
    public static ScreenRect NetworkTile => new(22, 34, 274, 98);
    public static ScreenRect BluetoothTileRect => new(286, 34, 538, 98);
    public static ScreenRect BluetoothSwitch => new(484, 44, 528, 70);

    // Now playing
    public static ScreenRect Art => new(26, 18, 84, 76);
    public static ScreenRect Progress => new(98, 84, 462, 90);
    public static ScreenRect Previous => new(214, 98, 242, 120);
    public static ScreenRect PlayPause => new(266, 96, 294, 122);
    public static ScreenRect Next => new(318, 98, 346, 120);
    public static ScreenRect LyricsButton => new(40, 98, 68, 120);
    public static ScreenRect VolumeIcon => new(506, 98, 532, 120);
    public static ScreenRect VolumeSlider => new(388, 104, 496, 114);

    // around every page
    // inside the notch's body, clear of its curved shoulders at the top corners
    public static ScreenRect PageLeft => new(NotchShape.Shoulder + 4, 52, NotchShape.Shoulder + 22, 76);
    public static ScreenRect PageRight => new(Width - NotchShape.Shoulder - 22, 52, Width - NotchShape.Shoulder - 4, 76);
    public static ScreenRect ClearAll => new(Width - 110, 10, Width - 26, 30);

    // Clipboard: up to four rows; a click puts that copy back on the clipboard
    public const int ClipRows = 4;
    public static ScreenRect ClipRow(int i) => new(34, 30 + i * 22, Width - 34, 50 + i * 22);

    /// <summary>The tabs under the page: one icon button per page, centred in their own row.</summary>
    public static IReadOnlyList<ScreenRect> Dots(int count)
    {
        var total = count * TabW + (count - 1) * TabGap;
        var x0 = Width / 2 - total / 2;
        return Enumerable.Range(0, count).Select(i => new ScreenRect(x0 + i * (TabW + TabGap), TabTop, x0 + i * (TabW + TabGap) + TabW, TabTop + TabH)).ToList();
    }

    /// <summary>Volume 0..100 for a point along the slider.</summary>
    public static int VolumeAt(int x) =>
        (int)Math.Round(Math.Clamp((x - VolumeSlider.Left) / (double)VolumeSlider.Width, 0, 1) * 100);

    /// <summary>What's under the pointer on the expanded notch.</summary>
    public static string? HitTest(int x, int y, NotchPage page, int dotCount, bool volumeOpen)
    {
        static bool In(ScreenRect r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
        var dots = Dots(dotCount);
        for (var i = 0; i < dots.Count; i++)
            if (In(dots[i], x, y)) return $"dot:{i}";
        switch (page)
        {
            case NotchPage.Connections:
                if (In(BluetoothSwitch, x, y)) return "bt:toggle";
                break;
            case NotchPage.NowPlaying or NotchPage.Lyrics:
                if (In(Previous, x, y)) return "media:previous";
                if (In(PlayPause, x, y)) return "media:playpause";
                if (In(Next, x, y)) return "media:next";
                if (In(VolumeIcon, x, y)) return "volume:icon";
                if (volumeOpen && In(new ScreenRect(VolumeSlider.Left - 6, VolumeSlider.Top - 8, VolumeSlider.Right + 6, VolumeSlider.Bottom + 8), x, y)) return "volume:slider";
                if (page == NotchPage.NowPlaying && In(LyricsButton, x, y)) return "lyrics";
                if (page == NotchPage.NowPlaying && In(new ScreenRect(Progress.Left, Progress.Top - 6, Progress.Right, Progress.Bottom + 6), x, y)) return "media:seek";
                break;
            case NotchPage.Shelf:
                if (In(ClearAll, x, y)) return "shelf:clear";
                break;
            case NotchPage.Clipboard:
                if (In(ClearAll, x, y)) return "clip:clear";
                for (var i = 0; i < ClipRows; i++)
                    if (In(ClipRow(i), x, y)) return $"clip:{i}";
                break;
            case NotchPage.Notes:
                if (In(new ScreenRect(34, 8, Width - 34, 122), x, y)) return "notes:open";
                break;
        }
        return null;
    }
}

/// <summary>
/// The shape of a notch hanging from the top edge of the screen: a flat top that runs into the edge, rounded
/// bottom corners, and small curved shoulders where the sides meet the edge (so it looks attached, not floating).
/// Signed distance to its outline in pixels: negative inside, positive outside.
/// </summary>
public static class NotchShape
{
    /// <summary>How far the shoulders flare out at the top corners.</summary>
    public const int Shoulder = 9;

    public static double Distance(double x, double y, double w, double h, double bottomRadius)
    {
        const double s = Shoulder;
        // the body: a rectangle between the shoulders, rounded only at the bottom (its top corners sit above the screen)
        var body = RoundRect(x - s, y + bottomRadius, w - 2 * s, h + bottomRadius, bottomRadius);
        // each shoulder: the square in the top corner, minus a quarter circle, so the side curves out into the edge
        var left = Shoulders(x, y, s);
        var right = Shoulders(w - x, y, s);
        return Math.Min(body, Math.Min(left, right));
    }

    private static double Shoulders(double x, double y, double s)
    {
        var fromCircle = s - Math.Sqrt(x * x + (y - s) * (y - s)); // inside the shoulder means outside the circle
        return Math.Max(fromCircle, Math.Max(x - s, y - s));
    }

    private static double RoundRect(double x, double y, double w, double h, double r)
    {
        var qx = Math.Abs(x - w / 2) - (w / 2 - r);
        var qy = Math.Abs(y - h / 2) - (h / 2 - r);
        var ox = Math.Max(qx, 0);
        var oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - r;
    }
}

/// <summary>
/// The notch's Today page: what's left of the day in time order (calendar events and his own daily
/// reminders), the next timer, and unread mail. At most four lines, so it reads at a glance.
/// </summary>
public static class TodayBoard
{
    public static IReadOnlyList<string> Lines(DateTime nowLocal, IEnumerable<Jarvis.Core.Schedule.CalendarEvent>? events,
        IEnumerable<(DateTime At, string Label)> routines, string? nextTimer, int? unread, string? newestFrom, int max = 4)
    {
        var timed = new List<(DateTime At, string Text)>();
        var allDay = new List<string>();
        foreach (var e in events ?? [])
        {
            var title = Short(e.Title, 34);
            if (e.AllDay || e.Start is null) { allDay.Add("All day · " + title); continue; }
            var at = e.Start.Value.LocalDateTime;
            if (at.Date != nowLocal.Date || at < nowLocal.AddMinutes(-15)) continue; // started a while ago: gone from the board
            timed.Add((at, $"{Clock(at)} · {title}"));
        }
        foreach (var (at, label) in routines)
            if (at.Date == nowLocal.Date && at >= nowLocal) timed.Add((at, $"{Clock(at)} · {Short(label, 34)}"));
        var lines = allDay.Take(1).Concat(timed.OrderBy(x => x.At).Select(x => x.Text)).ToList();
        if (nextTimer is { Length: > 0 }) lines.Add("Timer · " + nextTimer);
        if (unread is > 0) lines.Add($"✉ {unread} unread" + (newestFrom is { Length: > 0 } from ? $" · newest from {Short(from, 22)}" : ""));
        // Keep the mail and timer lines when the day is busy: they matter now, the fifth event can wait.
        if (lines.Count <= max) return lines;
        var tail = lines.Where(l => l.StartsWith("Timer · ", StringComparison.Ordinal) || l.StartsWith('✉')).ToList();
        return lines.Except(tail).Take(max - tail.Count).Concat(tail).ToList();
    }

    private static string Clock(DateTime t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();

    private static string Short(string s, int n) => s.Length <= n ? s.Trim() : s[..(n - 1)].TrimEnd() + "…";
}
