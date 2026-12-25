using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.Bots;
using Ro3Emu.Server.Maps;
using Rule = Ro3Emu.Server.Game.ReconstructedDungeons.TrialRule;

namespace Ro3Emu.Tests;

/// <summary>What bots understand and say, how fast they grow, and what they do in raid trials: pure rules, no server.</summary>
public sealed class SoloWorldTalkTests
{
    [Theory]
    [InlineData("Tunggu sini", nameof(BotOrder.Stay))]
    [InlineData("serang target aku!", nameof(BotOrder.Attack))]
    [InlineData("jangan serang", nameof(BotOrder.Passive))]
    [InlineData("jangan guna skill besar", nameof(BotOrder.Save))]
    [InlineData("follow", nameof(BotOrder.Follow))]
    [InlineData("don't attack", nameof(BotOrder.Passive))]
    [InlineData("aria rapat", nameof(BotOrder.Stack))]
    [InlineData("healer tunggu", nameof(BotOrder.Stay))]
    [InlineData("semua ikut", nameof(BotOrder.Follow))]
    [InlineData("balik", nameof(BotOrder.Leave))]
    [InlineData("tank tunggu", null)] // not this one
    [InlineData("balik town jom kita jual barang", null)] // talk, not an order to leave
    [InlineData("serang ke?", null)]
    [InlineData("tunggu aku nak pergi minum air kejap", null)]
    [InlineData("hai semua", null)]
    public void OrdersAreShortLinesInEitherLanguage(string line, string? order) =>
        Assert.Equal(order, BotOrders.Read(line, "Aria", BotDuty.Healer)?.ToString());

    [Fact]
    public void ABotSaysThatItIsOneWhenAsked()
    {
        Assert.Contains("bot", new BotTalk("ms").Answer("kau ni bot ke", 60, "Knight"), StringComparison.Ordinal);
        Assert.Contains("bot", new BotTalk("en").Answer("are you a bot?", 60, "Knight"), StringComparison.Ordinal);
        Assert.Contains("60", new BotTalk("ms").Answer("lvl berapa ke", 60, "Knight"), StringComparison.Ordinal);
        Assert.Null(new BotTalk("ms").Answer("malam ni kita buat apa pun boleh asal semua orang setuju", 60, "Knight"));
    }

    [Fact]
    public void BotsGrowSlowerTheHigherTheyAre()
    {
        Assert.Equal(40, BotProfiles.Grown(40, 0.9));
        Assert.Equal(45, BotProfiles.Grown(40, 5));
        Assert.Equal(55, BotProfiles.Grown(50, 10));
        Assert.Equal(82, BotProfiles.Grown(80, 8));
        Assert.Equal(99, BotProfiles.Grown(1, 100_000));
    }

    /// <summary>Every trial of every raid that is judged by where the players stand: five bots, scattered at random, with its
    /// objects round the boss, pass it by the verdict's own rule.</summary>
    [Fact]
    public void FiveBotsPassEveryTrialThatIsAboutStandingRight()
    {
        var failed = new List<string>();
        int played = 0;
        foreach (var raid in new ReconstructedDungeons(Microsoft.Extensions.Options.Options.Create(new Ro3Emu.Server.ServerOptions())).AllRaids)
            foreach (var trial in raid.Trials.Where(t => t.Rule is Rule.Stand or Rule.Avoid or Rule.Occupy or Rule.Shelter or Rule.Spread or Rule.Collect or Rule.Guard
                && t.Objects.All(o => o is { Spin: null, Chase: null, Sweep: false, Burst: null, Fuse: null, Use: ReconstructedDungeons.TrialUse.None })))
                for (int seed = 0; seed < 20; seed++)
                {
                    played++;
                    if (!new TrialGame(trial, seed).Passes()) failed.Add($"{raid.Name}: {trial.Name} ({trial.Rule}) seed {seed}");
                }
        Assert.True(played >= 100, $"only {played} trials played");
        Assert.True(failed.Count == 0, $"{failed.Count} of {played}: " + string.Join("; ", failed.Take(12)));
    }

    /// <summary>One trial on open ground: each turn (0.3 s) every bot walks 1.5 m by what BotTrials says.</summary>
    private sealed class TrialGame
    {
        private const float Step = 1.5f;
        private const int Turns = 40;
        private readonly TrialRun _run;
        private readonly GameSession[] _bots;

        internal TrialGame(ReconstructedDungeons.RaidTrial trial, int seed)
        {
            var random = new Random(seed);
            var home = new SpawnPoint(-1, 0, 0, 0, 0, 1);
            var boss = new MonsterUnit { SceneEntry = 1, Uid = 1, Template = null!, Group = new SpawnGroup(-1, false, 1, 0, [], [home]), Home = home, Hp = 1 };
            _run = new TrialRun { Trial = trial, Index = 0, Boss = boss, StartedAtMs = 0, EndsAtMs = trial.WindowMs, Players = 5 };
            _bots = [.. Enumerable.Range(1, 5).Select(id => Bot(id, random))];
            foreach (var bot in _bots.Take(trial.Marks)) _run.Marked.Add(bot.Role!.Id);
            if (trial.Assign && trial.Colors.Count > 0)
                for (int i = 0; i < _bots.Length; i++) Give(_bots[i], trial.Colors[i % trial.Colors.Count]);
            foreach (var spec in trial.Objects) Put(spec, random);
        }

        private static GameSession Bot(int id, Random random)
        {
            var bot = new GameSession(new BotChannel(), null!) { Role = new Role(id, $"bot-{id}", 1, $"Bot{id}", 1, 1000, 50, 0, 0, 0, 1, 0, 0, 0, 0) };
            (bot.Position.X, bot.Position.Z) = (random.NextSingle() * 16 - 8, random.NextSingle() * 16 - 8);
            return bot;
        }

        private static void Give(GameSession bot, int buff) => bot.Buffs.Add(new ActiveBuff(buff, buff, long.MaxValue, 0, [], 0));

        /// <summary>Up to four of a kind on a ring round the boss, or under those it follows.</summary>
        private void Put(ReconstructedDungeons.TrialObject spec, Random random)
        {
            var under = spec.Place.OnPlayers ? _bots : spec.Place.OnMarked ? [.. _bots.Where(b => _run.Marked.Contains(b.Role!.Id))] : [];
            int count = under.Length > 0 ? under.Length : spec.Place.AtBoss ? 1 : Math.Clamp(spec.Npcs.Count, spec.Place.Count > 0 ? Math.Min(spec.Place.Count, 4) : 2, 4);
            float turn = random.NextSingle() * MathF.Tau;
            for (int i = 0; i < count; i++)
            {
                float angle = turn + MathF.Tau * i / count;
                var (x, z) = under.Length > 0 ? (under[i].Position.X, under[i].Position.Z) : spec.Place.AtBoss ? (0, 0) : (MathF.Sin(angle) * 14, MathF.Cos(angle) * 14);
                var unit = new SceneActorUnit { Uid = 100 + _run.Objects.Count, SceneEntry = 1, X = x, Z = z, Face = random.Next(360), NpcId = 1, Point = 0, EntityType = 4, Camp = 0, Name = "" };
                _run.Objects.Add(new TrialUnit { Unit = unit, Spec = spec, Color = spec.Npcs.Count > 1 ? i % spec.Npcs.Count : -1 });
            }
        }

        internal bool Passes()
        {
            for (int turn = 0; turn < Turns; turn++)
            {
                foreach (var bot in _bots) Move(bot);
                Touch();
            }
            var (_, failing, party) = RaidTrialVerdict.Judge(_run.Trial, _run, _run.Boss, _bots);
            return failing.Count == 0 && !party;
        }

        private void Move(GameSession bot)
        {
            var at = bot.Position;
            if (BotTrials.Hits(_run, bot, _bots, at.X, at.Z, 0))
            {
                // As BotBrain.Escape: the nearest place that does not hurt.
                foreach (float stride in new[] { 2f, 4f, 6f, 9f, 12f, 16f, 22f })
                    for (int i = 0; i < 16; i++)
                    {
                        float angle = i * MathF.Tau / 16, x = at.X + MathF.Sin(angle) * stride, z = at.Z + MathF.Cos(angle) * stride;
                        if (BotTrials.Hits(_run, bot, _bots, x, z, 0)) continue;
                        Walk(bot, x, z);
                        return;
                    }
                return;
            }
            var task = BotTrials.Of(_run, bot, _bots);
            if (task.What == BotTrials.Do.Stand && MathF.Sqrt(MathF.Pow(task.X - at.X, 2) + MathF.Pow(task.Z - at.Z, 2)) > task.Slack) Walk(bot, task.X, task.Z);
        }

        private static void Walk(GameSession bot, float x, float z)
        {
            float dx = x - bot.Position.X, dz = z - bot.Position.Z, d = MathF.Sqrt(dx * dx + dz * dz), t = d <= Step ? 1 : Step / d;
            (bot.Position.X, bot.Position.Z) = (bot.Position.X + dx * t, bot.Position.Z + dz * t);
        }

        /// <summary>As RaidTrialsService.TrialTouchesAsync: who walks into an object to collect or carry takes it.</summary>
        private void Touch()
        {
            if (_run.Trial.Rule is not (Rule.Collect or Rule.Guard)) return;
            foreach (var o in _run.Objects.Where(o => !o.Gone))
                if (_bots.FirstOrDefault(b => RaidTrialGeometry.InTrialArea(o, Math.Max(1, _run.Trial.Radius), b.Position.X, b.Position.Z)
                    && (!o.Spec.Match || RaidTrialsService.ColorOf(b, _run.Trial) == o.Color)) is { } taker)
                {
                    o.Gone = true;
                    if (_run.Trial.Carry.Buff > 0) Give(taker, _run.Trial.Carry.Buff);
                }
        }
    }
}
