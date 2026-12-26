using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

public enum MemoryOrderKind { Remember, Recall, Forget, ForgetAll }

/// <summary>A plain memory order: what to do, and the fact or topic ("" for everything).</summary>
public sealed record MemoryOrder(MemoryOrderKind Kind, string Text);

/// <summary>
/// "Remember that …", "what do you remember about …?" and "forget …", understood without the model, so they work with a
/// small model or none. The facts themselves are kept by <see cref="Jarvis.Core.Chat.LongTermMemory"/>, as on the PC.
/// </summary>
public static partial class MemoryOrders
{
    public static MemoryOrder? Parse(string request)
    {
        var t = Polite().Replace(request.Trim(), "").Trim().TrimEnd('.', '!', '?').Trim();
        if (Everything().IsMatch(t)) return new MemoryOrder(MemoryOrderKind.ForgetAll, "");
        if (RecallAll().Match(t) is { Success: true } recall) return new MemoryOrder(MemoryOrderKind.Recall, recall.Groups["topic"].Value.Trim());
        // "Remember to call mum" is a reminder and "remember when we…" is talk: neither is a fact to keep.
        if (Remember().Match(t) is { Success: true } keep) return new MemoryOrder(MemoryOrderKind.Remember, keep.Groups["fact"].Value.Trim());
        // "Forget it" and "forget about that" mean never mind.
        if (Forget().Match(t) is { Success: true } drop && !NeverMind().IsMatch(drop.Groups["what"].Value))
            return new MemoryOrder(MemoryOrderKind.Forget, drop.Groups["what"].Value.Trim());
        return null;
    }

    [GeneratedRegex(@"^(?:(?:please|okay|ok|hey|jarvis|can you|could you)[\s,]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Polite();

    [GeneratedRegex(@"^forget\s+(?:everything|all)(?:\s+(?:you know|you remember|i(?:'ve)? told you)(?:\s+about me)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Everything();

    [GeneratedRegex(@"^(?:what|tell me what)\s+(?:do\s+)?you\s+remember(?:\s+about\s+(?:me$|(?<topic>.+)))?$|^what\s+have\s+i\s+(?:told|asked)\s+you\s+to\s+remember(?:\s+about\s+(?:me$|(?<topic>.+)))?$|^what\s+do\s+you\s+know\s+about\s+me$|^(?:show|list|read|tell)\s+(?:me\s+)?(?:everything|all|what)\s+(?:that\s+)?you(?:'ve)?\s+(?:remember(?:ed)?|know\s+about\s+me|stored)$|^(?:show|list|read)\s+(?:me\s+)?(?:your|my)\s+memor(?:y|ies)$|^what(?:'s|\s+is)\s+in\s+your\s+memory$", RegexOptions.IgnoreCase)]
    private static partial Regex RecallAll();

    [GeneratedRegex(@"^(?:remember|keep in mind|don't forget)(?!\s+(?:to|when|how|if|me|him|her|them|it|this|the time)\b)(?:\s+that)?[\s,:]+(?<fact>.*\s.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Remember();

    [GeneratedRegex(@"^forget\s+(?:about\s+|that\s+|what i (?:said|told you) about\s+)?(?<what>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Forget();

    [GeneratedRegex(@"^(?:it|that|this|about it|about that|to\b.*|me|you)$", RegexOptions.IgnoreCase)]
    private static partial Regex NeverMind();
}
