using Romsg;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// Free bots come to a player who looks for people: they fill up his dungeon matchmaking once he has waited a while, and
/// apply to his party when he recruits (he still decides whom he takes). Who comes: bots without a party, on an open map,
/// closest to his level, a healer among them where there is one. All of it is ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    private static readonly TimeSpan SpokenFor = TimeSpan.FromSeconds(45);
    /// <summary>How many of the closest in level are looked through for a healer.</summary>
    private const int HealerSearch = 60;

    /// <summary>DungeonMatchService.Short (on the world's loop): the missing members queue for the same boss.</summary>
    internal void FillSearch(DungeonMatchService.Shortage search)
    {
        foreach (var bot in Hire(search.Seeker, search.Missing, [search.Seeker]))
            Answer(bot, 0.5, 6, DungeonMatchService.StartMatch, search.Request.Clone());
    }

    /// <summary>TeamService.Recruited: they apply one after the other (42014).</summary>
    internal void AnswerRecruitment(GameSession leader, long team, int free)
    {
        var party = services.Teams.MembersOf(leader.Role?.Id ?? 0).Select(services.Sessions.ByRole).OfType<GameSession>().ToArray();
        foreach (var bot in Hire(leader, free, party))
            Answer(bot, 1.5, 12, TeamService.TeamEnter, new EnterTeamReq { TeamId = team });
    }

    private List<GameSession> Hire(GameSession seeker, int count, IReadOnlyList<GameSession> group)
    {
        try { return Choose(seeker, count, group); }
        catch (Exception e) { director.TurnFailed(seeker, e); return []; } // the search or the recruitment itself goes on
    }

    private List<GameSession> Choose(GameSession seeker, int count, IReadOnlyList<GameSession> group)
    {
        int level = seeker.Progress?.Level ?? 1;
        int spoken = director.Online.Count(b => b.GetSlot(Mind) is { Companion: null } m && m.HiredUntil > TickNow && m.HiredFor == seeker);
        if ((count -= spoken) <= 0) return [];
        var free = director.Online.Where(Free).OrderBy(b => Math.Abs((b.Progress?.Level ?? 1) - level)).Take(Math.Max(HealerSearch, count * 2)).ToList();
        var hired = free.Take(count).ToList();
        if (hired.Count > 0 && !group.Concat(hired).Any(Heals) && free.Skip(count).FirstOrDefault(Heals) is { } healer) hired[^1] = healer;
        foreach (var bot in hired)
            if (bot.GetSlot(Mind) is { } mind) (mind.HiredUntil, mind.HiredFor) = (TickNow + SpokenFor, seeker);
        return hired;
    }

    private bool Free(GameSession bot) => bot is { Role: not null, SceneLoading: false, Dead: false, InstanceId: 0 }
        && bot.WorldState.UnitTeamId == 0 && bot.GetSlot(Mind) is { Companion: null } mind && mind.HiredUntil <= TickNow;

    private bool Heals(GameSession s) => s.Progress != null && BotSkillBook.Of(s, services.Data, services.Skills, services.Casting, Skills).Healer;
}
