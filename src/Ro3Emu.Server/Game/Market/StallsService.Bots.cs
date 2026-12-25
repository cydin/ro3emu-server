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
    /// (StallSystemItem) that players may trade as well, so no bot sells what the game does not sell in the street.</summary>
    internal List<(int Entry, int Count)> BotNeeds(GameSession s)
    {
        var needs = new List<(int, int)>();
        if (PublicParams.Of(_data).StallsExpenses is [var currency, var fee] && s.Progress?.Currency.GetValueOrDefault((int)currency) is var held && (held ?? 0) < fee)
            needs.Add(((int)currency, (int)(fee - (held ?? 0))));
        var carried = Offers(s).Select(i => i.Entry).ToHashSet();
        var goods = StallSystemItem.All(_data).Where(r => SystemItemAvailable(r.Row) && SaleConfig((int)r.ItemId) != null && !carried.Contains((int)r.ItemId))
            .Select(r => (int)r.ItemId).Distinct().ToArray();
        Random.Shared.Shuffle(goods);
        foreach (int entry in goods.Take(Math.Max(0, BotKinds - carried.Count)))
            if (SaleConfig(entry) is { } config && Math.Min(BotStack, new TradeConfig(config).ShelveLimit) is > 0 and var most)
                needs.Add((entry, Random.Shared.Next(1, (int)most + 1)));
        return needs;
    }

    /// <summary>33401 with what the bag holds, each at one of the prices the seller's window offers; null: nothing to sell.</summary>
    internal PlayerStartStallsReq? BotOpening(GameSession s, string title)
    {
        var request = new PlayerStartStallsReq { StallsTitle = title };
        foreach (var item in Offers(s).Take(MaxGrid(s)))
        {
            if (SaleConfig(item.Entry) is not { } config) continue;
            var (min, max) = Range(config);
            long price = (new TradeConfig(config).BasePrice * Random.Shared.Next(min, max + 1) + 5) / 10;
            int currency = (int)new TradeConfig(config).Money;
            if (price > int.MaxValue || !ValidPrice(config, (int)price, currency)) continue;
            request.Itembase.Add(new StallsPutItem
            { Itemid = item.Guid, Itemnum = Math.Min(item.Stack, new TradeConfig(config).ShelveLimit), Price = (int)price, Pricetype = currency });
        }
        return request.Itembase.Count > 0 ? request : null;
    }

    private IEnumerable<Accounts.InvItem> Offers(GameSession s) =>
        s.Items.Where(i => i.Stack > 0 && SaleConfig(i.Entry) is { } config && new TradeConfig(config).ShelveLimit > 0 && _trade.TransactionItemError(s, i) == 0);
}
