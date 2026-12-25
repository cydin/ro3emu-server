using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// The parts in a party: who heals, which one bot holds the monsters, and the rest. The tank is the sturdiest bot of the
/// swordsman lines (a Crusader before a Knight), unless a real player has that part or somebody was told to be it. He
/// opens the fight, takes back what is after the others and provokes it; the others wait a moment for him and then hit
/// what he hits. Ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    /// <summary>JobConfig ids: the swordsman lines are 1100-1999 (1000 is the Novice), the Crusader's end in 10-19.</summary>
    private const int SwordsmanFrom = 1100, SwordsmanTo = 2000;
    private static readonly TimeSpan TankOpens = TimeSpan.FromSeconds(3);

    private static bool Swordsman(GameSession s) => s.Progress?.Career is >= SwordsmanFrom and < SwordsmanTo;
    private static bool Crusader(GameSession s) => Swordsman(s) && s.Progress?.Career % 100 is >= 10 and < 20;

    private void Assign(GameSession bot, BotCompanion c, List<GameSession> allies)
    {
        if (c.ToldDuty is { } told) { c.Duty = told; return; }
        c.Duty = c.Book?.Healer == true ? BotDuty.Healer : IsTank(bot, allies) ? BotDuty.Tank : BotDuty.Damage;
    }

    private bool IsTank(GameSession bot, List<GameSession> allies)
    {
        if (!Swordsman(bot) || allies.Exists(a => !a.IsBot && Crusader(a))
            || allies.Exists(a => a != bot && a.GetSlot(Mind)?.Companion?.ToldDuty == BotDuty.Tank)) return false;
        return allies.Where(a => a.IsBot && Swordsman(a) && a.GetSlot(Mind)?.Companion?.ToldDuty != BotDuty.Damage)
            .OrderByDescending(Crusader).ThenByDescending(a => services.Character.Stats(a)[AttributeId.MaxHp]).ThenBy(a => a.Role?.Id ?? 0)
            .FirstOrDefault() == bot;
    }

    /// <summary>The bot that tanks here and now, or null.</summary>
    private static GameSession? TankOf(List<GameSession> allies) => allies.Find(a => a is { IsBot: true, Dead: false }
        && a.GetSlot(Mind)?.Companion is { Duty: BotDuty.Tank, Passive: false, Hold: null });

    /// <summary>Whether a monster nobody fights yet is still left to the tank.</summary>
    private static bool TanksFirst(BotCompanion c, MonsterUnit m, TimeSpan now)
    {
        if (m.Target != null || m.ThreatTable.Count > 0) return false;
        if (c.LeftToTank.Uid != m.Uid) c.LeftToTank = (m.Uid, now);
        return now - c.LeftToTank.At < TankOpens;
    }

    /// <summary>The tank turns a monster that is after somebody else to itself.</summary>
    private bool Taunt(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, MonsterUnit target, List<GameSession> allies, TimeSpan now)
    {
        if (c.Duty != BotDuty.Tank || target.Target is not { } victim || victim == bot || !allies.Contains(victim)) return false;
        foreach (var skill in book.Taunts)
        {
            var request = BotSkills.Build(bot, bot.Role?.Id ?? 0, skill.Row, target);
            if (!services.Casting.BotMayCast(bot, request)) continue;
            Cast(bot, mind, request, now);
            return true;
        }
        return false;
    }
}
