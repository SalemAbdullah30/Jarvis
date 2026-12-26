using System.Text.Json.Nodes;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <param name="Camera">Where it was seen; null when nothing was looked at.</param>
internal sealed record Seen(string Say, string? Problem, LookOrder? Order = null, CameraInfo? Camera = null, bool Private = false);

/// <summary>
/// Looking, when he asks: one picture, one question to the vision model in Ollama here, and the picture is gone. An answer is only given from a picture
/// taken for that question; without one he hears why. The vision model shares the graphics card with the language model: it's loaded when needed and
/// leaves after a short while, or at once when Ollama needs the room.
/// </summary>
internal sealed class Sight(ServerVisionSettings settings, HttpClient ollama, CameraBook book)
{
    private readonly OllamaChat _model = new(ollama, settings.Model, defaultThink: false, contextTokens: settings.ContextTokens);
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(3);
    private (LookOrder Order, CameraInfo Camera, string Said, DateTime At)? _last;

    public CameraBook Book => book;
    public bool Looking { get; private set; }

    /// <summary>Null: not about a camera.</summary>
    public async Task<Seen?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        if (VisionTalk.Parse(request) is not { } order) return null;
        if (!settings.Enabled) return new("My cameras are turned off in the settings, sir.", "vision off");
        if (order.Kind == LookKind.Status) return new(VisionTalk.Report(book.All()), null);
        if (order.Kind == LookKind.Switch) return Switch(order, now);
        if (order.Kind == LookKind.Again)
        {
            if (_last is not { } l || now - l.At > CameraBook.Remembered) return null;
            return await LookAsync(l.Order, [order.Role is { } role ? book.For(role, order.OnPc, now) : l.Camera], now, ct).ConfigureAwait(false);
        }
        return await LookAsync(order, Where(order, now), now, ct).ConfigureAwait(false);
    }

    /// <summary>"What colour is it?" after an answer about a picture: looked at again.</summary>
    public async Task<Seen?> FollowUpAsync(string request, DateTime now, CancellationToken ct)
    {
        if (!settings.Enabled || _last is not { } l || now - l.At > Fresh || !VisionTalk.FollowsUp(request)) return null;
        var question = $"{request.Trim()}\" (A moment ago you told him about this same view: \"{(l.Said.Length > 300 ? l.Said[..300] : l.Said)}";
        return await LookAsync(new LookOrder(LookKind.Look, l.Camera.Role, null, question), [l.Camera], now, ct).ConfigureAwait(false);
    }

    /// <summary>Something else was talked about: "what colour is it?" isn't about the picture any more.</summary>
    public void Elsewhere() { if (_last is { } l) _last = l with { At = l.At - Fresh }; }

    private Seen Switch(LookOrder order, DateTime now)
    {
        var current = book.Chosen(now) ?? book.For(CameraRole.User, null, now);
        var to = order.Role is { } role ? book.For(role, order.OnPc, now)
            : order.OnPc is { } pc ? book.For(current?.Role ?? CameraRole.User, pc, now) ?? book.For(CameraRole.Desk, pc, now)
            : book.Next(current);
        if (to is null) return new(order.OnPc == true ? "Your PC has no camera linked to me." : "There's no other camera connected to switch to.", "camera");
        if (to.Problem is { } off) return new($"I can't switch: {off}.", "camera");
        book.Choose(to, now);
        return new($"Using {to.Said} now.", null);
    }

    /// <summary>The cameras to try. "What am I holding?" may be before either of them; a named one is the only one.</summary>
    private List<CameraInfo?> Where(LookOrder order, DateTime now)
    {
        if (order.Role is { } named) return [book.For(named, order.OnPc, now)];
        var chosen = order.OnPc is null ? book.Chosen(now) : null;
        var deskFirst = order.Kind == LookKind.Read || order.Kind == LookKind.Look && order.Question.Contains("this", StringComparison.OrdinalIgnoreCase);
        var first = chosen ?? book.For(deskFirst ? CameraRole.Desk : CameraRole.User, order.OnPc, now);
        var second = book.For((first?.Role ?? CameraRole.User) == CameraRole.User ? CameraRole.Desk : CameraRole.User, order.OnPc, now);
        // For a look around, the second only stands in for a first that's missing.
        return order.Kind == LookKind.Look && first is { Connected: true } ? [first] : [first, second];
    }

    private async Task<Seen> LookAsync(LookOrder order, List<CameraInfo?> places, DateTime now, CancellationToken ct)
    {
        var there = places.OfType<CameraInfo>().DistinctBy(c => c.Id).ToList();
        if (there.Count == 0) return new(order.OnPc == true ? "I can't look: your PC has no camera linked to me." : "I can't look: that camera isn't set up.", "camera");
        // The one kept from before may have been unplugged since.
        there = [.. there.Select(c => book.All().FirstOrDefault(x => x.Id == c.Id) ?? c with { Problem = $"{c.Said} isn't connected" })];
        if (there.All(c => !c.Connected)) return new($"I can't look: {string.Join(", and ", there.Select(c => c.Problem))}.", "camera");

        Looking = true;
        try
        {
            JsonNode keep = $"{settings.KeepSeconds}s";
            _ = _model.LoadAsync(keep, CancellationToken.None); // while the camera starts
            var looked = new List<CameraInfo>();
            var problems = new List<string>();
            foreach (var camera in there.Where(c => c.Connected))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var shot = await book.TakeAsync(camera, order.Kind == LookKind.Read, ct).ConfigureAwait(false);
                if (shot.Jpeg is null) { problems.Add(shot.Problem ?? $"{camera.Said} gave no picture"); continue; }
                var taken = clock.Elapsed;
                var answer = await _model.AskAsync([new ChatMessage("system", Jarvis.Core.Config.Owner.Fill(VisionTalk.System(order.Kind))),
                    new ChatMessage("user", Jarvis.Core.Config.Owner.Fill(VisionTalk.Ask(order)), Images: [Convert.ToBase64String(shot.Jpeg)])], keep, order.Kind == LookKind.Read ? 400 : 160, ct, think: false, temperature: 0.1).ConfigureAwait(false);
                Log.Write($"Looked through {camera.Id}: picture {taken.TotalSeconds:0.0} s, answer {(clock.Elapsed - taken).TotalSeconds:0.0} s. The picture isn't kept.");
                if (!answer.Ok) return new($"I have the picture, but I can't look at it: {answer.Error}", "vision model");
                looked.Add(camera);
                if (VisionTalk.Empty(answer.Text)) continue;
                var say = (camera.Place.Length > 0 ? "Through your PC's camera: " : "") + answer.Text.Trim();
                _last = (order, camera, answer.Text.Trim(), now);
                return new(say, null, order, camera, Private: order.Kind == LookKind.Read || LongTermMemory.HasSecret(answer.Text));
            }
            if (looked.Count == 0) return new($"I can't look: {string.Join(", and ", problems)}.", "camera");
            _last = (order, looked[0], "nothing of what he asked about", now);
            return new(VisionTalk.NothingSeen(order.Kind, looked), null, order, looked[0]);
        }
        finally { Looking = false; }
    }
}
