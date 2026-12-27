namespace Jarvis.Core.Vision;

/// <summary>What a camera is for. The same two jobs on every computer.</summary>
public static class CameraRole
{
    /// <summary>Looks at him.</summary>
    public const string User = "user";
    /// <summary>Looks at his desk, for things and text.</summary>
    public const string Desk = "desk";
    public static bool Valid(string? role) => role is User or Desk;
}

/// <param name="Id">"here:user", "pc-1a2b:desk": the place and the job, never a device number.</param>
/// <param name="Place">Empty: on this server. Otherwise the name of the computer it's on.</param>
/// <param name="Problem">Why it can't be used now, in words he can be told; null when it's connected.</param>
public sealed record CameraInfo(string Id, string Role, string Name, string Place, string? Problem)
{
    public bool Connected => Problem is null;
    /// <summary>"the Logitech camera", "the Logitech camera on your PC".</summary>
    public string Said => $"the {Name} camera{(Place.Length > 0 ? " on your PC" : "")}";
}

/// <param name="Fine">Text is to be read: the full picture. Otherwise a smaller one, which the model answers sooner.</param>
public sealed record CameraShot(byte[]? Jpeg, string? Problem)
{
    /// <summary>When the camera took it (UTC): from the camera's own driver where there is one, else when it arrived. Null: not known.</summary>
    public DateTime? Taken { get; init; }
    /// <summary>For the log: "frame 23, 4 older ones thrown away".</summary>
    public string Detail { get; init; } = "";

    public static CameraShot Failed(string why) => new(null, why);
}

/// <summary>Somewhere cameras are: this server, or a computer far away. The brain sees no difference.</summary>
public interface ICameraSource
{
    IReadOnlyList<CameraInfo> Cameras();
    /// <summary>One fresh picture, or why there's none. Never an old one.</summary>
    Task<CameraShot> TakeAsync(string id, bool fine, CancellationToken ct);
    /// <summary>Every picture as it's taken, until it's cancelled (null) or the camera ends it (why). The camera is let go with the last one watching.</summary>
    Task<string?> WatchAsync(string id, Action<CameraShot> frame, CancellationToken ct) => Task.FromResult<string?>("that camera can't send live video yet");
}

/// <summary>All his cameras together, and which one is meant.</summary>
public sealed class CameraBook(params ICameraSource[] sources)
{
    private string? _chosen;
    private DateTime _chosenAt;
    private string? _used;
    private DateTime _usedAt;
    private readonly Dictionary<string, string> _prints = []; // of the last picture of each camera, never the picture
    /// <summary>How long "switch cameras" counts for questions that don't say which camera.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromMinutes(10);

    /// <summary>His own name for a camera, and whether he allows it: every picture and every live view starts from here.</summary>
    public Func<CameraInfo, CameraInfo> Dress { get; set; } = c => c;

    public IReadOnlyList<CameraInfo> All() => [.. sources.SelectMany(s => s.Cameras()).Select(c => Dress(c))];

    /// <summary>The camera he switched to, while that still counts.</summary>
    public CameraInfo? Chosen(DateTime now) => _chosen is not null && now - _chosenAt < Remembered ? All().FirstOrDefault(c => c.Id == _chosen) : null;
    public void Choose(CameraInfo camera, DateTime now) => (_chosen, _chosenAt) = (camera.Id, now);
    /// <summary>He was answered from this one. "Switch cameras" and "what do you see now?" go on from there; it isn't a choice for other questions.</summary>
    public void Used(CameraInfo camera, DateTime now)
    {
        (_used, _usedAt) = (camera.Id, now);
        if (_chosen is not null && _chosen != camera.Id) _chosen = null; // he has asked for another one since
    }
    /// <summary>The camera he's on: used last or switched to, whichever was later.</summary>
    public CameraInfo? Current(DateTime now) => Chosen(now) is { } c && _chosenAt >= _usedAt ? c : _used is not null && now - _usedAt < Remembered ? All().FirstOrDefault(x => x.Id == _used) : Chosen(now);

    /// <summary>
    /// The camera for a job. On the PC if he said so; here if he said so; else where he switched to; else here. When that one isn't connected but
    /// another computer's is, that one: its place is said with the answer. Null: there's no such camera at all.
    /// </summary>
    public CameraInfo? For(string role, bool? onPc, DateTime now)
    {
        var fit = All().Where(c => c.Role == role).ToList();
        if (onPc is { } pc) fit = [.. fit.Where(c => c.Place.Length > 0 == pc)];
        var place = Chosen(now)?.Place ?? "";
        return fit.OrderByDescending(c => c.Connected).ThenByDescending(c => c.Place == place).ThenBy(c => c.Place.Length > 0).FirstOrDefault();
    }

    /// <summary>"Switch cameras": the next connected one after the current one, or null when there's no other.</summary>
    public CameraInfo? Next(CameraInfo? current)
    {
        var up = All().Where(c => c.Connected).ToList();
        var at = up.FindIndex(c => c.Id == current?.Id);
        return up.Count == 0 || up.Count == 1 && at == 0 ? null : up[(at + 1) % up.Count];
    }

    public Task<string?> WatchAsync(CameraInfo camera, Action<CameraShot> frame, CancellationToken ct) =>
        camera.Problem is { } off ? Task.FromResult<string?>(off) : sources.FirstOrDefault(s => s.Cameras().Any(c => c.Id == camera.Id)) is { } source ? source.WatchAsync(camera.Id, frame, ct) : Task.FromResult<string?>($"{camera.Said} isn't connected");

    /// <summary>One checked picture: whole, with something to see in it, and taken after it was asked for. An old one is tried again once, then refused.</summary>
    public async Task<CameraShot> TakeAsync(CameraInfo camera, bool fine, CancellationToken ct)
    {
        if (camera.Problem is { } off) return CameraShot.Failed(off);
        var source = sources.FirstOrDefault(s => s.Cameras().Any(c => c.Id == camera.Id));
        if (source is null) return CameraShot.Failed($"{camera.Said} isn't connected");
        for (var again = 0; ; again++)
        {
            var asked = DateTime.UtcNow;
            var shot = await source.TakeAsync(camera.Id, fine, ct).ConfigureAwait(false);
            if (shot.Jpeg is null) return shot;
            if (JpegPicture.Complete(shot.Jpeg) is not { } whole || JpegPicture.Read(whole) is not { } picture) return CameraShot.Failed($"{camera.Said} sent a broken picture");
            // A lens always has some noise: the very same bytes twice are one picture sent twice.
            var print = Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(whole))[..12];
            bool same;
            lock (_prints) { same = _prints.GetValueOrDefault(camera.Id) == print; _prints[camera.Id] = print; }
            var old = shot.Taken is { } at && at < asked;
            if ((same || old) && again == 0) continue;
            if (old) return CameraShot.Failed($"{camera.Said} only gave an old picture");
            if (same) return CameraShot.Failed($"{camera.Said} keeps sending the same picture");
            if (picture.Blank) return CameraShot.Failed($"the picture from {camera.Said} is black: the lens is covered or there's no light");
            return shot with { Jpeg = whole, Detail = $"{picture.Width}x{picture.Height}, print {print}{(shot.Detail.Length > 0 ? $", {shot.Detail}" : "")}" };
        }
    }
}
