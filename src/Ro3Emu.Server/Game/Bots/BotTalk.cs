namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// What bots say: a few fixed lines, in the language of Ro3Emu:SoloWorld:Language ("ms" or "en"). They answer what a
/// player says to them and what happens in their party, and say that they are bots when asked. Ours (inferred).
/// </summary>
internal sealed class BotTalk(string language)
{
    private readonly bool _malay = !language.Equals("en", StringComparison.OrdinalIgnoreCase);

    internal string Hello => Pick(["hai semua", "hi", "salam", "hai, jom"], ["hi all", "hi", "hey, let's go"]);
    internal string Yes => Pick(["ok", "okay", "baik", "k"], ["ok", "okay", "sure", "k"]);
    internal string Thanks => Pick(["tq", "thanks", "terima kasih"], ["ty", "thanks", "thx"]);
    internal string Won => Pick(["gg", "gg wp", "nice, settle", "mantap"], ["gg", "gg wp", "nice one"]);
    internal string Down => Pick(["aduh", "alamak", "mati dah"], ["ouch", "oops", "i'm down"]);
    internal string Bye => Pick(["ok, saya gerak dulu", "bye", "jumpa lagi"], ["ok, bye", "see you", "bye"]);
    internal string Lost => Pick(["hmm", "tak faham sangat", "taip \"arahan\" dalam party chat"], ["hmm", "not sure what you mean", "type \"commands\" in party chat"]);

    internal string Orders => _malay
        ? "ikut, tunggu, serang, jangan serang, jimat skill, guna semua skill, rapat, sebar, jadi tank, bebas, balik"
        : "follow, stay, attack, passive, save skill, all out, stack, spread, be tank, reset, leave party";

    private static readonly string[] Salam = ["salam", "assalamualaikum", "asalamualaikum", "slm"],
        Hi = ["hi", "hai", "hello", "helo", "hey", "yo", "hii", "hye"], Ty = ["tq", "ty", "thx", "thanks", "thank", "tqvm", "terima"],
        Good = ["gg", "ggwp", "nice", "mantap", "padu"], Sorry = ["sorry", "sori", "maaf"], Gone = ["bye", "afk", "off"],
        Level = ["level", "lvl", "lv"], Job = ["job", "class", "kelas"],
        Bot = ["bot", "robot", "npc", "ai"], Asks = ["ke", "apa", "are", "is", "u", "you", "awak", "kau", "ni"];

    /// <summary>The answer to a player's line, or null when it says nothing to a bot.</summary>
    internal string? Answer(string line, int level, string job)
    {
        string[] words = BotOrders.Plain(line).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string[] any) => words.Any(any.Contains);
        bool asked = line.Contains('?') || Has(Asks);
        if (words.Length is 0 or > 8) return null;
        if (Has(Bot) && asked) return Pick(["ya, saya bot server ni", "ya, bot. taip \"arahan\" kalau nak suruh saya"],
            ["yes, i'm one of the server's bots", "yes, a bot. type \"commands\" to see what i do"]);
        if (Has(Salam)) return Pick(["waalaikumussalam", "wslm"], ["wa alaikum salam"]);
        if (Has(Level) && asked) return Pick([$"lvl {level}", $"baru lvl {level}"], [$"lvl {level}", $"i'm level {level}"]);
        if (Has(Job) && asked && job.Length > 0) return job;
        if (Has(Hi)) return Pick(["hai", "hi", "ye hai"], ["hi", "hello", "hey"]);
        if (Has(Ty)) return Pick(["sama-sama", "no hal", "np"], ["np", "you're welcome"]);
        if (Has(Good)) return Pick(["gg", "hehe", "nice"], ["gg", "hehe", "nice"]);
        if (Has(Sorry)) return Pick(["takpe", "no hal"], ["no worries", "it's fine"]);
        if (Has(Gone)) return Pick(["ok bye", "jumpa lagi"], ["bye", "see you"]);
        return null;
    }

    private string Pick(string[] malay, string[] english)
    {
        var lines = _malay ? malay : english;
        return lines[Random.Shared.Next(lines.Length)];
    }
}
