using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

/// <summary>
/// Understanding what's asked of the cameras. Not by whole sentences: a request is taken apart into its steps, and each step is read by what it's about (him, his desk,
/// what he holds, a camera), what's wanted (look, read, compare, switch, remember) and when (now, again, still, before). So a wording nobody thought of still works, and
/// "switch back, switch cameras and look at me" is a look at him. What only might be about the cameras is <see cref="MaybeVisual"/>: that is judged, not guessed.
/// "My screen", "this window" and "my desktop" belong to the desktop, and a sentence with another order in it is left to be taken apart by the brain.
/// </summary>
public static partial class VisionTalk
{
    /// <summary>What a step is about, and what he wants of it.</summary>
    private sealed record Piece(LookKind? Kind, string? Role, bool Named, bool Switches, bool Rider, string Text, string Words, string? Claim = null);

    /// <summary>The first look he asks for, or null: not about the cameras.</summary>
    public static LookOrder? Parse(string request) => ParseAll(request) is { Count: > 0 } all ? all[0] : null;

    /// <summary>Everything he asks of the cameras, in order.</summary>
    /// <param name="lately">Something was looked at a moment ago, so "what about now?" and "switch back" are about that.</param>
    public static IReadOnlyList<LookOrder> ParseAll(string request, bool lately = false)
    {
        var words = request.Trim();
        var t = Normal(request);
        if (t.Length is 0 or > 400) return [];
        t = Regex.Replace(t, @"\b(?<look>look|have a look|take a look) at me and (?:at )?my (?=" + DeskWord + ")", "${look} at me and ${look} at my "); // two things to look at, two cameras
        bool? onPc = PcPlace().IsMatch(t) ? true : ServerPlace().IsMatch(t) ? false : null;
        t = Spaces().Replace(ServerPlace().Replace(PcPlace().Replace(t, " "), " "), " ").Trim();
        var keep = false;
        if (KeepIt().Match(t) is { Success: true } k) (keep, t) = (true, k.Groups["x"].Value);

        var steps = new List<string>();
        foreach (var part in Joints().Split(t).Select(Trim).Where(p => p.Length > 0)) steps.Add(part);
        if (steps.Count == 0 || steps.Any(s => OnScreen().IsMatch(s) || Foreign(s))) return [];

        // "I put something on my desk. What is it?": the desk is what "it" is about.
        var hint = (string?)null;
        var pieces = new List<Piece>();
        foreach (var s in steps)
        {
            var p = Read(s, lately || hint is not null || pieces.Any(x => x.Kind is not null || x.Switches));
            if (p.Kind is null && !p.Switches && pieces.Count == 0) { hint ??= Desk().IsMatch(s) ? CameraRole.Desk : null; continue; }
            pieces.Add(p.Kind is not null && p.Role is null && hint is not null ? p with { Role = hint } : p);
        }
        return pieces.Any(p => p.Kind is not null || p.Switches) ? Join(pieces, onPc, words, keep) : [];
    }

    /// <summary>Steps that belong together become one look: "look at my desk and tell me what's there"; "switch cameras and look at me".</summary>
    private static List<LookOrder> Join(List<Piece> pieces, bool? onPc, string words, bool keep)
    {
        var orders = new List<(LookKind Kind, string? Role, bool Named, bool Other, string Text, string? Claim)>();
        (string? Role, bool Named)? turn = null;
        foreach (var p in pieces)
        {
            if (p.Switches) { turn = (p.Role ?? turn?.Role, p.Named || turn?.Named == true); continue; }
            var last = orders.Count > 0 ? orders[^1] : default;
            if (p.Kind is not { } kind)
            {
                if (orders.Count > 0) orders[^1] = last with { Text = $"{last.Text} {p.Words}" }; // "… and is it clean?": part of the question
                continue;
            }
            if (orders.Count > 0 && turn is null && Same(last.Kind, last.Role, kind, p.Role, p.Rider))
            {
                var both = Finer(last.Kind, kind);
                orders[^1] = (both, last.Named ? last.Role : p.Role is not null && (last.Role is null || p.Named) ? p.Role : last.Role ?? p.Role, last.Named || p.Named, last.Other, $"{last.Text} {p.Words}", p.Claim ?? last.Claim);
                continue;
            }
            // Where he says to look comes before where the camera was turned to.
            var role = p.Role ?? turn?.Role;
            orders.Add((kind, role, p.Named || turn?.Named == true, turn is not null && role is null, p.Words, p.Claim));
            turn = null;
        }
        if (turn is { } left) orders.Add((LookKind.Switch, left.Role, left.Named, left.Role is null, words, null));
        // Alone, his own words are the question; of several, each gets its own.
        return [.. orders.Select(o => new LookOrder(o.Kind, o.Role, onPc, orders.Count == 1 ? words : o.Text, keep && o.Kind is not (LookKind.Switch or LookKind.Status or LookKind.Past), o.Other, o.Claim))];
    }

    private static bool Same(LookKind a, string? roleA, LookKind b, string? roleB, bool rider) =>
        a is not (LookKind.Status or LookKind.Past) && b is not (LookKind.Status or LookKind.Past)
        && (rider || roleA is null || roleB is null || roleA == roleB || b is LookKind.Holding or LookKind.Read);

    /// <summary>Of two halves of one request the one that says more: "look at me" + "what am I holding" is about what he holds.</summary>
    private static LookKind Finer(LookKind a, LookKind b)
    {
        static int Says(LookKind k) => k switch { LookKind.Changed => 7, LookKind.Still => 6, LookKind.Read => 5, LookKind.Holding => 4, LookKind.AboutMe => 3, LookKind.SeeMe => 2, LookKind.Look => 1, _ => 0 };
        return Says(b) > Says(a) ? b : a;
    }

    private static Piece Read(string s, bool lately)
    {
        var named = DeskCamera().IsMatch(s) ? CameraRole.Desk : UserCamera().IsMatch(s) ? CameraRole.User : null;
        var camera = AnyCamera().IsMatch(s);
        var other = OtherCamera().IsMatch(s);
        var desk = Desk().IsMatch(s);
        var past = Before().IsMatch(s);
        Piece Is(LookKind? kind, string? role = null, string? claim = null) => new(kind, named ?? role, named is not null, false, Rider().IsMatch(s), s, s, claim);

        if (camera && Status().IsMatch(s)) return Is(LookKind.Status);

        // Which camera: "switch cameras", "use the desk camera", "switch back", "go back to the other one".
        if (Turn().IsMatch(s) && (camera || lately && (TurnBack().IsMatch(s) || other)) && !See().IsMatch(s)) return new(null, named, named is not null, true, false, s, s);
        if (TurnTo().Match(s) is { Success: true } to && (lately || camera))
            return Is(to.Groups["me"].Success ? LookKind.SeeMe : LookKind.Look, to.Groups["me"].Success ? CameraRole.User : CameraRole.Desk);
        if (camera) s = Spaces().Replace(Through().Replace(s, " "), " ").Trim();

        // Before now: from what he remembers.
        if (Past().IsMatch(s) || past && (AmI().IsMatch(s) || Hand().IsMatch(s) || desk && Asks().IsMatch(s) || lately && Regex.IsMatch(s, "^(?:and )?(?:what|how) about ")))
            return Is(LookKind.Past, desk ? CameraRole.Desk : PastMe().IsMatch(s) || Hand().IsMatch(s) ? CameraRole.User : null);

        var me = Me().IsMatch(s) || desk is false && BodyLook().IsMatch(s);
        if (Domain().IsMatch(s)) return Is(null);
        if (Changed().IsMatch(s) && (lately || desk || me || See().IsMatch(s))) return Is(LookKind.Changed, desk ? CameraRole.Desk : me || MyBody().IsMatch(s) ? CameraRole.User : null);
        if (Still().IsMatch(s) && !Regex.IsMatch(s, @"\bsee me\b"))
        {
            if (StillMe().Match(s) is { Success: true } m && (lately || VisibleDoing().IsMatch(m.Groups["x"].Value)))
                return Is(LookKind.Still, CameraRole.User, SameThing().IsMatch(m.Groups["x"].Value) ? null : m.Groups["x"].Value.Trim());
            if (desk || lately && StillThere().IsMatch(s)) return Is(LookKind.Still, desk ? CameraRole.Desk : null, StillThing().Match(s) is { Success: true } x ? x.Groups["x"].Value.Trim() : null);
        }
        if (Reads().IsMatch(s) && !Regex.IsMatch(s, "^read (?:that|it)$") || lately && Regex.IsMatch(s, @"\bread (?:it|that)\b")) return Is(LookKind.Read, desk ? CameraRole.Desk : null);
        if (Holds().IsMatch(s)) return Is(LookKind.Holding, desk ? CameraRole.Desk : null);
        if (SeesMe().IsMatch(s)) return Is(LookKind.SeeMe, CameraRole.User);
        if (AboutMe().IsMatch(s) || AmI().IsMatch(s) && Asks().IsMatch(s) || MyBody().IsMatch(s) && AsksOfBody().IsMatch(s) && !Advice().IsMatch(s)) return Is(LookKind.AboutMe, CameraRole.User);
        if (desk && (See().IsMatch(s) || OnDesk().IsMatch(s) && Asks().IsMatch(s) || DeskState().IsMatch(s)) && !Advice().IsMatch(s)) return Is(LookKind.Look, CameraRole.Desk);
        if (me && See().IsMatch(s)) return Is(LookKind.SeeMe, CameraRole.User);
        // "Look again", "what about now?"
        if (Again().IsMatch(s) && See().IsMatch(s) || lately && Now().IsMatch(s)) return Is(LookKind.Again);
        if (Anything().IsMatch(s) || lately && WhatIsIt().IsMatch(s)) return Is(LookKind.Look);
        return Is(null);
    }

    /// <summary>
    /// It could be about something in the room ("is this tie straight?", "do you see my keys?"), and no rule is sure. Advice, prices, films, plans and the like are out, so
    /// that the camera isn't opened for them.
    /// </summary>
    public static bool MaybeVisual(string request)
    {
        var t = Normal(request);
        return t.Length > 0 && t.Split(' ').Length <= 24 && !OnScreen().IsMatch(t) && !Domain().IsMatch(t) && !Advice().IsMatch(t) && !Foreign(Trim(t)) && (Asks().IsMatch(Trim(t)) || See().IsMatch(t))
            && (See().IsMatch(t) || Desk().IsMatch(t) || MyBody().IsMatch(t) || AmI().IsMatch(t) || Around().IsMatch(t));
    }

    /// <summary>Which camera an unsure request is about.</summary>
    public static string? RoleIn(string request)
    {
        var t = Normal(request);
        return Desk().IsMatch(t) ? CameraRole.Desk : MyBody().IsMatch(t) || AmI().IsMatch(t) || Regex.IsMatch(t, @"\bdo i\b") ? CameraRole.User : null;
    }

    /// <summary>For the judge (the vision model, without a picture): few-shot, one word. Null pairs don't exist: every example has its answer.</summary>
    public static IReadOnlyList<(string Role, string Text)> Judge(string request) =>
    [
        ("system", "You sort requests. Answer yes only if answering needs eyes in this room right now: looking at the speaker's own body, clothes, hands or face, at a thing he is holding up, at his desk, or around the room. " +
            "Answer no for advice, facts, prices, buying, planning, opinions, stories, apps, screens, films, the past, or figures of speech."),
        ("user", "Is my collar crooked?"), ("assistant", "yes"), ("user", "What is a good laptop?"), ("assistant", "no"), ("user", "Anything lying on the table?"), ("assistant", "yes"), ("user", "I see your point."), ("assistant", "no"),
        ("user", "How do I tie a tie?"), ("assistant", "no"), ("user", "Which finger am I pointing with?"), ("assistant", "yes"), ("user", "What should I wear to a wedding?"), ("assistant", "no"),
        ("user", "Tell me about the history of desks."), ("assistant", "no"), ("user", "هل عيوني حمراء؟"), ("assistant", "yes"), ("user", "شنو أحسن تلفون؟"), ("assistant", "no"), ("user", request),
    ];

    /// <summary>"What colour is it?" just after an answer about a picture: it takes a new look, since a model without eyes would make it up.</summary>
    public static bool FollowsUp(string request)
    {
        var t = Normal(request);
        return FollowUp().IsMatch(t) && !NotSeen().IsMatch(t);
    }

    /// <summary>It leans on something said before: "how much does it cost?"</summary>
    public static bool PointsBack(string request) => Pointer().IsMatch(Normal(request));

    /// <summary>The language model says what it sees. It has no eyes: that's an old answer, or made up.</summary>
    public static bool ClaimsSight(string reply) => Claims().IsMatch(reply.Replace('’', '\''));

    /// <summary>A look around with no question of its own.</summary>
    private static bool Plain(string question)
    {
        var t = Normal(question);
        return !Regex.IsMatch(t, @"\p{IsArabic}") && !Word().Matches(t).Any(m => !Filler().IsMatch(m.Value));
    }

    private static string Normal(string request)
    {
        var t = request.ToLowerInvariant().Replace('’', '\'').Replace('‘', '\'');
        t = Regex.Replace(t, @"[.!?،؛؟;:,\n]+", " | ");
        if (Regex.IsMatch(t, @"\p{IsArabic}")) t = VisionArabic.Gloss(t);
        t = Spaces().Replace(NotWord().Replace(t, " "), " ").Trim(' ', '|');
        t = Regex.Replace(Regex.Replace(t, @"\bwhats\b", "what's"), @"\bim\b", "i'm");
        return Trim(t);
    }

    private static string Trim(string s) => Tail().Replace(Lead().Replace(s.Trim(' ', '|'), ""), "").Trim(' ', '|');

    /// <summary>Something to do that isn't a look, so that "tell me what you see and tell me a joke" are two things.</summary>
    public static bool OtherThing(string said) => Foreign(Normal(said));

    /// <summary>An order for somebody else: the desktop, the agenda, the music. Never when it's about a camera.</summary>
    private static bool Foreign(string s) => OtherOrder().IsMatch(s) && !(AnyCamera().IsMatch(s) && Turn().IsMatch(s));

    private const string Cam = @"(?:web)?cam(?:era)?s?";
    private const string Body = @"(?:hands?|fingers?|thumbs?|fists?|arms?|face|hair|beard|m[ou]+stache|eyes?|head|nose|teeth|shirt|t ?shirt|hoodie|sweater|jacket|coat|suit|clothes|clothing|outfit|glasses|hat|cap|tie|collar|scarf|shoes?|socks?|watch|ring|expression|posture|smile|gesture|pose)";
    private const string Visible = @"(?:holding|wearing|showing|sitting|standing|lying|laying|kneeling|smiling|frowning|laughing|crying|waving|pointing|raising|lifting|making|giving|carrying|touching|scratching|covering|drinking|eating|facing|leaning|walking|dancing|sleeping|yawning|blinking|crossing|clapping|nodding|visible|alone|(?:in|out of) (?:the |your )?(?:frame|picture|view|shot|image)|looking (?:at you|at the camera|tired|away|down|up|left|right|ok|okay|good))";
    private const string DeskWord = @"(?:desk|table|tabletop|workbench|work ?space|work ?station|work area)";

    [GeneratedRegex(@"[^\w\s'|]")] private static partial Regex NotWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[\p{L}']+")] private static partial Regex Word();
    [GeneratedRegex(@"^(?:(?:hey|hi|hello|ok|okay|alright|all right|so|now|and|then|but|well|um|uh|please|jarvis|quickly|just|sir|actually|also|first|next|finally|great|good|thanks|thank you|no|yes|yeah|cool|perfect)\s+(?:\|\s*)?)+(?=\S)")] private static partial Regex Lead();
    [GeneratedRegex(@"(?:\s+(?:please|for me|jarvis|thanks|thank you|sir|then))+$")] private static partial Regex Tail();
    // A new step starts at a stop, at "then", or at an "and" with a verb or a question after it: "my phone and keys on my desk" stays whole.
    [GeneratedRegex(@"\s*\|\s*(?:and\s+|then\s+)*|\s+(?:and then|then|after that|afterwards)\s+|\s+(?:and|but)\s+(?=(?:also |please |just |quickly |can you |could you |will you )*(?:look|see|watch|take|have|tell|say|describe|show|read|check|scan|switch|swap|change|flip|use|go|turn|come|give|let|explain|identify|name|count|compare|spot|find|what|what's|which|who|who's|where|where's|how|is|are|am|do|does|did|can|was|set|remind|open|close|play|pause|stop|start|run|add|send|create|make|put|move|mute|unmute|search|call|write|save|wake|tidy)\b)")]
    private static partial Regex Joints();
    [GeneratedRegex(@"\b(?:screen|screenshot|monitor|window|page|tab|desktop|website|article|e ?mails?|message|file|document called|clipboard|notification|error|logs?)s?\b")] private static partial Regex OnScreen();
    [GeneratedRegex(@"^(?:(?:can|could|would|will) you )?(?:remind|remember|open|close|play|pause|resume|set|add|create|schedule|run|start|stop|send|delete|cancel|notify|alert|translate|convert|search|google|research|call|phone|text|type|click|press|minimi[sz]e|maximi[sz]e|mute|unmute|wake|restart|reboot|shut|launch|install|order|write|increase|lower|save|arrange|look up|turn (?:it )?(?:on|off|up|down)|turn (?:the|my) (?!other|cam|web)|every|at \d|in \d+|when(?:ever)? (?!did|was|were|have)|if|tell (?:me |us )?(?:a|an|another|some))\b")] private static partial Regex OtherOrder();
    /// <summary>Things that change, go wrong and are looked at, but not with a camera.</summary>
    [GeneratedRegex(@"\b(?:servers?|containers?|docker|websites?|internet|wi ?fi|network|github|code|commit|version|settings|updates?|price|weather|news|tasks?|calendar|schedule|agenda|reminders?|meeting|music|song|movie|film|video|playlist|volume|battery|disk|cpu|gpu|ram|memory|app|automations?|workflows?|n8n|briefing|assignments?|homework|routine|project)\b")] private static partial Regex Domain();
    [GeneratedRegex(@"\b(?:(?:on|at|from|through|via|using|to|with)\s+)?(?:my|the)\s+(?:main |gaming |windows )?(?:pc|computer)(?:'s)?\b")] private static partial Regex PcPlace();
    [GeneratedRegex(@"\b(?:on|at|from|through|via|using|to|with)\s+(?:the|this|my)\s+(?:home )?server(?:'s)?\b|\b(?:the|this) server's\b")] private static partial Regex ServerPlace();
    [GeneratedRegex(@"^remember (?<x>(?:what|how|who|this|where)\b(?! (?:i|we|you) (?:said|told|asked)).*)$")] private static partial Regex KeepIt();

    [GeneratedRegex(@"\b(?:" + DeskWord + @"|object|microsoft|lifecam|other side)(?:'s)? " + Cam + @"\b|\b" + Cam + @" (?:on|over|above|at|facing|for|that looks at|looking at|pointed at|pointing at) (?:my |the )?" + DeskWord + @"\b")] private static partial Regex DeskCamera();
    [GeneratedRegex(@"\b(?:logitech|brio|front|face|user|user facing|front facing|main|person)(?:'s)? " + Cam + @"\b|\b" + Cam + @" (?:on|at|facing|for|that looks at|looking at|pointed at|pointing at) me\b")] private static partial Regex UserCamera();
    [GeneratedRegex(@"\b" + Cam + @"\b")] private static partial Regex AnyCamera();
    [GeneratedRegex(@"\b(?:the )?(?:other|second|previous|first|last|opposite) (?:one|side|view|angle|" + Cam + @")\b|\b" + Cam + @" other\b")] private static partial Regex OtherCamera();
    [GeneratedRegex(@"\b(?:through|from|with|using|via|on|in|at|into)\s+(?:(?:the|my|your|that|this|other)\s+)+(?:[a-z]+ ){0,2}" + Cam + @"\b")] private static partial Regex Through();
    [GeneratedRegex(@"\b(?:switch|change|swap|flip|toggle|rotate|turn|use|using|select|pick|choose|go|jump|move|cut|try|back|activate|give me|put)\b")] private static partial Regex Turn();
    [GeneratedRegex(@"^(?:(?:can|could|would|will) you )?(?:switch|change|swap|flip|toggle|go|turn|jump|move)(?: it| them)?(?: back| over| around| sides?| views?| angles?)+(?: again| now)?$|^(?:switch|swap|flip)(?: again| now)?$")] private static partial Regex TurnBack();
    [GeneratedRegex(@"^(?:(?:can|could|would|will) you )?(?:(?:switch|change|go|turn|jump|move|come|cut)(?: it)?(?: back| over| around)?|back|return) (?:to|on|onto|at) (?:(?<me>me|my face)|(?:my|the) " + DeskWord + @")(?: again| now)?$")] private static partial Regex TurnTo();
    [GeneratedRegex(@"^(?:(?:are|is) .*\b(?:connected|working|on|online|available|ready|plugged in|ok|okay|broken)|(?:what|which|how many) (?:" + Cam + @") (?:do you have|are there|are connected|are you using|can you use|is this|is that|is on|is active)|which " + Cam + @"|(?:check|how are|what's the status of) (?:the |my |your |both )*" + Cam + @"(?: status)?|" + Cam + @" status|(?:turn on|start|open) (?:the|your|my) " + Cam + @"|do (?:the|your|my) " + Cam + @" work)(?: now)?$")] private static partial Regex Status();

    [GeneratedRegex(@"\b(?:see|seeing|look|looks|looking|view|viewing|watch|watching|observe|spot|notice|glance|gaze|peek|peep|describe|inspect|examine|scan|check|show me|identify|recogni[sz]e|visible|picture of|photo of|snapshot)\b")] private static partial Regex See();
    [GeneratedRegex(@"\b(?:my|the|this|that|your) (?:[a-z]+ )?" + DeskWord + @"\b(?! (?:tennis|of contents))")] private static partial Regex Desk();
    [GeneratedRegex(@"\b(?:on|at|over|across|under|near|next to) (?:my|the|this|that) (?:[a-z]+ )?" + DeskWord + @"\b|\b" + DeskWord + @" have\b")] private static partial Regex OnDesk();
    [GeneratedRegex(@"^(?:is|are|does|do|how (?:is|does|messy|clean|tidy)|how's|what(?:'s| is| does)|what's up with)\b.*\b(?:clean|tidy|messy|empty|clear|organi[sz]ed|cluttered|dirty|look|looks|looking|full|like)\b")] private static partial Regex DeskState();
    [GeneratedRegex(@"\b(?:see|seeing|spot|watch|watching|view|viewing|describe|observe|observing|check out|checking out|(?:look|looking|glance|peek|gaze|stare)(?: (?:back|over|again|now|directly|straight))* (?:at|to|on|toward|towards)|focus on|check(?:ing)? (?:on|up on)|picture of|photo of|snapshot of|view of) (?:me|myself)\b(?! (?:as|the|a|an|some)\b)|\bwhat (?:do|does|would) i look like\b")] private static partial Regex Me();
    [GeneratedRegex(@"\b(?:look|looking|glance|peek|zoom)(?: (?:back|over|again|now))* (?:at|on|in on) my (?:[a-z]+ ){0,2}" + Body + @"\b")] private static partial Regex BodyLook();
    [GeneratedRegex(@"^(?:(?:can|do|could) you (?:still |even |actually )?see (?:me|us|my face)\b.*|am i (?:still )?(?:visible|(?:in|out of) (?:the |your )?(?:picture|frame|view|shot|image))(?: now)?|(?:take a |have a )?look at me(?: (?:again|now|please|once more|one more time))*)$")] private static partial Regex SeesMe();
    [GeneratedRegex(@"\bmy (?:[a-z]+ ){0,2}" + Body + @"\b|\b(?:this|these) (?:" + Body + @")\b")] private static partial Regex MyBody();
    [GeneratedRegex(@"^(?:what(?:'s| is| are)? (?:colou?r|kind|sort|type|size|brand|wrong|on|in|around|behind)|(?:is|are) (?:there |my |this |these )|how (?:is|are|does|do|many)|which|whose|describe|look|see|check|(?:can you |do you |could you )?(?:see|describe|tell me|spot|look|check|count)|does (?:my|this)|do (?:my|these))\b")] private static partial Regex AsksOfBody();
    [GeneratedRegex(@"\b(?:am i|are we|i'm|i am|we're|was i|i was|have i been) (?:still |currently |now |just |right now |even )*(?:doing(?! (?:wrong|tomorrow|today|tonight|this|next|on|at|after|with my))|" + Visible + @")\b(?! (?:a |the |my )?(?:meeting|call|party|conference|event|trip|speech|presentation|decision|plan))")] private static partial Regex AmI();
    [GeneratedRegex(@"^(?:" + Visible + @"|doing)\b")] private static partial Regex VisibleDoing();
    [GeneratedRegex(@"\b(?:in|inside|with) (?:my|this|the) (?:left |right |other |both )?hands?\b")] private static partial Regex Hand();
    [GeneratedRegex(@"^(?:(?:can|could|do|would) you )?(?:please )?(?:(?:see|tell(?: me)?|know|look at|guess|describe|say|identify|name|explain) )?(?:again )?(?:(?:what|which)\b.*\b(?:i'm|am i|i am|are we|we're) (?:still |currently |now |just )?(?:holding|showing(?: you)?|carrying)\b.*|what(?:'s| is| do i have| have i got| i have| i've got| i've)?\b.*\bin my (?:left |right |other |both )?hands?\b.*|(?:this|the) (?:thing|object|item) (?:that )?(?:i'm|i am|am i) (?:holding|showing)\b.*)$|^(?:am i|do i|have i) (?:holding|have|got) (?:something|anything)\b.*\b(?:hands?|now|up)?$")] private static partial Regex Holds();
    [GeneratedRegex(@"^(?:how do i look(?: today| like| now| tonight)?|how does (?:this|my (?:outfit|hair)) look(?: on me)?|do i (?:look|seem|appear) .+|who(?:'s| is) (?:behind|next to|beside|with) me|what(?:'s| is) (?:behind|next to|beside) me|how many fingers\b.+|(?:is|are) (?:there )?(?:any ?one|any ?body|some ?one|some ?body|people)(?: else)? (?:here|in (?:the|this|my) room|with me|behind me|next to me|beside me|around)|how many (?:people|persons|of us) (?:are (?:here|there|we|in (?:the|this|my) room)|can you see|do you see|is here)|who(?:'s| is) (?:here|in (?:the|this|my) room)|is anyone (?:here|behind me|the room))(?: now| right now)?$")] private static partial Regex AboutMe();
    [GeneratedRegex(@"\bread (?:out )?(?:(?:to me|out loud|aloud|for me) )?(?:me )?(?:this|that|what(?:'s| is| it| this| that)?|the (?:text|label|paper|note|letter|box|book|card|receipt|sign|packet|bottle|writing|handwriting|title|cover)|my (?:handwriting|note|notes|paper|letter)|it from)\b(?! (?:to|book by))|\bread .*\bon (?:my|the) " + DeskWord + @"\b|\bwhat(?:'s| is| does| do)?\b.*\b(?:written|(?:this|it|that|the (?:label|paper|note|letter|box|book|card|receipt|sign|bottle|packet)|this [a-z]+) says?|say on (?:this|it))\b|^what does (?:this|it|(?:the|this|that) (?:label|paper|note|letter|box|book|card|receipt|sign|bottle|packet)) say$|\b(?:this|the|that) (?:label|paper|note|letter|box|book|card|receipt|sign|bottle|packet) says?\b")] private static partial Regex Reads();
    [GeneratedRegex(@"^(?:(?:tell me |show me |can you see |do you see |can you tell(?: me)? |did you notice |do you notice |see |notice |spot |check |look(?: at)? )?(?:and )?(?:(?:what|which|who|how|if|whether|where|has|have|did|is|are|any|anything|something)\b.*\b(?:changed?|changing|different|difference|differences|new|missing|gone|moved?|removed?|added|take away|took away)\b)|(?:spot|find|see|notice|look for) (?:the |any |a )?(?:changes?|differences?)|any (?:changes?|differences?)|anything (?:changed|different|new|missing)|(?:do you )?(?:see|notice) (?:any ?thing|something) (?:different|new|missing|changed)|(?:look at )?(?:what )?changed|compare (?:it|that|this|them|now).*).*$")] private static partial Regex Changed();
    [GeneratedRegex(@"\b(?:still|any ?more|the same(?: thing)?)\b")] private static partial Regex Still();
    [GeneratedRegex(@"\b(?:am i|are we|i'm|i am) (?:still |even |now )*(?<x>.+?)(?: any ?more| still| now)*$")] private static partial Regex StillMe();
    [GeneratedRegex(@"^(?:doing|making|giving|showing|holding|wearing|there|here)(?: (?:it|that|this|so|them|one|the same(?: (?:thing|gesture|sign|pose))?|that (?:gesture|sign|pose|thing)|you|(?:am i|doing) .*))?$")] private static partial Regex SameThing();
    [GeneratedRegex(@"\b(?:is|are|it's|do you see|can you see|does)\b.*\b(?:it|that|this|they|those|these|the|my|there|same)\b")] private static partial Regex StillThere();
    [GeneratedRegex(@"\b(?:is|are|see) (?<x>(?:the|my|a|an) (?!same)[a-z]+(?: [a-z]+){0,2}?) (?:still|there|on|here)\b|\bstill see (?<x>(?:the|my|a|an) [a-z]+(?: [a-z]+)??)(?: on| there|$)")] private static partial Regex StillThing();

    [GeneratedRegex(@"^(?:(?:and |but |so )?(?:do you remember |tell me |can you tell me |remember )?(?:what|who|which|where|when|how)\b.*\b(?:did|have|had) (?:you|i|we) (?:last |just |already |ever )?(?:seen?|notice|spot|look(?:ed)? at|have (?:on|in)|hold|wear|show)\b.*|(?:did|have) you (?:just |ever |already )?(?:seen?|notice|spot) (?:me|my|anyone|anything|what|on|that i|how)\b.*|(?:do you remember |tell me )?(?:what|which|who|how many|where|was|were) (?:else )?(?:thing |colou?r )?(?:was|were)?\b.*\b(?:was|were) (?:i|you) (?:doing|" + Visible + @"|seeing|looking at)\b.*|(?:do you remember |tell me )?(?:(?:what|which|who|how many|where)\b.*\b(?:was|were)|was|were)\b.*\b(?:(?:on|at) (?:my|the) " + DeskWord + @"|in my (?:left |right )?hands?|behind me)\b.*|was i (?:just |already )?" + Visible + @"\b.*|when (?:did|was) .*\b(?:see me|saw me|look at me|see my " + DeskWord + @"|look at my " + DeskWord + @")\b.*|(?:the )?last time you (?:saw|looked)\b.*|.*\byou (?:saw|looked at|noticed) (?:last time|before|earlier|yesterday|this morning)\b.*)$")] private static partial Regex Past();
    [GeneratedRegex(@"\b(?:was i|were we|did i|i was|see me|saw me|look at me|wearing|holding|my (?:hand|face|shirt|hair))\b")] private static partial Regex PastMe();
    [GeneratedRegex(@"\b(?:before|earlier|previously|last time|yesterday|this morning|(?:a|one|two|five|ten|\d+|few) (?:minutes?|moment|while|hours?|seconds?|bit) ago|just now)\b")] private static partial Regex Before();

    [GeneratedRegex(@"^(?:(?:can|could|would|will|do|did) you |please |and |i want you to |i'd like you to |i need you to )*(?:what|what's|which|who|who's|whose|where|where's|how|is|are|am|do|does|did|was|were|can|could|any|anything|tell|show|describe|see|look|looking|check|guess|find|spot|count|name|identify|explain|say|know|have|take)\b")] private static partial Regex Asks();
    [GeneratedRegex(@"^(?:(?:can|could|would) you )?(?:tell|describe|say|explain|let me know|show me|report|what|what's|how many|is|are|and)\b")] private static partial Regex Rider();
    [GeneratedRegex(@"\b(?:again|once more|one more time|another (?:look|picture|photo|glance)|second look|re ?check|look now|check now)\b")] private static partial Regex Again();
    [GeneratedRegex(@"^(?:(?:and |so |but )?(?:(?:what|how) (?:about|is it|does it look|do i look|do you see) )?(?:right )?now|(?:what|how) about (?:this|that|it|these|this one|that one|this thing|me|here)(?: now)?|(?:and )?this(?: one| thing)?(?: now)?|again|once more|one more time|try again|(?:do|check) (?:it|that) again)$")] private static partial Regex Now();
    [GeneratedRegex(@"^(?:what|who|where) (?:is|are|was) (?:it|that|this|those|these|they|there)\b.*$|^what's (?:it|that|this|there)\b.*$")] private static partial Regex WhatIsIt();
    [GeneratedRegex(@"^(?:(?:can you |could you |will you |please )*(?:tell me |describe |show me |say |explain )?(?:exactly |everything )?(?:what|where|everything|anything|all)(?: else| all)?(?: that)? (?:(?:can|do|are|did) )?you(?:'re| are)? (?:now |currently |actually )?(?:can |could )?(?:see|seeing|looking at|spot|notice|observe)(?: (?:now|here|there|right now|at the moment|around|around (?:me|you|here)|again|in front of (?:you|me)|in (?:the|this|my) (?:room|picture|view|image|frame)|with your eyes|over there))*|what(?:'s| is) (?:this|that)(?: thing| object| item| here| i'm showing you)?|what (?:thing|object|item) is (?:this|that)|what am i looking at|(?:can you |could you |please )*(?:take|have|get|grab|snap|do) (?:a|an|another|one more) (?:quick |good |close |closer |fresh |new |second )*(?:look|picture|photo|glance|peek|snapshot|scan)(?: around(?: the room)?| at (?:this|that|it|the room)| here| now| again)*|(?:can you |could you |please )*look(?: (?:around(?: (?:the|this|my) room| here| you)?|here|there|now|at (?:this|that|these|those|it|what i(?:'m| am) .+|the (?:room|floor|wall|door|sofa|couch|bed|rug|carpet|shelf|chair|plant|cat|dog|box|thing|object|cup|bottle|bag)|this .+)|closely|closer|carefully|through))*|(?:can you |could you |please )*(?:describe|scan|check out|view|identify) (?:this|that|it|the (?:room|view|scene|surroundings|picture|area)|my (?:room|surroundings)|this (?:room|view|scene|object|thing))|what(?:'s| is) (?:in front of|around|near) (?:you|me)|what(?:'s| is) (?:happening|going on|there)(?: (?:here|in (?:the|this|my) room|in front of (?:you|me)))|how does (?:the|my|this) room look|what (?:does|do) (?:the|my|this) (?:room|place) look like|is anything in front of (?:you|me)|this|do you see|do you see now|what (?:do you see|you see) .{0,12}(?:here|there|now))$")] private static partial Regex Anything();
    [GeneratedRegex(@"\b(?:here|in front of (?:you|me)|behind me|next to me|around (?:me|here)|in (?:the|this|my) room|this|these|that|there)\b")] private static partial Regex Around();
    [GeneratedRegex(@"^(?:how (?:do|can|could|should|would|to|far|much|long|often|fast)\b(?! i (?:look|seem|appear))|why|should|what should|what would|explain|tell me (?:about|a|how|why)|what(?:'s| is| are) (?:the |a |some )?(?:best|cheapest|good|meaning|history|price|point|difference between|capital)|who (?:invented|wears|made|was|won)|what (?:does|do) (?!my|this|the|it|that|these|i\b|you)|where can i|is it (?:ok|okay|safe|normal|good|bad)|when)\b|\b(?:best|better|buy|bought|price|cost|cheap|expensive|history|recommend|suggest|tomorrow|next (?:week|month|year)|meaning|movies?|films?|songs?|story|recipe|you mean|i mean|future|point of view|makes sense|plan|idea|i see|see you|see ya|hurts?|pain|itchy|doctor|need a|want a|want to|i need|like to)\b")] private static partial Regex Advice();

    [GeneratedRegex(@"^(?:and |so |but )?(?:what|which|who|how (?:many|big|old|much)|is|are|was|does|do|can you (?:see|read|tell)|where|describe|read)\b.*\b(?:it|its|it's|that|this|these|those|they|them|he|there|one|ones|next to|behind|left|right|colou?r|brand)\b")] private static partial Regex FollowUp();
    [GeneratedRegex(@"\b(?:cost|price|weather|time is it|news|remind|server|volume|play|open|close|invented|history|capital|mean|means|doing today|tomorrow|yesterday)\b")] private static partial Regex NotSeen();
    [GeneratedRegex(@"\b(?:it|its|that|this|these|those|they|them|one)\b")] private static partial Regex Pointer();
    [GeneratedRegex(@"\bi (?:can |do |still |now |also )*see (?:you|that you|a|an|your|the|some|no|nothing|two|three|several)\b|\b(?:you are|you're) (?:currently |still |now |also |\w+ly )*(?:sitting|standing|wearing|holding|giving a|smiling|waving|looking at|lying|showing)\b|\b(?:switching|switched) (?:the |to the |to )?(?:\w+ )?cameras?\b|\bin the (?:picture|image|photo)\b|\b(?:on your desk,? (?:there|i|is|are)|your desk (?:has|is|shows|looks))\b", RegexOptions.IgnoreCase)] private static partial Regex Claims();
    [GeneratedRegex(@"^(?:please|jarvis|hey|ok|okay|so|and|then|now|again|once|more|one|time|right|just|also|still|can|could|would|will|you|your|do|did|are|is|be|i|i'm|me|my|myself|we|us|the|a|an|this|that|it|there|here|what|what's|whats|where|everything|anything|thing|things|see|seeing|look|looks|looking|tell|describe|show|say|report|explain|check|scan|view|watch|watching|notice|observe|remember|take|have|get|give|quick|good|close|closer|new|fresh|another|second|picture|photo|image|snapshot|glance|peek|at|on|in|of|to|for|from|through|with|using|via|over|around|front|room|desk|table|desktop|workspace|workbench|side|other|camera|cameras|cam|webcam|logitech|microsoft|main|switch|switching|change|swap|flip|turn|use|go|back|come|move|exactly|currently|moment|sir|thanks|thank|doing|up|let|know|carefully|closely|all|about|both|well|clearly|sitting|lying|placed)$")] private static partial Regex Filler();
}
