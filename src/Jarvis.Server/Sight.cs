using System.Diagnostics;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <param name="Camera">Where it was seen; null when nothing was looked at.</param>
internal sealed record Seen(string Say, string? Problem, LookOrder? Order = null, CameraInfo? Camera = null, bool Private = false);

/// <summary>
/// Looking, when he asks: a new picture for every question, one question to the vision model on this machine, and an answer from that picture alone. What was seen
/// before is kept apart: the words in <see cref="VisualMemory"/>, told only when he asks about before and always with the time; the last picture of each camera in
/// memory only, for ten minutes, for "what changed?". No picture is written to disk. The vision model (<see cref="VisionProcess"/>) is loaded when needed and leaves
/// after a short while.
/// </summary>
internal sealed class Sight : IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(3);

    /// <summary>The last look through one camera.</summary>
    /// <param name="Claims">What was in it, each checkable by itself: "giving a thumbs-up", "juice box".</param>
    private sealed record Look(LookOrder Order, CameraInfo Camera, string Said, IReadOnlyList<string> Claims, byte[]? Jpeg, DateTime At);

    private readonly ServerVisionSettings _settings;
    private readonly VisionProcess _eyes;
    private readonly CameraBook _book;
    private readonly VisualMemory _memory;
    private readonly Dictionary<string, Look> _looks = [];
    private readonly Timer _tidy;
    private Look? _last;
    private bool _elsewhere = true; // he has moved on from the last look
    private bool _talkedSince; // something was said since, so "it" may be something else

    public Sight(ServerVisionSettings settings, VisionProcess eyes, CameraBook book, VisualMemory memory)
    {
        (_settings, _eyes, _book, _memory) = (settings, eyes, book, memory);
        _tidy = new Timer(_ => Drop(DateTime.Now), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public CameraBook Book => _book;
    public VisualMemory Memory => _memory;
    public bool Looking { get; private set; }
    /// <summary>A check after an update: answered, not remembered.</summary>
    public bool Trial { get; set; }

    private bool Lately(DateTime now) => !_elsewhere && _last is { } l && now - l.At < CameraBook.Remembered;

    /// <summary>Null: not about a camera.</summary>
    public async Task<Seen?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        var orders = VisionTalk.ParseAll(request, Lately(now));
        if (orders.Count == 0) return null;
        return await DoAsync(orders, Lately(now) ? "words, after a look" : "words", now, ct).ConfigureAwait(false);
    }

    /// <summary>What no rule is sure of ("is this tie straight?"): judged, before the desktop or the conversation gets it. Null: not for the cameras.</summary>
    public async Task<Seen?> MaybeAsync(string request, DateTime now, CancellationToken ct)
    {
        if (!_settings.Enabled) return null;
        if (_last is { } l && !_elsewhere && !_talkedSince && now - l.At <= Fresh && VisionTalk.FollowsUp(request))
            return await DoAsync([new LookOrder(LookKind.Look, null, null, request.Trim())], "follow-up", now, ct, l).ConfigureAwait(false);
        if (!VisionTalk.MaybeVisual(request)) return null;
        var clock = Stopwatch.StartNew();
        var yes = await _eyes.JudgeAsync(request, ct).ConfigureAwait(false);
        Log.Write($"Intent: might need the cameras; judged {(yes is null ? "not (can't be judged now)" : yes == true ? "yes" : "no")} in {clock.ElapsedMilliseconds} ms.");
        return yes == true ? await LookFor(request, "judged", now, ct).ConfigureAwait(false) : null;
    }

    /// <summary>The language model described something as seen. It can't see: looked at now instead, when he can have meant that. Null: he can't.</summary>
    public async Task<Seen?> InsteadAsync(string request, DateTime now, CancellationToken ct) =>
        _settings.Enabled && (Lately(now) || VisionTalk.MaybeVisual(request)) ? await LookFor(request, "the language model claimed to see", now, ct).ConfigureAwait(false) : null;

    private Task<Seen> LookFor(string request, string why, DateTime now, CancellationToken ct)
    {
        var role = VisionTalk.RoleIn(request);
        return DoAsync([new LookOrder(role == CameraRole.User ? LookKind.AboutMe : LookKind.Look, role, null, request.Trim())], why, now, ct);
    }

    /// <summary>For the conversation, when he leans on what was seen ("how much does it cost?"): a dated fact, not part of what was said.</summary>
    public string? Note(string request, DateTime now) =>
        Lately(now) && _last is { Said.Length: > 0 } l && VisionTalk.PointsBack(request) && !LongTermMemory.HasSecret(l.Said)
            ? $"Seen through a camera {VisualMemory.Clock(l.At, now)}, not now: {(l.Said.Length > 300 ? l.Said[..300] : l.Said)} You have no eyes in this conversation: never say what you see now." : null;

    /// <summary>He asked for something else.</summary>
    /// <param name="talk">Only talk: "what about now?" still means the cameras, "what colour is it?" may not.</param>
    public void Elsewhere(bool talk) { _talkedSince = true; if (!talk) _elsewhere = true; }

    public void Forget(DateTime? day) { _memory.Forget(day); lock (_looks) _looks.Clear(); _last = null; }

    private void Drop(DateTime now) { lock (_looks) foreach (var old in _looks.Where(x => now - x.Value.At >= CameraBook.Remembered).Select(x => x.Key).ToList()) _looks.Remove(old); if (_last is { } l && now - l.At >= CameraBook.Remembered) _last = null; }

    private async Task<Seen> DoAsync(IReadOnlyList<LookOrder> orders, string why, DateTime now, CancellationToken ct, Look? about = null)
    {
        if (!_settings.Enabled) return new("My cameras are turned off in the settings, sir.", "vision off");
        Log.Write($"Intent: cameras by {why}: {string.Join(" + ", orders.Select(o => $"{o.Kind}({(o.Other ? "other camera" : o.Role ?? "no camera named")}{(o.Claim is null ? "" : ", a claim")})"))}.");
        var all = new List<Seen>();
        foreach (var order in orders)
        {
            ct.ThrowIfCancellationRequested();
            var seen = order.Kind switch
            {
                LookKind.Status => new Seen(VisionTalk.Report(_book.All()), null),
                LookKind.Switch => Switch(order, now),
                LookKind.Past => new Seen(_memory.Tell(order.Question, order.Role, now), null),
                LookKind.Again => await AgainAsync(order, now, ct).ConfigureAwait(false),
                LookKind.Changed or LookKind.Still => await CompareAsync(order, now, ct).ConfigureAwait(false),
                _ => await LookAsync(order, Where(order, now, about), now, ct, about).ConfigureAwait(false),
            };
            all.Add(seen);
            (_elsewhere, _talkedSince) = (false, false);
        }
        if (all.Count == 1) return all[0];
        return new(string.Join(" ", all.Select(s => s.Say)), all.Select(s => s.Problem).FirstOrDefault(p => p is not null), all[^1].Order, all[^1].Camera, all.Any(s => s.Private));
    }

    /// <summary>For the app: one named camera, or a picture from the phone itself. The picture goes back with the answer, so he sees what was looked at.</summary>
    public async Task<(Seen Seen, byte[]? Jpeg)> ShowAsync(LookOrder order, string? cameraId, byte[]? own, DateTime now, CancellationToken ct)
    {
        CameraInfo? camera = null;
        if (own is null && (camera = _book.All().FirstOrDefault(c => c.Id == cameraId)) is null) return (new("That camera isn't set up.", "camera"), null);
        Looking = true;
        try
        {
            var (jpeg, log) = (own, "a picture from the phone");
            if (camera is not null)
            {
                (var shot, log) = await TakeAsync(camera, order.Kind == LookKind.Read, ct).ConfigureAwait(false);
                if (shot.Jpeg is null) return (new($"I can't look: {shot.Problem ?? $"{camera.Said} gave no picture"}.", "camera", null, camera), null);
                jpeg = shot.Jpeg;
            }
            var clock = Stopwatch.StartNew();
            var (told, trouble) = await AskAsync(order, jpeg!, null, ct).ConfigureAwait(false);
            Log.Write($"Looked ({order.Kind}, for the app): {log}, model {clock.Elapsed.TotalSeconds:0.0} s. The picture isn't written anywhere.");
            if (trouble is not null) return (new($"I have the picture, but I can't look at it: {trouble}", "vision model", null, camera), jpeg);
            var secret = order.Kind == LookKind.Read || told is not null && LongTermMemory.HasSecret(told);
            if (camera is not null)
            {
                // "What colour is it?" said to him afterwards looks through the same camera again; a photo from the phone can't be looked at twice.
                Keep(order, camera, told ?? "", told is null || secret ? [] : await ClaimsAsync(jpeg!, false, told, ct).ConfigureAwait(false), jpeg!, now, secret);
                (_elsewhere, _talkedSince) = (false, false);
            }
            var none = camera is not null ? VisionTalk.NothingSeen(order.Kind, [camera]) : order.Kind == LookKind.Read ? "I can't make out any text in this picture." : "I don't see that in this picture.";
            return (new(told ?? none, null, order, camera, Private: secret), jpeg);
        }
        finally { Looking = false; }
    }

    private Seen Switch(LookOrder order, DateTime now)
    {
        var current = _book.Current(now) ?? _book.For(CameraRole.User, null, now);
        var to = order.Role is { } role ? _book.For(role, order.OnPc, now)
            : order.OnPc is { } pc ? _book.For(current?.Role ?? CameraRole.User, pc, now) ?? _book.For(CameraRole.Desk, pc, now)
            : _book.Next(current);
        if (to is null) return new(order.OnPc == true ? "Your PC has no camera linked to me." : "There's no other camera connected to switch to.", "camera");
        if (to.Problem is { } off) return new($"I can't switch: {off}.", "camera");
        _book.Choose(to, now);
        return new($"Using {to.Said} now.", null);
    }

    /// <summary>"Look again": the last question once more, with a new picture. Nothing looked at lately: a look around.</summary>
    private Task<Seen> AgainAsync(LookOrder order, DateTime now, CancellationToken ct)
    {
        if (_last is not { } l || now - l.At > CameraBook.Remembered) return LookAsync(order with { Kind = LookKind.Look }, Where(order with { Kind = LookKind.Look }, now), now, ct);
        var elsewhere = order.Role is not null && order.Role != l.Camera.Role || order.Other || _book.Current(now) is { } c && c.Id != l.Camera.Id;
        // Through another camera, "you" and "your desk" don't go along: then it's a look around there.
        if (!elsewhere) return LookAsync(l.Order, [l.Camera], now, ct);
        var there = order.Role is { } role ? _book.For(role, order.OnPc, now) : order.Other ? _book.Next(_book.Current(now)) : _book.Current(now);
        return LookAsync(order with { Kind = there?.Role == CameraRole.User ? LookKind.SeeMe : LookKind.Look, Question = "what do you see" }, [there], now, ct);
    }

    /// <summary>The cameras to try. One he named, or that the question is about, is the only one.</summary>
    private List<CameraInfo?> Where(LookOrder order, DateTime now, Look? about = null)
    {
        if (about is not null) return [about.Camera];
        if (order.Role is { } named) return [_book.For(named, order.OnPc, now)];
        if (order.Other) return [_book.Next(_book.Current(now) ?? _book.For(CameraRole.User, null, now))];
        // "What do you see now?" goes on where he is; what he holds or shows may be before either camera.
        var current = order.OnPc is not null ? null : order.Kind == LookKind.Look ? _book.Current(now) : _book.Chosen(now);
        var deskFirst = order.Kind == LookKind.Read || order.Kind == LookKind.Look && order.Question.Contains("this", StringComparison.OrdinalIgnoreCase);
        var first = current ?? _book.For(deskFirst ? CameraRole.Desk : CameraRole.User, order.OnPc, now);
        var second = _book.For((first?.Role ?? CameraRole.User) == CameraRole.User ? CameraRole.Desk : CameraRole.User, order.OnPc, now);
        // For a look around, the second only stands in for a first that's missing.
        return order.Kind == LookKind.Look && first is { Connected: true } ? [first] : [first, second];
    }

    private static string Fill(string s) => Jarvis.Core.Config.Owner.Fill(s);

    /// <summary>What he hears about this picture; both null when what he asked about isn't in it.</summary>
    private async Task<(string? Told, string? Trouble)> AskAsync(LookOrder order, byte[] jpeg, IReadOnlyList<string>? there, CancellationToken ct)
    {
        if (order.Kind == LookKind.Look && VisionTalk.Wanted(order.Question) is { } wanted && await CheckAsync([wanted], jpeg, ct).ConfigureAwait(false) is { No.Count: 1 }) return ($"No, I don't see {VisionChat.A(wanted)} there.", null);
        var (text, trouble) = await _eyes.AskAsync(Fill(VisionTalk.Ask(order, there)), jpeg, order.Kind == LookKind.Read ? 400 : 120, ct).ConfigureAwait(false);
        if (text is null) return (null, trouble);
        if (order.Kind == LookKind.Holding) return (VisionChat.Held(text), null);
        if (order.Kind == LookKind.Look && VisionTalk.Lost(text) && await _eyes.AskAsync(VisionTalk.Describe, jpeg, 120, ct).ConfigureAwait(false) is { Text: { } plain }) text = plain;
        if (!VisionTalk.AboutPerson(order.Kind)) return (VisionTalk.Empty(text) ? null : order.Kind == LookKind.Read ? text : VisionChat.Spoken(text), null);
        var parts = VisionChat.Parts(text);
        if (parts.Count == 0) return (null, null);
        if (VisionChat.OnlyPart(parts) is { } only) return (only, null);
        (text, trouble) = await _eyes.AskAsync(Fill(VisionTalk.AskAboutHim(order)), jpeg, 100, ct).ConfigureAwait(false);
        if (text is null) return (null, trouble);
        return ((order.Kind == LookKind.SeeMe ? "Yes, I can see you. " : "") + VisionChat.Spoken(text), null);
    }

    /// <summary>What's in a picture, as claims that can each be checked in another one. A fraction of a second: the model has looked at it already.</summary>
    private async Task<IReadOnlyList<string>> ClaimsAsync(byte[] jpeg, bool person, string? told, CancellationToken ct)
    {
        var (list, _) = await _eyes.AskAsync(VisionTalk.Inventory, jpeg, 60, ct).ConfigureAwait(false);
        var things = VisionChat.Things(list ?? "").ToList();
        if (told is null && person)
        {
            var (who, _) = await _eyes.AskAsync(VisionTalk.WhoIsThere, jpeg, 40, ct).ConfigureAwait(false);
            if (VisionChat.Parts(who ?? "").Any(p => p is "face" or "body")) (told, _) = await _eyes.AskAsync(VisionTalk.AskAboutHim(new(LookKind.SeeMe, null, null, "")), jpeg, 100, ct).ConfigureAwait(false);
        }
        return [.. VisionChat.Doings(told ?? "").Concat(things).Distinct()];
    }

    /// <summary>Which of these hold in this picture: each asked by itself, yes or no.</summary>
    private async Task<(List<string> Yes, List<string> No)> CheckAsync(IEnumerable<string> claims, byte[] jpeg, CancellationToken ct)
    {
        List<string> yes = [], no = [];
        foreach (var c in claims.Take(10))
        {
            var (text, _) = await _eyes.AskAsync(VisionChat.Check(c), jpeg, 5, ct).ConfigureAwait(false);
            if (text is not null) (VisionChat.Yes(text) ? yes : no).Add(c);
        }
        return (yes, no);
    }

    /// <summary>One new picture, and what the log needs to show that it's new.</summary>
    private async Task<(CameraShot Shot, string Log)> TakeAsync(CameraInfo camera, bool fine, CancellationToken ct)
    {
        _ = Task.Run(() => _eyes.EnsureReadyAsync(CancellationToken.None), CancellationToken.None); // while the camera starts
        var (asked, clock) = (DateTime.UtcNow, Stopwatch.StartNew());
        var shot = await _book.TakeAsync(camera, fine, ct).ConfigureAwait(false);
        if (shot.Jpeg is null) return (shot, "");
        var taken = shot.Taken ?? DateTime.UtcNow;
        return (shot, $"camera {camera.Id}, asked {asked.ToLocalTime():HH:mm:ss.fff}, frame taken {taken.ToLocalTime():HH:mm:ss.fff} ({(taken - asked).TotalMilliseconds:0} ms after asking, {(DateTime.UtcNow - taken).TotalMilliseconds:0} ms old when looked at), {shot.Detail}, picture {clock.Elapsed.TotalSeconds:0.0} s");
    }

    private void Keep(LookOrder order, CameraInfo camera, string said, IReadOnlyList<string> claims, byte[] jpeg, DateTime now, bool secret)
    {
        var look = new Look(order, camera, secret ? "" : said, claims, jpeg, now);
        lock (_looks) _looks[camera.Id] = look;
        _last = look;
        _book.Used(camera, now);
        if (!Trial && !secret && claims.Count > 0) _memory.Add(new(now, camera.Role, camera.Said, said)); // nothing found is nothing to remember
    }

    private (List<CameraInfo> There, Seen? Cant) Available(LookOrder order, List<CameraInfo?> places)
    {
        var there = places.OfType<CameraInfo>().DistinctBy(c => c.Id).ToList();
        if (there.Count == 0) return ([], new(order.OnPc == true ? "I can't look: your PC has no camera linked to me." : order.Other ? "There's no other camera connected to switch to." : "I can't look: that camera isn't set up.", "camera"));
        // The one kept from before may have been unplugged since.
        there = [.. there.Select(c => _book.All().FirstOrDefault(x => x.Id == c.Id) ?? c with { Problem = $"{c.Said} isn't connected" })];
        return (there, there.All(c => !c.Connected) ? new($"I can't look: {string.Join(", and ", there.Select(c => c.Problem))}.", "camera") : null);
    }

    private static string Through(CameraInfo camera) => camera.Place.Length > 0 ? "Through your PC's camera: " : "";

    private async Task<Seen> LookAsync(LookOrder order, List<CameraInfo?> places, DateTime now, CancellationToken ct, Look? about = null)
    {
        var (there, cant) = Available(order, places);
        if (cant is not null) return cant;
        Looking = true;
        try
        {
            var looked = new List<(CameraInfo Camera, byte[] Jpeg)>();
            var problems = new List<string>();
            foreach (var camera in there.Where(c => c.Connected))
            {
                var (shot, log) = await TakeAsync(camera, order.Kind == LookKind.Read, ct).ConfigureAwait(false);
                if (shot.Jpeg is not { } jpeg) { problems.Add(shot.Problem ?? $"{camera.Said} gave no picture"); continue; }
                var clock = Stopwatch.StartNew();
                // "What colour is it?": what "it" can be is only what's in this picture too.
                var still = about is null ? null : (await CheckAsync(about.Claims, jpeg, ct).ConfigureAwait(false)).Yes;
                var (told, trouble) = await AskAsync(order.Role is null ? order with { Role = camera.Role } : order, jpeg, still, ct).ConfigureAwait(false);
                Log.Write($"Looked ({order.Kind}): {log}, model {clock.Elapsed.TotalSeconds:0.0} s{(told is null ? ", nothing found" : "")}. The picture isn't written anywhere.");
                if (trouble is not null) return new($"I have the picture, but I can't look at it: {trouble}", "vision model");
                looked.Add((camera, jpeg));
                if (told is null) continue;
                var secret = order.Kind == LookKind.Read || LongTermMemory.HasSecret(told);
                Keep(order, camera, told, await ClaimsAsync(jpeg, false, order.Kind == LookKind.Read ? null : told, ct).ConfigureAwait(false), jpeg, now, secret);
                return new(Through(camera) + told, null, order, camera, Private: secret);
            }
            if (looked.Count == 0) return new($"I can't look: {string.Join(", and ", problems)}.", "camera");
            var nothing = VisionTalk.NothingSeen(order.Kind, [.. looked.Select(l => l.Camera)]);
            // From the last camera back to the first, so that the first is where he is.
            foreach (var (camera, jpeg) in looked.AsEnumerable().Reverse()) Keep(order, camera, nothing, [], jpeg, now, camera.Id != looked[0].Camera.Id);
            return new(nothing, null, order, looked[0].Camera);
        }
        finally { Looking = false; }
    }

    /// <summary>"What changed?", "am I still doing that?": a new picture against what was seen before, claim by claim.</summary>
    private async Task<Seen> CompareAsync(LookOrder order, DateTime now, CancellationToken ct)
    {
        Look? before;
        lock (_looks)
            before = order.Role is { } role ? _looks.Values.Where(l => l.Camera.Role == role && (order.OnPc is not { } pc || l.Camera.Place.Length > 0 == pc)).MaxBy(l => l.At)
                : order.Other ? null : _last is { } l0 ? _looks.GetValueOrDefault(l0.Camera.Id) : null;
        if (before is not null && now - before.At > CameraBook.Remembered) before = null;
        if (before is null && order.Claim is null)
        {
            // Nothing to compare with: he hears that, and what's there now.
            var first = await LookAsync(order with { Kind = order.Role == CameraRole.User ? LookKind.SeeMe : LookKind.Look, Question = "what do you see" }, Where(order with { Kind = LookKind.Look }, now), now, ct).ConfigureAwait(false);
            return first.Problem is not null ? first : first with { Say = $"I haven't looked there in the last ten minutes, so I can't compare. {first.Say}" };
        }
        var (there, cant) = Available(order, [before?.Camera ?? _book.For(order.Role ?? CameraRole.User, order.OnPc, now)]);
        if (cant is not null) return cant;
        Looking = true;
        try
        {
            var camera = there[0];
            var (shot, log) = await TakeAsync(camera, false, ct).ConfigureAwait(false);
            if (shot.Jpeg is not { } jpeg) return new($"I can't look: {shot.Problem ?? $"{camera.Said} gave no picture"}.", "camera");
            var clock = Stopwatch.StartNew();
            string say;
            var what = await NowAsync(camera, jpeg, ct).ConfigureAwait(false);
            var claims = await ClaimsAsync(jpeg, false, what, ct).ConfigureAwait(false);
            if (order.Kind == LookKind.Still)
            {
                // "That" is what he was doing, not what he had on; on the desk, the things that aren't the room itself.
                var asked = order.Claim is { } c ? [c] : before!.Claims.Where(x => VisionChat.IsDoing(x) && !x.StartsWith("wearing", StringComparison.Ordinal)).ToList();
                if (asked.Count == 0 && camera.Role == CameraRole.Desk) asked = [.. before!.Claims.Where(x => !Setting(x)).Take(3)];
                if (asked.Count == 0) say = $"I didn't notice anything in particular last time. Now: {what}";
                else
                {
                    if (asked.Any(VisionChat.IsDoing) && !claims.Any(VisionChat.IsDoing) && !await SomebodyAsync(jpeg, ct).ConfigureAwait(false)) say = $"No, I don't see you through {camera.Said} any more.";
                    else
                    {
                        var (yes, no) = await CheckAsync(asked, jpeg, ct).ConfigureAwait(false);
                        say = yes.Count + no.Count == 0 ? "I have the picture, but I can't look at it now." : VisionChat.StillSo(yes, no);
                        if (no.Count > 0 && what.Length > 0) say += $" Now: {what}";
                    }
                }
            }
            else
            {
                var was = before!.Claims.Count > 0 || before.Jpeg is null ? before.Claims : await ClaimsAsync(before.Jpeg, camera.Role == CameraRole.User, null, ct).ConfigureAwait(false);
                var gone = (await CheckAsync(was.Except(claims), jpeg, ct).ConfigureAwait(false)).No;
                // New is only what isn't in the old picture either, under whatever name it had there.
                var added = before.Jpeg is { } old ? (await CheckAsync(claims.Except(was), old, ct).ConfigureAwait(false)).No : [];
                say = VisionChat.Difference(gone, added, VisualMemory.Clock(before.At, now));
            }
            Log.Write($"Looked ({order.Kind}): {log}, model {clock.Elapsed.TotalSeconds:0.0} s, compared with {(before is null ? "nothing" : $"{before.Camera.Id} at {before.At:HH:mm:ss}")}. The picture isn't written anywhere.");
            var secret = LongTermMemory.HasSecret(say);
            // "Look again" after this looks at him or the desk, not for changes.
            Keep(new LookOrder(camera.Role == CameraRole.User ? LookKind.SeeMe : LookKind.Look, camera.Role, null, "what do you see"), camera, what, claims, jpeg, now, secret || what.Length == 0);
            return new(Through(camera) + say, null, order, camera, secret);
        }
        finally { Looking = false; }
    }

    private async Task<bool> SomebodyAsync(byte[] jpeg, CancellationToken ct) => (await _eyes.AskAsync(VisionTalk.WhoIsThere, jpeg, 40, ct).ConfigureAwait(false)).Text is { } t && VisionChat.Parts(t).Count > 0;

    /// <summary>A plain description of what's there now.</summary>
    private async Task<string> NowAsync(CameraInfo camera, byte[] jpeg, CancellationToken ct)
    {
        var order = new LookOrder(camera.Role == CameraRole.User ? LookKind.AboutMe : LookKind.Look, camera.Role, null, "what do you see");
        return (await AskAsync(order, jpeg, null, ct).ConfigureAwait(false)).Told ?? "";
    }

    /// <summary>The room itself, which is always "still there".</summary>
    private static bool Setting(string thing) => System.Text.RegularExpressions.Regex.IsMatch(thing, @"\b(?:rug|carpet|floor|wall|background|table|desk|ceiling|room|light|surface|pattern|cables?)\b");

    public void Dispose() => _tidy.Dispose();
}
