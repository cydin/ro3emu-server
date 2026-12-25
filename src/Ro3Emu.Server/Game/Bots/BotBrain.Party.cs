using Romsg;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// A bot in a player's party: a companion. Its captain is the leader, or the first real member when a bot leads. It goes
/// where he goes (another map or line, into and out of a dungeon), keeps a place of its own beside him, steps out of
/// danger (BotBrain.Evade), looks after the party and fights (BotBrain.Support), in that order of importance. Without a
/// real player it leaves the party and goes home. Nothing of this is the original game's: every distance and time here is
/// ours (inferred). It acts through the client's requests; only the follow to another map or over a gap is the server's.
/// </summary>
internal sealed partial class BotBrain
{
    /// <summary>It stands this close to its captain, starts after him beyond <see cref="Loose"/>, breaks off a fight beyond
    /// <see cref="Leash"/>. It runs after him however far he is, and is put near him only once it got nowhere for
    /// <see cref="Stuck"/>, or is still beyond <see cref="Lost"/> after <see cref="Hopeless"/>; in a room sooner.</summary>
    private const float Near = 2.5f, Loose = 5f, Leash = 20f, Lost = 45f;
    private static readonly TimeSpan Alone = TimeSpan.FromMinutes(2), Stuck = TimeSpan.FromSeconds(12), Hopeless = TimeSpan.FromSeconds(60),
        WalkOff = TimeSpan.FromSeconds(20), Patience = TimeSpan.FromSeconds(25), Again = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BookLife = TimeSpan.FromSeconds(30);

    /// <summary>The bots' parties, by bot: copied from TeamService on the world's loop at each change, so that a map's loop never
    /// reads a roster being changed.</summary>
    private sealed record Party(long Leader, long[] Members);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, Party> _parties = new();

    /// <summary>TeamService.RosterChanged (on the world's loop).</summary>
    internal Task RosterChangedAsync(IReadOnlyList<long> roles)
    {
        foreach (long role in roles)
        {
            if (services.Sessions.ByRole(role) is not { IsBot: true }) continue;
            var (team, leader) = services.Teams.TeamOf(role);
            if (team == 0) _parties.TryRemove(role, out _);
            else _parties[role] = new Party(leader, [.. services.Teams.MembersOf(role)]);
        }
        return Task.CompletedTask;
    }

    /// <summary>Whether the companion pass decides for the bot (a member, or one that just left and is not home yet).</summary>
    private static bool InParty(GameSession bot, BotMind mind) => mind.Companion != null || bot.WorldState.UnitTeamId != 0;

    /// <summary>The companions' turn, at a fighting bot's pace (<see cref="FightPhases"/>).</summary>
    private void CompanionPass(ShardView shard, TimeSpan now)
    {
        foreach (var bot in shard.Sessions)
            if (bot.IsBot && bot.Role != null && !bot.SceneLoading && bot.GetSlot(Mind) is { } mind && InParty(bot, mind))
                try { Accompany(bot, mind, now); }
                catch (Exception e) { director.TurnFailed(bot, e); }
    }

    private void Accompany(GameSession bot, BotMind mind, TimeSpan now)
    {
        var c = mind.Companion ??= Enlist(bot, mind, now);
        if (bot.WorldState.UnitTeamId == 0) { Part(bot, mind, c, now); return; }
        if (bot.Role is not { } role || !_parties.TryGetValue(role.Id, out var party)) return;
        if (Captain(party) is not { } captain) { Orphaned(bot, c, party, now); return; }
        c.AloneSince = null;
        if (RunOver(bot, c, now)) return;
        if (bot.Dead && (bot.InstanceId == 0 || captain.InstanceId == bot.InstanceId || captain.SceneLoading)) { Down(bot, mind, c, party.Members, now); return; }
        if (!bot.Dead) c.DownSince = null;
        if (mind.State == BotMind.Phase.Reviving) Stand(mind);
        if (captain.SceneLoading) { if (!WalksOff(bot, mind, c, now) && mind.State == BotMind.Phase.Walking) StopHere(bot, mind); return; }
        if (captain.WorldScene != bot.WorldScene) { GoAfter(bot, mind, c, captain, now); return; }
        c.Seen = (bot.WorldScene, captain.Position.X, captain.Position.Z);
        c.WalkOffUntil = null;
        if (party.Leader == role.Id) HandOver(bot, c, captain, now);
        BesideCaptain(bot, mind, c, captain, party.Members, now);
    }

    /// <summary>Its turn on the captain's own map.</summary>
    private void BesideCaptain(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, long[] party, TimeSpan now)
    {
        if (c.Book == null || now >= c.BookUntil)
        {
            c.Book = BotSkillBook.Of(bot, services.Data, services.Skills, services.Casting, Skills);
            c.BookUntil = now + BookLife;
        }
        var allies = Present(bot, party);
        if (Evade(bot, mind, c, captain, now)) return;
        if (Huddle(bot, mind, c, captain, now)) return;
        if (CatchUp(bot, mind, c, captain, now)) return;
        bool busy = Casting(bot) || now < mind.CastAt;
        if (Support(bot, mind, c, c.Book, allies, busy, now)) return;
        if (Assist(bot, mind, c, c.Book, captain, allies, busy, now)) return;
        Keep(bot, mind, c, captain, party, now);
    }

    /// <summary>It joined a party: whatever it did ends, and it remembers where it was.</summary>
    private BotCompanion Enlist(GameSession bot, BotMind mind, TimeSpan now)
    {
        if (bot.Role != null) accounts.MarkBotAwake(bot.Role.Id);
        EndEmote(bot);
        if (mind.State == BotMind.Phase.Walking) Halt(bot);
        if (mind.State != BotMind.Phase.Asleep) Disarm(bot, mind);
        Stand(mind);
        var at = bot.Position;
        bool matched = mind.Matched;
        mind.Matched = false;
        // A matched party can form in the room itself, which is no place to go back to: it stays where the room lets it out.
        return new BotCompanion(bot.InstanceId == 0 ? bot.SceneEntry : 0, new MapPoint(at.X, at.Y, at.Z, bot.Face)) { LastNear = now, Matched = matched, Since = now };
    }

    /// <summary>The party is over: out of the dungeon first, then back to where it came from, and the old life goes on.</summary>
    private void Part(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now)
    {
        if (bot.InstanceId != 0)
        {
            // Dead too: a room may refuse its revive for good, and leaving brings it back to life outside.
            if (now >= c.NextRequest || c.DownSince != null) LeaveRoom(bot, mind, c, now);
            return;
        }
        if (bot.Dead) { Down(bot, mind, c, [], now); return; }
        c.DownSince = null;
        if (now < c.NextRequest) return;
        Disarm(bot, mind);
        if (c.HomeScene != 0 && bot.SceneEntry != c.HomeScene)
        {
            Travel(bot, c, c.HomeScene, c.Home, 0, now);
            return;
        }
        if (mind.State == BotMind.Phase.Walking) Halt(bot);
        mind.Generation++;
        mind.Companion = null;
        mind.Anchor = c.HomeScene != 0 ? new Vec3 { X = c.Home.X, Y = c.Home.Y, Z = c.Home.Z } : bot.Position.Clone();
        mind.Place = mind.Previous = -1;
        mind.State = BotMind.Phase.Asleep; // its next turn wakes it if a player is here
        if (bot.Role != null) accounts.MarkBotAsleep(bot.Role.Id);
    }

    private GameSession? Captain(Party party)
    {
        if (services.Sessions.ByRole(party.Leader) is { IsBot: false } real) return real;
        foreach (long id in party.Members)
            if (services.Sessions.ByRole(id) is { IsBot: false } member) return member;
        return null;
    }

    /// <summary>The party's members on the bot's map, itself first; the dead ones too.</summary>
    private List<GameSession> Present(GameSession bot, long[] party)
    {
        var present = new List<GameSession> { bot };
        foreach (long id in party)
            if (services.Sessions.ByRole(id) is { SceneLoading: false } member && member != bot && member.WorldScene == bot.WorldScene) present.Add(member);
        return present;
    }

    /// <summary>No real player online: he may come back within <see cref="Alone"/>, then the bot leaves. One who left the party
    /// does not: only bots are in it, and each goes after a few seconds.</summary>
    private void Orphaned(GameSession bot, BotCompanion c, Party party, TimeSpan now)
    {
        c.AloneSince ??= now;
        bool deserted = party.Members.All(id => services.Sessions.ByRole(id) is { IsBot: true });
        if (now - c.AloneSince < (deserted ? TimeSpan.FromSeconds(3 + Mix(bot, 0x2A65C1D3) / 20.0) : Alone) || now < c.NextRequest) return;
        c.NextRequest = now + Again;
        Send(bot, TeamService.TeamLeave, new LeaveTeamReq { Guid = bot.Role?.Id ?? 0 });
    }

    /// <summary>A matched party's run is over, or never began: the bot says goodbye. True while it waits to be out.</summary>
    private bool RunOver(GameSession bot, BotCompanion c, TimeSpan now)
    {
        if (!c.Matched) return false;
        if (bot.InstanceId != 0) { c.WasInside = true; return false; }
        if (!c.WasInside && now - c.Since < Alone) return false;
        if (now >= c.NextRequest)
        {
            c.NextRequest = now + Again;
            Send(bot, TeamService.TeamLeave, new LeaveTeamReq { Guid = bot.Role?.Id ?? 0 });
        }
        return true;
    }

    /// <summary>The lead fell to a bot (the leader left): it goes to the real player.</summary>
    private void HandOver(GameSession bot, BotCompanion c, GameSession captain, TimeSpan now)
    {
        if (now < c.NextRequest || captain.Role is not { } role) return;
        c.NextRequest = now + Again;
        Send(bot, TeamService.TeamOperate, new TeamOperateReq { Oper = TeamOperationType.TeamOperTypeChangeLeader, TargetGuid = role.Id });
    }

    /// <summary>Dead: it waits a while for a resurrection, longer with a healer of ours at hand, then asks for the map's own revive
    /// (31013) until it is up.</summary>
    private void Down(GameSession bot, BotMind mind, BotCompanion c, long[] party, TimeSpan now)
    {
        if (c.DownSince == null)
        {
            c.DownSince = now;
            mind.Generation++;
            mind.Target = null;
            mind.Locked = 0;
            c.Goal = null;
            c.Evading = false;
            mind.State = BotMind.Phase.Reviving;
            c.NextRequest = now + TimeSpan.FromSeconds(8);
        }
        if (now < c.NextRequest || now - c.DownSince < Patience && HelpIsNear(bot, party)) return;
        c.NextRequest = now + Again;
        Send(bot, CombatService.Relive, new EntityReliveReq());
    }

    /// <summary>The captain is on another map, line or room. Only an open map is followed to: a dungeon takes the party in by
    /// its ready check.</summary>
    private void GoAfter(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, TimeSpan now)
    {
        mind.Target = null;
        c.LastNear = now;
        c.Moved = null;
        var at = captain.Position;
        if (c.Arrival?.World != captain.WorldScene) c.Arrival = (captain.WorldScene, new MapPoint(at.X, at.Y, at.Z, captain.Face));
        if (bot.InstanceId == 0 && captain.InstanceId == 0 && WalksOff(bot, mind, c, now)) return;
        if (mind.State == BotMind.Phase.Walking) StopHere(bot, mind);
        if (now < c.NextRequest) return;
        if (bot.InstanceId != 0) { LeaveRoom(bot, mind, c, now); return; }
        if (captain.InstanceId != 0 || captain.Dead || CombatService.Airborne(captain) || c.Arrival is not { } arrival) return;
        // By the way he took it comes in where he did; called from elsewhere, some steps off. It walks the rest.
        bool sameWay = c.Seen?.World == bot.WorldScene;
        Travel(bot, c, captain.SceneEntry, Around(bot, captain.SceneEntry, arrival.At, sameWay ? 2f : Aside), captain.LineNumber, now);
    }

    /// <summary>Its captain left this map: it first goes to where he did, as one takes the same portal. False once it is there,
    /// or cannot get there in time.</summary>
    private bool WalksOff(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now)
    {
        if (c.Seen is not { } seen || seen.World != bot.WorldScene) return false;
        c.WalkOffUntil ??= now + WalkOff;
        if (now >= c.WalkOffUntil || Distance(bot.Position.X, bot.Position.Z, seen.X, seen.Z) <= Near) return false;
        GoTo(bot, mind, c, seen.X, seen.Z, 1f, now);
        return true;
    }

    /// <summary>A place <paramref name="distance"/> m from (at), in the bot's own direction first, with free ground between; else (at).</summary>
    private MapPoint Around(GameSession bot, long scene, MapPoint at, float distance)
    {
        if (worldData.Map(scene) is not { Nav: { } nav } map) return at;
        for (int turn = 0; turn < 8; turn++)
        {
            float angle = MathF.Tau * (Mix(bot, 0x51ED270B) / 100f + turn / 8f);
            var spot = map.Standable(map.Grounded(at with { X = at.X + MathF.Sin(angle) * distance, Z = at.Z + MathF.Cos(angle) * distance }));
            if (nav.CanWalk(at.X, at.Y, at.Z, spot.X, spot.Z)) return spot;
        }
        return at;
    }
    private const float Aside = 14f;

    private void LeaveRoom(GameSession bot, BotMind mind, BotCompanion c, TimeSpan now)
    {
        if (mind.State == BotMind.Phase.Walking) StopHere(bot, mind);
        c.DownSince = null;
        c.NextRequest = now + Again;
        Send(bot, DungeonService.Leave, new LeaveDungeonReq());
    }

    private void Travel(GameSession bot, BotCompanion c, long scene, MapPoint to, int line, TimeSpan now)
    {
        c.NextRequest = now + Again;
        c.Goal = null;
        var at = worldData.Map(scene)?.Standable(to) ?? to;
        loop.PostOwned(bot, async () => { await services.Scenes.EnterSceneAsync(bot, scene, at, lineNumber: line); }, "bot follow");
    }

    // ---- keeping up ----

    /// <summary>Too far from the captain to do anything else: it runs after him; only when it is stuck or far behind for
    /// long is it put some steps from him, and walks up.</summary>
    private bool CatchUp(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, TimeSpan now)
    {
        float d = Distance(bot.Position.X, bot.Position.Z, captain.Position.X, captain.Position.Z);
        if (d <= Leash) { c.LastNear = now; c.Moved = null; return false; }
        if (Casting(bot)) return false; // the heal or the resurrection first
        mind.Target = null;
        if (c.Moved is not { } moved || Distance(bot.Position.X, bot.Position.Z, moved.X, moved.Z) > 2f) c.Moved = moved = (bot.Position.X, bot.Position.Z, now);
        double hurry = bot.InstanceId != 0 ? 4 : 1; // a room's next part can be out of reach on foot
        if ((now - moved.At > Stuck / hurry || d > Lost && now - c.LastNear > Hopeless / hurry) && !CombatService.Airborne(captain))
        {
            c.LastNear = now;
            c.Moved = null;
            StopHere(bot, mind);
            var at = captain.Position;
            var beside = Around(bot, bot.SceneEntry, new MapPoint(at.X, at.Y, at.Z, captain.Face), Aside);
            loop.PostOwned(bot, () => services.Scenes.TeleportInMapAsync(bot, beside), "bot catch up");
            return true;
        }
        GoTo(bot, mind, c, captain.Position.X, captain.Position.Z, Math.Max(4f, d / 5), now);
        return true;
    }

    /// <summary>
    /// While a raid boss runs one of its scripted trials the player knows what to do and the bot does not: it stays right on
    /// him, so it shares his circle, his cover and his side. It still heals and casts from there.
    /// </summary>
    private bool Huddle(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, TimeSpan now)
    {
        if (!DungeonService.TrialUnderWay(bot) || captain.Dead) return false;
        c.LastNear = now;
        if (Distance(bot.Position.X, bot.Position.Z, captain.Position.X, captain.Position.Z) > OnHim)
        {
            GoTo(bot, mind, c, captain.Position.X, captain.Position.Z, 0.5f, now);
            return true;
        }
        if (mind.State == BotMind.Phase.Walking) StopHere(bot, mind);
        return false;
    }
    private const float OnHim = 1.2f;

    /// <summary>Nothing to do: it keeps its own place round the captain, so companions do not stand in one another.</summary>
    private void Keep(GameSession bot, BotMind mind, BotCompanion c, GameSession captain, long[] party, TimeSpan now)
    {
        mind.Target = null;
        float d = Distance(bot.Position.X, bot.Position.Z, captain.Position.X, captain.Position.Z);
        if (mind.State != BotMind.Phase.Walking && d <= Loose || Casting(bot)) return;
        float angle = MathF.Tau * Math.Max(0, Array.IndexOf(party, bot.Role?.Id ?? 0)) / Math.Max(1, party.Length);
        GoTo(bot, mind, c, captain.Position.X + MathF.Sin(angle) * Near, captain.Position.Z + MathF.Cos(angle) * Near, 2f, now);
    }

    /// <summary>
    /// Goes on toward (x, z): along the walk under way while it still ends within <paramref name="slack"/> of there, else a
    /// new one, straight where the ground allows and by a searched path where not.
    /// </summary>
    private void GoTo(GameSession bot, BotMind mind, BotCompanion c, float x, float z, float slack, TimeSpan now)
    {
        bool heading = c.Goal is { } goal && Distance(goal.X, goal.Z, x, z) <= slack;
        if (mind.State == BotMind.Phase.Walking && heading && !Dangerous(bot, x, z)) { Step(bot, mind, now); return; }
        if (mind.State == BotMind.Phase.Planning && now < mind.Until) return;
        if (mind.State == BotMind.Phase.Waiting && now < mind.Until && heading) return; // no way there was found just now
        if (Dangerous(bot, x, z)) { StopHere(bot, mind); return; } // it waits outside until the hit has landed
        c.Goal = (x, z);
        if (!Straight(bot, mind, x, z, now)) StartPathTo(bot, mind, now, x, z);
    }

    private bool Straight(GameSession bot, BotMind mind, float x, float z, TimeSpan now)
    {
        var at = bot.Position;
        if (worldData.Map(bot.SceneEntry)?.Nav is not { } nav || !nav.CanWalk(at.X, at.Y, at.Z, x, z, out float y)) return false;
        Follow(bot, mind, [(x, y, z)], now);
        return true;
    }

    private void StopHere(GameSession bot, BotMind mind)
    {
        if (mind.State == BotMind.Phase.Walking) Halt(bot);
        Stand(mind);
        if (mind.Companion is { } c) (c.Goal, c.Evading) = (null, false);
    }

    /// <summary>Standing, free to decide; a path still being searched is no longer wanted.</summary>
    private static void Stand(BotMind mind)
    {
        mind.Generation++;
        mind.State = BotMind.Phase.Waiting;
        mind.Until = TimeSpan.Zero;
    }

    /// <summary>A cast that moving would break off.</summary>
    private bool Casting(GameSession bot) => bot.SkillCast is { Cancelled: false } cast && loop.NowMs < cast.StartMs + cast.ChantMs + cast.ActionMs;
}
