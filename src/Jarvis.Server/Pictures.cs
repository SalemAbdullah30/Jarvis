using System.Diagnostics;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <param name="ForPhone">For the phone that asked, or for the app when he sent them there: by number, fetched one by one by a paired phone.</param>
internal sealed record Shown(string Say, string? Problem, IReadOnlyList<KeptPicture> ForPhone, bool Private = false);

/// <summary>
/// "Take a photo of my desk and show it to me on the TV": takes it from the right device and puts it where he wants it, and says it's there only when it is.
/// A moving picture goes on until he closes it, says stop, or the time is up. Pictures are in memory only (<see cref="PictureShelf"/>).
/// </summary>
internal sealed class Pictures(ServerVisionSettings settings, Sight sight, DesktopLink desktop) : IDisposable
{
    private static readonly TimeSpan LiveFor = TimeSpan.FromMinutes(10);
    private readonly PictureShelf _shelf = new();
    private CancellationTokenSource? _live;
    private Timer? _clock;

    public PictureShelf Shelf => _shelf;
    /// <summary>The computer his words are for: a screenshot is of that one. Shown is always on this server's screen, the one on the TV.</summary>
    public DesktopLink Screen { get => _screen ?? desktop; set => _screen = value; }
    private DesktopLink? _screen;
    /// <summary>The cameras in the moving picture on the TV now.</summary>
    public IReadOnlyList<string> LiveRoles { get; private set; } = [];

    public bool Recent(DateTime now) => _shelf.Last(now).Count > 0;

    /// <param name="phone">He asked from his phone.</param>
    /// <param name="phoneShows">That app has said it can show pictures.</param>
    public async Task<Shown> DoAsync(PictureOrder order, string request, bool phone, bool phoneShows, DateTime now, CancellationToken ct)
    {
        _clock ??= new Timer(_ => _shelf.Tidy(DateTime.Now), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        if (order.Verb == PictureVerb.Close) return await CloseAsync(ct).ConfigureAwait(false);
        if (order.Source == PictureSource.Camera && !settings.Enabled) return new("My cameras are turned off in the settings, sir.", "vision off", []);
        var toPhone = order.To == PicturePlace.Phone || order.To is null && phone;
        // Said before anything is taken: a picture nobody can look at isn't shown.
        var note = "";
        if (toPhone && !phoneShows)
        {
            if (order.To == PicturePlace.Phone) note = "The app on your phone can't show pictures yet, so ";
            toPhone = false;
        }

        if (order.Live && !toPhone) return await LiveAsync(order, note, now, ct).ConfigureAwait(false);

        var (taken, problems, told, hidden) = await TakeAsync(order, request, now, ct).ConfigureAwait(false);
        if (taken.Count == 0) return new($"I can't show you that: {string.Join(", and ", problems)}.", "picture", []);
        var what = What(taken);
        var but = problems.Count > 0 ? $" But {string.Join(", and ", problems)}." : "";
        var say = told.Length > 0 ? " " + told : "";
        if (order.Verb == PictureVerb.Take)
        {
            // "Take a screenshot" has always meant a file in his Pictures; "show me that screenshot" now works as well.
            var saved = await Screen.DoAsync(new(DesktopKind.Screenshot), ct).ConfigureAwait(false);
            return new(saved.Ok ? saved.Say : $"I have the screenshot, but it wasn't saved: {saved.Say}", saved.Ok ? null : "not saved", [], hidden);
        }
        if (toPhone) return new($"Here's {what}.{but}{say}", null, taken, hidden);
        StopLive();
        var shown = await desktop.ShowPicturesAsync([.. taken.Select(t => (t.Caption, t.Jpeg))], false, false, ct).ConfigureAwait(false);
        if (shown is { } wrong) return new($"I have {what}, but I couldn't put {(taken.Count > 1 ? "them" : "it")} on the TV: {wrong}.{say}", "not shown", [], hidden);
        Log.Write($"Pictures: {taken.Count} on the TV ({string.Join(", ", taken.Select(t => t.Source))}); checked that the window is in front. Not written anywhere.");
        return new($"{(note.Length > 0 ? note + $"here's {what}, " : $"Here's {what}, ")}on the TV.{but}{say}", null, [], hidden);
    }

    private static string What(IReadOnlyList<KeptPicture> all) => string.Join(" and ", all.Select(p => p.Source switch { CameraRole.User => "you", CameraRole.Desk => "your desk", _ => "the screenshot" }));

    private async Task<(IReadOnlyList<KeptPicture> Taken, List<string> Problems, string Told, bool Private)> TakeAsync(PictureOrder order, string request, DateTime now, CancellationToken ct)
    {
        var problems = new List<string>();
        if (order.Source == PictureSource.Last) return _shelf.Last(now) is { Count: > 0 } kept ? (kept, problems, "", false) : ([], ["there's no picture from the last minutes"], "", false);
        var at = now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        if (order.Source == PictureSource.Screen)
        {
            // Not of his own pictures lying over what he wants to see.
            await CloseAsync(ct).ConfigureAwait(false);
            var (jpeg, problem) = await Screen.CaptureAsync(ct).ConfigureAwait(false);
            if (jpeg is null) return ([], [problem ?? "the screenshot failed"], "", false);
            var said = order.Tell ? (await sight.ShowAsync(new(LookKind.Look, null, null, request), null, jpeg, now, ct).ConfigureAwait(false)).Seen : null;
            return (_shelf.Add([("screen", $"Screen, {at}", jpeg)], now), problems, said?.Say ?? "", true);
        }
        var got = new List<(string, string, byte[])>();
        var told = new List<string>();
        var hidden = false;
        foreach (var camera in Cameras(order, now, problems))
        {
            byte[]? jpeg;
            if (order.Tell)
            {
                (var seen, jpeg) = await sight.ShowAsync(new(camera.Role == CameraRole.User ? LookKind.SeeMe : LookKind.Look, camera.Role, null, "what do you see"), camera.Id, null, now, ct).ConfigureAwait(false);
                if (jpeg is not null) told.Add(seen.Say); else problems.Add(seen.Say.TrimEnd('.'));
                hidden |= seen.Private;
            }
            else
            {
                var shot = await sight.Book.TakeAsync(camera, true, ct).ConfigureAwait(false);
                jpeg = shot.Jpeg;
                if (jpeg is null) problems.Add(shot.Problem ?? $"{camera.Said} gave no picture");
                else sight.Book.Used(camera, now);
            }
            if (jpeg is not null) got.Add((camera.Role, $"{camera.Name} camera, {at}", jpeg));
        }
        return (_shelf.Add(got, now), problems, string.Join(" ", told), hidden);
    }

    private List<CameraInfo> Cameras(PictureOrder order, DateTime now, List<string> problems)
    {
        var chosen = new List<CameraInfo>();
        if (order.Roles.Count == 0)
        {
            if ((sight.Book.Current(now) ?? sight.Book.For(CameraRole.User, null, now)) is { } current) chosen.Add(current); else problems.Add("no camera is set up");
        }
        foreach (var role in order.Roles)
            if (sight.Book.For(role, null, now) is { } c) chosen.Add(c); else problems.Add($"there's no {role} camera");
        foreach (var off in chosen.Where(c => !c.Connected)) problems.Add(off.Problem!);
        return [.. chosen.Where(c => c.Connected)];
    }

    // ------------------------------------------------------------ moving

    private async Task<(List<(string, byte[])> Frames, string? Problem)> FramesAsync(IReadOnlyList<CameraInfo> cameras, CancellationToken ct)
    {
        var shots = await Task.WhenAll(cameras.Select(c => sight.Book.TakeAsync(c, false, ct))).ConfigureAwait(false); // two cameras, two USB devices
        for (var i = 0; i < shots.Length; i++) if (shots[i].Jpeg is null) return ([], shots[i].Problem ?? $"{cameras[i].Said} gave no picture");
        return ([.. shots.Select((s, i) => ($"{cameras[i].Name} camera", s.Jpeg!))], null);
    }

    private async Task<Shown> LiveAsync(PictureOrder order, string note, DateTime now, CancellationToken ct)
    {
        StopLive();
        var problems = new List<string>();
        var cameras = Cameras(order, now, problems);
        if (cameras.Count == 0) return new($"I can't show you that: {string.Join(", and ", problems)}.", "camera", []);
        var (frames, problem) = await FramesAsync(cameras, ct).ConfigureAwait(false);
        problem ??= await desktop.ShowPicturesAsync(frames, true, false, ct).ConfigureAwait(false);
        if (problem is not null) return new($"I can't show you that: {problem}.", "not shown", []);
        var stop = new CancellationTokenSource(LiveFor);
        (_live, LiveRoles) = (stop, [.. cameras.Select(c => c.Role)]);
        _ = Task.Run(() => KeepGoingAsync(cameras, stop), CancellationToken.None);
        Log.Write($"Pictures: live from {string.Join(" and ", cameras.Select(c => c.Id))} on the TV, for {LiveFor.TotalMinutes:0} minutes at most. Nothing is recorded.");
        var which = cameras.Count > 1 ? "both cameras are" : $"{cameras[0].Said} is";
        return new($"{(note.Length > 0 ? note + which : VisionTalk.Capital(which))} live on the TV.{(problems.Count > 0 ? $" But {string.Join(", and ", problems)}." : "")}", null, []);
    }

    private async Task KeepGoingAsync(IReadOnlyList<CameraInfo> cameras, CancellationTokenSource stop)
    {
        var (count, clock, why) = (0, Stopwatch.StartNew(), "the time is up");
        var closing = true;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var next = Task.Delay(150, stop.Token); // a few a second is enough to follow, and leaves the machine free
                var (frames, problem) = await FramesAsync(cameras, stop.Token).ConfigureAwait(false);
                if (problem is not null) { why = problem; break; }
                if (await desktop.ShowPicturesAsync(frames, true, true, stop.Token).ConfigureAwait(false) is { } off) { (why, closing) = (off, off != "closed"); break; }
                count++;
                await next.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { why = $"{ex.GetType().Name}: {ex.Message}"; }
        if (Interlocked.CompareExchange(ref _live, null, stop) != stop) why = "he stopped it"; // whoever stopped it looks after the window
        else
        {
            LiveRoles = [];
            if (closing) await desktop.ClosePicturesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        Log.Write($"Pictures: live ended ({why}); {count} frames in {clock.Elapsed.TotalSeconds:0} s.");
        stop.Dispose();
    }

    private bool StopLive()
    {
        LiveRoles = [];
        if (Interlocked.Exchange(ref _live, null) is not { } running) return false;
        try { running.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }

    /// <summary>For his stop as well: the cameras are let go at once.</summary>
    public async Task<Shown> CloseAsync(CancellationToken ct)
    {
        var live = StopLive();
        var closed = await desktop.ClosePicturesAsync(ct).ConfigureAwait(false);
        return closed is null ? new("I can't reach the TV's desktop to close them.", "desktop", []) : new(closed == true || live ? "Closed." : "There are no pictures open.", null, []);
    }

    public void Dispose() { StopLive(); _clock?.Dispose(); }
}
