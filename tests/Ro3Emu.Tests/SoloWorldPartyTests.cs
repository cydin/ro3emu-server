using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.Bots;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Tests;

/// <summary>
/// Bots with real players (Ro3Emu:SoloWorld:Companions): they accept a party, a guild and a friend, follow the player to
/// another map and into a dungeon, look after him, fight at his side and leave a boss's marked area. On the synthetic data
/// with a flat, wholly walkable nav grid, a one-wave dungeon and two invented skills added.
/// </summary>
public sealed class SoloWorldPartyTests : IAsyncLifetime
{
    private const int Monster = 16320006;
    private const long Cave = 4000201, Field = 10112;
    private const int HealGroup = 986, BlessGroup = 987, Blessed = 98701;
    private const int GridSize = 256;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ro3emu-companions-" + Guid.NewGuid().ToString("N"));
    private TestServer _server = null!;

    public Task InitializeAsync() { PrepareData(_root); return Task.CompletedTask; }

    public async Task DisposeAsync()
    {
        if (_server != null) await _server.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ABotAcceptsAPartyAndWalksBesideItsCaptain()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await Loop(() => Place(captain, bot.Position.X + 15, bot.Position.Z));
        await _server.UntilAsync(() => Apart(captain, bot) < 5, "the bot walked to its captain", Wait);
        Assert.False(await Read(() => BotBrain.IsAsleep(bot)));
        Assert.Equal(0, _server.Service<AccountStore>().BotWrites);
    }

    [Fact]
    public async Task ABotThatWasToldToAcceptNothingAnswersNoInvitation()
    {
        await StartAsync(o => o.SoloWorld.Companions.AcceptParty = false);
        await using var player = await _server.InWorldAsync("Captain");
        var bot = await BotAsync();
        await InviteAsync(player, bot);
        await PassAsync(TimeSpan.FromSeconds(4)); // longer than any answer takes
        Assert.Equal(0, await Read(() => bot.WorldState.UnitTeamId));
    }

    [Fact]
    public async Task ABotFollowsToAnotherMapAndGoesHomeWhenThePartyIsOver()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await MoveAsync(player, captain, Field, 40, 40);
        await _server.UntilAsync(() => bot.WorldScene == captain.WorldScene && !bot.SceneLoading, "the bot followed", Wait);
        await _server.UntilAsync(() => Apart(captain, bot) < 6, "the bot stands beside its captain", Wait);

        await player.SendGameAsync(TeamService.TeamLeave, new LeaveTeamReq());
        // The lead falls to the bot, alone: without a real player it leaves after two minutes. Kicked here instead.
        await Loop(() => _server.Service<TeamService>().LeaveAsync(bot));
        await _server.UntilAsync(() => bot.SceneEntry == SyntheticData.Town && !bot.SceneLoading, "the bot went home", Wait);
    }

    [Fact]
    public async Task ABotEntersTheDungeonWithItsCaptainAndLeavesAfterHim()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await player.SendGameAsync(DungeonService.Enter, new EnterDungeonReq { SceneEntry = Cave });
        await _server.UntilAsync(() => captain.InstanceId != 0 && bot.InstanceId == captain.InstanceId, "both entered the room", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => bot.DungeonAttempt is { Started: true }, "the run began: every member loaded", Wait);
        // One of the room's monsters stands near the captain: the bot takes it on unasked.
        await _server.UntilAsync(() => bot.Combat.LockTarget != 0, "the bot fights in the room", Wait);

        await player.SendGameAsync(DungeonService.Leave, new LeaveDungeonReq());
        await _server.UntilAsync(() => captain.InstanceId == 0, "the captain left", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => bot.InstanceId == 0 && !bot.SceneLoading, "the bot left after him", Wait);
    }

    /// <summary>Kicked in the middle of a run, alive or dead: it leaves the room and goes home, and the captain's run goes on.
    /// The dead one asks for no revive first: a room may refuse it for good.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABotKickedInADungeonLeavesItAndGoesHome(bool dead)
    {
        var (player, captain, bot) = await InTheCaveAsync();
        await using var _ = player;
        if (dead) await DieForGoodAsync(bot);
        await player.SendGameAsync(TeamService.TeamOperate, new TeamOperateReq
        { Oper = TeamOperationType.TeamOperTypeKick, TargetGuid = bot.Role!.Id });
        await _server.UntilAsync(() => bot is { InstanceId: 0, SceneLoading: false, Dead: false, SceneEntry: SyntheticData.Town }, "the bot went home", Wait);
        Assert.Equal(0, await Read(() => bot.WorldState.UnitTeamId));
        Assert.NotEqual(0, await Read(() => captain.InstanceId));
    }

    [Fact]
    public async Task ADeadBotLeavesTheDungeonAfterItsCaptainToo()
    {
        var (player, captain, bot) = await InTheCaveAsync();
        await using var _ = player;
        await DieForGoodAsync(bot);
        await player.SendGameAsync(DungeonService.Leave, new LeaveDungeonReq());
        await _server.UntilAsync(() => captain.InstanceId == 0, "the captain left", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => bot is { InstanceId: 0, SceneLoading: false, Dead: false }, "the bot left after him", Wait);
    }

    private async Task<(BotClient Player, GameSession Captain, GameSession Bot)> InTheCaveAsync()
    {
        var (player, captain, bot) = await PartyAsync();
        await player.SendGameAsync(DungeonService.Enter, new EnterDungeonReq { SceneEntry = Cave });
        await _server.UntilAsync(() => captain.InstanceId != 0 && bot.InstanceId == captain.InstanceId, "both entered the room", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => bot.DungeonAttempt is { Started: true }, "the run began", Wait);
        return (player, captain, bot);
    }

    /// <summary>Dead with every revive of the run used up.</summary>
    private Task DieForGoodAsync(GameSession bot) => Loop(async () =>
    {
        bot.DungeonAttempt!.RevivesUsed[bot.Role!.Id] = 1000;
        await _server.Service<CombatService>().PlayerDiesAsync(bot);
    });

    [Fact]
    public async Task ABotHealsAndBlessesItsCaptain()
    {
        var (player, captain, bot) = await PartyAsync(HealGroup, BlessGroup);
        await using var _ = player;
        long hurt = await Read(() =>
        {
            long max = _server.Service<CharacterService>().Stats(captain)[AttributeId.MaxHp];
            captain.CurrentHp = Math.Max(1, max / 5);
            return captain.CurrentHp.Value;
        });
        await _server.UntilAsync(() => captain.CurrentHp is null || captain.CurrentHp > hurt * 2, "the bot healed its captain", Wait);
        await _server.UntilAsync(() => captain.Buffs.Any(b => b.ConfigId == Blessed), "the bot blessed its captain", Wait);
        await _server.UntilAsync(() => bot.Buffs.Any(b => b.ConfigId == Blessed), "and itself", Wait);
    }

    [Fact]
    public async Task ABotFightsWhatAttacksItsCaptainButStartsNoFightItself()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        var monster = await SpawnAsync(captain, 4);
        await PassAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, await Read(() => bot.Combat.LockTarget)); // it minds its own business
        await Loop(() => _server.Service<MonsterService>().Engage(monster, captain));
        await _server.UntilAsync(() => bot.Combat.LockTarget == monster.Uid, "the bot took on its captain's attacker", Wait);
    }

    [Fact]
    public async Task ABotLeavesTheAreaABossMarksAndStaysOutUntilTheHit()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        var boss = await SpawnAsync(captain, 1);
        await Loop(() => Place(bot, captain.Position.X, captain.Position.Z));
        var mark = await Read(() =>
        {
            var skill = new BossSkill
            {
                Id = 1, Row = default, Area = BossSkillArea.AroundSelf, Radius = 7, HitMs = [6000], HitsPlayers = true, Damages = true,
            };
            boss.BossSkills = new BossSkillRuntime(new BossSkillBook { Family = "test", Skills = [skill] }) { CastSerial = 1 };
            return boss.BossSkills.Marked = new BossMark(skill, 1, boss.Pos, boss.Pos, 0, _server.Loop.NowMs, 0);
        });
        bool Inside() => mark.Threatens(bot.Position.X, bot.Position.Z, _server.Loop.NowMs);
        Assert.True(await Read(Inside));
        await _server.UntilAsync(() => !Inside(), "the bot stepped out", TimeSpan.FromSeconds(4));
        // Its captain stays inside: it does not walk back to him before the hit.
        for (int i = 0; i < 10; i++)
        {
            Assert.False(await Read(Inside));
            await PassAsync(TimeSpan.FromMilliseconds(100));
        }
        await _server.UntilAsync(() => Apart(captain, bot) < 6, "it came back after the hit", Wait);
    }

    [Fact]
    public void AMarkedAreaThreatensOnlyUntilItsLastHitAndARingOnlyItsWave()
    {
        var at = new Vec3 { X = 10, Z = 10 };
        BossSkill Skill((float, float)[]? rings) => new()
        {
            Id = 1, Row = default, Area = BossSkillArea.AroundSelf, Radius = 12, HitMs = [1000, 3000], HitsPlayers = true, HitRings = rings,
        };
        var whole = new BossMark(Skill(null), 1, at, at, 0, 0, 0);
        Assert.True(whole.Threatens(15, 10, 0));
        Assert.True(whole.Threatens(15, 10, 2999));
        Assert.False(whole.Threatens(15, 10, 3001));
        Assert.False(whole.Threatens(30, 10, 0));
        var ringed = new BossMark(Skill([(0, 4), (4, 12)]), 1, at, at, 0, 0, 0);
        Assert.False(ringed.Threatens(18, 10, 0)); // the outer wave comes later
        Assert.True(ringed.Threatens(12, 10, 0));
        Assert.True(ringed.Threatens(18, 10, 2000));
        Assert.False(ringed.Threatens(12, 10, 2000)); // the inner one is over
    }

    [Fact]
    public async Task ABotAcceptsAFriend()
    {
        await StartAsync();
        await using var player = await _server.InWorldAsync("Captain");
        var bot = await BotAsync();
        long self = (long)player.Self!.Uuid, other = bot.Role!.Id;
        await player.MicroAsync("FriendService", "apply", new() { ["Uid"] = self.ToString(), ["Target"] = other.ToString() });
        await _server.UntilAsync(() => _server.Service<FriendStore>().AreFriends(self, other), "the bot accepted", Wait);
    }

    [Fact]
    public async Task ABotJoinsAGuildItIsInvitedTo()
    {
        await StartAsync();
        await using var player = await _server.InWorldAsync("Captain");
        var captain = _server.Session(player);
        var bot = await BotAsync();
        var guilds = _server.Service<GuildService>();
        await Loop(() => guilds.CreateInstantAsync(captain, new GuildCreateReq { Name = "Friends", Icon = new GuildHeadIcon { BackgroundType = 100101, IconType = 200101 } }));
        long guild = _server.Service<GuildStore>().ForRole(captain.Role!.Id)?.Id ?? 0;
        Assert.NotEqual(0, guild);
        var invite = new GuildInviteReq();
        invite.TarPlayerID.Add(bot.Role!.Id);
        await player.SendGameAsync(GuildService.Invite, invite);
        await _server.UntilAsync(() => _server.Service<GuildStore>().ForRole(bot.Role!.Id)?.Id == guild, "the bot joined the guild", Wait);
    }

    [Fact]
    public async Task WithTheLoopSplitACompanionIsDecidedOnItsMapsLoop()
    {
        var (player, captain, bot) = await PartyAsync(o => { o.Loops.MapLoops = 2; o.Loops.Threads = true; });
        await using var _ = player;
        await MoveAsync(player, captain, Field, 40, 40);
        await _server.UntilAsync(() => bot.WorldScene == captain.WorldScene && !bot.SceneLoading, "the bot followed", Wait);
        var shards = _server.Service<LoopShards>();
        await Loop(shards.Reset);
        await PassAsync(TimeSpan.FromSeconds(2));
        var origins = System.Text.Json.JsonSerializer.SerializeToElement(shards.Snapshot()).GetProperty("byOrigin");
        Assert.DoesNotContain(origins.EnumerateObject(), o => o.Name.Contains(nameof(BotBrain), StringComparison.Ordinal));
    }

    // ---- setting up ----

    private async Task StartAsync(Action<Ro3Emu.Server.ServerOptions>? configure = null)
    {
        _server = await TestServer.StartSyntheticAsync(o =>
        {
            o.GameDataDir = _root;
            o.SoloWorld.Bots = 1;
            o.SoloWorld.Towns = [SyntheticData.Town];
            o.SoloWorld.Fields = [];
            configure?.Invoke(o);
        });
        await _server.Service<BotDirector>().Started.WaitAsync(Wait);
    }

    private Task<GameSession> BotAsync() => Read(() => _server.Service<BotDirector>().Online.Single());

    private Task<(BotClient Player, GameSession Captain, GameSession Bot)> PartyAsync(params int[] skills) => PartyAsync(null, skills);

    private async Task<(BotClient Player, GameSession Captain, GameSession Bot)> PartyAsync(Action<Ro3Emu.Server.ServerOptions>? configure, params int[] skills)
    {
        await StartAsync(configure);
        var bot = await BotAsync();
        await Loop(() => { foreach (int group in skills) bot.Progress!.Skills[group] = 1; });
        var player = await _server.InWorldAsync("Captain");
        await InviteAsync(player, bot);
        await _server.UntilAsync(() => bot.WorldState.UnitTeamId != 0, "the bot joined the party", Wait);
        return (player, _server.Session(player), bot);
    }

    private static async Task InviteAsync(BotClient player, GameSession bot)
    {
        await player.SendGameAsync(TeamService.TeamCreate, new TeamCreateReq { TeamType = TeamType.Five, TargetId = 1001 });
        await TestServer.NextAsync(player, TeamService.TeamCreate, TeamCreateResp.Parser);
        await player.SendGameAsync(TeamService.TeamInvite, new InviteIntoTeamReq { Guid = bot.Role!.Id });
        Assert.Equal(0, (await TestServer.NextAsync(player, TeamService.TeamInvite, InviteIntoTeamResp.Parser)).Result);
    }

    private async Task MoveAsync(BotClient player, GameSession session, long scene, float x, float z)
    {
        await Loop(() => _server.Service<SceneService>().EnterSceneAsync(session, scene, new MapPoint(x, 0, z, 0)));
        await LoadedAsync(player, session);
    }

    private async Task LoadedAsync(BotClient player, GameSession session)
    {
        await player.SendGameAsync(MsgId.SceneLoaded, new SceneLoadedReq { SceneId = session.SceneEntry, ViewMaxCount = 20 });
        await _server.UntilAsync(() => !session.SceneLoading && session.Handoff == null, "the player loaded the map", Wait);
    }

    private Task<MonsterUnit> SpawnAsync(GameSession beside, float distance) => _server.OnLoopAsync(async () =>
    {
        var monsters = _server.Service<MonsterService>();
        var template = monsters.Template(Monster) ?? throw new InvalidOperationException("Missing synthetic monster.");
        return await monsters.SpawnSingleAsync(beside.SceneEntry, Monster, new MapPoint(beside.Position.X + distance, 0, beside.Position.Z, 0),
            beside.InstanceId, customTemplate: template with { SpeedCm = 0, RoamDistance = 0 }) ?? throw new InvalidOperationException("No monster.");
    });

    private static void Place(GameSession session, float x, float z) => session.Position = new Vec3 { X = x, Y = 0, Z = z };

    private static float Apart(GameSession a, GameSession b) => a.WorldScene != b.WorldScene ? float.MaxValue
        : MathF.Sqrt(MathF.Pow(a.Position.X - b.Position.X, 2) + MathF.Pow(a.Position.Z - b.Position.Z, 2));

    /// <summary>Lets the loop run for a while.</summary>
    private async Task PassAsync(TimeSpan time)
    {
        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Loop(() => _server.Loop.Schedule(time, () => { elapsed.SetResult(); return Task.CompletedTask; }));
        await elapsed.Task.WaitAsync(Wait);
    }

    private Task<T> Read<T>(Func<T> read) => _server.OnLoopAsync(() => Task.FromResult(read()));
    private Task Loop(Action work) => _server.OnLoopAsync(work);
    private Task Loop(Func<Task> work) => _server.OnLoopAsync(work);

    private static void PrepareData(string root)
    {
        foreach (string file in Directory.EnumerateFiles(SyntheticData.Dir, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(root, Path.GetRelativePath(SyntheticData.Dir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Write(root, "MapConfig", """
            {"10111":{"_iID":10111,"_kResSceneEditorName":"synthetic_town","_iMapResourceID":1},
             "10112":{"_iID":10112,"_kResSceneEditorName":"synthetic_field","_iMapResourceID":1}}
            """);
        Write(root, "MapResource", """{"1":{"_iID":1,"_kNavDataName":"flat_dynamicmapdata.bytes"}}""");
        Write(root, "DungeonConfig", $$$"""
            {"{{{Cave}}}":{"_iID":{{{Cave}}},"_kResSceneEditorName":"synthetic_cave","_iMapResourceID":1,"_iDungeonType":1,"_iGamePlayType":6,
              "_iRoleCntLimit":5,"_iLimitTime":600000}}
            """);
        File.WriteAllText(Path.Combine(root, "sceneeditor", "synthetic_cave.json"), $$$"""
            {"m_kBornPoints":[{"isDefault":true,"position":{"x":60,"y":0,"z":60},"direction":0}],
             "m_kResurrectionPointList":[{"position":{"x":60,"y":0,"z":60},"direction":0}],
             "m_kMonsterSpawnPoints":{"1":{"Id":1,"npcId":{{{Monster}}},"position":{"x":66,"y":0,"z":60},"direction":0} }
            }
            """);
        // A heal and a blessing for one ally: both lock their target (_iRelease 1) and carry one of the client's auto battle trees.
        Write(root, "SkillConfig", $$$"""
            {"98601":{"_iID":98601,"_iSkillID":{{{HealGroup}}},"_iLevel":1,"_iMaxLevel":1,"_iMode":0,"_iBasicType":1,"_iAutoUse":1,
               "_kAutoAttackAI":"newheal","_iDmgType":3,"_iRelease":1,"_iRangeType":1,"_iTargetMax":1,"_iDistanceMax":1000,"_iActionTime":300,
               "_kDamageParam1":[10000],"_kDamageParam2":[5000]},
             "98701":{"_iID":98701,"_iSkillID":{{{BlessGroup}}},"_iLevel":1,"_iMaxLevel":1,"_iMode":0,"_iBasicType":1,"_iAutoUse":1,
               "_kAutoAttackAI":"testblessing","_iDmgType":3,"_iRelease":1,"_iRangeType":1,"_iTargetMax":1,"_iDistanceMax":1000,"_iActionTime":300,
               "_kBuff1":[[{{{Blessed}}},10000,600000]]}}
            """);
        // Maximum HP and SP for the level 1 Novice: without them nobody can be hurt or healed.
        Write(root, "AttriBaseLvConfig", """{"1000001":{"_iID":1000001,"_kAttri":[[101,1000],[102,500]]}}""");
        Write(root, "BuffConfig", $$$"""{"{{{Blessed}}}":{"_iID":{{{Blessed}}},"_iBuffID":987,"_iType":1}}""");
        Directory.CreateDirectory(Path.Combine(root, "nav"));
        File.WriteAllBytes(Path.Combine(root, "nav", "flat_dynamicmapdata.bytes"), FlatGrid());
    }

    /// <summary>A nav grid (NavGrid) of one block, every cell walkable at height 0.</summary>
    private static byte[] FlatGrid()
    {
        const int Header = 48, Entry = 16;
        byte[] grid = new byte[Header + Entry + GridSize * GridSize * 4];
        BitConverter.TryWriteBytes(grid.AsSpan(20), GridSize);
        BitConverter.TryWriteBytes(grid.AsSpan(24), GridSize);
        BitConverter.TryWriteBytes(grid.AsSpan(28), GridSize);
        BitConverter.TryWriteBytes(grid.AsSpan(Header), Header + Entry);
        for (int cell = Header + Entry; cell < grid.Length; cell += 4) grid[cell] = 0x80;
        return grid;
    }

    private static void Write(string root, string table, string json) => File.WriteAllText(Path.Combine(root, "config", table + ".json"), json);
}
