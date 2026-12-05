using System.Globalization;
using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>What the notch shows, read from JARVIS a few times a second.</summary>
internal sealed record NotchData(
    NowPlaying? Media, byte[]? Art, (byte R, byte G, byte B)? AlbumColor, Lyrics? Lyrics, bool LyricsOn,
    int Volume, IReadOnlyList<string> Today, IReadOnlyList<string> Timers, IReadOnlyList<ShelfItem> Shelf, string? Weather = null,
    IReadOnlyList<string>? Clips = null, IReadOnlyList<string>? NoteLines = null, string? Live = null, bool LiveUrgent = false, double? Ring = null,
    IReadOnlyList<string>? Devices = null, LinkStatus? Links = null);

/// <summary>A file on the shelf as shown: its name, "2.4 MB" or "Folder", and a kind for its tile colour.</summary>
internal sealed record ShelfItem(string Name, string Size, string Kind);

/// <summary>
/// The island as a notch, like Nusa: hover it while JARVIS is idle and it opens into pages (Now playing with
/// the album art, progress and controls, Lyrics, Today, Timers, Shelf). Hover the dots to pick a page. Hover the
/// speaker for the volume slider. Drop files on it for the shelf. While music plays it stays a small pill with
/// the art and moving bars, or the current lyric line. Everything here is the owner's own mouse; JARVIS never moves it.
/// </summary>
internal sealed partial class Island
{
    private Func<NotchData>? _notchSource;
    private NotchData? _notchData;
    private DateTime _notchReadAt;
    private int _notchMode; // 0 normal, 1 pill (music), 2 open notch
    private string? _pillLine;
    private bool _pillIsLink; // the pill shows Bluetooth and Wi-Fi, not a song or a timer
    private (byte R, byte G, byte B)? _tint;
    private bool _tracking, _volumeOpen, _volumeDrag;
    private DateTime _hoverUntil, _pinnedUntil, _volumeSentAt;
    private NotchPage _page = NotchPage.NowPlaying;
    private int _mouseX = -1, _mouseY = -1;
    private IntPtr _titleFont, _iconFont, _bigFont;

    /// <summary>A notch button or slider: "media:playpause", "media:next", "media:previous", "seek" (permille), "volume" (0-100), "shelf:clear", "lyrics:on".</summary>
    public Action<string, int>? NotchAction { get; set; }

    /// <summary>Files the owner dropped on the island.</summary>
    public Action<IReadOnlyList<string>>? FilesDropped { get; set; }

    public void SetNotchSource(Func<NotchData> source)
    {
        _notchSource = source;
        DragAcceptFiles(_hwnd, true);
    }

    /// <summary>Opens the notch on a page for a while ("show my timers").</summary>
    public void ShowPage(NotchPage page, int seconds = 8)
    {
        _page = page;
        _pinnedUntil = DateTime.UtcNow.AddSeconds(seconds);
    }

    public void ClosePage() => _pinnedUntil = DateTime.MinValue;

    public bool NotchIsOpen => _notchMode == 2;

    /// <summary>The pointer is over the island right now.</summary>
    public bool Hovered => _mouseX >= 0;

    /// <summary>Hangs from the top edge of the screen like a notch (the default), rather than floating below it.</summary>
    public bool Docked { get; set; } = true;

    /// <summary>Minimal: a smaller pill (just the eyes) when nothing is playing and JARVIS is idle.</summary>
    public bool Minimal { get; set; }

    private NotchData? Notch(DateTime now)
    {
        if (_notchSource is null) return null;
        if (_notchData is null || now - _notchReadAt > TimeSpan.FromMilliseconds(250))
        {
            try
            {
                _notchData = _notchSource();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
            {
            }
            _notchReadAt = now;
        }
        return _notchData;
    }

    private IReadOnlyList<NotchPage> Pages(NotchData d) => NotchPages.Available(d.Media is not null, d.LyricsOn);

    /// <summary>Open after a click on him (or while a voice command pinned it), never just from hovering; only when JARVIS is idle with nothing else to show.</summary>
    private bool NotchOpen(DateTime now, string state) =>
        state is "ready" or "listening" or "speaking" or "thinking" && (state != "ready" || (_view.Text is null && _view.Lines is null))
        && _guide is null && _done is null && _note is null
        && (now < _pinnedUntil || _volumeDrag || (_notchMode == 2 && (_mouseX >= 0 || _dragging))); // open stays open while the pointer is on him, or while he's dragged (he bends open)

    /// <summary>
    /// A click on him opens the notch for a while, and a click with it open closes it. Hovering no longer makes him bigger.
    /// False when there is no notch to open, so the click falls through to its usual action.
    /// </summary>
    private bool NotchTap()
    {
        // Speaking: a click stops him (the island's own click), so the notch doesn't swallow it.
        if (_notchSource is null || _guide is not null || _view.State == "speaking") return false;
        if (_notchMode == 2) ClosePage();
        else _pinnedUntil = DateTime.UtcNow.AddSeconds(8);
        return true;
    }

    /// <summary>The lyric line being sung, for the closed pill (lyrics on and synced).</summary>
    private static string? LyricLine(NotchData d, DateTime now)
    {
        if (!d.LyricsOn || d.Media is not { } m || d.Lyrics is not { Synced: true } lyrics) return null;
        var i = lyrics.IndexAt(m.PositionAt(now));
        return i >= 0 && lyrics.Lines[i].Text.Length > 0 ? lyrics.Lines[i].Text : null;
    }

    private int PillWidth() =>
        _pillIsLink && _notchData?.Links is { } links ? LinkPillWidth(links)
        : _pillLine is { } line ? Math.Clamp(Measure(line, _font) + 74, 200, 560) : 150;

    private void EnsureNotchFonts()
    {
        if (_titleFont != IntPtr.Zero) return;
        _titleFont = CreateFontW(-17, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        _bigFont = CreateFontW(-36, 0, 0, 0, 300, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        _iconFont = CreateFontW(-16, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe MDL2 Assets"); // Windows' own icon font
    }

    // ------------------------------------------------------------ input

    /// <summary>Mouse and drop messages for the notch. True when handled here.</summary>
    private bool NotchInput(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_notchSource is null) return false;
        var (x, y) = FlatPoint((short)((long)lParam & 0xFFFF), (short)(((long)lParam >> 16) & 0xFFFF)); // bent along the rail: its flat spot
        var now = DateTime.UtcNow;
        switch (msg)
        {
            case WM_MOUSEMOVE when _volumeDrag:
                SendVolume(x, force: false);
                return true;
            case WM_MOUSEMOVE when !_pressed:
                if (!_tracking)
                {
                    var track = new TRACKMOUSEEVENT { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE, hwndTrack = hwnd };
                    _tracking = TrackMouseEvent(ref track);
                }
                (_mouseX, _mouseY) = (x, y);
                if (_notchMode == 2 && _notchData is { } d)
                {
                    var hit = NotchLayout.HitTest(x, y, _page, Pages(d).Count, _volumeOpen);
                    if (hit == "volume:icon") _volumeOpen = true; // hover the speaker, then slide
                }
                return false; // the normal handler still runs (it does nothing unless pressed)
            case WM_MOUSELEAVE:
                _tracking = false;
                _volumeOpen = false;
                _hoverUntil = now.AddMilliseconds(350); // a moment to come back before it closes
                if (_notchMode == 2 && _pinnedUntil < now.AddSeconds(3)) _pinnedUntil = now.AddSeconds(3); // reading time after the pointer leaves
                (_mouseX, _mouseY) = (-1, -1);
                return true;
            case WM_LBUTTONDOWN when _notchMode == 2 && _notchData is { } d2:
                if (NotchLayout.HitTest(x, y, _page, Pages(d2).Count, _volumeOpen) == "volume:slider")
                {
                    _volumeDrag = true;
                    SetCapture(hwnd);
                    SendVolume(x, force: true);
                    return true;
                }
                return false; // a press elsewhere: the normal handler (drag to move, click to talk)
            case WM_LBUTTONUP when _volumeDrag:
                _volumeDrag = false;
                ReleaseCapture();
                SendVolume(x, force: true);
                return true;
            case WM_LBUTTONDBLCLK when _notchMode == 2 && _notchData is { } d3
                                       && NotchLayout.HitTest(x, y, _page, Pages(d3).Count, _volumeOpen) is { } again:
                Act(again, x); // a quick second press on "next" is another next, not the HUD
                return true;
            case WM_DROPFILES:
                var drop = wParam;
                var count = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
                var files = new List<string>();
                for (uint i = 0; i < count && i < 50; i++)
                {
                    var length = DragQueryFileW(drop, i, null, 0);
                    var buffer = new char[length + 1];
                    if (DragQueryFileW(drop, i, buffer, length + 1) > 0) files.Add(new string(buffer, 0, (int)length));
                }
                DragFinish(drop);
                if (files.Count > 0)
                {
                    FilesDropped?.Invoke(files);
                    ShowPage(NotchPage.Shelf, 6);
                }
                return true;
        }
        return false;
    }

    /// <summary>A click (not a drag) on the open notch. True when it landed on a control.</summary>
    private bool NotchClick(int x, int y)
    {
        if (_notchMode != 2 || _notchData is not { } d) return false;
        var hit = NotchLayout.HitTest(x, y, _page, Pages(d).Count, _volumeOpen);
        if (hit is null) return false;
        Act(hit, x);
        return true;
    }

    private void Act(string hit, int x)
    {
        if (_notchData is not { } d) return;
        var pages = Pages(d);
        switch (hit)
        {
            case var dot when dot.StartsWith("dot:", StringComparison.Ordinal):
                _page = pages[Math.Clamp(int.Parse(dot[4..], CultureInfo.InvariantCulture), 0, pages.Count - 1)];
                break;
            case "page:prev": _page = NotchPages.Step(pages, _page, -1); break;
            case "page:next": _page = NotchPages.Step(pages, _page, 1); break;
            case "media:seek":
                var p = NotchLayout.Progress;
                NotchAction?.Invoke("seek", (int)Math.Round(Math.Clamp((x - p.Left) / (double)p.Width, 0, 1) * 1000));
                break;
            case "volume:icon": _volumeOpen = !_volumeOpen; break;
            case "volume:slider": SendVolume(x, force: true); break;
            case "lyrics":
                if (!d.LyricsOn) NotchAction?.Invoke("lyrics:on", 0);
                _page = NotchPage.Lyrics;
                break;
            default:
                NotchAction?.Invoke(hit, 0);
                break;
        }
        var stay = DateTime.UtcNow.AddSeconds(8); // a click inside keeps him open longer, never shorter
        if (_pinnedUntil < stay) _pinnedUntil = stay;
    }

    private void SendVolume(int x, bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _volumeSentAt < TimeSpan.FromMilliseconds(60)) return;
        _volumeSentAt = now;
        NotchAction?.Invoke("volume", NotchLayout.VolumeAt(x));
    }

    // ------------------------------------------------------------ drawing

    private unsafe void DrawNotch(uint* px, int w, int h, (byte R, byte G, byte B) accent)
    {
        if (_notchData is not { } d) return;
        EnsureNotchFonts();
        var pages = Pages(d);
        if (!pages.Contains(_page)) _page = pages[0];
        var now = DateTime.UtcNow;
        var color = d.AlbumColor ?? accent;

        // pixels first: art, bars, chips, dots
        switch (_page)
        {
            case NotchPage.NowPlaying when d.Media is { } m:
                DrawArt(px, d.Art, NotchLayout.Art, w, h, color);
                Bar(px, NotchLayout.Progress, m.Progress(now), w, h);
                ControlsBackground(px, w, h);
                if (m.Playing) EqualizerBars(px, w - 54, 12, color, w, h);
                break;
            case NotchPage.Lyrics when d.Media is not null:
                ControlsBackground(px, w, h);
                break;
            case NotchPage.Connections:
                ConnectionsPixels(px, d.Links ?? LinkStatus.Unknown, w, h);
                break;
            case NotchPage.Shelf:
                if (d.Shelf.Count > 0) FillRound(px, NotchLayout.ClearAll.Left, NotchLayout.ClearAll.Top, NotchLayout.ClearAll.Width, NotchLayout.ClearAll.Height, 10, (70, 22, 26), w, h);
                else DashedBox(px, 60, 22, w - 120, 78, w, h);
                for (var i = 0; i < Math.Min(5, d.Shelf.Count); i++)
                {
                    var x0 = 60 + i * 92;
                    FillRound(px, x0 + 18, 30, 40, 40, 9, KindColor(d.Shelf[i].Kind), w, h);
                }
                break;
        }
        if (_page is NotchPage.NowPlaying or NotchPage.Lyrics && _volumeOpen && d.Media is not null)
            Bar(px, NotchLayout.VolumeSlider, d.Volume / 100.0, w, h);
        Tabs(px, pages.Count, pages.ToList().IndexOf(_page), w, h);
        GdiFlush();

        // then words and icons
        switch (_page)
        {
            case NotchPage.NowPlaying when d.Media is { } m:
                var local = DateTime.Now;
                Text(local.ToString("ddd d MMM  h:mm", CultureInfo.InvariantCulture), _labelFont, Col(Ice.Dim), 98, 6, 520, 22, DT_CENTER);
                Text(m.Title, _titleFont, Rgb(244, 248, 252), 98, 26, 520, 48, 0);
                var by = string.Join(" - ", new[] { m.Artist, m.Album }.Where(s => s.Length > 0));
                Text(by.Length > 0 ? by : m.App, _labelFont, Rgb(160, 172, 186), 98, 50, 520, 68, 0);
                var (elapsed, left) = m.Times(now);
                Text(elapsed, _labelFont, Rgb(200, 210, 222), 30, 79, 92, 95, DT_RIGHT);
                Text(left, _labelFont, Rgb(200, 210, 222), 468, 79, 540, 95, 0);
                Controls(m.Playing, lyricsButton: true);
                break;
            case NotchPage.Lyrics when d.Media is { } m2:
                Text($"{m2.Title}  ·  {m2.Artist}", _labelFont, Rgb(170, 182, 196), 30, 6, w - 30, 22, DT_CENTER);
                var lines = d.Lyrics?.Around(m2.PositionAt(now)) ?? [];
                if (lines.Count == 0)
                    Text(d.LyricsOn ? "No synced lyrics for this one." : "Lyrics are off. Say \"turn on lyrics\".", _font, Rgb(170, 182, 196), 40, 40, w - 40, 62, DT_CENTER);
                for (var i = 0; i < lines.Count; i++)
                    Text(lines[i], i == 0 ? _titleFont : _font, i == 0 ? Rgb(248, 250, 255) : i == 1 ? Rgb(176, 188, 204) : Rgb(120, 132, 148),
                        40, 26 + i * 22, w - 40, 48 + i * 22, DT_CENTER);
                Controls(m2.Playing, lyricsButton: false);
                break;
            case NotchPage.Today:
                var clock = DateTime.Now;
                Text(clock.ToString("h:mm", CultureInfo.InvariantCulture), _bigFont, Rgb(244, 248, 252), 30, 22, 200, 70, DT_CENTER);
                Text(clock.ToString("dddd d MMMM", CultureInfo.InvariantCulture), _labelFont, Rgb(160, 172, 186), 30, 72, 200, 88, DT_CENTER);
                if (d.Weather is { Length: > 0 } weather) Text(weather, _labelFont, Rgb(accent.R, accent.G, accent.B), 30, 92, 200, 108, DT_CENTER);
                if (d.Today.Count == 0) Text("Nothing else on today. Enjoy it, sir.", _font, Rgb(160, 172, 186), 220, 44, w - 30, 66, 0);
                for (var i = 0; i < Math.Min(4, d.Today.Count); i++)
                    Text(d.Today[i], _font, i == 0 ? Rgb(236, 244, 250) : d.Today[i].StartsWith('✉') ? Rgb(accent.R, accent.G, accent.B) : Rgb(176, 188, 204),
                        220, 14 + i * 26, w - 30, 36 + i * 26, 0);
                break;
            case NotchPage.Timers:
                Text("TIMERS", _labelFont, Rgb(accent.R, accent.G, accent.B), 30, 8, 200, 24, 0);
                if (d.Timers.Count == 0)
                {
                    Text("No timers running.", _font, Rgb(220, 230, 240), 40, 40, w - 40, 62, DT_CENTER);
                    Text("Say \"set a timer for 10 minutes\".", _labelFont, Rgb(150, 162, 176), 40, 66, w - 40, 82, DT_CENTER);
                }
                for (var i = 0; i < Math.Min(4, d.Timers.Count); i++)
                    Text(d.Timers[i], _font, Rgb(236, 244, 250), 40, 30 + i * 22, w - 40, 52 + i * 22, 0);
                break;
            case NotchPage.Connections:
                ConnectionsText(d.Links ?? LinkStatus.Unknown, w);
                break;
            case NotchPage.Clipboard:
                Text("CLIPBOARD", _labelFont, Rgb(accent.R, accent.G, accent.B), 30, 8, 200, 24, 0);
                var clips = d.Clips ?? [];
                if (clips.Count == 0)
                {
                    Text("Nothing copied yet.", _font, Rgb(220, 230, 240), 40, 44, w - 40, 66, DT_CENTER);
                    Text("Kept in memory only, never saved.", _labelFont, Rgb(150, 162, 176), 40, 70, w - 40, 86, DT_CENTER);
                }
                else
                {
                    var c = NotchLayout.ClearAll;
                    Text("Clear", _labelFont, Rgb(255, 120, 120), c.Left, c.Top + 3, c.Right, c.Bottom, DT_CENTER);
                }
                for (var i = 0; i < Math.Min(NotchLayout.ClipRows, clips.Count); i++)
                {
                    var r = NotchLayout.ClipRow(i);
                    var hover = _mouseX >= r.Left && _mouseX < r.Right && _mouseY >= r.Top && _mouseY < r.Bottom;
                    Text($"{i + 1}  {clips[i]}", _font, hover ? Rgb(255, 255, 255) : i == 0 ? Rgb(236, 244, 250) : Rgb(176, 188, 204), r.Left, r.Top, r.Right, r.Bottom, 0);
                }
                break;
            case NotchPage.Notes:
                Text("NOTES", _labelFont, Rgb(accent.R, accent.G, accent.B), 30, 8, 200, 24, 0);
                var notes = d.NoteLines ?? [];
                if (notes.Count == 0)
                {
                    Text("No notes yet.", _font, Rgb(220, 230, 240), 40, 44, w - 40, 66, DT_CENTER);
                    Text("Say \"note that…\" or \"add eggs to my shopping list\".", _labelFont, Rgb(150, 162, 176), 40, 70, w - 40, 86, DT_CENTER);
                }
                for (var i = 0; i < Math.Min(4, notes.Count); i++)
                    Text(notes[i], _font, i == notes.Count - 1 ? Rgb(236, 244, 250) : Rgb(176, 188, 204), 34, 30 + i * 22, w - 34, 52 + i * 22, 0);
                break;
            case NotchPage.Shelf:
                Text("Shelf", _titleFont, Rgb(244, 248, 252), 30, 6, 200, 28, 0);
                if (d.Shelf.Count > 0)
                {
                    var c = NotchLayout.ClearAll;
                    Text("Clear all", _labelFont, Rgb(255, 120, 120), c.Left, c.Top + 3, c.Right, c.Bottom, DT_CENTER);
                    for (var i = 0; i < Math.Min(5, d.Shelf.Count); i++)
                    {
                        var x0 = 60 + i * 92;
                        Text(d.Shelf[i].Kind.ToUpperInvariant(), _labelFont, Rgb(20, 24, 30), x0 + 18, 43, x0 + 58, 58, DT_CENTER);
                        Text(d.Shelf[i].Name, _labelFont, Rgb(236, 244, 250), x0, 74, x0 + 76, 90, DT_CENTER);
                        Text(d.Shelf[i].Size, _labelFont, Rgb(150, 162, 176), x0, 90, x0 + 76, 106, DT_CENTER);
                    }
                    if (d.Shelf.Count > 5) Text($"+{d.Shelf.Count - 5}", _font, Rgb(200, 210, 222), 520, 40, 550, 60, 0);
                }
                else
                {
                    Text("Drop files here", _font, Rgb(236, 244, 250), 60, 42, w - 60, 62, DT_CENTER);
                    Text("Then tell me what to do with them", _labelFont, Rgb(150, 162, 176), 60, 66, w - 60, 82, DT_CENTER);
                }
                break;
        }
        TabIcons(pages, _page);
        GdiFlush();
        OpaqueText(px, w, h);
    }

    /// <summary>The closed pill while music plays: art, the eyes and moving bars; or the lyric line being sung.</summary>
    private unsafe void DrawPill(uint* px, int w, int h, (byte R, byte G, byte B) accent)
    {
        if (_notchData is not { } d) return;
        var color = d.AlbumColor ?? accent;
        if (d.Ring is { } progress && progress > 0)
            FillRound(px, 12, h - 3, Math.Max(2, (int)((w - 24) * progress)), 2, 1, accent, w, h); // the timer's progress along the bottom edge
        if (_pillIsLink && d.Links is { } links)
        {
            LinkPill(px, links, w, h, accent);
            return;
        }
        if (_pillLine is { } line)
        {
            GdiFlush();
            var lyric = line != d.Live && !_pillIsLink;
            if (lyric) Text("♪", _font, Rgb(color.R / 2 + 120, color.G / 2 + 120, color.B / 2 + 120), 12, 8, 34, 28, DT_CENTER);
            Text(line, _font, d.LiveUrgent && !lyric ? Rgb(255, 120, 110) : Rgb(244, 248, 252), lyric ? 38 : 16, 8, w - 16, 28, lyric ? 0 : DT_CENTER);
            GdiFlush();
            OpaqueText(px, w, h);
            return;
        }
        DrawArt(px, d.Art, new ScreenRect(7, 6, 29, 28), w, h, color);
        DrawCore(px, w, h, w / 2.0, h / 2.0, 10, "ready", accent);
        EqualizerBars(px, w - 34, 10, color, w, h);
    }

    // The idle pill: [core]  [ᛒ] Example Headset 7  ·  [network] Ethernet
    private const int PillCore = 22, PillFirst = 42, PillIcon = 20, PillGap = 10, PillDot = 14;

    private (string? Bt, string? Net) LinkParts(LinkStatus links) => (links.BluetoothShort, links.NetworkShort);

    private int LinkPillWidth(LinkStatus links)
    {
        var (bt, net) = LinkParts(links);
        var width = PillFirst + 16;
        if (bt is not null) width += PillIcon + Measure(bt, _font);
        if (net is not null) width += (bt is not null ? PillDot * 2 : 0) + PillIcon + Measure(net, _font);
        return Math.Clamp(width, 150, 560);
    }

    private unsafe void LinkPill(uint* px, LinkStatus links, int w, int h, (byte R, byte G, byte B) accent)
    {
        DrawCore(px, w, h, PillCore, h / 2.0, Math.Min(10, h / 2.0 - 6), "ready", accent);
        var (bt, net) = LinkParts(links);
        var x = PillFirst;
        if (bt is not null && net is not null)
        {
            var dotX = x + PillIcon + Measure(bt, _font) + PillDot;
            FillRound(px, dotX - 1, h / 2 - 1, 3, 3, 1.5, (58, 71, 86), w, h);
        }
        GdiFlush();
        EnsureNotchFonts();
        if (bt is not null)
        {
            Text(Glyph.Bluetooth, _iconFont, links.BluetoothOn == false ? Col(Ice.Faint) : Col(Ice.Cyan), x, 0, x + 16, h, DT_VCENTER);
            x += PillIcon;
            Text(bt, _font, links.BluetoothDevices.Count > 0 ? Col(Ice.Text) : Col(Ice.Dim), x, 0, x + Measure(bt, _font) + 4, h, DT_VCENTER);
            x += Measure(bt, _font) + PillDot * 2;
        }
        if (net is not null)
        {
            var glyph = links.WifiName is { Length: > 0 } ? Glyph.Wifi : links.Wired is not null ? Glyph.Ethernet : links.WifiOn == false ? Glyph.WifiOff : Glyph.Offline;
            Text(glyph, _iconFont, Col(Ice.Dim), x, 0, x + 16, h, DT_VCENTER);
            x += PillIcon;
            Text(net, _font, Col((185, 196, 207)), x, 0, w - 12, h, DT_VCENTER);
        }
        GdiFlush();
        OpaqueText(px, w, h);
    }

    private void Controls(bool playing, bool lyricsButton)
    {
        Icon("", NotchLayout.Previous);
        Icon(playing ? "" : "", NotchLayout.PlayPause);
        Icon("", NotchLayout.Next);
        Icon("", NotchLayout.VolumeIcon);
        if (lyricsButton) Text("♪", _titleFont, Rgb(220, 228, 238), NotchLayout.LyricsButton.Left, NotchLayout.LyricsButton.Top, NotchLayout.LyricsButton.Right, NotchLayout.LyricsButton.Bottom, DT_CENTER | DT_VCENTER);
    }

    private void Icon(string glyph, ScreenRect r) =>
        Text(glyph, _iconFont, Rgb(236, 244, 250), r.Left, r.Top, r.Right, r.Bottom, DT_CENTER | DT_VCENTER);

    private void Text(string text, IntPtr font, uint color, int l, int t, int r, int b, uint align)
    {
        SelectObject(_memDc, font);
        SetTextColor(_memDc, color);
        var rect = new RECT { Left = l, Top = t, Right = r, Bottom = b };
        DrawTextW(_memDc, text, -1, ref rect, align | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
        SelectObject(_memDc, _font);
    }

    /// <summary>GDI leaves alpha at 0 where it drew text: make those pixels inside the island opaque again.</summary>
    private unsafe void OpaqueText(uint* px, int w, int h)
    {
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * MaxW + x;
                if (_shape[i] == 255 && (px[i] >> 24) == 0) px[i] |= 0xFF000000;
            }
    }

    /// <summary>A soft circle behind the control under the pointer.</summary>
    private unsafe void ControlsBackground(uint* px, int w, int h)
    {
        foreach (var r in new[] { NotchLayout.Previous, NotchLayout.PlayPause, NotchLayout.Next, NotchLayout.VolumeIcon, NotchLayout.LyricsButton })
            if (_mouseX >= r.Left && _mouseX < r.Right && _mouseY >= r.Top && _mouseY < r.Bottom)
                FillRound(px, r.Left - 2, r.Top - 2, r.Width + 4, r.Height + 4, (r.Height + 4) / 2.0, (48, 54, 62), w, h);
    }

    private unsafe void DrawArt(uint* px, byte[]? art, ScreenRect r, int w, int h, (byte R, byte G, byte B) fallback)
    {
        var radius = Math.Max(4, r.Width / 7.0);
        for (var y = r.Top; y < Math.Min(h, r.Bottom); y++)
            for (var x = r.Left; x < Math.Min(w, r.Right); x++)
            {
                var i = y * MaxW + x;
                if (_shape[i] < 255) continue;
                var cover = Math.Clamp(0.5 - RoundRectDistance(x + 0.5 - r.Left, y + 0.5 - r.Top, r.Width, r.Height, radius), 0, 1);
                if (cover <= 0) continue;
                double cr, cg, cb;
                if (art is { Length: >= 64 * 64 * 4 })
                {
                    var sx = (x - r.Left) * 64 / r.Width;
                    var sy = (y - r.Top) * 64 / r.Height;
                    var s = (sy * 64 + sx) * 4;
                    (cb, cg, cr) = (art[s], art[s + 1], art[s + 2]);
                }
                else
                {
                    // no art: a soft square in the album (or JARVIS) colour with a note feel
                    (cr, cg, cb) = (fallback.R * 0.55, fallback.G * 0.55, fallback.B * 0.55);
                }
                var (pr, pg, pb) = Unpack(px[i]);
                px[i] = Pack(pr + (cr - pr) * cover, pg + (cg - pg) * cover, pb + (cb - pb) * cover, 255);
            }
    }

    private unsafe void Bar(uint* px, ScreenRect r, double fraction, int w, int h)
    {
        FillRound(px, r.Left, r.Top, r.Width, r.Height, r.Height / 2.0, (70, 76, 86), w, h);
        var filled = (int)Math.Round(r.Width * Math.Clamp(fraction, 0, 1));
        if (filled >= r.Height) FillRound(px, r.Left, r.Top, filled, r.Height, r.Height / 2.0, (236, 242, 248), w, h);
    }

    private unsafe void EqualizerBars(uint* px, int x, int top, (byte R, byte G, byte B) c, int w, int h)
    {
        for (var k = 0; k < 4; k++)
        {
            var bh = 4 + (Math.Sin(_frame * 0.22 + k * 1.7) * 0.5 + 0.5) * 10;
            FillRound(px, x + k * 6, (int)(top + 7 - bh / 2), 3, (int)bh, 1.5, (Math.Min(255, c.R + 60), Math.Min(255, c.G + 60), Math.Min(255, c.B + 60)), w, h);
        }
    }

    /// <summary>The tab row: a hairline above it, the current page's tab lit, a soft shade under the pointer.</summary>
    private unsafe void Tabs(uint* px, int count, int active, int w, int h)
    {
        FillRound(px, 18, NotchLayout.TabTop - 6, w - 36, 1, 0, (Ice.Line.R, Ice.Line.G, Ice.Line.B), w, h);
        var tabs = NotchLayout.Dots(count);
        for (var i = 0; i < tabs.Count; i++)
        {
            var r = tabs[i];
            var under = _mouseX >= r.Left && _mouseX < r.Right && _mouseY >= r.Top && _mouseY < r.Bottom;
            if (i == active) FillRound(px, r.Left, r.Top, r.Width, r.Height, 12, (Ice.IconTile.R, Ice.IconTile.G, Ice.IconTile.B), w, h);
            else if (under) FillRound(px, r.Left, r.Top, r.Width, r.Height, 12, (Ice.Tile.R, Ice.Tile.G, Ice.Tile.B), w, h);
        }
    }

    private void TabIcons(IReadOnlyList<NotchPage> pages, NotchPage current)
    {
        var tabs = NotchLayout.Dots(pages.Count);
        for (var i = 0; i < tabs.Count; i++)
            Text(PageGlyph(pages[i]), _iconFont, pages[i] == current ? Col(Ice.Cyan) : Col(Ice.Faint), tabs[i].Left, tabs[i].Top, tabs[i].Right, tabs[i].Bottom, DT_CENTER | DT_VCENTER);
    }

    private static string PageGlyph(NotchPage page) => page switch
    {
        NotchPage.NowPlaying => Glyph.Music,
        NotchPage.Lyrics => Glyph.Lyrics,
        NotchPage.Today => Glyph.Calendar,
        NotchPage.Timers => Glyph.Timer,
        NotchPage.Connections => Glyph.Connections,
        NotchPage.Shelf => Glyph.Shelf,
        NotchPage.Clipboard => Glyph.Clipboard,
        _ => Glyph.Notes,
    };

    /// <summary>Connections, pixels: the two tiles, their icon squares, and the Bluetooth switch.</summary>
    private unsafe void ConnectionsPixels(uint* px, LinkStatus links, int w, int h)
    {
        foreach (var tile in new[] { NotchLayout.NetworkTile, NotchLayout.BluetoothTileRect })
        {
            FillRound(px, tile.Left, tile.Top, tile.Width, tile.Height, 14, (Ice.Line.R, Ice.Line.G, Ice.Line.B), w, h);
            FillRound(px, tile.Left + 1, tile.Top + 1, tile.Width - 2, tile.Height - 2, 13, (Ice.Tile.R, Ice.Tile.G, Ice.Tile.B), w, h);
            FillRound(px, tile.Left + 12, tile.Top + 12, 32, 32, 9, (Ice.IconTile.R, Ice.IconTile.G, Ice.IconTile.B), w, h);
        }
        if (links.Loaded && links.BluetoothOn is { } on)
        {
            var s = NotchLayout.BluetoothSwitch;
            var track = on ? Ice.Cyan : Ice.Chip;
            FillRound(px, s.Left, s.Top + 2, s.Width, s.Height - 4, (s.Height - 4) / 2.0, (track.R, track.G, track.B), w, h);
            var knob = s.Height - 10;
            var kx = on ? s.Right - 3 - knob : s.Left + 3;
            FillRound(px, kx, s.Top + 5, knob, knob, knob / 2.0, on ? (7, 19, 26) : (Ice.Dim.R, Ice.Dim.G, Ice.Dim.B), w, h);
        }
        if (links.BluetoothDevices.Count > 0) CoreDot(px, 32, 117, w, h);
    }

    private unsafe void CoreDot(uint* px, int x, int y, int w, int h) =>
        FillRound(px, x - 3, y - 3, 6, 6, 3, (Ice.Mint.R, Ice.Mint.G, Ice.Mint.B), w, h);

    /// <summary>Connections, words: the header, each tile's title and detail, and one row per connected device.</summary>
    private void ConnectionsText(LinkStatus links, int w)
    {
        Text(Spaced("CONNECTIONS"), _labelFont, Col(Ice.Cyan), 24, 9, 240, 25, 0);
        Text(links.Loaded ? "Live from Windows" : "Looking…", _labelFont, Col(Ice.Faint), w - 220, 9, w - 24, 25, DT_RIGHT);
        var net = NotchLayout.NetworkTile;
        var netGlyph = links.WifiName is { Length: > 0 } ? Glyph.Wifi : links.Wired is not null ? Glyph.Ethernet : links.WifiOn == false ? Glyph.WifiOff : Glyph.Offline;
        Text(netGlyph, _iconFont, Col(Ice.Cyan), net.Left + 12, net.Top + 12, net.Left + 44, net.Top + 44, DT_CENTER | DT_VCENTER);
        var (netTitle, netDetail) = links.NetworkTile;
        Text(netTitle, _titleFont, Col(Ice.Text), net.Left + 54, net.Top + 10, net.Right - 12, net.Top + 30, 0);
        Text(netDetail, _labelFont, Col(Ice.Dim), net.Left + 54, net.Top + 32, net.Right - 12, net.Top + 48, 0);
        var bt = NotchLayout.BluetoothTileRect;
        Text(Glyph.Bluetooth, _iconFont, links.BluetoothOn == false ? Col(Ice.Faint) : Col(Ice.Cyan), bt.Left + 12, bt.Top + 12, bt.Left + 44, bt.Top + 44, DT_CENTER | DT_VCENTER);
        var (btTitle, btDetail) = links.BluetoothTile;
        Text(btTitle, _titleFont, Col(Ice.Text), bt.Left + 54, bt.Top + 10, NotchLayout.BluetoothSwitch.Left - 8, bt.Top + 30, 0);
        Text(btDetail, _labelFont, Col(Ice.Dim), bt.Left + 54, bt.Top + 32, bt.Right - 12, bt.Top + 48, 0);
        if (links.BluetoothDevices.Count == 0)
        {
            Text(links.BluetoothOn == false ? "Turn Bluetooth on with the switch, or say \"turn on Bluetooth\"." : "No Bluetooth device connected.", _labelFont, Col(Ice.Faint), 24, 108, w - 24, 126, 0);
            return;
        }
        var first = links.BluetoothDevices[0];
        Text(Glyph.Headphone, _iconFont, Col(Ice.Dim), 40, 106, 62, 128, DT_CENTER | DT_VCENTER);
        Text(first, _font, Col(Ice.Text), 68, 107, w - 150, 127, 0);
        var more = links.BluetoothDevices.Count > 1 ? $"+{links.BluetoothDevices.Count - 1} more · Connected" : "Connected";
        Text(more, _labelFont, Col(Ice.Mint), w - 200, 110, w - 24, 126, DT_RIGHT);
    }

    /// <summary>A dashed rounded outline: the shelf's drop area.</summary>
    private unsafe void DashedBox(uint* px, int x0, int y0, int bw, int bh, int w, int h)
    {
        for (var y = y0 - 1; y < Math.Min(h, y0 + bh + 1); y++)
            for (var x = x0 - 1; x < Math.Min(w, x0 + bw + 1); x++)
            {
                var i = y * MaxW + x;
                if (x < 0 || y < 0 || _shape[i] < 255) continue;
                var d = RoundRectDistance(x + 0.5 - x0, y + 0.5 - y0, bw, bh, 12);
                if (Math.Abs(d) > 0.8 || (x + y) / 6 % 2 == 1) continue;
                px[i] = Pack(110, 118, 130, 255);
            }
    }

    private static (int R, int G, int B) KindColor(string kind) => kind.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "heic" => (110, 180, 240),
        "folder" => (240, 200, 92),
        "pdf" => (232, 96, 96),
        "mp4" or "mov" or "mkv" or "avi" => (190, 120, 240),
        "mp3" or "wav" or "flac" or "m4a" => (110, 210, 160),
        "zip" or "rar" or "7z" => (200, 170, 120),
        "cs" or "py" or "js" or "ts" or "json" or "html" or "css" or "md" => (150, 130, 240),
        _ => (150, 160, 172),
    };

    private void DisposeNotch()
    {
        if (_titleFont != IntPtr.Zero) DeleteObject(_titleFont);
        if (_bigFont != IntPtr.Zero) DeleteObject(_bigFont);
        if (_iconFont != IntPtr.Zero) DeleteObject(_iconFont);
    }
}
