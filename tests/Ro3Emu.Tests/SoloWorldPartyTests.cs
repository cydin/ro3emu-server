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
public sealed partial class SoloWorldPartyTests : IAsyncLifetime
{
    private const int Monster = 16320006;
    private const long Cave = 4000201, Field = 10112;
    private const long Lair = 4000301;
    private const int LairMulti = 9601, MatchEntry = 100, Potion = 1000000;
    private const int PlainArmour = 2990010, GoodArmour = 2990020, LaterArmour = 2990030, PlainRing = 2990040, GoodRing = 2990050, Dress = 40990001, Hat = 10990001, RareHat = 20990001;
    private const int HealGroup = 986, BlessGroup = 987, ReviveGroup = 988, HandHealGroup = 989, Blessed = 98701;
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
        // Only the bot is left in the party: it leaves too.
        await _server.UntilAsync(() => bot.SceneEntry == SyntheticData.Town && !bot.SceneLoading, "the bot went home", Wait);
        Assert.Equal(0, await Read(() => bot.WorldState.UnitTeamId));
    }

    /// <summary>Far away on the same map: it runs all the way. Its place is read at every tick; a jump would show.</summary>
    [Fact]
    public async Task ABotRunsAfterItsCaptainRatherThanTeleport()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await _server.UntilAsync(() => Apart(captain, bot) < 5, "side by side", Wait);
        float farthest = 0;
        var (x, z) = await Read(() => (bot.Position.X, bot.Position.Z));
        await Loop(() => Place(captain, x > 128 ? x - 70 : x + 70, z));
        await _server.UntilAsync(() =>
        {
            farthest = Math.Max(farthest, MathF.Abs(bot.Position.X - x) + MathF.Abs(bot.Position.Z - z));
            (x, z) = (bot.Position.X, bot.Position.Z);
            return Apart(captain, bot) < 6;
        }, "it ran there", TimeSpan.FromSeconds(50));
        Assert.True(farthest < 10, $"it jumped {farthest} m");
    }

    /// <summary>The captain leaves the map: the bot first goes to where he did.</summary>
    [Fact]
    public async Task ABotTakesTheWayItsCaptainTook()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await _server.UntilAsync(() => Apart(captain, bot) < 5, "side by side", Wait);
        var (x, z) = await Read(() => (captain.Position.X > 128 ? captain.Position.X - 15 : captain.Position.X + 15, captain.Position.Z));
        await Loop(() => Place(captain, x, z));
        await PassAsync(TimeSpan.FromMilliseconds(400)); // it sees him there
        float nearest = float.MaxValue;
        var move = MoveAsync(player, captain, Field, 40, 40);
        await _server.UntilAsync(() =>
        {
            if (bot.SceneEntry == SyntheticData.Town) nearest = MathF.Min(nearest, MathF.Abs(bot.Position.X - x) + MathF.Abs(bot.Position.Z - z));
            return bot.WorldScene == captain.WorldScene && !bot.SceneLoading && bot.SceneEntry == Field;
        }, "it followed", Wait);
        await move;
        Assert.True(nearest < 5, $"it left {nearest} m from where the captain did");
    }

    /// <summary>A bot's outfit suits its level, is upgraded, and is not done twice; the costume share takes it on and off.</summary>
    [Fact]
    public async Task ABotIsDressedAndArmedForItsLevel()
    {
        await StartAsync(o => o.SoloWorld.Costumes = 1);
        var bot = await BotAsync();
        var seeder = _server.Service<BotSeeder>();
        await Loop(async () =>
        {
            var character = _server.Service<CharacterService>();
            await character.SetLevelAsync(bot, 60, 1);
            await character.AddItemAsync(bot, PlainRing, 2);
            foreach (var ring in bot.Items.Where(i => i.Entry == PlainRing).ToArray())
            {
                await _server.Service<AppraisalService>().AppraiseGrantedAsync(bot, ring);
                await character.EquipAsync(bot, new EquipItemOprReq { ItemGUID = ring.Guid });
            }
            Assert.Equal(2, bot.Items.Count(i => i.Grid > 0));
            await seeder.OutfitAsync(bot, 0);
        });
        var worn = await Read(() => bot.Items.Where(i => i.Grid > 0).Select(i => (i.Entry, CharacterService.IsAppraised(i))).ToArray());
        Assert.Equal([(GoodArmour, true), (GoodRing, true), (GoodRing, true)], worn.OrderBy(w => w.Entry)); // not the plain ones, nor the one of level 70
        int grid = await Read(() => bot.Items.Single(i => i.Entry == GoodArmour).Grid);
        var before = await Read(() => bot.Profile.EquipLevels);
        Assert.InRange(before.Refine[grid], 5, 7);
        Assert.InRange(before.Strength[grid], 7, 10);
        Assert.Contains(await Read(() => bot.Profile.Wardrobe!.CurUseAppearances.Values.ToArray()), id => id is Dress or Hat);

        Assert.DoesNotContain(RareHat, await Read(() => bot.Profile.Wardrobe!.AllLightUpAppearances.Keys.ToArray())); // rare looks stay the players'
        int items = await Read(() => bot.Items.Count);
        await Loop(() => seeder.OutfitAsync(bot, 0));
        Assert.Same(before, await Read(() => bot.Profile.EquipLevels));
        Assert.Equal(items, await Read(() => bot.Items.Count));
        await Loop(async () => { _server.Service<Microsoft.Extensions.Options.IOptions<Ro3Emu.Server.ServerOptions>>().Value.SoloWorld.Costumes = 0; await seeder.OutfitAsync(bot, 0); });
        Assert.DoesNotContain(await Read(() => bot.Profile.Wardrobe!.CurUseAppearances.Values.ToArray()), id => id is Dress or Hat);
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

    /// <summary>One player queues alone for a five-person boss: free bots fill the match, enter with him, and leave the party
    /// when he does.</summary>
    [Fact]
    public async Task FreeBotsFillAPlayersMatchmakingAndLeaveAfterTheRun()
    {
        var (player, captain, online) = await MatchedRunAsync();
        await using var _ = player;
        await player.SendGameAsync(DungeonService.Leave, new LeaveDungeonReq());
        await _server.UntilAsync(() => captain.InstanceId == 0, "the captain left", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => online.All(b => b is { InstanceId: 0, SceneLoading: false } && b.WorldState.UnitTeamId == 0), "the bots said goodbye", Wait);
    }

    /// <summary>In a boss room the party shares its revives (three here): bots are raised while one is left for the captain.</summary>
    [Fact]
    public async Task AHealerRaisesBotsTooButKeepsTheCaptainsRevive()
    {
        var (player, captain, online) = await MatchedRunAsync(ReviveGroup, HandHealGroup);
        await using var _ = player;
        var party = await Read(() => online.Where(b => b.InstanceId == captain.InstanceId).ToArray());
        foreach (var fallen in party[..2])
        {
            await Loop(() => _server.Service<CombatService>().PlayerDiesAsync(fallen));
            await _server.UntilAsync(() => !fallen.Dead, "another bot raised it", Wait);
        }
        Assert.Equal(1, await Read(() => DungeonService.SharedRevivesLeft(captain)));
        await Loop(() => _server.Service<CombatService>().PlayerDiesAsync(party[0]));
        await PassAsync(TimeSpan.FromSeconds(6));
        Assert.True(await Read(() => party[0].Dead));
        await Loop(() => _server.Service<CombatService>().PlayerDiesAsync(captain));
        await _server.UntilAsync(() => captain.WorldState.ReviveSource != 0, "the captain was offered the last one", Wait);
    }

    [Fact]
    public async Task OnAnOpenMapABotWaitsForTheHealerAndIsHealedAfterwards()
    {
        await StartAsync(o => o.SoloWorld.Bots = 2);
        await using var player = await _server.InWorldAsync("Captain");
        var bots = await Read(() => _server.Service<BotDirector>().Online.ToArray());
        await Loop(() => { foreach (int group in new[] { ReviveGroup, HandHealGroup }) bots[0].Progress!.Skills[group] = 1; });
        await InviteAsync(player, bots[0]);
        await player.SendGameAsync(TeamService.TeamInvite, new InviteIntoTeamReq { Guid = bots[1].Role!.Id });
        var captain = _server.Session(player);
        await _server.UntilAsync(() => bots.All(b => b.WorldState.UnitTeamId != 0 && Apart(b, captain) < 6), "both beside him", Wait);
        await Loop(() => _server.Service<CombatService>().PlayerDiesAsync(bots[1]));
        await _server.UntilAsync(() => bots[1].WorldState.ReviveSource == bots[0].Role!.Id, "the healer offered to raise it", Wait);
        await _server.UntilAsync(() => !bots[1].Dead, "it got up", Wait);
        long hurt = await Read(() =>
        {
            bots[1].CurrentHp = Math.Max(1, _server.Service<CharacterService>().Stats(bots[1])[AttributeId.MaxHp] / 5);
            return bots[1].CurrentHp!.Value;
        });
        await _server.UntilAsync(() => bots[1].CurrentHp is null || bots[1].CurrentHp > hurt * 2, "and healed it", Wait);
    }

    /// <summary>The captain in a five-person boss room with four hired bots, all of which learned <paramref name="skills"/>.</summary>
    private async Task<(BotClient Player, GameSession Captain, GameSession[] Bots)> MatchedRunAsync(params int[] skills)
    {
        await StartAsync(o => o.SoloWorld.Bots = 6);
        var player = await _server.InWorldAsync("Captain");
        var captain = _server.Session(player);
        var online = await Read(() => _server.Service<BotDirector>().Online.ToArray());
        await Loop(() => { foreach (var bot in online) foreach (int group in skills) bot.Progress!.Skills[group] = 1; });
        await Loop(() => _server.Service<DungeonMatchService>().ShortAfterSeconds = 1);
        var search = new StartMatchReq
        {
            MatchEntryId = MatchEntry,
            MatchData = new MatchData { MultiDungeon = new MultiDungeonMatchData { DungeonId = Lair, MultiDungeonId = LairMulti, MarkId = 1 } },
        };
        await player.SendGameAsync(DungeonMatchService.StartMatch, search);
        Assert.Equal(0, (await TestServer.NextAsync(player, DungeonMatchService.StartMatch, StartMatchResp.Parser)).Result);
        await player.Inbox.WaitAsync(e => e.IsGame(DungeonMatchService.ReadyNotify), Wait);
        await player.SendGameAsync(DungeonMatchService.Ready, new MatchReadyReq { MatchEntryId = MatchEntry, PlayerId = captain.Role!.Id, IsReady = true });
        await _server.UntilAsync(() => captain.InstanceId != 0 && online.Count(b => b.InstanceId == captain.InstanceId) == 4, "four bots entered with him", Wait);
        await LoadedAsync(player, captain);
        await _server.UntilAsync(() => captain.DungeonAttempt is { Started: true }, "the run began", Wait);
        return (player, captain, online);
    }

    [Fact]
    public async Task BotsStopSearchingWhenThePlayerDoes()
    {
        await StartAsync(o => o.SoloWorld.Bots = 2); // too few to fill the match
        await using var player = await _server.InWorldAsync("Captain");
        var matches = _server.Service<DungeonMatchService>();
        await Loop(() => matches.ShortAfterSeconds = 1);
        await player.SendGameAsync(DungeonMatchService.StartMatch, new StartMatchReq
        {
            MatchEntryId = MatchEntry,
            MatchData = new MatchData { MultiDungeon = new MultiDungeonMatchData { DungeonId = Lair, MultiDungeonId = LairMulti, MarkId = 1 } },
        });
        var online = await Read(() => _server.Service<BotDirector>().Online.ToArray());
        await _server.UntilAsync(() => online.All(matches.Owns), "the bots joined his search", Wait);
        await player.SendGameAsync(DungeonMatchService.CancelMatch, new CancelMatchReq { MatchEntryId = MatchEntry });
        await _server.UntilAsync(() => !online.Any(matches.Owns), "the bots stopped too", Wait);
    }

    [Fact]
    public async Task BotsApplyToAPartyThatRecruits()
    {
        await StartAsync(o => o.SoloWorld.Bots = 6);
        await using var player = await _server.InWorldAsync("Captain");
        await player.SendGameAsync(TeamService.TeamCreate, new TeamCreateReq { TeamType = TeamType.Five, TargetId = 1001 });
        await TestServer.NextAsync(player, TeamService.TeamCreate, TeamCreateResp.Parser);
        await player.SendGameAsync(TeamService.TeamChangeInfo, new ChangeTeamInfoReq { TargetId = 1001, IsAutoAgree = true });
        await player.SendGameAsync(TeamService.TeamRecruit, new TeamRecruitReq { Content = "LFM" });
        long self = (long)player.Self!.Uuid;
        await _server.UntilAsync(() => _server.Service<TeamService>().MembersOf(self).Count == 5, "four bots joined", Wait);
    }

    [Fact]
    public async Task ABotKeepsOffTheGroundABossLeft()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        var boss = await SpawnAsync(captain, 12);
        var ground = new MvpFieldUnit
        {
            Uid = (1L << 52) | (1L << 47) | 77, SceneEntry = captain.SceneEntry, InstanceId = 0, RuntimeMap = captain.RuntimeMap, NpcId = Monster,
            EntityType = 4, Boss = boss, BornMs = 0, EndMs = long.MaxValue, X = bot.Position.X, Z = bot.Position.Z, DangerRadius = 4,
        };
        await Loop(() => _server.Service<World>().AddUnitAsync(ground));
        await _server.UntilAsync(() => MathF.Sqrt(MathF.Pow(ground.X - bot.Position.X, 2) + MathF.Pow(ground.Z - bot.Position.Z, 2)) > 4, "the bot stepped off it", Wait);
    }

    /// <summary>A bot of a town with stalls opens one: goods of the system stalls' list, at a price the client offers. The player
    /// buys there, and the bot's stall counts the sale.</summary>
    [Fact]
    public async Task ABotOpensAStallAPlayerCanBuyFrom()
    {
        await StartAsync(o => o.SoloWorld.Stalls = 1);
        await using var player = await _server.InWorldAsync("Buyer");
        var bot = await BotAsync();
        Task<StallsService.StallRow?> StallAsync() => _server.Service<MarketStore>().ReadCurrentAsync<StallsService.StallRow>("stall", $"p:{bot.Role!.Id}");
        await _server.UntilAsync(() => StallsService.HasStall(bot), "the bot opened its stall", TimeSpan.FromSeconds(120));
        var stall = await _server.OnLoopAsync(StallAsync);
        var offer = Assert.Single(stall!.Stock);
        Assert.Equal(Potion, offer.Item.Entry);
        Assert.Equal(220, offer.Price); // twice the 110 a player may ask at most

        var buyer = _server.Session(player);
        await Loop(() => _server.Service<CharacterService>().AddItemAsync(buyer, 2, 1000));
        await Loop(() => Place(buyer, stall.X, stall.Z));
        await player.SendGameAsync(StallsService.Buy, new PlayerStallsBuyItemReq { StallsID = stall.Owner, StallsItemID = offer.Id, Num = 1, Price = offer.Price });
        Assert.Equal(0, (await TestServer.NextAsync(player, StallsService.Buy, PlayerStallsBuyItemResp.Parser)).Result);
        Assert.Equal(offer.Price, (await _server.OnLoopAsync(StallAsync))!.Gains.Values.Sum());
    }

    [Fact]
    public async Task TheRealmChoosesWhatBotsSellAndTheStallsName()
    {
        await StartAsync(o =>
        {
            o.SoloWorld.Stalls = 1;
            o.SoloWorld.StallPricePercent = 500;
            o.SoloWorld.StallNames = ["Acid Shop"];
            o.SoloWorld.StallGoods = [new() { Item = Potion, Count = 7 }, new() { Item = 987654321 }];
        });
        await using var player = await _server.InWorldAsync("Buyer");
        var bot = await BotAsync();
        await _server.UntilAsync(() => StallsService.HasStall(bot), "the bot opened its stall", TimeSpan.FromSeconds(120));
        var stall = await _server.OnLoopAsync(() => _server.Service<MarketStore>().ReadCurrentAsync<StallsService.StallRow>("stall", $"p:{bot.Role!.Id}"));
        Assert.Equal("Acid Shop", stall!.Title);
        var offer = Assert.Single(stall.Stock);
        Assert.Equal((Potion, 7L, 550), (offer.Item.Entry, offer.Item.Stack, offer.Price));
    }

    /// <summary>
    /// Parties under stress on threaded loops: for a while the captain invites, kicks, travels, enters and leaves the dungeon in
    /// any order, while his bots are hurt, killed and marked by a boss. Then he disbands: every bot is alive, out of the
    /// dungeon, without a party and back in town, and no turn of any bot failed. The seed is in the failure message.
    /// </summary>
    [Theory]
    [Trait("Category", "Slow")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task NoBotGetsStuckWhateverHappensToItsParty(int seed)
    {
        var random = new Random(seed);
        await StartAsync(o => { o.SoloWorld.Bots = 8; o.Loops.MapLoops = 2; o.Loops.Threads = true; });
        await using var player = await _server.InWorldAsync("Captain");
        var captain = _server.Session(player);
        long self = captain.Role!.Id;
        var director = _server.Service<BotDirector>();
        var teams = _server.Service<TeamService>();
        var bots = await Read(() => director.Online.ToArray());
        for (int step = 0; step < 60; step++)
        {
            await SettledAsync(player, captain);
            var mates = bots.Where(b => b.WorldState.UnitTeamId != 0).ToArray();
            var mate = mates.Length > 0 ? mates[random.Next(mates.Length)] : null;
            switch (random.Next(9))
            {
                case 0 or 1 or 2:
                    if (captain.WorldState.UnitTeamId == 0)
                        await player.SendGameAsync(TeamService.TeamCreate, new TeamCreateReq { TeamType = TeamType.Five, TargetId = 1001 });
                    foreach (var guest in bots.Where(b => b.WorldState.UnitTeamId == 0).Take(3))
                        await player.SendGameAsync(TeamService.TeamInvite, new InviteIntoTeamReq { Guid = guest.Role!.Id });
                    break;
                case 3 or 4 when captain.InstanceId == 0:
                    await player.SendGameAsync(DungeonService.Enter, new EnterDungeonReq { SceneEntry = Cave });
                    break;
                case 5 when captain.InstanceId != 0:
                    await player.SendGameAsync(DungeonService.Leave, new LeaveDungeonReq());
                    break;
                case 5:
                    await Loop(() => _server.Service<SceneService>().EnterSceneAsync(captain, captain.SceneEntry == Field ? SyntheticData.Town : Field, new MapPoint(random.Next(40, 200), 0, random.Next(40, 200), 0)));
                    break;
                case 6 when mate != null:
                    await player.SendGameAsync(TeamService.TeamOperate, new TeamOperateReq { Oper = TeamOperationType.TeamOperTypeKick, TargetGuid = mate.Role!.Id });
                    break;
                case 7 when mate is { Dead: false, SceneLoading: false }:
                    await _server.OnLoopAsync(() => _server.Loop.OnSessionAsync(mate, () => _server.Service<CombatService>().PlayerDiesAsync(mate)));
                    break;
                case 8:
                    await Loop(() => Place(captain, random.Next(40, 200), random.Next(40, 200)));
                    break;
            }
            await PassAsync(TimeSpan.FromMilliseconds(random.Next(200, 2500)));
        }
        await SettledAsync(player, captain);
        await player.SendGameAsync(TeamService.TeamLeave, new LeaveTeamReq());
        await Loop(async () => { foreach (var b in bots) await teams.LeaveAsync(b); });
        await PassAsync(TimeSpan.FromSeconds(4)); // an answer to the last invitation may still be on its way
        await Loop(async () => { foreach (var b in bots) await teams.LeaveAsync(b); });
        await _server.UntilAsync(() => bots.All(b => b is { InstanceId: 0, SceneLoading: false, Dead: false, SceneEntry: SyntheticData.Town } && b.WorldState.UnitTeamId == 0),
            $"every bot home (seed {seed}): " + string.Join("; ", bots.Select(b => $"{b.SceneEntry}/{b.InstanceId} dead {b.Dead} loading {b.SceneLoading} team {b.WorldState.UnitTeamId}")),
            TimeSpan.FromSeconds(60));
        Assert.Equal(0, director.FailedTurns);
    }

    /// <summary>Loads whatever map the captain is being sent to, and gets him up again.</summary>
    private async Task SettledAsync(BotClient player, GameSession captain)
    {
        if (captain.SceneLoading) await LoadedAsync(player, captain);
        if (captain.Dead) await Loop(() => _server.Service<CombatService>().PublishReviveAsync(captain, null));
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
              "_iRoleCntLimit":5,"_iLimitTime":600000},
             "{{{Lair}}}":{"_iID":{{{Lair}}},"_kResSceneEditorName":"synthetic_cave","_iMapResourceID":1,"_iDungeonType":2,"_iGamePlayType":10,
              "_iRoleCntLimit":5,"_iLimitTime":600000,"_iReviveTrigger":2}}
            """);
        // A five-person boss and its matchmaking entry.
        Write(root, "TenGameplayConfig", $$$"""
            {"{{{LairMulti}}}":{"_iID":{{{LairMulti}}},"_iType":{{{LairMulti}}},"_iGroup":1,"_iDifficulty":1,"_kLimit":[5,5],"_kBoss":[[1,96011,901]]}}
            """);
        Write(root, "TenGameplayBossConfig", $$$"""
            {"96011":{"_iID":96011,"_iBoss":{{{Monster}}},"_iDungeon":{{{Lair}}},"_iMatchID":{{{MatchEntry}}},"_iOriginalReviveNum":3}}
            """);
        Write(root, "MatchConfig", $$$"""{"{{{MatchEntry}}}":{"_iID":{{{MatchEntry}}},"_iMatchType":2,"_iStartQuantity":5} }""");
        // The town allows stalls, and the system stalls sell one thing a player may trade.
        var parameters = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root, "config", "PublicParamConfig.json")))!;
        parameters["StallsMapID"] = System.Text.Json.Nodes.JsonNode.Parse("[10111]");
        parameters["StallsExpenses"] = System.Text.Json.Nodes.JsonNode.Parse("[2,50]");
        Write(root, "PublicParamConfig", parameters.ToJsonString());
        Write(root, "TradeConfig", $$$"""
            {"{{{Potion}}}":{"_iID":{{{Potion}}},"_iTrade":2,"_iTradeType":0,"_iBasePrice":100,"_iMoney":2,"_iShelveLimit":10,"_iBuyLimit":10,"_kStableRange":[9,11]}}
            """);
        Write(root, "StallSystemItem", $$$"""{"1":{"_iID":1,"_iItemID":{{{Potion}}},"_kPrice":[2,100],"_iTakeFirst":[1,5],"_iBuyLimit":5} }""");
        PrepareOutfits(root);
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
             "98901":{"_iID":98901,"_iSkillID":{{{HandHealGroup}}},"_iLevel":1,"_iMaxLevel":1,"_iMode":0,"_iBasicType":1,"_iAutoUse":0,
               "_iDmgType":3,"_iRelease":1,"_iRangeType":1,"_iTargetMax":1,"_iDistanceMax":1000,"_iActionTime":300,
               "_kDamageParam1":[10000],"_kDamageParam2":[5000]},
             "98801":{"_iID":98801,"_iSkillID":{{{ReviveGroup}}},"_iLevel":1,"_iMaxLevel":1,"_iMode":0,"_iBasicType":1,"_iAutoUse":1,
               "_kAutoAttackAI":"reborn","_kScriptLogic":"Resurrection","_iDmgType":3,"_iRelease":1,"_iRangeType":1,"_iTargetMax":1,
               "_iDistanceMax":1000,"_iActionTime":300},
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

    /// <summary>Three suits of armour and two rings (grid levels up to 10, one more per six base levels), a dress and a hat; invented rows.</summary>
    private static void PrepareOutfits(string root)
    {
        var items = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root, "config", "ItemConfig.json")))!;
        foreach (var (id, level, quality, part) in new[] { (PlainArmour, 50, 2, 4), (GoodArmour, 50, 5, 4), (LaterArmour, 70, 5, 4), (PlainRing, 10, 2, 7), (GoodRing, 50, 5, 7) })
            items[id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = System.Text.Json.Nodes.JsonNode.Parse($$$"""
                {"_iID":{{{id}}},"_iType":5,"_iBagTab":2,"_iStackLimit":1,"_iQuality":{{{quality}}},"_iLevelNeed":{{{level}}},"_iEquipPart":{{{part}}},"_iEquipId":2990000}
                """);
        Write(root, "ItemConfig", items.ToJsonString());
        Write(root, "EquipConfig", """{"2990000":{"_iID":2990000,"_iIfAppraise":1,"_kBasicAttribute":[[103,10,20]]}}""");
        foreach (var (table, field) in new[] { ("StrengthenTable", "_iStrengthenInterval"), ("RefiningTable", "_iRefiningInterval") })
            Write(root, table, "{" + string.Join(",", from grid in Enumerable.Range(1, 8)
                                                      from level in Enumerable.Range(1, 12)
                                                      select $$"""  "{{grid * 100 + level}}":{"_iID":{{grid * 100 + level}},"_iEquipType":{{grid}},"{{field}}":{{level}},"_iLev":{{level * 6}}}""") + "}");
        Write(root, "WardRobeConfig", $$$"""{"{{{Dress}}}":{"_iID":{{{Dress}}},"_iType":4},"{{{Hat}}}":{"_iID":{{{Hat}}},"_iType":1},"{{{RareHat}}}":{"_iID":{{{RareHat}}},"_iType":2,"_iQuality":5}}""");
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
