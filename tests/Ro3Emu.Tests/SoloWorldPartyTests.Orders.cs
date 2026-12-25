using System.Collections.Concurrent;
using System.Globalization;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.Bots;
using Tencent.IM;

namespace Ro3Emu.Tests;

/// <summary>What a player says to his bots, the parts they take, and bots without a party: his guild's and an event's.</summary>
public sealed partial class SoloWorldPartyTests
{
    [Fact]
    public async Task CompanionsDoWhatTheyAreToldInThePartyChat()
    {
        var (player, captain, bot) = await PartyAsync();
        await using var _ = player;
        await _server.UntilAsync(() => Apart(captain, bot) < 5, "side by side", Wait);
        var said = await LinesOfBotsAsync();
        string channel = $"3_{captain.WorldState.UnitTeamId}";
        await player.JoinChatAsync(channel);

        await player.SendChatAsync(channel, 2, "wait here", channelIndex: 3);
        await _server.UntilAsync(() => said.Any(l => l.ReceiveId == channel && l.Content.Length > 0), "it answers", Wait);
        // The client shows a line only with its channel's parameters, and the sender's own id.
        Assert.Contains("\"iChannelIndex\":3", said.First().ExtraParam, StringComparison.Ordinal);
        Assert.Contains($"\"iRoleId\":{bot.Role!.Id}", said.First().ExtraParam, StringComparison.Ordinal);
        var (x, z) = await Read(() => (bot.Position.X, bot.Position.Z));
        await Loop(() => Place(captain, x > 128 ? x - 40 : x + 40, z));
        await PassAsync(TimeSpan.FromSeconds(4));
        Assert.True(await Read(() => Apart(captain, bot)) > 30, "it did not stay");
        await player.SendChatAsync(channel, 2, "follow", channelIndex: 3);
        await _server.UntilAsync(() => Apart(captain, bot) < 6, "it follows again", Wait);

        // It leaves a monster alone when told to, and takes it on when told that.
        await player.SendChatAsync(channel, 2, "stop attack", channelIndex: 3);
        await _server.UntilAsync(() => Companion(bot).Passive, "it was told", Wait);
        var monster = await SpawnAsync(captain, 4);
        await player.SendGameAsync(CombatService.LockEnemy, new LockEnemyReq { EnemyId = monster.Uid });
        await PassAsync(TimeSpan.FromSeconds(2));
        Assert.NotEqual(monster.Uid, await Read(() => bot.Combat.LockTarget));
        await player.SendChatAsync(channel, 2, "attack my target", channelIndex: 3);
        await _server.UntilAsync(() => bot.Combat.LockTarget == monster.Uid, "it attacks his target", Wait);

        await player.SendChatAsync(channel, 2, "leave party", channelIndex: 3);
        await _server.UntilAsync(() => bot.WorldState.UnitTeamId == 0, "it left", Wait);
        Assert.Equal(0, _server.Service<BotDirector>().FailedTurns);
    }

    [Fact]
    public async Task ABotAnswersAWhisperAndDoesNotHideWhatItIs()
    {
        await StartAsync();
        await using var player = await _server.InWorldAsync("Curious");
        var bot = await BotAsync();
        long self = _server.Session(player).Role!.Id;
        await player.SendChatAsync(bot.Role!.Id.ToString(CultureInfo.InvariantCulture), 1, "are you a bot?", channelIndex: 1);
        TextChatMessage line;
        do line = await player.NextChatLineAsync(); while (line.SenderId == self.ToString(CultureInfo.InvariantCulture)); // his own comes back too
        Assert.Equal(bot.Role.Id.ToString(CultureInfo.InvariantCulture), line.SenderId);
        Assert.Contains("bot", line.Content, StringComparison.Ordinal);
    }

    /// <summary>One bot of the swordsman lines is the tank; it goes for what is after somebody else.</summary>
    [Fact]
    public async Task OneBotTanksAndTakesTheMonsterOffTheOthers()
    {
        await StartAsync(o => o.SoloWorld.Bots = 2);
        await using var player = await _server.InWorldAsync("Captain");
        var captain = _server.Session(player);
        var bots = await Read(() => _server.Service<BotDirector>().Online.ToArray());
        await Loop(() => bots[1].Progress!.Career = 1410);
        await InviteAsync(player, bots[0]);
        await player.SendGameAsync(TeamService.TeamInvite, new InviteIntoTeamReq { Guid = bots[1].Role!.Id });
        await _server.UntilAsync(() => bots.All(b => b.WorldState.UnitTeamId != 0 && Apart(b, captain) < 6), "both beside him", Wait);
        await _server.UntilAsync(() => Companion(bots[1]).Duty == BotDuty.Tank, "the swordsman tanks", Wait);
        Assert.Equal(BotDuty.Damage, await Read(() => Companion(bots[0]).Duty));
        var (near, far) = (await SpawnAsync(captain, 3), await SpawnAsync(captain, 8));
        await Loop(() =>
        {
            var monsters = _server.Service<MonsterService>();
            monsters.Provoke(near, bots[1]); // already on the tank
            monsters.Provoke(far, captain);
        });
        await _server.UntilAsync(() => bots[1].Combat.LockTarget == far.Uid, "the tank took the captain's", Wait);
    }

    /// <summary>Called by a guild mate (32298): the bot answers, comes to him and goes home when he is gone.</summary>
    [Fact]
    public async Task ABotComesWhenItsGuildCalls()
    {
        await StartAsync();
        await using var player = await _server.InWorldAsync("Captain");
        var captain = _server.Session(player);
        var bot = await BotAsync();
        var guilds = _server.Service<GuildService>();
        await Loop(() => guilds.CreateInstantAsync(captain, new GuildCreateReq { Name = "Friends", Icon = new GuildHeadIcon { BackgroundType = 100101, IconType = 200101 } }));
        var invite = new GuildInviteReq();
        invite.TarPlayerID.Add(bot.Role!.Id);
        await player.SendGameAsync(GuildService.Invite, invite);
        await _server.UntilAsync(() => bot.Guild?.GuildId is > 0 && bot.Guild.GuildId == captain.Guild?.GuildId, "the bot joined the guild", Wait);
        await MoveAsync(player, captain, Field, 60, 60);
        await Loop(() => bot.SendGameAsync(GuildWartimeService.ConveneNotify, new GuildConveneNtf { PlayerId = captain.Role!.Id, Token = 1 }));
        await _server.UntilAsync(() => bot.WorldScene == captain.WorldScene && !bot.SceneLoading && Apart(bot, captain) < 8, "it came", Wait);
        await player.DisposeAsync();
        await _server.UntilAsync(() => bot is { SceneEntry: SyntheticData.Town, SceneLoading: false } && Mind(bot).Companion == null, "it went home", TimeSpan.FromSeconds(90));
        Assert.Equal(0, _server.Service<BotDirector>().FailedTurns);
    }

    /// <summary>In a room without a party, as in an event: it stays and looks after itself until the room lets it out.</summary>
    [Fact]
    public async Task ABotInAnEventsRoomFightsForItself()
    {
        await StartAsync();
        var bot = await BotAsync();
        var instances = _server.Service<InstanceService>();
        var room = await _server.OnLoopAsync(async () =>
        {
            var made = instances.Create(Cave, [bot]);
            await instances.EnterAsync(made, bot, 5);
            return made;
        });
        await _server.UntilAsync(() => bot.InstanceId == room.Id && !bot.SceneLoading && Mind(bot).Companion is { Solo: true }, "it is in the room", Wait);
        var monster = await SpawnAsync(bot, 6);
        await _server.UntilAsync(() => bot.Combat.LockTarget == monster.Uid, "it fights there", Wait);
        await Loop(() => instances.LeaveAsync(bot, recoverDeadOnReturn: true));
        await _server.UntilAsync(() => bot is { InstanceId: 0, SceneLoading: false } && Mind(bot).Companion == null, "its old life goes on", Wait);
        Assert.Equal(0, _server.Service<BotDirector>().FailedTurns);
    }

    /// <summary>Mock Battle: bots sign up beside a waiting player, and leave the queue when he does.</summary>
    [Fact]
    public async Task BotsSignUpForAMockBattleWithAPlayer()
    {
        await StartAsync(o => { o.SoloWorld.Bots = 6; o.SoloWorld.MockBattleSize = 5; });
        await using var player = await _server.InWorldAsync("Fighter");
        var battle = _server.Service<CasualBattleService>();
        var bots = await Read(() => _server.Service<BotDirector>().Online.ToArray());
        await Loop(() => battle.OpenForTest = true);
        await Loop(() => battle.QueueForTest(_server.Session(player)));
        await _server.UntilAsync(() => battle.QueuedForTest == 5, "four bots signed up", Wait);
        await PassAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(5, await Read(() => battle.QueuedForTest)); // no more than asked for
        await Loop(() => battle.CancelSignUpAsync(_server.Session(player)));
        await _server.UntilAsync(() => battle.QueuedForTest == 0, "nobody waits any more", Wait);
        Assert.Equal(6, bots.Length);
    }

    /// <summary>A bot behind the level of its age gets there step by step, with the next job on the way, and never loses a level.</summary>
    [Fact]
    public async Task ABotGrowsTowardTheLevelOfItsAge()
    {
        Write(_root, "JobConfig", "{" + string.Join(",", new[] { (1000, 0), (1100, 1000), (1200, 1100), (1300, 1200), (1400, 1300) }.Select((job, rank) =>
            $$"""  "{{job.Item1}}":{"_iID":{{job.Item1}},"_iJob":{{job.Item1}},"_iJobRank":{{rank + 1}},"_iParentId":{{job.Item2}},"_iNotTransformJob":{{(rank == 4 ? 1 : 0)}}}""")) + "}");
        await StartAsync(o => o.SoloWorld.GrowthPerDay = 0);
        var bot = await BotAsync();
        var seeder = _server.Service<BotSeeder>();
        int from = await Read(() => bot.Progress!.Level);
        await Loop(() => _server.Service<CharacterService>().SetLevelAsync(bot, 28, 1));
        Assert.True(await _server.OnLoopAsync(() => seeder.GrowAsync(bot, 0, 40)));
        Assert.Equal((31, 1200), await Read(() => (bot.Progress!.Level, bot.Progress.Career))); // three at most, and the job of level 30
        Assert.False(await _server.OnLoopAsync(() => seeder.GrowAsync(bot, 0, 20)));
        Assert.Equal(31, await Read(() => bot.Progress!.Level));
        Assert.InRange(from, 1, 99);
    }

    private static BotMind Mind(GameSession bot) => bot.GetSlot(BotBrain.MindForTest) ?? throw new InvalidOperationException("No mind.");
    private static BotCompanion Companion(GameSession bot) => Mind(bot).Companion ?? throw new InvalidOperationException("Not a companion.");

    /// <summary>Every line a bot says from now on.</summary>
    private async Task<ConcurrentQueue<SendTextChatMessageRequest>> LinesOfBotsAsync()
    {
        var said = new ConcurrentQueue<SendTextChatMessageRequest>();
        var chat = _server.Service<ChatService>();
        await Loop(() =>
        {
            var brain = chat.Heard;
            chat.Heard = (speaker, line) => { if (speaker.IsBot) said.Enqueue(line); brain?.Invoke(speaker, line); };
        });
        return said;
    }
}
