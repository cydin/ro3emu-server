using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>How far companions stand from their captain when there is nothing to do.</summary>
internal enum Formation { Loose, Close, Wide }

/// <summary>What a bot remembers while it is in a player's party (loop-owned, on its <see cref="BotMind"/>).</summary>
internal sealed class BotCompanion(long homeScene, MapPoint home)
{
    /// <summary>Where it stood when it joined: it goes back there once the party is over (0: it joined inside a room).</summary>
    internal long HomeScene { get; } = homeScene;
    internal MapPoint Home { get; } = home;

    /// <summary>Its castable skills by use, read again now and then (a level-up, a new skill).</summary>
    internal BotSkillBook? Book { get; set; }
    internal TimeSpan BookUntil { get; set; }
    /// <summary>Where the turn over its attack skills resumes.</summary>
    internal int AttackTurn { get; set; }
    /// <summary>Buffs tried on an ally, by (skill, role): not again before this time, whether or not it took.</summary>
    internal Dictionary<(int Skill, long Role), TimeSpan> Tried { get; } = [];

    // ---- its part, and what it was told (BotBrain.Talk) ----

    /// <summary>What it does in the party (<see cref="BotBrain"/>.Duties), and what a player told it to be.</summary>
    internal BotDuty Duty { get; set; }
    internal BotDuty? ToldDuty { get; set; }
    /// <summary>It stays here, until then.</summary>
    internal (float X, float Z)? Hold { get; set; }
    internal TimeSpan HoldUntil { get; set; }
    /// <summary>It does not fight.</summary>
    internal bool Passive { get; set; }
    /// <summary>It keeps its long-cooldown skills.</summary>
    internal bool Sparing { get; set; }
    /// <summary>The monster it was told to attack (its uid); 0: none.</summary>
    internal long Focus { get; set; }
    internal Formation Stand { get; set; }
    /// <summary>In a raid boss's trial: it must not move from its place this turn, and the unit to fight (its uid; 0: any).</summary>
    internal bool Rooted { get; set; }
    internal long Quarry { get; set; }
    /// <summary>Since when it leaves an unfought monster to the tank.</summary>
    internal (long Uid, TimeSpan At) LeftToTank { get; set; }

    /// <summary>The point its present walk goes to; null while it stands.</summary>
    internal (float X, float Z)? Goal { get; set; }
    /// <summary>It walks out of danger until it arrives: nothing else moves it.</summary>
    internal bool Evading { get; set; }
    /// <summary>When it may next step back from monsters at its side.</summary>
    internal TimeSpan NextRetreat { get; set; }
    /// <summary>When it was last near its captain, and where and when it last got on while running after him: it is put beside
    /// him only once it is stuck or hopelessly behind.</summary>
    internal TimeSpan LastNear { get; set; }
    internal (float X, float Z, TimeSpan At)? Moved { get; set; }
    /// <summary>Where it last saw its captain on its map: he left there, and it goes there before it follows.</summary>
    internal (long World, float X, float Z)? Seen { get; set; }
    /// <summary>Until when it walks there.</summary>
    internal TimeSpan? WalkOffUntil { get; set; }
    /// <summary>Where the captain came in on the map he is on now.</summary>
    internal (long World, MapPoint At)? Arrival { get; set; }

    /// <summary>When it may next ask for a map change, a leave, a new leader or a revive.</summary>
    internal TimeSpan NextRequest { get; set; }
    /// <summary>Since when no real player is online in the party.</summary>
    internal TimeSpan? AloneSince { get; set; }
    /// <summary>The party came from matchmaking (BotMind.Matched), since when, and whether it was in the run.</summary>
    internal bool Matched { get; init; }
    internal TimeSpan Since { get; init; }
    internal bool WasInside { get; set; }
    /// <summary>It is here without a party: in an event's room, or called by its guild; and since when the caller is elsewhere.</summary>
    internal bool Solo { get; init; }
    internal bool Called { get; set; }
    internal TimeSpan? LiegeGone { get; set; }
    /// <summary>Since when it lies dead.</summary>
    internal TimeSpan? DownSince { get; set; }
}
