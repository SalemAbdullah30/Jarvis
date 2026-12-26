using System.Text.RegularExpressions;
using Jarvis.Core.Files;

namespace Jarvis.Core.Server;

/// <summary>Where the files are: the device agent. <paramref name="back"/> takes a move back from Name to To, by exact path.</summary>
public interface IFiles
{
    Task<FileOutcome> FileAsync(FileOrder order, bool back, CancellationToken ct);
}

/// <summary>File orders in the conversation: asks before the trash and when several fit, knows which file and folder were spoken of last, remembers what was done, and takes it back.</summary>
public sealed partial class FileTalk(IFiles files, ActionMemory memory)
{
    public const string Kind = "File";
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(60), Spoken = TimeSpan.FromMinutes(15);
    private (FileOrder Order, string Request, DateTime Until)? _pending;
    private (FileOrder Order, string Request, IReadOnlyList<string> Which, DateTime Until)? _choice;
    private (string Path, DateTime At)? _file, _folder; // spoken of last, under the home folder
    private bool _justFound; // the last thing he said was about a file, so "open it" means that one

    /// <summary>Waits for the window of a folder he opened, brings it to the front and remembers it, so that "it" and "both" can mean it. False: no window came up.</summary>
    public Func<string, string, DateTime, CancellationToken, Task<bool>>? Opened { get; set; }

    public async Task<DialogReply?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        var found = _justFound;
        _justFound = false;
        if (_pending is { } p)
        {
            _pending = null;
            if (now <= p.Until && Answer.YesNo(request) is { } yes) return yes ? await DoAsync(p.Order, p.Request, now, ct).ConfigureAwait(false) : new("Very well, I'll leave it.", true);
        }
        if (_choice is { } c)
        {
            _choice = null;
            if (now <= c.Until && Chosen(request, c.Which) is { } one) return await DoAsync(c.Order with { Name = FileOrder.Exact + one, Pick = "" }, c.Request, now, ct).ConfigureAwait(false);
            if (now <= c.Until && Answer.YesNo(request) == false) return new("Very well.", true);
        }
        FileOrder? order = found && OpenIt().IsMatch(request.Trim()) ? new FileOrder(FileVerb.OpenFile, FileOrder.It) : FileOrders.Parse(request);
        if (Up().IsMatch(request.Trim()) && Lately(_folder, now) is { } inside && inside != ".")
            order = Path.GetDirectoryName(inside) is { Length: > 0 } parent ? new(FileVerb.OpenFolder, FileOrder.Exact + parent) : new(FileVerb.OpenFolder, Place: "home");
        if (order is null) return null;
        if (order.Verb == FileVerb.Restore && order.Name == FileOrder.It)
        {
            var gone = memory.All().LastOrDefault(a => a is { Kind: Kind, Ok: true, Undone: false } && a.Verb == nameof(FileVerb.Trash));
            if (gone is null) return new("I haven't put anything in the trash lately, so I don't know which one you mean.", false);
            var back = await UndoAsync(gone, now, ct).ConfigureAwait(false);
            if (back.Ok) memory.MarkUndone(gone.Id);
            return back;
        }
        if (order.Name == FileOrder.It)
        {
            if (Lately(_file, now) is not { } it) return new("Which file do you mean? Say its name.", false);
            order = order with { Name = FileOrder.Exact + it };
        }
        if (order.To == FileOrder.It)
        {
            if (Lately(_folder, now) is not { } into) return new("Which folder do you mean? Say its name.", false);
            order = order with { To = FileOrder.Exact + into };
        }
        if (order.Verb != FileVerb.Trash) return await DoAsync(order, request, now, ct).ConfigureAwait(false);
        _pending = (order, request, now + Within);
        return new($"Shall I move {Path.GetFileName(order.Name.TrimStart(FileOrder.Exact))}{(order.Place.Length > 0 ? $" from {order.Place}" : "")} to the trash?", true);
    }

    private static string? Lately((string Path, DateTime At)? it, DateTime now) => it is { } x && now - x.At < Spoken ? x.Path : null;

    /// <summary>"The second one", "the one in documents", or its name.</summary>
    private static string? Chosen(string request, IReadOnlyList<string> which)
    {
        var t = Regex.Replace(request.Trim().TrimEnd('.', '!', '?').ToLowerInvariant(), @"^(?:(?:open|the|one|in|on|from|my|i mean|please)\s+)+", "");
        var n = Regex.Match(t, @"^(first|second|third|fourth|last|\d)\b") is { Success: true } m ? m.Value switch { "first" => 0, "second" => 1, "third" => 2, "fourth" => 3, "last" => which.Count - 1, var d => int.Parse(d, System.Globalization.CultureInfo.InvariantCulture) - 1 } : -1;
        if (n >= 0) return n < which.Count ? which[n] : null;
        t = Regex.Replace(t, @"\s+(?:one|folder|file)$", "");
        var fit = which.Where(w => SpokenNames.SameName(Path.GetFileName(w), t) || SpokenNames.SameName(Path.GetFileNameWithoutExtension(w), t) || (Path.GetDirectoryName(w) ?? "").Split('/').Any(d => SpokenNames.SameName(d, t))).ToList();
        return fit.Count == 1 ? fit[0] : null;
    }

    private async Task<DialogReply> DoAsync(FileOrder order, string request, DateTime now, CancellationToken ct)
    {
        var done = await files.FileAsync(order, false, ct).ConfigureAwait(false);
        if (done.Many is { Count: > 1 } many)
        {
            _choice = (order, request, many, now + Within);
            return new(done.Say, true);
        }
        if (done.Ok) Remember(order.Verb, done, now);
        if (order.Verb == FileVerb.OpenFolder && done.Ok && Opened is not null)
        {
            var name = done.From is "." or "" ? "Home" : Path.GetFileName(done.From);
            return await Opened(name, request, now, ct).ConfigureAwait(false) ? new(done.Say.Replace("Opening ", "").TrimEnd('.') is var x ? $"{char.ToUpperInvariant(x[0])}{x[1..]} is open." : "", true)
                : new($"I asked for {name}, but no folder window came up.", false);
        }
        if (order.Verb is not (FileVerb.Find or FileVerb.List or FileVerb.OpenFile or FileVerb.OpenFolder or FileVerb.Properties))
            memory.Add(new ActionRecord(now, Kind, request, done.Ok, done.Say) { Verb = order.Verb.ToString(), TargetKind = "file", Target = done.From, FactBefore = done.To });
        return new(done.Say, done.Ok);
    }

    private void Remember(FileVerb verb, FileOutcome done, DateTime now)
    {
        if (verb is FileVerb.OpenFolder && done.From.Length > 0) _folder = (done.From, now);
        else if (verb is FileVerb.CreateFolder && done.To.Length > 0) _folder = (done.To, now);
        else if (verb is FileVerb.Move or FileVerb.Copy or FileVerb.Rename && done.To.Length > 0) _file = (done.To, now);
        else if (verb is FileVerb.Find or FileVerb.OpenFile or FileVerb.Properties && done.From.Length > 0) (_file, _justFound) = ((done.From, now), true);
        else if (verb is FileVerb.Trash) _file = null;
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

    [GeneratedRegex(@"^(?:please )?(?:go|move) (?:up|back)(?: (?:a|one))? (?:folder|level)(?: up)?[.!]?$|^(?:open|show(?: me)?) the (?:parent|folder above)(?: folder)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Up();
    [GeneratedRegex(@"^(?:please |ok |okay |and |then )*(?:open|show me|show) (?:it|that|that one|the file|that file)(?: please)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenIt();
}
