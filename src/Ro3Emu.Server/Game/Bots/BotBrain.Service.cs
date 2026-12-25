using Romsg;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// Bots outside a party: in an event's room they fight for themselves; in a real player's guild they come when he calls
/// (Guild Rally 32298, the Guild Challenge's muster 32267), to his Bonfire Party and into his guild's League and siege
/// battles, and stay at his side there as companions do. How many come (Ro3Emu:SoloWorld:GuildHelpers) and for how long is
/// ours (inferred). They take no objectives of their own.
/// </summary>
internal sealed partial class BotBrain
{
    private static readonly TimeSpan ServesFor = TimeSpan.FromMinutes(10), WaitsForLiege = TimeSpan.FromSeconds(40);
    private const float SeeksRivals = 300f;

    // ---- filling an event ----

    /// <summary>TimedBattleService.Short: Survivor Battle or Dragon Coffin Island still lacks people a player waits for. Only when
    /// there are bots enough for the whole match: half a lobby helps nobody.</summary>
    internal void FillMatch(TimedBattleService.Shortage search)
    {
        foreach (var bot in HireAll(search.Seeker, search.Missing))
            Answer(bot, 0.5, 8, DungeonMatchService.StartMatch, new StartMatchReq { MatchEntryId = search.Entry });
    }

    /// <summary>CasualBattleService.Short: Mock Battle takes any number for two camps.</summary>
    internal void FillMockBattle(GameSession seeker, int missing)
    {
        foreach (var bot in Hire(seeker, missing, []))
            Answer(bot, 0.5, 8, DailyActivityService.RingAccept, new CommonDailyActivityReq { ActivityId = CasualBattleService.ActivityId, CasualBattleSignUp = new() });
    }

    private List<GameSession> HireAll(GameSession seeker, int missing)
    {
        int able = director.Online.Count(b => Free(b) || b.GetSlot(Mind) is { Companion: null } m && m.HiredUntil > TickNow && m.HiredFor == seeker);
        return able < missing ? [] : Hire(seeker, missing, []);
    }

    // ---- a guild's call ----

    private int GuildHelpers => services.Options.Value.SoloWorld.GuildHelpers;

    /// <summary>Whether this bot is one of those that answer <paramref name="caller"/>: a free member of his guild, among the
    /// first GuildHelpers by id.</summary>
    private bool Serves(GameSession bot, GameSession caller) => bot.Role is { } role && !caller.IsBot && caller.Guild?.GuildId is > 0 and var guild
        && bot.Guild?.GuildId == guild && Free(bot)
        && director.Online.Where(b => b.Guild?.GuildId == guild && Free(b)).Select(b => b.Role?.Id ?? 0).Order().Take(GuildHelpers).Contains(role.Id);

    /// <summary>The bot heard a call: it answers with the client's request, and serves the caller from then on.</summary>
    private void Heed(GameSession bot, long caller, uint id, Google.Protobuf.IMessage answer)
    {
        if (services.Sessions.ByRole(caller) is { } liege && Serves(bot, liege)) Attend(bot, liege, id, answer);
    }

    private void Attend(GameSession bot, GameSession liege, uint id, Google.Protobuf.IMessage answer)
    {
        if (bot.GetSlot(Mind) is not { } mind) return;
        (mind.Liege, mind.LiegeUntil) = (liege, TickNow + ServesFor);
        (mind.HiredUntil, mind.HiredFor) = (TickNow + SpokenFor, liege);
        Answer(bot, 1, 6, id, answer);
    }

    /// <summary>GuildCampfireService.Joined: a member came to the bonfire; the guild's bots come too.</summary>
    internal void CampfireLit(GameSession member) => CallGuild(member, () => (GuildHomeService.EnterHome, new GuildEnterHomeReq()));

    /// <summary>SceneService.Loaded: a real player stands in a guild battle's room.</summary>
    internal Task ArrivedInBattle(GameSession player)
    {
        if (!player.IsBot && player.InstanceId != 0 && services.Wars.Any(war => war(player.SceneEntry)))
            CallGuild(player, () => (DungeonService.Enter, new EnterDungeonReq { SceneEntry = player.SceneEntry }));
        return Task.CompletedTask;
    }

    private void CallGuild(GameSession player, Func<(uint Id, Google.Protobuf.IMessage Request)> call)
    {
        if (player.IsBot || GuildHelpers <= 0) return;
        var (id, request) = call();
        // The roster of bots and who is free are read on the world's loop, as for a search.
        loop.PostOnWorld(() =>
        {
            int inside = director.Online.Count(b => b.InstanceId != 0 && b.InstanceId == player.InstanceId);
            foreach (var bot in director.Online.Where(b => Serves(b, player)).Take(GuildHelpers - inside).ToArray()) Attend(bot, player, id, request);
            return Task.CompletedTask;
        });
    }

    // ---- on their own feet ----

    /// <summary>A bot without a party, called by a guild mate or in an event's room. False: neither (any more).</summary>
    private bool OnItsOwn(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now)
    {
        var liege = mind.Liege is { Role: not null } called && now < mind.LiegeUntil && services.Sessions.Contains(called)
            && called.Guild?.GuildId == bot.Guild?.GuildId ? called : mind.Liege = null;
        if (liege == null && (!c.Solo || c.Called || bot.InstanceId == 0)) return false;
        if (liege != null && liege.WorldScene != bot.WorldScene)
        {
            // On its way to him, or he left: it waits a while, on an open map it goes after him.
            c.LiegeGone ??= now;
            if (now - c.LiegeGone > WaitsForLiege) { mind.Liege = null; return false; }
            if (bot.InstanceId == 0 && liege.InstanceId == 0 && !liege.SceneLoading && !bot.Dead && now - c.Since > TimeSpan.FromSeconds(12)) GoAfter(bot, mind, c, liege, now);
            else if (mind.State == BotMind.Phase.Walking) Step(bot, mind, now);
            return true;
        }
        if (liege != null) c.Called = true;
        c.LiegeGone = null;
        if (bot.Dead) { Down(bot, mind, c, [], now); return true; }
        c.DownSince = null;
        if (mind.State == BotMind.Phase.Reviving) Stand(mind);
        if (liege != null)
        {
            if (bot.InstanceId != 0) mind.LiegeUntil = now + ServesFor; // a battle lasts as long as it lasts
            c.Seen = (bot.WorldScene, liege.Position.X, liege.Position.Z);
            c.WalkOffUntil = null;
            BesideCaptain(bot, mind, c, liege, Fellows(liege), now);
        }
        else Fend(bot, mind, c, now);
        return true;
    }

    /// <summary>Those who serve the same player here, and he.</summary>
    private long[] Fellows(GameSession liege) =>
    [
        liege.Role?.Id ?? 0,
        .. director.Online.Where(b => b.WorldScene == liege.WorldScene && b.GetSlot(Mind)?.Liege == liege).Select(b => b.Role?.Id ?? 0).Where(id => id != 0).Order(),
    ];

    /// <summary>In an event's room for itself: out of danger, heal, fight what is near, else look for somebody to fight.</summary>
    private void Fend(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now)
    {
        ReadBook(bot, c, now);
        c.Rooted = false;
        if (c.Book is not { } book || Evade(bot, mind, c, bot, now)) return;
        List<GameSession> self = [bot];
        bool busy = Casting(bot) || now < mind.CastAt;
        if (Support(bot, mind, c, book, self, busy, now) || Assist(bot, mind, c, book, bot, self, busy, now)) return;
        var seen = new List<GameSession>();
        services.Aoi.CollectPlayers(bot.WorldScene, bot.Position.X, bot.Position.Z, SeeksRivals, seen);
        var rival = seen.Where(p => p is { Dead: false, SceneLoading: false } && services.Combat.CanPlayerHit(bot, p)).MinBy(p => Beside(p, bot));
        if (rival != null) { GoTo(bot, mind, c, rival.Position.X, rival.Position.Z, 6f, now); return; }
        switch (mind.State)
        {
            case BotMind.Phase.Walking: Step(bot, mind, now); break;
            case BotMind.Phase.Planning when now >= mind.Until: Stand(mind); break;
            case BotMind.Phase.Waiting when now >= mind.Until:
                float angle = Random.Shared.NextSingle() * MathF.Tau;
                StartPathTo(bot, mind, now, bot.Position.X + MathF.Sin(angle) * Roam, bot.Position.Z + MathF.Cos(angle) * Roam);
                break;
        }
    }
}
