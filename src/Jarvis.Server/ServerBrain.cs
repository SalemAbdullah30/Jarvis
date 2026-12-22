using System.Text.Json.Nodes;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>Where a request came from: the room mic, the iPhone app, or the command line on the server.</summary>
internal enum From { Room, Phone, Console }

internal sealed record TurnResult(ServerAct Act, string Reply, string? Problem);

/// <summary>
/// JARVIS's brain on the server. Each request is routed by fixed rules (ServerRouter): the server wakes the PC,
/// says whether it's on and reports on itself; anything to do on the PC goes to the JARVIS on the PC; questions and
/// conversation go to the model here. One request at a time. Every request that reaches him is written to the
/// audit log (data/audit-YYYY-MM.log) with what he did and whether it worked.
/// </summary>
internal sealed class ServerBrain(ServerConfig config, Jarvis.Core.Infrastructure.AppPaths paths, IChatModel model, Conversation conversation,
    PcLink pc, RoomVoice voice)
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private ListenGate _gate = new(config.Listen.Mode, TimeSpan.FromSeconds(config.Listen.FollowUpSeconds));
    private string _listenMode = config.Listen.Mode;
    private string? _pendingForPc;
    private DateTime _pendingUntil;
    private string _lastReply = "";

    /// <summary>addressed, name or off ("jarvis mute" / "jarvis unmute" change it until the next restart).</summary>
    public string ListenMode
    {
        get => _listenMode;
        set
        {
            _listenMode = value;
            _gate = new ListenGate(value, TimeSpan.FromSeconds(config.Listen.FollowUpSeconds));
        }
    }
    public int Turns { get; private set; }
    public string LastHeard { get; private set; } = "";
    public string LastReply => _lastReply;
    public string? LastProblem { get; private set; }
    public DateTime LastAt { get; private set; } = DateTime.MinValue;
    public bool Busy => _one.CurrentCount == 0;

    /// <summary>A sentence from the room mic: judged first (was it said to him?), then answered out loud.</summary>
    public async Task HeardInRoomAsync(string text, bool? ownerVoice, CancellationToken ct)
    {
        var judged = _gate.Judge(text, DateTime.UtcNow, ownerVoice);
        if (!judged.ForJarvis)
        {
            Log.Write($"Room mic: ignored a sentence ({judged.Why}).");
            return;
        }
        Log.Write($"Heard ({judged.Why}): \"{judged.Request}\"");
        if (judged.Why == "named" && config.Listen.Tones && !voice.Speaking)
            _ = Task.Run(() => SoundsAsync(Jarvis.Core.Audio.ToneGenerator.Start(config.Listen.ToneVolume)));
        await HandleAsync(judged.Request, From.Room, speak: true, ct).ConfigureAwait(false);
    }

    private Func<byte[], Task>? _tone;
    public void UseTones(Func<byte[], Task> play) => _tone = play;
    private Task SoundsAsync(byte[] wav) => _tone?.Invoke(wav) ?? Task.CompletedTask;

    public async Task<TurnResult> HandleAsync(string request, From from, bool speak, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LastHeard = request;
            // "Hey Jarvis" typed or said on the phone: his name is taken off, like the room mic does, so it gets
            // "Yes, sir?" rather than the model, and "Jarvis, turn on my PC" is the same as "turn on my PC".
            var clean = from == From.Room ? request.Trim() : ListenGate.StripName(request);
            var result = await DecideAsync(clean, from, ct).ConfigureAwait(false);
            _lastReply = result.Reply;
            LastProblem = result.Problem;
            LastAt = DateTime.Now;
            Turns++;
            Audit(from, request, result);
            // A conversation with him, or a question from him, keeps him listening without the name. After an action
            // he goes quiet again, so the friends' conversation carries on without him (whiteboard: action → return to conversation).
            if (from == From.Room)
            {
                if (result.Act is ServerAct.Chat or ServerAct.Attention || result.Reply.TrimEnd().EndsWith('?')) _gate.KeepOpen(DateTime.UtcNow);
                else _gate.Close();
            }
            Log.Write($"Reply ({result.Act}): \"{result.Reply}\"{(result.Problem is null ? "" : $" [problem: {result.Problem}]")}");
            if (speak && result.Reply.Length > 0)
                if (await voice.SayAsync(result.Reply, ct).ConfigureAwait(false) is { } voiceProblem)
                    Log.Write($"Voice: {voiceProblem}");
            return result;
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<TurnResult> DecideAsync(string request, From from, CancellationToken ct)
    {
        // "Your PC is off. Shall I turn it on?" … "Yes." → wake it, then do what he asked once it's up.
        if (_pendingForPc is { } pending && DateTime.UtcNow < _pendingUntil)
        {
            _pendingForPc = null;
            if (Offers.Accept("Shall I turn it on?", request) is not null) return await WakeThenAsync(pending, ct).ConfigureAwait(false);
            if (No(request)) return new TurnResult(ServerAct.Chat, "Very well.", null);
        }
        _pendingForPc = null;

        var act = ServerRouter.Route(request);
        switch (act)
        {
            case ServerAct.Attention:
                return new TurnResult(act, Jarvis.Core.Config.Owner.Fill("Yes, sir?"), null);
            case ServerAct.EndConversation:
                _gate.Close();
                conversation.Forget();
                return new TurnResult(act, "Standing by.", null);
            case ServerAct.Stop:
                voice.Stop();
                return new TurnResult(act, "", null);
            case ServerAct.PcStatus:
                if (!pc.Paired && !pc.CanWake) return new TurnResult(act, "I'm not linked to your PC yet, so I can't tell.", "not paired");
                return await pc.OnlineAsync(ct).ConfigureAwait(false)
                    ? new TurnResult(act, $"Your {PcWord} is on, and I'm running there.", null)
                    : new TurnResult(act, $"Your {PcWord} is off, or I'm not running on it.", null);
            case ServerAct.WakePc:
                if (await pc.OnlineAsync(ct).ConfigureAwait(false)) return new TurnResult(act, $"Your {PcWord}'s already on.", null);
                if (await pc.WakeAsync().ConfigureAwait(false) is { } cant) return new TurnResult(act, cant, "no mac");
                _ = Task.Run(() => AnnounceWhenUpAsync(null, CancellationToken.None), CancellationToken.None);
                return new TurnResult(act, $"Waking your {PcWord} now.", null);
            case ServerAct.ServerStatus:
                return new TurnResult(act, (await HealthReader.ReadAsync(ct).ConfigureAwait(false)).Spoken(), null);
            case ServerAct.ToPc:
                if (!pc.Paired)
                {
                    // A question can still get an answer from here (the model knows the PC isn't linked); an order can't.
                    if (TalkKind.IsQuestion(request)) return await ChatAsync(request, from, ct).ConfigureAwait(false);
                    return new TurnResult(act, "I can't reach your PC yet: it isn't linked to me. With the PC on, run jarvis pair-pc on the server.", "not paired");
                }
                if (await pc.OnlineAsync(ct).ConfigureAwait(false))
                {
                    var (reply, problem) = await pc.AskAsync(request, ct).ConfigureAwait(false);
                    return new TurnResult(act, reply ?? Plain(problem), problem);
                }
                if (!pc.CanWake) return new TurnResult(act, $"Your {PcWord} is off, and I can't wake it until its network card address is set.", "pc off");
                _pendingForPc = request;
                _pendingUntil = DateTime.UtcNow.AddSeconds(45);
                return new TurnResult(act, $"Your {PcWord} is off. Shall I turn it on?", "pc off");
            default:
                return await ChatAsync(request, from, ct).ConfigureAwait(false);
        }
    }

    private string PcWord => "PC";

    private async Task<TurnResult> ChatAsync(string request, From from, CancellationToken ct)
    {
        var online = pc.Paired && await pc.OnlineAsync(ct).ConfigureAwait(false);
        var heardFrom = from switch { From.Room => "out loud, in the room, through the server's speaker", From.Phone => "on his iPhone", _ => "typed on the server" };
        var messages = conversation.Build(request, DateTime.Now, ServerPersona.Situation(online, pc.Paired, heardFrom));
        var keep = JsonValue.Create(config.Model.KeepWarmMinutes == 0 ? "0" : $"{config.Model.KeepWarmMinutes}m");
        var answer = await model.AskAsync(messages, keep, config.Model.MaxReplyTokens, ct, think: false).ConfigureAwait(false);
        if (!answer.Ok) return new TurnResult(ServerAct.Chat, Plain(answer.Error), answer.Error);
        var reply = answer.Text;
        if (TalkKind.SaysAction(reply)) reply = "That's one for your PC. Say it again as an order and I'll pass it on.";
        conversation.Record(request, reply, DateTime.Now, chat: true);
        return new TurnResult(ServerAct.Chat, reply, null);
    }

    /// <summary>Wakes the PC and, once JARVIS answers there, passes on what he asked for.</summary>
    private async Task<TurnResult> WakeThenAsync(string request, CancellationToken ct)
    {
        if (await pc.WakeAsync().ConfigureAwait(false) is { } cant) return new TurnResult(ServerAct.WakePc, cant, "no mac");
        _ = Task.Run(() => AnnounceWhenUpAsync(request, CancellationToken.None), CancellationToken.None);
        return new TurnResult(ServerAct.WakePc, "Turning it on. I'll see to it once it's up.", null);
    }

    private async Task AnnounceWhenUpAsync(string? thenAsk, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(config.Pc.BootWaitSeconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (!await pc.OnlineAsync(ct).ConfigureAwait(false)) continue;
            Log.Write("The PC is up and JARVIS answers there.");
            if (thenAsk is null || !pc.Paired)
            {
                await SpeakNoticeAsync($"Your {PcWord} is up.", ct).ConfigureAwait(false);
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false); // let JARVIS finish starting there
            await HandleAsync(thenAsk, From.Console, speak: true, ct).ConfigureAwait(false);
            return;
        }
        Log.Write("The PC didn't come up in time after Wake-on-LAN.");
        await SpeakNoticeAsync($"Your {PcWord} didn't come up. Wake-on-LAN may be off in its settings.", ct).ConfigureAwait(false);
    }

    private async Task SpeakNoticeAsync(string text, CancellationToken ct)
    {
        _lastReply = text;
        Turns++;
        LastAt = DateTime.Now;
        if (await voice.SayAsync(text, ct).ConfigureAwait(false) is { } problem) Log.Write($"Voice: {problem}");
    }

    private static bool No(string text) =>
        text.Trim().TrimEnd('.', '!').ToLowerInvariant() is "no" or "nope" or "nah" or "no thanks" or "no thank you" or "don't" or "leave it" or "never mind";

    /// <summary>A problem as something he can say ("Ollama isn't running." → "I can't think right now: Ollama isn't running.").</summary>
    private static string Plain(string? problem) =>
        problem is null ? "Something went wrong." : char.ToUpperInvariant(problem[0]) + problem[1..].TrimEnd('.') + ".";

    private void Audit(From from, string request, TurnResult result)
    {
        try
        {
            var line = new JsonObject
            {
                ["at"] = DateTime.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["from"] = from.ToString().ToLowerInvariant(),
                ["request"] = request,
                ["act"] = result.Act.ToString(),
                ["ok"] = result.Problem is null,
                ["reply"] = result.Reply,
                ["problem"] = result.Problem,
            };
            Directory.CreateDirectory(paths.Data);
            var file = Path.Combine(paths.Data, $"audit-{DateTime.Now:yyyy-MM}.log");
            var fresh = !File.Exists(file);
            File.AppendAllText(file, line.ToJsonString() + "\n");
            if (fresh) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); // what he asked for is his alone
        }
        catch (IOException ex)
        {
            Log.Write($"Audit log: couldn't write ({ex.Message}).");
        }
    }
}
