using Jarvis.Core.Files;

namespace Jarvis.Core.Server;

/// <summary>Where the files are: the device agent. <paramref name="back"/> takes a move back from Name to To, by exact path.</summary>
public interface IFiles
{
    Task<FileOutcome> FileAsync(FileOrder order, bool back, CancellationToken ct);
}

/// <summary>File orders in the conversation: asks before the trash, remembers what was done, and takes it back.</summary>
public sealed class FileTalk(IFiles files, ActionMemory memory)
{
    public const string Kind = "File";
    private (FileOrder Order, string Request, DateTime Until)? _pending;

    public async Task<DialogReply?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        if (_pending is { } p)
        {
            _pending = null;
            if (now <= p.Until && Answer.YesNo(request) is { } yes) return yes ? await DoAsync(p.Order, p.Request, now, ct).ConfigureAwait(false) : new("Very well, I'll leave it.", true);
        }
        if (FileOrders.Parse(request) is not { } order) return null;
        if (order.Verb != FileVerb.Trash) return await DoAsync(order, request, now, ct).ConfigureAwait(false);
        _pending = (order, request, now + TimeSpan.FromSeconds(60));
        return new($"Shall I move {order.Name}{(order.Place.Length > 0 ? $" from {order.Place}" : "")} to the trash?", true);
    }

    private async Task<DialogReply> DoAsync(FileOrder order, string request, DateTime now, CancellationToken ct)
    {
        var done = await files.FileAsync(order, false, ct).ConfigureAwait(false);
        if (order.Verb is not (FileVerb.Find or FileVerb.List or FileVerb.OpenFile or FileVerb.OpenFolder))
            memory.Add(new ActionRecord(now, Kind, request, done.Ok, done.Say) { Verb = order.Verb.ToString(), TargetKind = "file", Target = done.From, FactBefore = done.To });
        return new(done.Say, done.Ok);
    }

    public async Task<DialogReply> UndoAsync(ActionRecord a, DateTime now, CancellationToken ct)
    {
        var done = !Enum.TryParse<FileVerb>(a.Verb, out var verb) ? new(false, "I can't take that one back.") : verb switch
        {
            FileVerb.Move or FileVerb.Rename => await files.FileAsync(new(FileVerb.Move, a.FactBefore, "", a.Target), true, ct).ConfigureAwait(false),
            FileVerb.Trash => await files.FileAsync(new(FileVerb.Restore, a.Target), false, ct).ConfigureAwait(false),
            // What he made since may be in it, so it isn't thrown away for him.
            _ => new FileOutcome(false, $"I'd have to delete {Path.GetFileName(a.FactBefore)} for that. Say: delete the {(verb == FileVerb.CreateFolder ? "folder" : "file")} {Path.GetFileName(a.FactBefore)}."),
        };
        memory.Add(new ActionRecord(now, Kind, "undo", done.Ok, done.Say) { Verb = "Undo", TargetKind = "file", Target = a.Target, UndoOf = a.Id });
        return new(done.Say, done.Ok);
    }
}
