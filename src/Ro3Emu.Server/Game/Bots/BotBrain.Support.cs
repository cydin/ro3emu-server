using Romsg;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// What a companion does for the party, the most urgent first: raise the dead, heal the hurt, renew missing buffs, then
/// fight the captain's target or whatever attacks the party, with every skill it learned. It never starts a fight on an
/// open map; in a dungeon it also takes on what stands near the captain. The thresholds are ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    /// <summary>HP shares (permyriad): healed below <see cref="Hurt"/>, before a dead bot is raised below <see cref="Dying"/>; the area heals first once this many are.</summary>
    private const int Hurt = 7500, Dying = 4000, Many = 3;
    /// <summary>A healer keeps this share of its SP for the party.</summary>
    private const int HealerReserve = 4000;
    private const int Crowd = 3;
    private const float CrowdRadius = 6f, HelpSight = 25f, RoomSight = 12f;
    private static readonly TimeSpan BuffAgain = TimeSpan.FromSeconds(10);

    private bool Support(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, List<GameSession> allies, bool busy, TimeSpan now)
    {
        if (busy) return Casting(bot); // a cast runs out before anything else moves the bot
        return Raise(bot, mind, c, book, allies, bots: false, now) || Heal(bot, mind, c, book, allies, Dying, now)
            || Raise(bot, mind, c, book, allies, bots: true, now) || Heal(bot, mind, c, book, allies, Hurt, now)
            || Bless(bot, mind, c, book, allies, now);
    }

    /// <summary>Raises a dead ally: the real players' turn (<paramref name="bots"/> false) comes before the other bots'.</summary>
    private bool Raise(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, List<GameSession> allies, bool bots, TimeSpan now)
    {
        if (book.Revives.Count == 0) return false;
        foreach (var ally in allies)
        {
            // An offer already waits for his answer, or another healer is at it.
            if (!ally.Dead || ally.IsBot != bots || BeingRaised(ally, allies) || bots && !MaySpendRevive(ally, allies)) continue;
            if (CastFor(bot, mind, c, book.Revives, ally, now)) return true;
        }
        return false;
    }

    private bool BeingRaised(GameSession dead, List<GameSession> allies) =>
        dead.WorldState.ReviveSource != 0 && dead.WorldState.ReviveExpiresMs > loop.NowMs
        || allies.Exists(a => a.WorldState.ResurrectionCastId != 0 && Casting(a) && a.SkillCast?.Request.TargetId == dead.Role?.Id);

    /// <summary>Where the whole party shares a count of revives, a bot gets one only while one is left for every real player,
    /// those under way counted.</summary>
    private bool MaySpendRevive(GameSession dead, List<GameSession> allies) => DungeonService.SharedRevivesLeft(dead) is not { } left
        || left - allies.Count(a => a.Dead && BeingRaised(a, allies)) > allies.Count(a => !a.IsBot);

    /// <summary>Whether a bot near the dead one can raise it soon: its skill is ready, or being cast.</summary>
    private bool HelpIsNear(GameSession dead, long[] party)
    {
        var present = Present(dead, party);
        if (BeingRaised(dead, present)) return true;
        return MaySpendRevive(dead, present) && present.Exists(a => a != dead && !a.Dead && a.IsBot
            && Distance(a.Position.X, a.Position.Z, dead.Position.X, dead.Position.Z) <= HelpSight
            && a.GetSlot(Mind)?.Companion?.Book is { } book && book.Revives.Exists(r => Ready(a, r, dead)));
    }

    private bool Heal(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, List<GameSession> allies, int below, TimeSpan now)
    {
        if (book.Heals.Count == 0) return false;
        GameSession? worst = null;
        int least = below, hurt = 0;
        foreach (var ally in allies)
        {
            if (ally.Dead || ally.Progress == null || ally != bot && !book.Healer) continue;
            int share = services.Casting.BotHpPermyriad(ally);
            if (share >= Hurt) continue;
            hurt++;
            if (share < least) (worst, least) = (ally, share);
        }
        if (worst == null) return false;
        // Many are hurt: what reaches several first; else what locks the one.
        var order = book.Heals.OrderBy(h => h.Locks == hurt >= Many);
        return CastFor(bot, mind, c, order, worst, now);
    }

    private bool Bless(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, List<GameSession> allies, TimeSpan now)
    {
        foreach (var skill in book.Buffs)
            foreach (var ally in allies)
            {
                if (ally.Dead || ally != bot && !skill.Allies || Tried(c, skill, ally, now)) continue;
                if (Holds(bot, skill, ally)) continue;
                if (Distance(bot.Position.X, bot.Position.Z, ally.Position.X, ally.Position.Z) > HelpSight) continue;
                if (!CastFor(bot, mind, c, [skill], ally, now)) continue;
                // Counted once cast, not while it still walks into range.
                if (mind.CastAt > now && ally.Role is { } role) c.Tried[(skill.Id, role.Id)] = now + BuffAgain;
                return true;
            }
        return false;
    }

    /// <summary>Whether the ally still holds the buff the skill gives; true for a skill without one (nothing to renew).</summary>
    private bool Holds(GameSession bot, BotSkillBook.Entry skill, GameSession ally)
    {
        if (services.Casting.EffectiveSkillRow(bot, skill.Id) is not { } row || new SkillConfig(row).Buff1 is not [[var first, ..], ..]) return true;
        long group = BuffConfig.Get(services.Data, first)?.BuffId ?? 0;
        return group <= 0 || services.Buffs.HoldsBuffGroup(ally, group);
    }

    private static bool Tried(BotCompanion c, BotSkillBook.Entry skill, GameSession ally, TimeSpan now) =>
        ally.Role is not { } role || c.Tried.TryGetValue((skill.Id, role.Id), out var until) && now < until;

    /// <summary>Casts the first of <paramref name="skills"/> that may be cast for the ally now, or walks into reach of him for
    /// one that is ready; false when there is none.</summary>
    private bool CastFor(GameSession bot, BotMind mind, BotCompanion c, IEnumerable<BotSkillBook.Entry> skills, GameSession ally, TimeSpan now)
    {
        float d = Distance(bot.Position.X, bot.Position.Z, ally.Position.X, ally.Position.Z);
        bool walk = false;
        foreach (var skill in skills)
        {
            if (ally != bot && !skill.Allies) continue;
            if (ally == bot || d <= skill.Reach)
            {
                var request = BotSkillBook.For(bot, skill, ally);
                if (!services.Casting.BotMayCast(bot, request)) continue;
                Cast(bot, mind, request, now);
                return true;
            }
            walk |= d <= HelpSight && Ready(bot, skill, ally);
        }
        if (!walk) return false;
        GoTo(bot, mind, c, ally.Position.X, ally.Position.Z, 2f, now);
        return true;
    }

    /// <summary>Whether only the distance keeps the skill from the ally: it may be cast at the bot's own feet, or, for one that
    /// never takes the caster (a resurrection), is off its cooldown.</summary>
    private bool Ready(GameSession bot, BotSkillBook.Entry skill, GameSession ally) => ally.Dead
        ? SkillCastingService.CooldownEnd(bot, (int)skill.Row.SkillId, (int)skill.Row.Mode) <= loop.NowMs
        : services.Casting.BotMayCast(bot, BotSkillBook.For(bot, skill, bot));

    /// <summary>One request at a time, standing.</summary>
    private void Cast(GameSession bot, BotMind mind, CastSkillReq request, TimeSpan now)
    {
        StopHere(bot, mind);
        Send(bot, CombatService.UseSkill, request);
        mind.CastAt = now + CastReply;
    }

    // ---- fighting ----

    private bool Assist(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, GameSession captain, List<GameSession> allies,
        bool busy, TimeSpan now)
    {
        float stand = book.Stand(AttackRange(bot));
        if (stand <= 0 || c.Passive) return false;
        var (postX, postZ) = c.Hold ?? (captain.Position.X, captain.Position.Z);
        var near = MonstersNear(bot, Leash + 10f);
        near.RemoveAll(m => Distance(m.X, m.Z, postX, postZ) > Leash || !services.Combat.CanHitMonster(bot, m));
        if (c.Focus != 0 && !near.Exists(m => m.Uid == c.Focus)) c.Focus = 0;
        var target = Choose(bot, mind, c, captain, allies, near, now);
        mind.Target = target;
        if (target == null) return Duel(bot, mind, c, book, captain, stand, busy, now);
        if (Distance(bot.Position.X, bot.Position.Z, target.X, target.Z) > stand + target.Template.DamageRadius + ReachMargin)
        {
            GoTo(bot, mind, c, target.X, target.Z, 1.5f, now);
            return true;
        }
        if (mind.State == BotMind.Phase.Walking) StopHere(bot, mind);
        if (busy) return true;
        if (mind.Locked != target.Uid)
        {
            mind.Locked = target.Uid;
            Send(bot, CombatService.LockEnemy, new LockEnemyReq { EnemyId = target.Uid });
        }
        if (Taunt(bot, mind, c, book, target, allies, now)) return true;
        if (NextAttack(bot, c, book, target, near) is { } request) Cast(bot, mind, request, now);
        else if (InReach(bot, bot.Position.X, bot.Position.Z, target)) Swing(bot, mind, target, now);
        return true;
    }

    /// <summary>In an event's room without a monster to fight: the nearest player of the other side near the captain. Never on an
    /// open map.</summary>
    private bool Duel(GameSession bot, BotMind mind, BotCompanion c, BotSkillBook book, GameSession captain, float stand, bool busy, TimeSpan now)
    {
        if (bot.InstanceId == 0) return false;
        var near = new List<GameSession>();
        services.Aoi.CollectPlayers(bot.WorldScene, captain.Position.X, captain.Position.Z, Leash, near);
        GameSession? rival = null;
        float least = float.MaxValue;
        foreach (var p in near)
        {
            if (p.Dead || p.SceneLoading || !services.Combat.CanPlayerHit(bot, p)) continue;
            float d = CombatService.PlayerDistance(bot, p);
            if (d < least) (rival, least) = (p, d);
        }
        if (rival?.Role is not { } role) return false;
        if (least > stand + ReachMargin) { GoTo(bot, mind, c, rival.Position.X, rival.Position.Z, 1.5f, now); return true; }
        if (mind.State == BotMind.Phase.Walking) StopHere(bot, mind);
        if (busy) return true;
        for (int tried = 0; tried < book.Attacks.Count; tried++)
        {
            int index = (c.AttackTurn + tried) % book.Attacks.Count;
            var skill = book.Attacks[index];
            var request = BotSkillBook.For(bot, skill, rival);
            if (c.Sparing && skill.Big || least > skill.Reach || !services.Casting.BotMayCast(bot, request)) continue;
            c.AttackTurn = index + 1;
            Cast(bot, mind, request, now);
            return true;
        }
        int swing = services.Skills.CurrentAttack(bot);
        var blow = new CastSkillReq { SkillId = swing, TargetId = role.Id, Face = Heading(bot.Position.X, bot.Position.Z, rival.Position.X, rival.Position.Z, bot.Face) };
        if (swing > 0 && bot.SkillCast == null && least <= AttackRange(bot) + ReachMargin && services.Casting.BotMayCast(bot, blow)) Cast(bot, mind, blow, now);
        return true;
    }

    /// <summary>The captain's target; else what he engaged, else what attacks the party; else, in a room, what
    /// stands near the captain. What it was told to attack comes before all; the tank first takes what is after another, the
    /// others join the tank's fight. The present target is kept while it is as good as any.</summary>
    private static MonsterUnit? Choose(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, List<GameSession> allies,
        List<MonsterUnit> near, TimeSpan now)
    {
        var tank = c.Duty == BotDuty.Tank ? null : TankOf(allies);
        long tanked = tank?.GetSlot(Mind)?.Target?.Uid ?? 0;
        long wanted = captain.Attack?.Target.Uid ?? 0;
        MonsterUnit? best = null;
        float least = float.MaxValue;
        foreach (var m in near)
        {
            bool attacks = m.Target is { } victim && allies.Contains(victim);
            float fromCaptain = Distance(m.X, m.Z, captain.Position.X, captain.Position.Z);
            // A caster's target has no attack loop of his: what he engaged counts like it.
            float rank = m.Uid == wanted ? 0 : m.ThreatTable.ContainsKey(captain) ? 50 : attacks ? 100 : bot.InstanceId != 0 && fromCaptain <= RoomSight ? 200 : float.MaxValue;
            if (m.Uid == c.Quarry) rank = -200;
            else if (m.Uid == c.Focus) rank = -100;
            else if (c.Duty == BotDuty.Tank && attacks && m.Target != bot) rank = m.Template.IsBoss ? -60 : -40;
            else if (rank < float.MaxValue && m.Uid == tanked) rank = Math.Min(rank, 40);
            if (rank == float.MaxValue || rank >= 200 && tank != null && TanksFirst(c, m, now)) continue;
            rank += Distance(m.X, m.Z, bot.Position.X, bot.Position.Z) - (m == mind.Target ? 10 : 0);
            if (rank < least) (best, least) = (m, rank);
        }
        return best;
    }

    /// <summary>The next of its attack skills, in turn, that may be cast at the target now: an area skill first into a crowd. A
    /// healer attacks with skills only while its SP is not needed.</summary>
    private CastSkillReq? NextAttack(GameSession bot, BotCompanion c, BotSkillBook book, MonsterUnit target, List<MonsterUnit> near)
    {
        long self = bot.Role?.Id ?? 0;
        if (book.Healer && services.Casting.BotSpPermyriad(bot) < HealerReserve) return null;
        foreach (var skill in book.FightCasts)
            if (BotSkills.Build(bot, self, skill.Row, null) is var boost && services.Casting.BotMayCast(bot, boost)) return boost;
        bool crowd = near.Count(m => Distance(m.X, m.Z, target.X, target.Z) <= CrowdRadius) >= Crowd;
        for (int pass = crowd ? 0 : 1; pass < 2; pass++)
            for (int tried = 0; tried < book.Attacks.Count; tried++)
            {
                int index = (c.AttackTurn + tried) % book.Attacks.Count;
                var skill = book.Attacks[index];
                if (pass == 0 && !skill.Area || c.Sparing && skill.Big) continue;
                var request = BotSkills.Build(bot, self, skill.Row, target);
                if (!skill.Locks && !BotSkills.Reaches(bot, skill.Row, target) || !services.Casting.BotMayCast(bot, request)) continue;
                c.AttackTurn = index + 1;
                return request;
            }
        return null;
    }
}
