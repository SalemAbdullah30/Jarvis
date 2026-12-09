using Jarvis.Core.Config;
using Jarvis.App.Guide;
using Jarvis.Core.Hud;
using Jarvis.Core.Input;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// What the mini HUD (the island) shows: your words and what JARVIS understood (green edge when no model
/// was needed, purple while the model thinks), numbered lists to pick from, and cards for things he says
/// on his own (briefing, reminders, alerts). Set from any thread as whole records; drawn on the UI thread.
/// </summary>
internal sealed partial class JarvisApp
{
    private sealed record IslandList(string Title, IReadOnlyList<string> Lines, DateTime Until, DateTime SetAt, bool Plain = false, bool Sticky = false);

    private sealed record IslandCardShown(IslandCard Card, DateTime Until, DateTime SetAt);

    private IslandList? _islandList;
    private IslandCardShown? _islandCard;
    /// <summary>"instant" (a plain command, no model) or "thinking" (the model has it); null between turns.</summary>
    private volatile string? _lane;
    private volatile string? _understood;
    private DateTime _turnStartedAt;

    /// <summary>
    /// A list in the island. Sticky (answers he's reading): it isn't cleared by the next thing he says ("stand by"), only by
    /// "thank you" or a newer list; and for ten minutes after it times out, pointing at the island brings it back.
    /// </summary>
    private void ShowList(string title, IEnumerable<string> lines, int seconds = 45, bool plain = false, bool sticky = false)
    {
        var rows = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Replace('\n', ' ').Trim()).Take(6).ToList();
        if (rows.Count == 0) return;
        _islandList = new IslandList(title, rows, DateTime.UtcNow.AddSeconds(seconds), DateTime.UtcNow, plain, sticky);
    }

    private void ShowCard(IslandCard card, int seconds = 12) =>
        _islandCard = new IslandCardShown(card, DateTime.UtcNow.AddSeconds(seconds), DateTime.UtcNow);

    private static string ListTitle(ResultKind kind) => kind switch
    {
        ResultKind.Tabs => "Your tabs · say \"open number 2\"",
        ResultKind.Files => "Files · say \"open number 2\"",
        ResultKind.Windows => "Windows · say \"open number 2\"",
        ResultKind.Videos => "Videos · say \"play number 2\"",
        ResultKind.Projects => "Projects · say \"open number 2\"",
        _ => "Results · say \"open number 2\"",
    };

    /// <summary>While he's still talking: what the words so far would do, if they're already a plain command.</summary>
    private static string? Preview(string live)
    {
        if (QuickCommands.IsThanks(live)) return "→ That's it";
        if (QuickCommands.IsStop(live)) return "→ Stop";
        if (QuickCommands.IsStandBy(live)) return "→ Stand by";
        var steps = QuickCommands.Steps(live) ?? (QuickCommands.Match(live) is { } one ? [one] : null);
        return steps is null ? null : "→ " + IslandWords.Steps(steps);
    }

    private void RefreshCompanion()
    {
        if (_companion is null || _pc is null) return;
        var away = _mode == PerformanceMode.Gaming || _handsOffFor is not null;
        if (_media is not null) _media.Wanted = !away; // no reading while gaming: the PC stays free
        var now = DateTime.UtcNow;
        var state = !_ptt.Enabled ? "paused" : _ptt.State == PttState.Listening && !_workListen ? "listening" : _busy ? "thinking" : _voice.IsSpeaking ? "speaking" : "ready";
        if (state == "speaking") _holdUntil = now.AddSeconds(5);
        var label = _talkMode ? "Listening · say \"stand by\" to stop" : "Listening";
        var list = _islandList is { } l && (now < l.Until || l.Sticky && _companion.Hovered && now - l.Until < TimeSpan.FromMinutes(10)) ? l : null;
        var card = _islandCard is { } c && now < c.Until ? c : null;
        var heard = _lastHeard is { Length: > 0 } h ? $"heard “{(h.Length > 60 ? h[..60] + "…" : h)}”" : null;
        var lane = _lane;
        var understood = _understood;
        IslandView view;
        if (state == "listening" && _liveText is { Length: > 0 } live)
        {
            var preview = Preview(live);
            view = new IslandView(state, live, Label: label, Small: preview, Tone: preview is null ? null : "instant");
        }
        // An answer list or card he's reading stays up while JARVIS listens for the next thing (talk mode listens straight
        // after speaking, and "Go ahead, I'm listening…" used to replace the answers within a moment).
        else if (state == "listening" && !_voice.IsSpeaking && list is not null) view = new IslandView(state, null, Label: list.Title, Lines: list.Lines, Plain: list.Plain);
        else if (state == "listening" && !_voice.IsSpeaking && card is not null)
            view = new IslandView(state, card.Card.Line, Label: card.Card.Title, Tone: card.Card.Tone is "warn" or "done" or "guide" ? card.Card.Tone : null,
                Chips: card.Card.Chips.Count > 0 ? card.Card.Chips : null);
        else if (state == "listening" && _voice.IsSpeaking && now > _ackUntil) view = new IslandView("speaking", _lastReply, Label: "JARVIS");
        else if (state == "listening" && _voice.IsSpeaking) view = new IslandView(state, "Yes, sir?", Label: label);
        else if (state == "listening") view = new IslandView(state, "Go ahead, I'm listening…", Dim: true, Label: label);
        else if (state == "thinking" && _stepLine is { } stepLine) view = new IslandView(state, stepLine, Label: "Working on it", Tone: lane == "instant" ? "instant" : "thinking");
        else if (state == "thinking" && lane == "instant" && understood is not null) view = new IslandView(state, understood, Label: "Instant · no model", Tone: "instant", Small: heard);
        else if (state == "thinking")
            view = new IslandView(state, _lastHeard is { Length: > 0 } lh ? $"“{lh}”" : "…", Dim: true,
                Label: _deepThinking ? "Thinking it through" : "Thinking", Tone: "thinking");
        else if (state == "paused") view = new IslandView(state, null);
        // A hide-and-seek line: he talks, but stays the small dot (no card with the words).
        else if (now < _dotOnlyUntil && state is "speaking" or "ready") view = new IslandView(state, null);
        else if (list is not null) view = new IslandView(state, null, Label: list.Title, Lines: list.Lines, Plain: list.Plain);
        else if (card is not null)
            view = new IslandView(state, card.Card.Line, Label: card.Card.Title, Tone: card.Card.Tone is "warn" or "done" or "guide" or "sleep" or "wake" ? card.Card.Tone : null,
                Chips: card.Card.Chips.Count > 0 ? card.Card.Chips : null);
        else if (state == "speaking")
            view = new IslandView(state, _lastReply, Label: _lastQuick ? "Done · instant" : "JARVIS", Tone: _lastQuick && !_lastFailed ? "instant" : null,
                Small: _lastQuick ? heard : null);
        else if (now < _holdUntil && _lastProblem is { } problem) view = new IslandView(state, Friendly.Problem(problem), Alert: true, Label: "Couldn't do that");
        else if (now < _holdUntil && _lastReply is { Length: > 0 } failed && _lastFailed) view = new IslandView(state, Friendly.Problem(failed), Alert: true, Label: "Couldn't do that");
        else if (now < _holdUntil && _lastReply is { Length: > 0 } reply)
            view = new IslandView(state, reply, Label: _lastQuick ? "Done · instant" : "JARVIS", Tone: _lastQuick ? "instant" : null, Small: _lastQuick ? heard : null);
        else view = new IslandView(state, null);
        // The small dot the whole time (colour says listening, thinking, talking); a list or a card still opens.
        if (!_config.MiniHud.ShowWords && view.Lines is null && !(card is not null && view.Text == card.Card.Line))
            view = new IslandView(view.State, null, Alert: view.Alert);
        _companion.Compact = !_config.MiniHud.ShowWords;
        _companion.Playful = !away && !_modes.Muted && !_modes.EffectivelyQuiet && _modes.Sass > 0;
        _companion.Update(view);
        _companion.Refresh(away, _pc.ListMonitors()); // hidden: he doesn't look at the windows (KeepClear) either
        ListenAfterQuestion(now, away);
    }

    // ------------------------------------------------------------ found (9 Dec)

    private DateTime _islandAskUntil = DateTime.MinValue, _foundSpokeAt = DateTime.MinValue, _foundFullAt = DateTime.MinValue, _listenAfterSince;
    private bool _listenAfterLine;

    /// <summary>
    /// The owner reached for the small bubble while he was undercover (pushed the pointer into the edge at his line, or
    /// hunted round the screen for him): he's out, he says he's here, and asks what's wanted. Spoken at most once a
    /// minute and a half (and never in a game, a call, quiet or mute), the card with the choices every time.
    /// </summary>
    private void OnIslandReached(Reach how)
    {
        var now = DateTime.UtcNow;
        _log.Write($"Island: found undercover ({(how == Reach.Pushed ? "pointer pushed into the edge at his line" : "pointer hunting round the edges")}).");
        AskWhatYouWant();
        if (_modes.Muted || _modes.EffectivelyQuiet || _mode == PerformanceMode.Gaming || _handsOffFor is not null) return;
        if (_ptt.State != PttState.Idle || _busy || _voice.IsSpeaking || now - _foundSpokeAt < TimeSpan.FromSeconds(90)) return;
        _foundSpokeAt = now;
        _voice.Speak(FoundLine());
        (_listenAfterLine, _listenAfterSince) = (true, now);
    }

    /// <summary>His line when he's found: the owner's own words when he hasn't said them for a while, else a short one.</summary>
    private string FoundLine()
    {
        var now = DateTime.UtcNow;
        var full = now - _foundFullAt > Located.FullAgain;
        if (full) _foundFullAt = now;
        return Owner.Fill(Located.Line(full, Random.Shared));
    }

    /// <summary>The card with the choices (bigger HUD, stay small, hide again), and a minute to answer by voice.</summary>
    private void AskWhatYouWant()
    {
        ShowCard(new IslandCard("I'm here", "The bigger HUD, the small me, or just looking?", Located.Chips, "guide"), 20);
        _islandAskUntil = DateTime.UtcNow.AddSeconds(60);
    }

    /// <summary>A chip on the island's card: the found card's choices act at once.</summary>
    private void OnIslandChip(string chip)
    {
        if (Located.Chip(chip) is not { } answer) return;
        _log.Write($"Island: \"{chip}\" clicked.");
        _listenAfterLine = false;
        if (_voice.IsSpeaking) _voice.Stop();
        ApplyFound(answer);
    }

    /// <summary>What a choice does: the HUD, the small bubble staying out, or back into the edge.</summary>
    private void ApplyFound(LocatedAnswer answer)
    {
        _islandAskUntil = DateTime.MinValue;
        _islandCard = null;
        switch (answer)
        {
            case LocatedAnswer.BigHud:
                _companion?.StayOut(TimeSpan.FromMinutes(1));
                OpenHud();
                break;
            case LocatedAnswer.Hide:
                _companion?.GoUndercover(TimeSpan.FromMinutes(2));
                break;
            case LocatedAnswer.StaySmall:
                _companion?.StayOut(TimeSpan.FromMinutes(2));
                break;
            default:
                _companion?.StayOut(TimeSpan.FromSeconds(30));
                break;
        }
    }

    /// <summary>A short spoken answer to his question, within a minute of it; null for anything else (a new request).</summary>
    private async Task<string?> AnswerIslandQuestionAsync(string text)
    {
        if (DateTime.UtcNow > _islandAskUntil || Located.Answer(text) is not { } answer) return null;
        await OnUi(() => { ApplyFound(answer); return true; }).ConfigureAwait(false);
        return Owner.Fill(Located.Reply(answer));
    }

    /// <summary>
    /// After he asks "what do you want from me?", the mic opens once (no chime) for the answer, as soon as he's done
    /// talking. Nothing heard: it closes by itself. Never in a game, a call, quiet or mute.
    /// </summary>
    private void ListenAfterQuestion(DateTime now, bool away)
    {
        if (!_listenAfterLine) return;
        if (away || now - _listenAfterSince > TimeSpan.FromSeconds(30) || _modes.Muted || _modes.EffectivelyQuiet || !_ptt.Enabled)
        {
            _listenAfterLine = false;
            return;
        }
        if (_voice.IsSpeaking || _ptt.State != PttState.Idle || _busy || _capture is not null || !_outcomes.IsEmpty) return;
        _listenAfterLine = false;
        _quietStart = true;
        _nextSource = ListenSource.Conversation;
        Handle(_ptt.Toggle(now));
        _quietStart = false;
    }

    private DateTime _dotOnlyUntil = DateTime.MinValue;

    /// <summary>Hide and seek is over: he says his sassy line, staying the small dot. Never over a game, a call or quiet.</summary>
    private void OnHideAndSeek(Jarvis.Core.Hud.SeekEnd end)
    {
        var line = Jarvis.Core.Hud.HideAndSeek.Line(end, Random.Shared);
        _log.Write($"Hide and seek: {(end == Jarvis.Core.Hud.SeekEnd.Found ? "found near his hiding place" : end == Jarvis.Core.Hud.SeekEnd.Searching ? "found while you searched all over" : "nobody looked")}; \"{line}\"");
        _dotOnlyUntil = DateTime.UtcNow.AddSeconds(7);
        if (_modes.Muted || _modes.EffectivelyQuiet || _mode == PerformanceMode.Gaming || _handsOffFor is not null) return;
        if (_ptt.State != PttState.Idle || _busy || _voice.IsSpeaking) return;
        _voice.Speak(line);
    }

    /// <summary>After a turn: a list or card from before this turn has had its moment.</summary>
    private void ClearStaleIslandExtras()
    {
        if (_islandList is { Sticky: false } l && l.SetAt < _turnStartedAt) _islandList = null;
        if (_islandCard is { } c && c.SetAt < _turnStartedAt) _islandCard = null;
    }
}
