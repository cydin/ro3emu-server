namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// What bots say: a few fixed lines in English. They answer what a player says to them and what happens in their party, and
/// say that they are bots when asked. Ours (inferred).
/// </summary>
internal static class BotTalk
{
    internal const string Orders = "follow, stay, attack, stop attack, save skill, all out, stack, spread, be tank, be dps, reset, leave party";

    internal static string Hello => Pick("hi all", "hi", "hey, let's go");
    internal static string Yes => Pick("ok", "okay", "sure", "k");
    internal static string Thanks => Pick("ty", "thanks", "thx");
    internal static string Won => Pick("gg", "gg wp", "nice one");
    internal static string Down => Pick("ouch", "oops", "i'm down");
    internal static string Bye => Pick("ok, bye", "see you", "bye");
    internal static string Lost => Pick("hmm", "not sure what you mean", "type \"commands\" in party chat");

    private static readonly string[] Hi = ["hi", "hello", "hey", "yo", "hii"], Ty = ["ty", "tq", "thx", "thanks", "thank"],
        Good = ["gg", "ggwp", "nice"], Sorry = ["sorry"], Gone = ["bye", "afk"], Level = ["level", "lvl", "lv"], Job = ["job", "class"],
        Bot = ["bot", "robot", "npc", "ai"], Asks = ["are", "is", "u", "you", "what", "which", "your"];

    /// <summary>The answer to a player's line, or null when it says nothing to a bot.</summary>
    internal static string? Answer(string line, int level, string job)
    {
        string[] words = BotOrders.Plain(line).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string[] any) => words.Any(any.Contains);
        bool asked = line.Contains('?') || Has(Asks);
        if (words.Length is 0 or > 8) return null;
        if (Has(Bot) && asked) return Pick("yes, i'm one of the server's bots", "yes, a bot. type \"commands\" to see what i do");
        if (Has(Level) && asked) return Pick($"lvl {level}", $"i'm level {level}");
        if (Has(Job) && asked && job.Length > 0) return job;
        if (Has(Hi)) return Pick("hi", "hello", "hey");
        if (Has(Ty)) return Pick("np", "you're welcome");
        if (Has(Good)) return Pick("gg", "hehe", "nice");
        if (Has(Sorry)) return Pick("no worries", "it's fine");
        if (Has(Gone)) return Pick("bye", "see you");
        return null;
    }

    private static string Pick(params string[] lines) => lines[Random.Shared.Next(lines.Length)];
}
