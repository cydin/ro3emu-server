using Ro3Emu.Server.Maps;
using Rule = Ro3Emu.Server.Game.ReconstructedDungeons.TrialRule;

using static Ro3Emu.Server.Game.RaidTrialGeometry;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// What a companion does in a raid boss's trial (<see cref="ReconstructedDungeons.RaidTrial"/>): by the trial's rule, never
/// by the boss, so every raid of raid-trials.json is played the same way. Where something will hit
/// (<see cref="Hits"/>) and where the bot has to be (<see cref="Of"/>), by the same geometry the verdict uses. Several bots
/// share the work without a word: each works out the same division. Ours (inferred). Pure functions of the run and the places.
/// </summary>
internal static class BotTrials
{
    /// <summary>What to do: nothing special, stay on the captain, stand somewhere, or fight one unit.</summary>
    internal enum Do { Free, WithCaptain, Stand, Fight, Use }
    internal readonly record struct Task(Do What, float X = 0, float Z = 0, float Slack = 0.8f, TrialUnit? Unit = null, long Uid = 0);

    private const float Margin = 0.7f, LookAhead = 14f, HuntMargin = 2.5f, SpinAheadSeconds = 1.2f;

    // ---- where it hurts ----

    /// <summary>Whether standing at (x, z) gets this fighter, or by him somebody else, hit by the trial.</summary>
    internal static bool Hits(TrialRun run, GameSession self, IReadOnlyList<GameSession> fighters, float x, float z, long now)
    {
        var trial = run.Trial;
        switch (trial.Rule)
        {
            case Rule.Avoid:
                return run.Objects.Exists(o => !o.Gone && !o.Pickup && Strikes(o, trial.Radius, x, z, now));
            case Rule.Spread:
                // A marked one keeps from everybody, everybody from a marked one.
                bool marked = Marked(run, self);
                return fighters.Any(p => p != self && (marked || Marked(run, p)) && Apart(p, x, z) <= trial.Radius + Margin);
            case Rule.Charge:
                return fighters.Any(p => p != self && Marked(run, p) && ChargeLane(run.Objects, run.Boss.X, run.Boss.Z, At(p).X, At(p).Z) is { } lane
                    && InChargeLane(run.Boss.X, run.Boss.Z, lane.Ux, lane.Uz, lane.Stop + ChargeStopShort + Margin, trial.Width + 2 * Margin, x, z));
            default: return false;
        }
    }

    private static bool Strikes(TrialUnit o, float radius, float x, float z, long now)
    {
        if (o.Spec.Spin is { } spin)
        {
            if (!o.SpinActive) return false;
            float turned = o.SpinSpeed * Math.Clamp(now - o.SpinStartMs, 0, o.SpinEndMs - o.SpinStartMs) / 1000f;
            return SpinBeamHit(o.Unit.X, o.Unit.Z, o.SpinStartFace, turned, turned + o.SpinSpeed * SpinAheadSeconds, spin.Beams, spin.Length,
                spin.Width + 2 * Margin, x, z);
        }
        if (o.Spec.Chase != null)
        {
            var (hx, hz) = HuntPosition(o, now);
            return Distance(hx, hz, x, z) <= radius + HuntMargin;
        }
        if (o.Spec.Lane is not { } lane) return Distance(o.Unit.X, o.Unit.Z, x, z) <= radius + Margin;
        var (forward, side) = CombatService.FacingOffset(x - o.Unit.X, z - o.Unit.Z, o.Unit.Face);
        float half = lane.Width / 2 + Margin;
        if (Math.Abs(side) > half) return false;
        return o.Spec.Sweep ? forward >= o.Travelled - half && forward <= Math.Min(o.Travelled + LookAhead, lane.Length + half)
            : forward >= -half && forward <= lane.Length + Margin;
    }

    // ---- where to be ----

    internal static Task Of(TrialRun run, GameSession self, IReadOnlyList<GameSession> fighters)
    {
        if (Partner(run, self) is { } partner && Apart(partner, At(self).X, At(self).Z) > run.Trial.Link!.Metres / 2)
            return new(Do.Stand, At(partner).X, At(partner).Z, 1.5f);
        if (Colour(run, self) is { } paint) return paint;
        return run.Trial.Rule switch
        {
            Rule.Stand => Nearest(Judged(run).Where(o => Fits(run, self, o)), self) is { } o ? Inside(run, o) : new(Do.WithCaptain),
            Rule.Occupy or Rule.Collect => Share(run, self, fighters) is { } mine ? Inside(run, mine) : new(Do.Free),
            Rule.Shelter => Nearest(Judged(run), self) is { } cover ? Behind(run, cover, Math.Min(run.Trial.Depth / 2, 2f)) : new(Do.WithCaptain),
            Rule.Guard => Guard(run, self, fighters),
            Rule.Kill => Quarry(run, self) is { } prey ? new(Do.Fight, Uid: prey.Unit.Uid) : new(Do.Free),
            Rule.Carry => Carries(run, self) ? new(Do.Fight, Uid: run.Boss.Uid) : Share(run, self, fighters) is { } load ? Inside(run, load) : new(Do.Free),
            Rule.Lure => run.Boss.Target == self && Nearest(Judged(run), self) is { } bait ? Inside(run, bait) : new(Do.Free),
            Rule.Charge => Marked(run, self) && Nearest(Judged(run), self) is { } pillar ? Behind(run, pillar, 3f) : new(Do.Free),
            Rule.Compose => new(Do.WithCaptain), // the party's leader chooses the order
            _ => new(Do.Free),
        };
    }

    /// <summary>A fighter without a colour where the objects ask for one takes one that is needed (Ilmo's notes).</summary>
    private static Task? Colour(TrialRun run, GameSession self)
    {
        if (RaidTrialsService.ColorOf(self, run.Trial) >= 0) return null;
        var needed = Judged(run).Where(o => o.Spec.Match && o.Color >= 0).Select(o => o.Color).ToHashSet();
        var notes = run.Objects.Where(o => !o.Gone && o.Spec.Use == ReconstructedDungeons.TrialUse.Color && needed.Contains(o.Color)).ToArray();
        if (notes.Length == 0) return null;
        // Different bots take different colours.
        var note = notes[(int)((self.Role?.Id ?? 0) % notes.Length)];
        return new(Do.Use, note.Unit.X, note.Unit.Z, 2f, note);
    }

    private static Task Guard(TrialRun run, GameSession self, IReadOnlyList<GameSession> fighters)
    {
        var trapped = fighters.Where(p => Marked(run, p)).OrderBy(p => p.IsBot).ThenBy(p => p.Role?.Id ?? 0).ToArray();
        if (trapped.Length == 0) return new(Do.Free);
        if (Marked(run, self))
        {
            // There can be fewer shields than trapped ones: one of them comes to the shield, if it can still move.
            if (Carries(run, self)) return new(Do.Free);
            if (fighters.Where(p => Carries(run, p)).MinBy(p => Apart(p, At(self).X, At(self).Z)) is { } cover)
                return new(Do.Stand, At(cover).X, At(cover).Z, run.Trial.Radius / 2);
            return Nearest(Judged(run), self) is { } dropped ? Inside(run, dropped) : new(Do.Free);
        }
        if (!Carries(run, self))
            return fighters.Count(p => Carries(run, p)) < trapped.Length && Share(run, self, fighters) is { } shield ? Inside(run, shield) : new(Do.Free);
        // Each carrier has its own trapped one, in the same order for all.
        var carriers = fighters.Where(p => Carries(run, p)).OrderBy(p => p.Role?.Id ?? 0).ToList();
        var ward = trapped[carriers.IndexOf(self) % trapped.Length];
        return new(Do.Stand, At(ward).X, At(ward).Z, run.Trial.Radius / 2);
    }

    /// <summary>
    /// The object this bot sees to: those a real player stands in are his; the rest go to the bots in the order of their ids,
    /// each the nearest one left that fits it. Null: enough others have one.
    /// </summary>
    private static TrialUnit? Share(TrialRun run, GameSession self, IReadOnlyList<GameSession> fighters)
    {
        var left = Judged(run).Where(o => !fighters.Any(p => !p.IsBot && Fits(run, p, o) && InTrialArea(o, Reach(run), At(p).X, At(p).Z))).ToList();
        foreach (var bot in fighters.Where(p => p.IsBot && !Marked(run, p) && !Carries(run, p)).OrderBy(p => p.Role?.Id ?? 0))
        {
            var mine = Nearest(left.Where(o => Fits(run, bot, o)), bot);
            if (bot == self) return mine;
            if (mine != null) left.Remove(mine);
        }
        return null;
    }

    private static TrialUnit? Quarry(TrialRun run, GameSession self)
    {
        var alive = Judged(run).Where(o => o.Unit is MonsterUnit { Dead: false } && Fits(run, self, o)).ToArray();
        return Nearest(alive.Where(o => o.Chosen), self) ?? (alive.Any(o => o.Chosen) || run.Objects.Exists(o => o.Chosen) ? null : Nearest(alive, self));
    }

    private static IEnumerable<TrialUnit> Judged(TrialRun run) => run.Objects.Where(o => !o.Gone && !o.Pickup);

    private static bool Fits(TrialRun run, GameSession p, TrialUnit o) => !o.Spec.Match || o.Color < 0 || RaidTrialsService.ColorOf(p, run.Trial) == o.Color;

    /// <summary>The touch radius (RaidTrialsService.TrialTouchesAsync takes at least a metre).</summary>
    private static float Reach(TrialRun run) => Math.Max(1, run.Trial.Radius);

    private static Task Inside(TrialRun run, TrialUnit o)
    {
        if (o.Spec.Lane is not { } lane || o.Spec.Sweep)
        {
            var (x, z) = ObjectPosition(o);
            return new(Do.Stand, x, z, Reach(run) / 2);
        }
        float angle = o.Unit.Face * MathF.PI / 180, middle = Math.Min(lane.Length / 2, 3f);
        return new(Do.Stand, o.Unit.X + MathF.Sin(angle) * middle, o.Unit.Z + MathF.Cos(angle) * middle, Math.Min(1f, lane.Width / 4));
    }

    /// <summary>The spot <paramref name="depth"/> m past the object as the boss sees it.</summary>
    private static Task Behind(TrialRun run, TrialUnit o, float depth)
    {
        float dx = o.Unit.X - run.Boss.X, dz = o.Unit.Z - run.Boss.Z, d = MathF.Sqrt(dx * dx + dz * dz);
        if (d < 0.5f) return new(Do.WithCaptain);
        return new(Do.Stand, o.Unit.X + dx / d * depth, o.Unit.Z + dz / d * depth, 0.6f);
    }

    private static bool Carries(TrialRun run, GameSession p) => run.Trial.Carry.Buff > 0
        && p.Buffs.Any(b => b.ConfigId == run.Trial.Carry.Buff && b.ExpireMs > p.NowMs);

    private static bool Marked(TrialRun run, GameSession p) => p.Role is { } role && run.Marked.Contains(role.Id);

    private static GameSession? Partner(TrialRun run, GameSession self) => run.Trial.Link == null ? null
        : run.Pairs.Find(p => p.A == self || p.B == self) is { } pair ? pair.A == self ? pair.B : pair.A : null;

    private static TrialUnit? Nearest(IEnumerable<TrialUnit> objects, GameSession p) =>
        objects.OrderBy(o => Distance(o.Unit.X, o.Unit.Z, At(p).X, At(p).Z)).ThenBy(o => o.Unit.Uid).FirstOrDefault();

    private static (float X, float Z) At(GameSession p) => RaidTrialsService.Where(p);
    private static float Apart(GameSession p, float x, float z) => Distance(At(p).X, At(p).Z, x, z);
    private static float Distance(float x0, float z0, float x1, float z1) => (float)MonsterService.Distance(x0, z0, x1, z1);
}
