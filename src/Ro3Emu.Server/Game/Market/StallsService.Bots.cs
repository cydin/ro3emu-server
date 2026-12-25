using Romsg;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>What a bot puts into its stall (Game/Bots/BotBrain.Stalls): the choice a player makes in the stall window. Opening,
/// fee, escrow, tax and sale are the ordinary stall's.</summary>
public sealed partial class StallsService
{
    /// <summary>Kinds of goods a bot's stall offers, and the most of one kind it brings along (inferred).</summary>
    private const int BotKinds = 6, BotStack = 20;

    internal static bool HasStall(GameSession s) => s.Social.Stalls is { StallsSceneID: not 0 };

    internal bool BotMayOpen(GameSession s) => s.Role != null && s.Progress != null && !HasStall(s)
        && (PublicParams.Of(_data).StallsMapID ?? []).Contains(s.SceneEntry) && PlayerGate(s) == 0;

    /// <summary>What it must bring for a proper stall: the fee it lacks, and goods of the system stalls' own list
    /// (StallSystemItem) that players may trade as well, so no bot sells what the game does not sell in the street. With
    /// <paramref name="own"/> goods (Ro3Emu:SoloWorld:StallGoods) it brings those instead.</summary>
    internal List<(int Entry, int Count)> BotNeeds(GameSession s, StallGood[]? own)
    {
        var needs = new List<(int, int)>();
        if (PublicParams.Of(_data).StallsExpenses is [var currency, var fee] && s.Progress?.Currency.GetValueOrDefault((int)currency) is var held && (held ?? 0) < fee)
            needs.Add(((int)currency, (int)(fee - (held ?? 0))));
        if (own is { Length: > 0 })
        {
            var picked = own.Where(g => Shelves(g.Item)).ToArray();
            Random.Shared.Shuffle(picked);
            foreach (var good in picked.Take(MaxGrid(s)))
                if (good.Count - Offers(s).Where(i => i.Entry == good.Item).Sum(i => i.Stack) is > 0 and var missing) needs.Add((good.Item, (int)missing));
            return needs;
        }
        var carried = Goods(s).Select(i => i.Entry).ToHashSet();
        var goods = StallSystemItem.All(_data).Where(r => SystemItemAvailable(r.Row) && SaleConfig((int)r.ItemId) != null && !carried.Contains((int)r.ItemId))
            .Select(r => (int)r.ItemId).Distinct().ToArray();
        Random.Shared.Shuffle(goods);
        foreach (int entry in goods.Take(Math.Max(0, BotKinds - carried.Count)))
            if (SaleConfig(entry) is { } config && Math.Min(BotStack, new TradeConfig(config).ShelveLimit) is > 0 and var most)
                needs.Add((entry, Random.Shared.Next(1, (int)most + 1)));
        return needs;
    }

    /// <summary>33401 with what the bag holds, each at <paramref name="pricePercent"/> of a player's highest price, of the realm's
    /// <paramref name="own"/> goods only if it names any; null: nothing to sell.</summary>
    internal PlayerStartStallsReq? BotOpening(GameSession s, string title, StallGood[]? own, int pricePercent)
    {
        var counts = own is { Length: > 0 } ? own.GroupBy(g => g.Item).ToDictionary(g => g.Key, g => (long)g.Max(x => x.Count)) : null;
        var request = new PlayerStartStallsReq { StallsTitle = title };
        foreach (var item in (counts == null ? Goods(s) : Offers(s).Where(i => counts.ContainsKey(i.Entry))).Take(MaxGrid(s)))
        {
            if (SaleConfig(item.Entry) is not { } config) continue;
            long price = HighestPrice(config) * pricePercent / 100;
            int currency = (int)new TradeConfig(config).Money;
            if (!BotPrice(config, price, currency)) continue;
            request.Itembase.Add(new StallsPutItem
            { Itemid = item.Guid, Itemnum = Math.Min(Math.Min(item.Stack, counts?[item.Entry] ?? item.Stack), new TradeConfig(config).ShelveLimit), Price = (int)price, Pricetype = currency });
        }
        return request.Itembase.Count > 0 ? request : null;
    }

    /// <summary>The top of the band a player may ask (Range).</summary>
    private static long HighestPrice(System.Text.Json.JsonElement config) => (new TradeConfig(config).BasePrice * Range(config).Max + 5) / 10;

    /// <summary>A bot may ask more than the band allows a player, never less than its top (Ro3Emu:SoloWorld:StallPricePercent,
    /// inferred): its goods are created, and must not undercut anyone. The game's limit for any price still holds.</summary>
    private bool BotPrice(System.Text.Json.JsonElement config, long price, int currency) => price > 0 && price >= HighestPrice(config)
        && price <= Math.Min(int.MaxValue, PublicParams.Of(_data).TradeLimitPrice ?? 999999999) && currency == new TradeConfig(config).Money;

    /// <summary>Whether players may put the item into a stall at all now (TradeConfig: tradeable, in season, a shelf limit).</summary>
    internal bool Shelves(int entry) => SaleConfig(entry) is { } config && new TradeConfig(config).ShelveLimit > 0;

    /// <summary>What it sells of its own accord: no equipment, which was given to it to wear.</summary>
    private IEnumerable<Accounts.InvItem> Goods(GameSession s) =>
        Offers(s).Where(i => ItemConfig.Get(_data, i.Entry)?.Type != CharacterService.ItemTypeEquip);

    private IEnumerable<Accounts.InvItem> Offers(GameSession s) =>
        s.Items.Where(i => i.Stack > 0 && SaleConfig(i.Entry) is { } config && new TradeConfig(config).ShelveLimit > 0 && _trade.TransactionItemError(s, i) == 0);
}
