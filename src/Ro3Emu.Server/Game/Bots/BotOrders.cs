using System.Text;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>What a player tells his companions in the party chat.</summary>
internal enum BotOrder { Follow, Stay, Attack, Passive, Free, Save, AllOut, Stack, Spread, Tank, Damage, Leave, Help }

/// <summary>What a companion does in a party.</summary>
internal enum BotDuty { Damage, Tank, Healer }

/// <summary>
/// Reads an order from a chat line, in Malay or English: a short line that starts with one of the phrases, at most two
/// words longer, so ordinary talk is not taken for one. A bot's name or a role before it ("healer tunggu") gives it to
/// that bot only. All of it is ours (inferred).
/// </summary>
internal static class BotOrders
{
    private const int MoreWords = 2;

    /// <summary>In this order: a phrase another one starts with comes after it.</summary>
    private static readonly (BotOrder Order, string[] Phrases)[] Phrases =
    [
        (BotOrder.Save, ["jangan guna skill besar", "jangan guna skill", "simpan skill", "jimat skill", "jimat", "save skill", "no big skills"]),
        (BotOrder.Passive, ["jangan serang", "jangan attack", "berhenti serang", "stop serang", "stop attack", "dont attack", "hold fire", "pasif", "passive"]),
        (BotOrder.AllOut, ["guna semua skill", "guna skill besar", "guna skill", "all out", "burst"]),
        (BotOrder.Tank, ["jadi tank", "be tank", "tank it"]),
        (BotOrder.Damage, ["jadi dps", "be dps"]),
        (BotOrder.Attack, ["serang", "attack", "bunuh", "kill", "fokus", "focus", "hentam", "pukul"]),
        (BotOrder.Stay, ["jangan ikut", "tunggu", "stay", "wait", "stop", "berhenti", "tahan"]),
        (BotOrder.Follow, ["ikut", "follow", "jom", "sini", "mari", "come"]),
        (BotOrder.Stack, ["rapat", "berkumpul", "kumpul", "stack"]),
        (BotOrder.Spread, ["berpecah", "pecah", "sebar", "spread"]),
        (BotOrder.Free, ["bebas", "macam biasa", "normal", "reset"]),
    ];

    /// <summary>These only as the whole line.</summary>
    private static readonly (BotOrder Order, string[] Lines)[] Lines =
    [
        (BotOrder.Leave, ["balik", "balik dulu", "keluar party", "leave party", "go home"]),
        (BotOrder.Help, ["arahan", "commands", "bot help", "bantuan bot"]),
    ];

    private static readonly (string Word, BotDuty? Duty)[] Groups =
        [("semua", null), ("all", null), ("bot", null), ("tank", BotDuty.Tank), ("healer", BotDuty.Healer), ("dps", BotDuty.Damage)];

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
