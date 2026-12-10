using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.App.Guide;
using Jarvis.App.Tools;
using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;

using Jarvis.Core.Everyday;
using Jarvis.Core.Schedule;

namespace Jarvis.App;

/// <summary>
/// The island as a notch, like Nusa: Now playing (from Windows' media session) with the album art, progress,
/// controls and a volume slider; synced lyrics in the album's colours (opt-in: looked up on lrclib.net);
/// Today and Timers pages; and a shelf for files the owner drops on it, which JARVIS can then act on by voice.
/// </summary>
internal sealed partial class JarvisApp
{
    private MediaSession? _media;
    private readonly Shelf _shelf = new();
    private readonly Dictionary<string, ShelfItem> _shelfShown = new(StringComparer.OrdinalIgnoreCase);
    private Lyrics? _lyrics;
    private string _lyricsKey = "";
    private bool _lyricsOn;
    private int _volumeLevel = -1;
    private DateTime _volumeReadAt;

    private string NotchFile => Path.Combine(_paths.Data, "notch.json");

    /// <summary>Starts the notch: the media reader, and what the island reads and does.</summary>
    private void StartNotch()
    {
        if (_companion is null) return;
        try
        {
            if (File.Exists(NotchFile) && JsonNode.Parse(File.ReadAllText(NotchFile)) is JsonObject saved)
            {
                _lyricsOn = saved["lyrics"]?.GetValue<bool>() == true;
                _companion.Minimal = saved["minimal"]?.GetValue<bool>() == true;
                if (saved["size"] is JsonValue size && size.TryGetValue<int>(out var px)) _companion.Size = px; // "make yourself bigger" is kept
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
        }
        _media = new MediaSession(_log.Write);
        _companion.SetNotchSource(NotchSnapshot);
        _companion.NotchAction = OnNotchAction;
        _companion.FilesDropped = OnFilesDropped;
        _log.Write($"Notch ready: hover the island for Now playing, Today, Timers and the Shelf{(_lyricsOn ? "; lyrics on" : "")}.");
    }

    /// <summary>What the island shows, a few times a second (on the UI thread; cheap).</summary>
    private NotchData NotchSnapshot()
    {
        var now = DateTime.UtcNow;
        if (_media is not null) _media.Wanted = _mode != PerformanceMode.Gaming;
        var media = _media?.Current;
        var art = _media?.Art;
        if (media is not null && _lyricsOn) FetchLyricsFor(media);
        if (now - _volumeReadAt > TimeSpan.FromSeconds(2))
        {
            _volumeReadAt = now;
            var (ok, message) = _pc?.Sound.Volume("get", null) ?? (false, "");
            if (ok && System.Text.RegularExpressions.Regex.Match(message, @"(\d+)%") is { Success: true } m)
                _volumeLevel = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        var key = media is null ? "" : media.Title + "|" + media.Artist;
        var live = LiveLine();
        RefreshBluetoothDevices(now);
        return new NotchData(media, art?.Pixels, art?.Color, key == _lyricsKey ? _lyrics : null, _lyricsOn, Math.Max(0, _volumeLevel),
            TodayLines(), TimerLines(now), _shelf.Items.Select(ShelfShown).ToList(), TodayWeather(),
            _clips.Items.Take(NotchLayout.ClipRows).Select(c => c.Preview(60)).ToList(), NoteLinesForNotch(), live.Line, live.Urgent, live.Ring, _bluetoothDevices, _links);
    }

    private IReadOnlyList<CalendarEvent>? _todayEvents;
    private (int Count, string? From)? _todayMail;
    private string? _todayWeather;
    private DateTime _todayFetchedUtc = DateTime.MinValue;
    private int _todayFetching;

    private List<string> TodayLines()
    {
        var local = DateTime.Now;
        RefreshTodayIfStale();
        var routines = (_routines?.LaterToday(local) ?? []).Select(r => (local.Date.AddHours(r.Hour).AddMinutes(r.Minute), r.Label));
        var next = _timers.List().FirstOrDefault() is { } t ? TimerBook.Describe(t, DateTime.UtcNow) : null;
        var lines = TodayBoard.Lines(local, _todayEvents, routines, next, _todayMail?.Count, _todayMail?.From).ToList();
        return lines;
    }

    /// <summary>The weather for the Today page's left column ("48° cloudy"), when a place is set.</summary>
    private string? TodayWeather() => _todayWeather;

    /// <summary>Calendar, unread mail and weather, fetched in the background at most every ten minutes (never while gaming).</summary>
    private void RefreshTodayIfStale()
    {
        if (_mode == PerformanceMode.Gaming || DateTime.UtcNow - _todayFetchedUtc < TimeSpan.FromMinutes(10)) return;
        if (Interlocked.Exchange(ref _todayFetching, 1) == 1) return;
        _todayFetchedUtc = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                if (GoogleReady)
                {
                    _todayEvents = await CalendarEventsAsync(DateTime.Today, limit.Token).ConfigureAwait(false) ?? _todayEvents;
                    if (await UnreadMailAsync(1, limit.Token).ConfigureAwait(false) is { } mail)
                        _todayMail = (mail.Count, mail.Items.FirstOrDefault()?.From is { Length: > 0 } f ? MailSender(f) : null);
                }
                var (_, shortWeather) = await WeatherAsync(limit.Token).ConfigureAwait(false);
                _todayWeather = shortWeather ?? _todayWeather;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                _log.Write($"Notch Today: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _todayFetching, 0);
            }
        });
    }

    /// <summary>"Amazon <no-reply@amazon.com>" → "Amazon".</summary>
    private static string MailSender(string from)
    {
        var name = from.Split('<')[0].Trim().Trim('"');
        return name.Length > 0 ? name : from.Trim('<', '>');
    }

    private static bool DueToday(string days, DayOfWeek today) => days.ToLowerInvariant() switch
    {
        "every" or "daily" or "" => true,
        "weekdays" => today is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        "weekends" => today is DayOfWeek.Saturday or DayOfWeek.Sunday,
        var d => d.Contains(today.ToString().ToLowerInvariant()[..3], StringComparison.Ordinal),
    };

    private List<string> TimerLines(DateTime now)
    {
        var lines = _timers.List().Take(4).Select(t => TimerBook.Describe(t, now)).ToList();
        if (_watch.Used) lines.Insert(0, $"Stopwatch · {LapWatch.Show(_watch.Elapsed(now))}{(_watch.Running ? "" : " (stopped)")}{(_watch.Laps.Count > 0 ? $" · {_watch.Laps.Count} laps" : "")}");
        return lines.Take(4).ToList();
    }

    private IReadOnlyList<string>? _noteLines;
    private DateTime _noteLinesAt;

    /// <summary>The last lines of Notes, read from disk at most every five seconds.</summary>
    private IReadOnlyList<string> NoteLinesForNotch()
    {
        if (_noteLines is not null && DateTime.UtcNow - _noteLinesAt < TimeSpan.FromSeconds(5)) return _noteLines;
        _noteLinesAt = DateTime.UtcNow;
        try
        {
            _noteLines = _notes?.Lines(null).TakeLast(4).ToList() ?? [];
        }
        catch (IOException)
        {
            _noteLines ??= [];
        }
        return _noteLines;
    }

    private ShelfItem ShelfShown(string path)
    {
        if (_shelfShown.TryGetValue(path, out var known)) return known;
        string size, kind;
        try
        {
            if (Directory.Exists(path)) (size, kind) = ("Folder", "folder");
            else
            {
                var info = new FileInfo(path);
                size = Shelf.Size(info.Exists ? info.Length : 0);
                kind = info.Extension.TrimStart('.').ToLowerInvariant() is { Length: > 0 } ext ? ext : "file";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            (size, kind) = ("", "file");
        }
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return _shelfShown[path] = new ShelfItem(name.Length > 0 ? name : path, size, kind.Length > 4 ? kind[..4] : kind);
    }

    private void OnNotchAction(string action, int value)
    {
        switch (action)
        {
            case "media:playpause": _media?.PlayPause(); break;
            case "media:next": _media?.Next(); break;
            case "media:previous": _media?.Previous(); break;
            case "seek" when _media?.Current is { Length.Ticks: > 0 } m:
                _media.Seek(TimeSpan.FromTicks(m.Length.Ticks * Math.Clamp(value, 0, 1000) / 1000));
                break;
            case "volume":
                _pc?.Sound.Volume("set", Math.Clamp(value, 0, 100));
                _volumeLevel = Math.Clamp(value, 0, 100);
                _volumeReadAt = DateTime.UtcNow;
                break;
            case "shelf:clear":
                _shelf.Clear();
                _shelfShown.Clear();
                _log.Write("Shelf cleared.");
                break;
            case "lyrics:on":
                SetLyrics(true);
                break;
            case "clip:clear":
                _clips.Clear();
                break;
            case var clip when clip.StartsWith("clip:", StringComparison.Ordinal) && int.TryParse(clip[5..], out var row):
                if (_clips.Items.ElementAtOrDefault(row) is { } item && PutOnClipboard(item))
                    ShowCard(new IslandCard("Copied", item.Preview(), []), 4);
                break;
            case "notes:open":
                if (_notes is not null && File.Exists(_notes.PathOf(null))) Native.ShellExecuteW(IntPtr.Zero, "open", _notes.PathOf(null), null, null, 1);
                break;
            case "bt:toggle":
                ToggleBluetooth();
                break;
        }
    }

    /// <summary>The Connections page's switch: Bluetooth on or off through Windows' radio list, then a fresh read.</summary>
    private void ToggleBluetooth()
    {
        var turnOn = _links.BluetoothOn != true;
        _links = _links with { BluetoothOn = turnOn }; // the switch moves at once; the read below confirms it
        _ = Task.Run(() =>
        {
            try
            {
                var (ok, message) = QuickSettings.Radio(3, turnOn);
                _log.Write($"Bluetooth switch: {message}");
                if (!ok) _ = OnUi(() => { ShowCard(new IslandCard("Bluetooth", message, []), 5); return true; });
            }
            catch (Exception ex) { _log.Write($"Bluetooth switch: {ex.Message}"); }
            finally { _linksAt = DateTime.MinValue; }
        });
    }

    private void OnFilesDropped(IReadOnlyList<string> files)
    {
        var added = _shelf.Add(files);
        _log.Write($"Shelf: {added} new item(s) dropped ({string.Join(", ", files.Take(5).Select(f => Path.GetFileName(f.TrimEnd('\\'))))}).");
    }

    private void SetLyrics(bool on)
    {
        _lyricsOn = on;
        if (!on) { _lyrics = null; _lyricsKey = ""; }
        try
        {
            SaveNotch();
        }
        catch (IOException)
        {
        }
        _log.Write(on ? "Lyrics on: the song's title and artist are looked up on lrclib.net for synced lyrics." : "Lyrics off.");
    }

    private void SaveNotch()
    {
        try
        {
            var saved = new JsonObject { ["lyrics"] = _lyricsOn, ["minimal"] = _companion?.Minimal == true };
            if (_companion is not null && _companion.Size != _config.MiniHud.Size) saved["size"] = _companion.Size;
            File.WriteAllText(NotchFile, saved.ToJsonString());
        }
        catch (IOException)
        {
        }
    }

    private int _lyricsBusy;

    /// <summary>
    /// Synced lyrics for the track, from lrclib.net (only with lyrics on: it's the one online lookup the notch makes,
    /// and only the title, artist, album and length are sent). Once per track.
    /// </summary>
    private void FetchLyricsFor(NowPlaying media)
    {
        var key = media.Title + "|" + media.Artist;
        if (key == _lyricsKey || Interlocked.Exchange(ref _lyricsBusy, 1) == 1) return;
        _lyricsKey = key;
        _lyrics = null;
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await LookUpLyricsAsync(media).ConfigureAwait(false);
                if (_lyricsKey == key) _lyrics = found;
                _log.Write(found is null ? $"Lyrics: none found for \"{media.Title}\"." : $"Lyrics: {(found.Synced ? "synced" : "plain")} lyrics for \"{media.Title}\".");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                _log.Write($"Lyrics lookup failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _lyricsBusy, 0);
            }
        });
    }

    private async Task<Lyrics?> LookUpLyricsAsync(NowPlaying media)
    {
        static string Q(string s) => Uri.EscapeDataString(s);
        var title = System.Text.RegularExpressions.Regex.Replace(media.Title, @"\s*[\(\[](?:official|lyric|audio|video|music video|hd|4k)[^\)\]]*[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        var exact = $"https://lrclib.net/api/get?track_name={Q(title)}&artist_name={Q(media.Artist)}" +
                    (media.Album.Length > 0 ? $"&album_name={Q(media.Album)}" : "") +
                    (media.Length.TotalSeconds > 0 ? $"&duration={(int)Math.Round(media.Length.TotalSeconds)}" : "");
        using (var request = new HttpRequestMessage(HttpMethod.Get, exact))
        {
            request.Headers.UserAgent.ParseAdd("JARVIS-V3/1.0 (personal desktop assistant)");
            using var response = await _web.SendAsync(request).ConfigureAwait(false);
            if (response.IsSuccessStatusCode && JsonNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false)) is JsonObject hit
                && Lyrics.Parse(hit["syncedLyrics"]?.GetValue<string>(), hit["plainLyrics"]?.GetValue<string>()) is { } lyrics)
                return lyrics;
        }
        var search = $"https://lrclib.net/api/search?track_name={Q(title)}" + (media.Artist.Length > 0 ? $"&artist_name={Q(media.Artist)}" : "");
        using (var request = new HttpRequestMessage(HttpMethod.Get, search))
        {
            request.Headers.UserAgent.ParseAdd("JARVIS-V3/1.0 (personal desktop assistant)");
            using var response = await _web.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || JsonNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false)) is not JsonArray results) return null;
            var best = results.OfType<JsonObject>().FirstOrDefault(r => r["syncedLyrics"] is JsonValue) ?? results.OfType<JsonObject>().FirstOrDefault();
            return best is null ? null : Lyrics.Parse(best["syncedLyrics"]?.GetValue<string>(), best["plainLyrics"]?.GetValue<string>());
        }
    }

    // ------------------------------------------------------------ by voice

    private void RegisterNotchTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("now_playing", "Say what song or video is playing on the PC (any app) and show it in the notch.", [], Risk.Read,
            (_, _) => Task.FromResult(NowPlayingSay()), QuickAction: true));

        r.Add(new ToolSpec("notch_page", "Open the notch (the island) on a page: music, lyrics, today, timers or shelf.",
            [new ToolParam("page", "string", "Which page.", Choices: ["music", "lyrics", "today", "timers", "shelf"])], Risk.Read,
            async (a, _) =>
            {
                var page = NotchPages.Named(a.Text("page") ?? "") ?? NotchPage.Today;
                if (page is NotchPage.NowPlaying or NotchPage.Lyrics && _media?.Current is null)
                    return ToolResult.Fail("Nothing's playing right now.");
                if (page == NotchPage.Lyrics && !_lyricsOn) SetLyrics(true);
                await OnUi(() => { _companion?.ShowPage(page, 10); return true; }).ConfigureAwait(false);
                return ToolResult.Done($"Showing the {page} page.", page switch
                {
                    NotchPage.Shelf => _shelf.Items.Count == 0 ? "The shelf is empty. Drop files on me." : $"{_shelf.Items.Count} on the shelf.",
                    NotchPage.Timers => _timers.List().Count == 0 ? "No timers running." : "Your timers.",
                    _ => "There you go.",
                });
            }, QuickAction: true));

        r.Add(new ToolSpec("lyrics", "Turn synced lyrics on or off (they're looked up online, on lrclib.net), or show them.",
            [new ToolParam("action", "string", "What to do.", Choices: ["on", "off", "show"])], Risk.Change,
            async (a, _) =>
            {
                var action = a.Text("action") ?? "show";
                if (action == "off") { SetLyrics(false); return ToolResult.Done("Lyrics off.", "Lyrics off."); }
                if (!_lyricsOn) SetLyrics(true);
                if (_media?.Current is null) return ToolResult.Done("Lyrics on; nothing is playing yet.", "Lyrics are on. Play something.");
                await OnUi(() => { _companion?.ShowPage(NotchPage.Lyrics, 15); return true; }).ConfigureAwait(false);
                return ToolResult.Done("Showing the lyrics.", "Here are the lyrics.");
            }, QuickAction: true));

        r.Add(new ToolSpec("island_locate", "\"Where are you?\": bring the small bubble (the island) out of hiding or undercover, with a flash, and say he's here.",
            [], Risk.Change,
            async (_, _) =>
            {
                var hidden = await OnUi(() => _companion?.Locate() == true).ConfigureAwait(false);
                if (_companion is null) return ToolResult.Fail("The mini HUD is off (mini_hud.enabled).", "The mini HUD is off, sir. Turn it on in the HUD.");
                var line = FoundLine();
                await OnUi(() => { AskWhatYouWant(); (_listenAfterLine, _listenAfterSince) = (true, DateTime.UtcNow); return true; }).ConfigureAwait(false);
                _log.Write($"Island: asked where he is ({(hidden ? "he was hidden" : "he was in plain sight")}).");
                return ToolResult.Done(hidden ? "He was undercover; he's out now and showing." : "He was already showing; he flashed.", line);
            }, QuickAction: true));

        r.Add(new ToolSpec("island_move", "The small bubble (the island, \"yourself\") is covering something, or is still in the way after a move: move it off that spot (further each time it's said again) and keep it off there. Never moves any app window.",
            [], Risk.Change,
            async (_, ct) =>
            {
                var moving = await OnUi(() => { _islandCard = null; return _companion?.MoveAway(); }).ConfigureAwait(false);
                if (moving is null) return ToolResult.Fail("The mini HUD is off (mini_hud.enabled).", "The mini HUD is off, sir.");
                var said = await IslandOutcome(moving, ct).ConfigureAwait(false);
                return said is null ? ToolResult.Fail("He didn't get to move within 3 seconds (busy showing something or being dragged).", "I couldn't move just now. Say it again in a moment.")
                    : ToolResult.Done($"Island moved: {said}", said);
            }, QuickAction: true));

        r.Add(new ToolSpec("island_place", "Put the small bubble (the island, \"yourself\") in a place on the screen's edge and keep it there: top_left or top_right corner, " +
            "top, middle (top centre), left or right side, left_top / right_top (a side, up near the top: \"the right top side\"), left_bottom / right_bottom, " +
            "nudge_left / nudge_right (a little along the top), here (\"stay put\"), back (where it was before the last move), auto (\"find your own spot\"). Never moves any app window.",
            [new ToolParam("spot", "string", "Where.", Choices: IslandPlace.Args)], Risk.Change,
            async (a, ct) =>
            {
                if (IslandPlace.FromArg(a.Text("spot")) is not { } spot) return ToolResult.Fail("Say where: the top-left or top-right corner, the top, or the left or right side.");
                var placing = await OnUi(() => { _islandCard = null; return _companion?.Place(spot); }).ConfigureAwait(false);
                if (placing is null) return ToolResult.Fail("The mini HUD is off (mini_hud.enabled).", "The mini HUD is off, sir.");
                var said = await IslandOutcome(placing, ct).ConfigureAwait(false);
                if (said is null) return ToolResult.Fail("He didn't get to move within 3 seconds (busy showing something or being dragged).", "I couldn't move just now. Say it again in a moment.");
                var failed = said.StartsWith("I can't sit", StringComparison.Ordinal) || said.StartsWith("I haven't moved", StringComparison.Ordinal) || said.StartsWith("I'm floating", StringComparison.Ordinal)
                    || said.StartsWith("I'm hidden", StringComparison.Ordinal);
                return failed ? ToolResult.Fail(said) : ToolResult.Done($"Island at {IslandPlace.Name(spot)}: {said}", said);
            }, QuickAction: true));

        r.Add(new ToolSpec("island_undercover", "Tuck the small bubble (the island) into the screen's edge as a thin line for a while, out of the way.",
            [], Risk.Change,
            async (_, _) =>
            {
                await OnUi(() => { _companion?.GoUndercover(TimeSpan.FromMinutes(2)); _islandCard = null; return true; }).ConfigureAwait(false);
                return ToolResult.Done("Undercover for two minutes (a thin line in the edge; clicks go through it).", Located.Reply(LocatedAnswer.Hide));
            }, QuickAction: true));

        r.Add(new ToolSpec("island_size", "Make the small bubble (the island) bigger or smaller: 1 a step bigger, -1 a step smaller, 9 as big as he gets, -9 as small (\"tiny\"), 0 back to normal size.",
            [new ToolParam("step", "number", "1 bigger, -1 smaller, 9 biggest, -9 smallest, 0 normal.")], Risk.Change,
            async (a, _) =>
            {
                var step = (int)Math.Round(a.Number("step") ?? 1);
                var before = 0;
                var (size, minimal) = await OnUi(() =>
                {
                    if (_companion is null) return (0, false);
                    before = _companion.Size;
                    if (step > 0 && _companion.Minimal) _companion.Minimal = false;   // bigger: out of minimal first
                    _companion.Size = IslandSizes.Next(_companion.Size, step, _config.MiniHud.Size);
                    return (_companion.Size, _companion.Minimal);
                }).ConfigureAwait(false);
                if (size == 0) return ToolResult.Fail("The mini HUD is off (mini_hud.enabled).", "The mini HUD is off, sir.");
                SaveNotch();
                return ToolResult.Done($"Bubble size {size} (at 100% scaling, was {before}){(minimal ? ", minimal" : "")}.", IslandSizes.Say(before, size, step));
            }, QuickAction: true));

        r.Add(new ToolSpec("island_style", "Make the island (notch) a small minimal pill when idle, or back to normal.",
            [new ToolParam("minimal", "boolean", "True for the small pill, false for normal.")], Risk.Change,
            async (a, _) =>
            {
                var minimal = a.Values["minimal"]?.GetValue<bool>() == true;
                await OnUi(() => { if (_companion is not null) _companion.Minimal = minimal; return true; }).ConfigureAwait(false);
                SaveNotch();
                return ToolResult.Done(minimal ? "Island set to minimal." : "Island back to normal size.", minimal ? "Smaller it is." : "Back to normal.");
            }, QuickAction: true));

        r.Add(new ToolSpec("shelf", "The files Salem dropped on the island: list them, or clear the shelf. To act on them (move, open, send), use their paths with the other file tools.",
            [new ToolParam("action", "string", "What to do.", Choices: ["list", "clear"])], Risk.Change,
            async (a, _) =>
            {
                if (a.Text("action") == "clear")
                {
                    _shelf.Clear();
                    _shelfShown.Clear();
                    return ToolResult.Done("Shelf cleared.", "Shelf cleared.");
                }
                await OnUi(() => { _companion?.ShowPage(NotchPage.Shelf, 10); return true; }).ConfigureAwait(false);
                return _shelf.Items.Count == 0
                    ? ToolResult.Done("The shelf is empty.", "The shelf is empty. Drop files on me and tell me what to do with them.")
                    : ToolResult.Done("On the shelf:\n" + string.Join("\n", _shelf.Items.Select((p, i) => $"{i + 1}. {p}")),
                        $"{_shelf.Items.Count} on the shelf: {string.Join(", ", _shelf.Items.Take(3).Select(p => Path.GetFileName(p.TrimEnd('\\'))))}{(_shelf.Items.Count > 3 ? ", and more" : "")}.");
            }, QuickAction: true));
    }

    /// <summary>
    /// The model aimed a window tool at the small bubble itself (resize_window with app "island", 9 Dec): the island
    /// tool that means the same. Right half → the right side, smaller → a size smaller, minimize → tucked away.
    /// </summary>
    private async Task<ToolResult> IslandWindowAsync(string tool, string? value, CancellationToken ct)
    {
        static JsonObject Spot(PlaceSpot spot) => new() { ["spot"] = IslandPlace.Arg(spot) };
        var (name, args) = (tool, (value ?? "").Trim().ToLowerInvariant().Replace(' ', '_')) switch
        {
            ("resize_window", "smaller") => ("island_size", new JsonObject { ["step"] = -1 }),
            ("resize_window", "bigger") => ("island_size", new JsonObject { ["step"] = 1 }),
            ("resize_window", "left_half") or ("move_window", "left") => ("island_place", Spot(PlaceSpot.Left)),
            ("resize_window", "right_half") or ("move_window", "right") => ("island_place", Spot(PlaceSpot.Right)),
            ("resize_window", _) => ("island_place", Spot(PlaceSpot.Middle)),
            ("window_action", "minimize" or "close") => ("island_undercover", new JsonObject()),
            ("window_action", _) => ("island_locate", new JsonObject()),
            _ => ("island_move", new JsonObject()),
        };
        _log.Write($"{tool} was aimed at the small bubble itself: {name} {JsonText.Compact(args)} instead.");
        return await _pc!.Registry.InvokeAsync(name, args, ct).ConfigureAwait(false);
    }

    /// <summary>Waits (up to 3 seconds) for the island to make the move it was told to make; what he says, or null when he didn't get to it.</summary>
    private static async Task<string?> IslandOutcome(Task<string> move, CancellationToken ct)
    {
        try
        {
            return await move.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private ToolResult NowPlayingSay()
    {
        if (_media?.Current is not { } m)
        {
            // Windows Media Player and other plain players don't tell Windows what's playing: say which one is open.
            if (_pc?.PlayerWindow?.Invoke() is { } player)
                return ToolResult.Done($"Windows doesn't report a song or video, but this player is open: {player}.", $"{player.Split(':')[0]} is open: {player[(player.IndexOf(':') + 1)..].Trim()}.");
            return ToolResult.Fail("Nothing's playing right now.");
        }
        _ = OnUi(() => { _companion?.ShowPage(NotchPage.NowPlaying, 8); return true; });
        var by = m.Artist.Length > 0 ? $" by {m.Artist}" : "";
        var where = m.App.Length > 0 ? $", on {m.App}" : "";
        return ToolResult.Done($"Now playing: {m.Title}{by}{where} ({(m.Playing ? "playing" : "paused")}).",
            $"{m.Title}{by}{where}.{(m.Playing ? "" : " It's paused.")}");
    }

    /// <summary>For the model: what's on the shelf, so "move these to Project files" or "send these to ChatGPT" has the paths.</summary>
    private string? ShelfSituation() =>
        _shelf.Items.Count == 0 ? null
            : "Files Salem dropped on the island's shelf (\"these\", \"the shelf files\"): " + string.Join("; ", _shelf.Items.Select((p, i) => $"{i + 1}. {p}"));

    private IReadOnlyList<string> _bluetoothDevices = [];
    private LinkStatus _links = LinkStatus.Unknown;
    private DateTime _linksAt = DateTime.MinValue;
    private bool _linksBusy;
    private string? _linksLogged;

    /// <summary>Asks Windows for Wi-Fi, Bluetooth on or off, and the connected Bluetooth devices: in the background, at most every 20 seconds.</summary>
    private void RefreshBluetoothDevices(DateTime now)
    {
        if (_linksBusy || now - _linksAt < TimeSpan.FromSeconds(_links.Loaded ? 15 : 3)) return;
        _linksBusy = true;
        _linksAt = now;
        _ = Task.Run(async () =>
        {
            try
            {
                var links = await ConnectionsReader.ReadAsync(CancellationToken.None, _log.Write).ConfigureAwait(false);
                var line = $"{links.NetworkTile.Title} ({links.NetworkTile.Detail}); {links.BluetoothTile.Detail}"
                    + (links.BluetoothDevices.Count > 0 ? ": " + string.Join(", ", links.BluetoothDevices) : "");
                if (line != _linksLogged) _log.Write($"Connections: {line}.");
                _linksLogged = line;
                _links = links;
                _bluetoothDevices = links.BluetoothDevices;
            }
            catch (Exception ex)
            {
                // Never silent: anything that goes wrong here is logged, and the next try comes in a few seconds.
                _log.Write($"Connections: couldn't read ({ex.GetType().Name}: {ex.Message}).");
            }
            finally { _linksBusy = false; }
        });
    }
}
