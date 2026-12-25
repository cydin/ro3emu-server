using Romsg;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// What a bot wears, looked over at every login: gear that suits its level and job, strengthened and refined as a careful
/// player's (Ro3Emu:SoloWorld:StrongGear), and for some a costume (Ro3Emu:SoloWorld:Costumes). Both are fixed per bot, so
/// a later login finds them on and writes nothing. The pieces are put on through the client's own requests and rules; who
/// gets what is ours (inferred).
/// </summary>
public sealed partial class BotSeeder
{
    /// <summary>The highest quality of a piece: 3 below level 20, 4 below 40 (and always without StrongGear), then 5.</summary>
    private const long EarlyQuality = 3, PlainQuality = 4, StrongQuality = 5;
    /// <summary>A quality step weighs as much as this many levels of a piece's level need.</summary>
    private const long QualityWorth = 6;
    /// <summary>Real equipment: below the GM and tournament ids, one id per item family (the variants end in 1-9), and no
    /// test piece with a row of fixed stunts.</summary>
    private const long GmItems = 90000000, FutureLevel = 999;
    private const int MostFixedStunts = 2;
    private const int Accessory = 7, MainHand = 2, OffHand = 3, TwoHanded = 1;
    private static readonly int[] Armour = [4, 5, 6];

    internal async Task OutfitAsync(GameSession bot, long school)
    {
        try
        {
            if (options.Value.SoloWorld.StrongGear && bot.Progress is { Level: > 1 } p)
            {
                await WearGearAsync(bot, Preset(p.Career, school), strong: true);
                await UpgradeAsync(bot, p.Level);
            }
            await DressAsync(bot);
        }
        catch (Exception e) when (e is not OperationCanceledException) { LogOutfitFailed(log, bot.Role?.Name ?? "", e); }
    }

    // ---- gear ----

    private async Task WearGearAsync(GameSession bot, PresetSteps preset, bool strong)
    {
        if (bot.Progress is not { } p) return;
        var wearable = Wearable(p.Level, p.Career, bot.Role?.Sex ?? 1, strong);
        var weapon = preset.Weapon is { } w && ItemConfig.Get(data, w) is { } shown ? (Part: (int)shown.EquipPart, shown.SubType) : (Part: 0, SubType: 0L);
        // The preset's weapon kind, in the best real piece the bot may wear; without a preset its best weapon of any kind.
        var hand = Best(wearable.Where(i => i.EquipPart == weapon.Part && i.SubType == weapon.SubType), p.Level)
            ?? Best(wearable.Where(i => i.EquipPart is TwoHanded or MainHand), p.Level);
        var pieces = new List<int>();
        if (hand is { } main)
        {
            pieces.Add((int)main.Id);
            if (preset.DualWield) pieces.Add((int)main.Id);
            else if (main.EquipPart == MainHand && Best(wearable.Where(i => i.EquipPart == OffHand), p.Level) is { } shield) pieces.Add((int)shield.Id);
        }
        foreach (int part in Armour)
            if (Best(wearable.Where(i => i.EquipPart == part), p.Level) is { } piece) pieces.Add((int)piece.Id);
        if (Best(wearable.Where(i => i.EquipPart == Accessory), p.Level) is { } ring) pieces.AddRange([(int)ring.Id, (int)ring.Id]);
        foreach (var piece in pieces.GroupBy(entry => entry))
            for (int missing = piece.Count() - bot.Items.Count(i => i.Entry == piece.Key && i.Grid > 0); missing > 0; missing--)
                await WearAsync(bot, piece.Key);
    }

    private List<ItemConfig> Wearable(int level, int career, int sex, bool strong)
    {
        long quality = level < 20 ? EarlyQuality : level < 40 || !strong ? PlainQuality : StrongQuality;
        return
        [
            .. _equipment.Value.Where(i => i.LevelNeed <= level && i.Quality <= quality && (strong || !Unappraised(i))
                && (i.SexNeed == 0 || i.SexNeed == sex) && (i.JobNeed.Length == 0 || i.JobNeed.Contains(0) || i.JobNeed.Contains(career))),
        ];
    }

    private bool Unappraised(ItemConfig item) => EquipConfig.Get(data, item.EquipId) is { IfAppraise: 1 };

    /// <summary>The real equipment of the client's tables, read once.</summary>
    private readonly Lazy<ItemConfig[]> _equipment = new(() =>
    [
        .. ItemConfig.All(data).Where(i => i.Type == CharacterService.ItemTypeEquip && i.Id < GmItems && i.Id % 10 == 0
            && i.LevelNeed != FutureLevel && !(EquipConfig.Get(data, i.EquipId)?.FixedSpecialAttribute.Length > MostFixedStunts)),
    ]);

    /// <summary>The best piece by level need and quality, then by id (a fixed choice per bot level).</summary>
    private static ItemConfig? Best(IEnumerable<ItemConfig> items, int level) => items
        .OrderByDescending(i => i.LevelNeed + i.Quality * QualityWorth).ThenByDescending(i => i.LevelNeed).ThenBy(i => (i.Id * 31 + level) % 97)
        .Cast<ItemConfig?>().FirstOrDefault();

    /// <summary>One piece granted, appraised where it comes unappraised, and worn through 31400's own rules (as GmCommands'
    /// equip step does).</summary>
    private async Task WearAsync(GameSession bot, int entry)
    {
        InvItem? InBag() => bot.Items.Where(i => i.Entry == entry && i.Grid == 0).MaxBy(i => i.Guid);
        if (InBag() == null) await character.AddItemAsync(bot, entry, 1);
        if (InBag() is not { } item) return;
        if (!CharacterService.IsAppraised(item)) await appraisal.AppraiseGrantedAsync(bot, item);
        await character.EquipAsync(bot, new EquipItemOprReq { ItemGUID = item.Guid, Opr = EquipItemOprType.EquipOprTypeEquip, Pos = Place(bot, entry) });
    }

    /// <summary>The grid of a pair (weapons, accessories) that does not hold the piece yet, so that two of a kind do not take
    /// each other's place; a single grid is the server's own choice.</summary>
    private EquipGridType Place(GameSession bot, int entry)
    {
        int[] pair = ItemConfig.Get(data, entry)?.EquipPart switch { Accessory => [6, 7], MainHand => [1, 2], _ => [] };
        return (EquipGridType)pair.FirstOrDefault(grid => !bot.Items.Any(i => i.Grid == grid && i.Entry == entry));
    }

    /// <summary>
    /// The worn grids' levels: strengthened to 75-100% of what the base level allows, refined to about a level in twelve
    /// (+4 to +6 at 50, +8 to +10 at 99), never lowered.
    /// </summary>
    private async Task UpgradeAsync(GameSession bot, int level)
    {
        var habits = Habits(bot, 0x3C6EF372);
        double care = 0.75 + habits.NextDouble() * 0.25;
        int luck = habits.Next(3);
        var levels = bot.Profile.EquipLevels;
        var grids = character.WornGrids(bot.Items);
        await RaiseAsync(bot, grids, levels.Strength, refine: false, grid =>
            (int)(Highest(l => character.StrengthenRow(grid, l) is { } row ? new StrengthenTable(row).LevelNeed : null, level) * care));
        await RaiseAsync(bot, grids, levels.Refine, refine: true, grid => Math.Min(level / 12 + luck,
            Highest(l => character.RefineRow(grid, l) is { } row ? new RefiningTable(row).LevelNeed : null, level)));
    }

    private async Task RaiseAsync(GameSession bot, IEnumerable<int> grids, IReadOnlyDictionary<int, int> now, bool refine, Func<int, int> wanted)
    {
        foreach (var step in grids.Select(grid => (Grid: grid, Level: wanted(grid))).Where(g => g.Level > now.GetValueOrDefault(g.Grid)).GroupBy(g => g.Level).ToArray())
            await equipment.GmSetLevelAsync(bot, [.. step.Select(g => g.Grid)], step.Key, refine);
    }

    /// <summary>The highest upgrade level a role of <paramref name="level"/> may reach, step by step.</summary>
    private static int Highest(Func<int, long?> need, int level)
    {
        int reached = 0;
        while (need(reached + 1) is { } asked && asked <= level) reached++;
        return reached;
    }

    // ---- costume ----

    /// <summary>The wardrobe slots a costume is put together from (WardRobeConfig _iType, MG_Common.proto AppearanceGridType) and
    /// how often a dressed bot fills each (%).</summary>
    private const int Clothing = 4;
    private static readonly (int Slot, int Share)[] CostumeSlots = [(1, 60), (2, 25), (3, 20), (Clothing, 80), (5, 45), (8, 10), (9, 20)];

    /// <summary>Puts the bot's costume on, or takes off one it no longer has (the share changed); its hair and mount look stay.</summary>
    private async Task DressAsync(GameSession bot)
    {
        if (bot.Profile.Wardrobe is not { } now || bot.Role is not { } role) return;
        var wanted = Costume(bot, role.Sex);
        foreach (var (slot, look) in now.CurUseAppearances)
            if (look != 0 && !CostumeSlots.Any(c => c.Slot == slot)) wanted[slot] = look;
        var worn = now.CurUseAppearances.Where(s => s.Value != 0).ToDictionary(s => s.Key, s => s.Value);
        if (worn.Count == wanted.Count && worn.All(s => wanted.GetValueOrDefault(s.Key) == s.Value)) return;
        await wardrobe.LightAndWearAsync(bot, wanted);
    }

    private Dictionary<int, int> Costume(GameSession bot, int sex)
    {
        var costume = new Dictionary<int, int>();
        var taste = Habits(bot, 0x1F83D9AB);
        if (taste.NextDouble() >= options.Value.SoloWorld.Costumes) return costume;
        foreach (var (slot, share) in CostumeSlots)
        {
            // Both are drawn whatever comes of them: one slot's looks do not change the choice of the next.
            bool fills = taste.Next(100) < share;
            double pick = taste.NextDouble();
            var looks = _looks.Value.Where(l => l.Type == slot && l.Quality <= options.Value.SoloWorld.CostumeMaxQuality
                && (l.SexNeed == 0 || l.SexNeed == sex)).ToArray();
            if (fills && looks.Length > 0) costume[slot] = (int)looks[(int)(pick * looks.Length)].Id;
        }
        return costume;
    }

    private readonly Lazy<WardRobeConfig[]> _looks = new(() => [.. WardRobeConfig.All(data).Where(l => l.Id > 0 && l.Disable <= 0).OrderBy(l => l.Id)]);

    /// <summary>The same draws for a bot at every start, others for each purpose.</summary>
    private static Random Habits(GameSession bot, int salt) => new(unchecked((int)((bot.Role?.Id ?? 0) * 0x9E3779B1L) ^ salt));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Solo world: outfitting bot {Name} failed; it goes on as it is")]
    private static partial void LogOutfitFailed(ILogger logger, string name, Exception error);
}
