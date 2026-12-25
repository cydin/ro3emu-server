using Romsg;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// Every active skill a companion has learned, by what it is for. The wheel holds six; a companion uses them all. A skill
/// the client's auto battle may cast is sorted by its own tree (<see cref="BotSkills.KindOf"/>); any other by its row: it
/// strikes, or it helps an ally. One that does neither (a stance, a stealth, a teleport) stays with a player's hand.
/// The sorting is ours (inferred).
/// </summary>
internal sealed class BotSkillBook
{
    internal readonly record struct Entry(int Id, SkillConfig Row, bool Allies)
    {
        /// <summary>It locks one unit, rather than an area or the caster's surroundings.</summary>
        internal bool Locks => Row.Release == BotSkills.LockRelease;
        /// <summary>How far from the caster it still reaches someone.</summary>
        internal float Reach => Math.Max(Row.DistanceMax, Locks ? 0 : Row.Range.FirstOrDefault(0)) / 100f;
        /// <summary>One it uses rarely: what a player means by a big skill (a cooldown from 15 s).</summary>
        internal bool Big => Row.Cd >= 15_000;
        internal bool Area => Row.RangeType == SkillRelease.Area && Row.TargetMax != 1;
    }

    internal List<Entry> Attacks { get; } = [];
    internal List<Entry> Heals { get; } = [];
    internal List<Entry> Buffs { get; } = [];
    internal List<Entry> Revives { get; } = [];
    /// <summary>Provoke and Taunt: the monster turns to the caster (MonsterService.Provoke).</summary>
    internal List<Entry> Taunts { get; } = [];
    /// <summary>Cast on itself whenever ready, in a fight (the bare CastSkill trees).</summary>
    internal List<Entry> FightCasts { get; } = [];

    /// <summary>It can heal others: it looks after the party before it fights.</summary>
    internal bool Healer => Heals.Exists(h => h.Allies);

    /// <summary>A reach beyond this is fighting from afar (m).</summary>
    internal const float Afar = 5f;
    private const float FarthestStand = 12f;

    /// <summary>
    /// How far from its target it stands to fight (m): its normal attack's <paramref name="normal"/> reach, or, when at least
    /// half its attack skills reach far, theirs. 0: a healer who could only hit hand to hand stays out of the fight.
    /// </summary>
    internal float Stand(float normal)
    {
        if (normal > Afar) return normal;
        var far = Attacks.Where(a => a.Row.DistanceMax / 100f > Afar).Select(a => a.Row.DistanceMax / 100f).ToArray();
        if (far.Length > 0 && (Healer || far.Length * 2 >= Attacks.Count)) return Math.Min(far.Min(), FarthestStand);
        return Healer ? 0 : normal;
    }

    internal static BotSkillBook Of(GameSession bot, GameData data, SkillService skills, SkillCastingService casting, BotSkills auto)
    {
        var book = new BotSkillBook();
        if (bot.Progress is not { } p) return book;
        foreach (int group in p.Skills.Keys.Concat(p.GrantedSkills.Keys).Distinct().Order())
        {
            int level = skills.Level(p, group);
            if (level <= 0 || SkillConfig.Get(data, skills.RealId(group, level)) is not { BasicType: 1, ExtraType: 0 } row || row.IsNormalAttack(data)) continue;
            book.Sort(new Entry((int)row.Id, row, ReachesAllies(casting, row)), casting, auto);
        }
        return book;
    }

    private void Sort(Entry skill, SkillCastingService casting, BotSkills auto)
    {
        if (SkillCastingService.IsResurrection(skill.Row.Row)) { Revives.Add(skill); return; }
        if (SkillCastingService.Script(skill.Row.Row) is "Provoke" or "Taunt") { Taunts.Add(skill); return; }
        switch (auto.KindOf(skill.Id, skill.Row).Kind)
        {
            case BotSkills.Kind.Heal: Heals.Add(skill); return;
            case BotSkills.Kind.SelfBuff: Buffs.Add(skill); return;
            case BotSkills.Kind.SelfNow: FightCasts.Add(skill); return;
            case BotSkills.Kind.Lineup: return; // its members are in the book themselves
            case BotSkills.Kind.Enemy or BotSkills.Kind.EnemyInRange when Strikes(casting, skill.Row): Attacks.Add(skill); return;
        }
        if (Strikes(casting, skill.Row)) Attacks.Add(skill);
        else if (skill.Allies && Restores(skill.Row)) Heals.Add(skill); // a heal the client leaves to the player's hand
        else if (skill.Allies && skill.Row.Buff1 is { Length: > 0 }) Buffs.Add(skill);
    }

    /// <summary>Whether a skill may be cast for an ally other than the caster (a dead one: a resurrection).</summary>
    private static bool ReachesAllies(SkillCastingService casting, SkillConfig skill) =>
        casting.Relation(skill.Row, friendly: true, self: false, dead: SkillCastingService.IsResurrection(skill.Row));

    /// <summary>Whether the skill strikes monsters.</summary>
    private static bool Strikes(SkillCastingService casting, SkillConfig skill) =>
        skill.DamageParam1 is { Length: > 0 } share && share[0] > 0 && casting.Relation(skill.Row, friendly: false);

    /// <summary>Whether the skill gives back HP (_iDmgType 3, a recovery) rather than only a buff.</summary>
    private static bool Restores(SkillConfig skill) => skill.DmgType == 3 && skill.Buff1 is not { Length: > 0 }
        && (skill.DamageParam1 is { Length: > 0 } share && share[0] > 0 || skill.DamageParam2 is { Length: > 0 } flat && flat[0] > 0);

    /// <summary>The request that casts <paramref name="skill"/> for <paramref name="ally"/> (or the caster itself).</summary>
    internal static CastSkillReq For(GameSession bot, Entry skill, GameSession ally)
    {
        var to = ally.Position;
        var at = bot.Position;
        var request = new CastSkillReq
        {
            SkillId = skill.Id,
            Face = ally == bot ? bot.Face : MathF.Atan2(to.X - at.X, to.Z - at.Z) * 180 / MathF.PI,
        };
        if (skill.Locks) request.TargetId = ally.Role?.Id ?? 0;
        else request.TargetPos = skill.Row.Release is BotSkills.GroundRelease or BotSkills.DragRelease ? to.Clone() : at.Clone();
        return request;
    }
}
