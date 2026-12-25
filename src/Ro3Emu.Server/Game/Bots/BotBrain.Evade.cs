using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// A companion out of harm's way: it leaves the area a boss's cast marks before the hit lands (<see cref="BossMark"/>, the
/// same geometry the hit uses) and keeps off the grounds bosses leave (<see cref="MvpFieldUnit"/>); one that fights from afar, or is badly hurt, steps back from the monsters at its side.
/// Ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    private const float DangerSight = 30f, AtItsSide = 3.5f, RetreatStep = 6f, Ahead = 3f;
    private const int BadlyHurt = 3000;
    private const int Bearings = 16;
    private static readonly float[] Strides = [2f, 4f, 6f, 9f, 12f, 16f, 22f];

    /// <summary>True while it moves out of danger: nothing else happens this turn.</summary>
    private bool Evade(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, TimeSpan now)
    {
        var marks = MarksNear(bot);
        if (c.Evading && mind.State == BotMind.Phase.Walking && c.Goal is { } goal && !Threatened(marks, goal.X, goal.Z))
        {
            Step(bot, mind, now);
            return true;
        }
        c.Evading = false;
        if (Threatened(marks, bot.Position.X, bot.Position.Z))
            return Escape(bot, mind, c, now, (x, z, stride) => Threatened(marks, x, z) ? null
                : stride + 0.2f * Distance(x, z, captain.Position.X, captain.Position.Z));
        return !DungeonService.TrialUnderWay(bot) && Retreat(bot, mind, c, captain, marks, now);
    }

    /// <summary>Steps back from monsters fighting it hand to hand, never far from the captain, and not all the time: it still
    /// has to cast.</summary>
    private bool Retreat(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, Dangers marks, TimeSpan now)
    {
        if (now < c.NextRetreat || Casting(bot)) return false;
        bool far = c.Book is { } book && (book.Healer || book.Stand(AttackRange(bot)) > BotSkillBook.Afar);
        bool hurt = services.Casting.BotHpPermyriad(bot) < BadlyHurt;
        if (!far && !hurt) return false;
        var close = new List<MonsterUnit>();
        foreach (var m in MonstersNear(bot, AtItsSide + 3f))
            if (m.Target == bot && Distance(m.X, m.Z, bot.Position.X, bot.Position.Z) <= AtItsSide + m.Template.DamageRadius) close.Add(m);
        if (close.Count == 0) return false;
        c.NextRetreat = now + TimeSpan.FromSeconds(hurt ? 2.5 : 5);
        return Escape(bot, mind, c, now, (x, z, stride) =>
            stride > RetreatStep || Threatened(marks, x, z) || Distance(x, z, captain.Position.X, captain.Position.Z) > Leash - 5f ? null
                : -close.Min(m => Distance(m.X, m.Z, x, z)));
    }

    /// <summary>Walks straight to the reachable spot of the least <paramref name="cost"/> (null: not there).</summary>
    private bool Escape(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now, Func<float, float, float, float?> cost)
    {
        if (worldData.Map(bot.SceneEntry)?.Nav is not { } nav) return false;
        var at = bot.Position;
        (float X, float Z)? best = null;
        float least = float.MaxValue;
        foreach (float stride in Strides)
            for (int i = 0; i < Bearings; i++)
            {
                float angle = i * MathF.Tau / Bearings, x = at.X + MathF.Sin(angle) * stride, z = at.Z + MathF.Cos(angle) * stride;
                if (cost(x, z, stride) is { } price && price < least && nav.CanWalk(at.X, at.Y, at.Z, x, z)) (best, least) = ((x, z), price);
            }
        if (best is not { } spot || !Straight(bot, mind, spot.X, spot.Z, now)) return false;
        c.Goal = spot;
        c.Evading = true;
        Step(bot, mind, now); // LastStep is now: this first turn only sets it off
        return true;
    }

    /// <summary>What hurts round the bot: the areas of casts in flight and the grounds bosses left behind.</summary>
    private sealed record Dangers(GameSession Bot, List<BossMark> Marks, List<MvpFieldUnit> Grounds)
    {
        /// <summary>A raid boss's trial, and those it is judged on.</summary>
        internal TrialRun? Trial { get; init; }
        internal List<GameSession> Fighters { get; init; } = [];
        internal bool None => Marks.Count == 0 && Grounds.Count == 0 && Trial == null;
    }

    private const float Skirt = 0.7f;

    private bool Threatened(Dangers dangers, float x, float z)
    {
        if (dangers.None) return false;
        long now = loop.NowMs;
        return dangers.Marks.Exists(m => m.Threatens(x, z, now))
            || dangers.Grounds.Exists(g => Distance(g.X, g.Z, x, z) <= g.DangerRadius + Skirt)
            || dangers.Trial is { } trial && BotTrials.Hits(trial, dangers.Bot, dangers.Fighters, x, z, now);
    }

    /// <summary>Whether the way to (x, z) ends in a marked area or enters one with the next steps.</summary>
    private bool Dangerous(GameSession bot, float x, float z)
    {
        var marks = MarksNear(bot);
        if (marks.None) return false;
        var at = bot.Position;
        float d = Distance(at.X, at.Z, x, z), t = d < Ahead ? 1 : Ahead / d;
        return Threatened(marks, x, z) || Threatened(marks, at.X + (x - at.X) * t, at.Z + (z - at.Z) * t);
    }

    private Dangers MarksNear(GameSession bot)
    {
        var trial = DungeonService.TrialOf(bot);
        var dangers = new Dangers(bot, [], [])
        {
            Trial = trial,
            Fighters = trial != null && bot.Role is { } role && _parties.TryGetValue(role.Id, out var party) ? Present(bot, party.Members).FindAll(p => !p.Dead) : [],
        };
        var near = Here.Near;
        near.Clear();
        services.Aoi.TryMap(bot.WorldScene)?.CollectNear(bot.Position.X, bot.Position.Z, DangerSight, near);
        foreach (var unit in near)
            if (unit is MonsterUnit { BossSkills: { Marked: { } mark } rt } m && Alive(bot, m) && mark.Serial == rt.CastSerial) dangers.Marks.Add(mark);
            else if (unit is MvpFieldUnit { Gone: false, DangerRadius: > 0 } ground) dangers.Grounds.Add(ground);
        near.Clear();
        return dangers;
    }

    /// <summary>The live monsters round the bot (a copy: the loop's scratch list is free again).</summary>
    private List<MonsterUnit> MonstersNear(GameSession bot, float radius)
    {
        var near = Here.Near;
        near.Clear();
        services.Aoi.TryMap(bot.WorldScene)?.CollectNear(bot.Position.X, bot.Position.Z, radius, near);
        var monsters = new List<MonsterUnit>();
        foreach (var unit in near)
            if (unit is MonsterUnit m && Alive(bot, m)) monsters.Add(m);
        near.Clear();
        return monsters;
    }
}
