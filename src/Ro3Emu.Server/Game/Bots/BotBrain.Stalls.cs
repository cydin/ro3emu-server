using Romsg;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// Bots that trade (Ro3Emu:SoloWorld:Stalls): one passing a street of a town with stalls opens its own there, through the
/// client's 33401, and goes on with its day; the stall stands and sells without it, as a player's does. It first claims its
/// mail (what it sold, what came back). When a stall is sold out or its time is over, another bot opens one. The number,
/// the times and the names are ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    private static readonly string[] DefaultStallNames =
        ["Fresh stock!", "Good prices", "S> materials", "Take a look", "Adventurer's goods", "Everything must go", "Cheap cheap", "Bits and pieces"];

    /// <summary>Between two openings on the realm, so a street fills up over time.</summary>
    private TimeSpan _nextOpening;

    private bool OpensStall(GameSession bot, BotMind mind, TimeSpan now)
    {
        int wanted = services.Options.Value.SoloWorld.Stalls;
        if (wanted <= 0 || now < mind.NextStall || now < _nextOpening || !services.Stalls.BotMayOpen(bot)) return false;
        if (director.Online.Count(StallsService.HasStall) >= wanted) return false;
        _nextOpening = now + TimeSpan.FromSeconds(5 + Random.Shared.NextDouble() * 15);
        mind.NextStall = now + TimeSpan.FromMinutes(5); // also after a refusal: too close to another stall, say
        After(bot, 1, 3, () => OpenStallAsync(bot));
        return true;
    }

    private async Task OpenStallAsync(GameSession bot)
    {
        if (bot.Role is not { } role || !services.Stalls.BotMayOpen(bot)) return;
        if (await services.Mail.ClaimableAsync(role.Id) is { Length: > 0 } letters)
        {
            var claim = new ClaimMailReq();
            claim.MailUid.Add(letters);
            await HandleAsync(bot, MailService.ClaimMail, claim);
        }
        var goods = services.Options.Value.SoloWorld.StallGoods;
        foreach (var (entry, count) in services.Stalls.BotNeeds(bot, goods)) await services.Character.AddItemAsync(bot, entry, count);
        var names = services.Options.Value.SoloWorld.StallNames is { Length: > 0 } own ? own : DefaultStallNames;
        if (services.Stalls.BotOpening(bot, names[Random.Shared.Next(names.Length)], goods, services.Options.Value.SoloWorld.StallPricePercent) is { } opening)
            await HandleAsync(bot, StallsService.Start, opening);
    }

    private Task HandleAsync(GameSession bot, uint id, Google.Protobuf.IMessage request) =>
        messages.HandleAsync(bot, id, Google.Protobuf.MessageExtensions.ToByteArray(request));
}
