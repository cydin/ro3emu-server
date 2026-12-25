using System.Text;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>What a player tells his companions in the party chat.</summary>
internal enum BotOrder { Follow, Stay, Attack, Passive, Free, Save, AllOut, Stack, Spread, Tank, Damage, Leave, Help }

/// <summary>What a companion does in a party.</summary>
internal enum BotDuty { Damage, Tank, Healer }

/// <summary>
/// Reads an order from a chat line, in English: a short line that starts with one of the phrases, at most two
/// words longer, so ordinary talk is not taken for one. A bot's name or a role before it ("healer wait") gives it to
/// that bot only. All of it is ours (inferred).
/// </summary>
internal static class BotOrders
{
    private const int MoreWords = 2;

    /// <summary>In this order: a phrase another one starts with comes after it.</summary>
    private static readonly (BotOrder Order, string[] Phrases)[] Phrases =
    [
        (BotOrder.Save, ["save skills", "save skill", "no big skills", "dont use big skills"]),
        (BotOrder.Passive, ["stop attacking", "stop attack", "dont attack", "hold fire", "passive"]),
        (BotOrder.AllOut, ["use all skills", "all out", "burst"]),
        (BotOrder.Tank, ["be tank", "tank it"]),
        (BotOrder.Damage, ["be dps"]),
        (BotOrder.Attack, ["attack", "kill", "focus"]),
        (BotOrder.Stay, ["dont follow", "stay", "wait", "stop"]),
        (BotOrder.Follow, ["follow", "come"]),
        (BotOrder.Stack, ["stack", "group up"]),
        (BotOrder.Spread, ["spread"]),
        (BotOrder.Free, ["reset", "as usual"]),
    ];

    /// <summary>These only as the whole line.</summary>
    private static readonly (BotOrder Order, string[] Lines)[] Lines =
    [
        (BotOrder.Leave, ["leave party", "leave the party", "go home"]),
        (BotOrder.Help, ["commands", "bot help"]),
    ];

    private static readonly (string Word, BotDuty? Duty)[] Groups =
        [("all", null), ("bots", null), ("bot", null), ("tank", BotDuty.Tank), ("healer", BotDuty.Healer), ("dps", BotDuty.Damage)];

    /// <summary>The order in <paramref name="line"/> for a bot of this name and duty; null: none, or not for it.</summary>
    internal static BotOrder? Read(string line, string name, BotDuty duty)
    {
        if (line.Contains('?')) return null;
        string text = Plain(line), own = Plain(name);
        if (Of(text) is { } everyone) return everyone;
        if (own.Length > 0 && text.StartsWith(own + " ", StringComparison.Ordinal)) return Of(text[(own.Length + 1)..]);
        foreach (var (word, of) in Groups)
            if (text.StartsWith(word + " ", StringComparison.Ordinal)) return of == null || of == duty ? Of(text[(word.Length + 1)..]) : null;
        return null;
    }

    private static BotOrder? Of(string text)
    {
        foreach (var (order, lines) in Lines) if (lines.Contains(text)) return order;
        foreach (var (order, phrases) in Phrases)
            foreach (string phrase in phrases)
                if (text == phrase || text.StartsWith(phrase + " ", StringComparison.Ordinal) && Words(text[phrase.Length..]) <= MoreWords) return order;
        return null;
    }

    internal static int Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Lower case letters and digits, single spaces between words.</summary>
    internal static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (char c in text.Replace("'", "", StringComparison.Ordinal))
            if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
            else if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        return plain.ToString().TrimEnd();
    }
}
