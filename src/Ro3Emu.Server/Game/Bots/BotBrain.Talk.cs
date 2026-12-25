using System.Globalization;
using System.Text.RegularExpressions;
using Ro3Emu.Server.Data.Config;
using Tencent.IM;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// Bots in the chat: a player's orders to his companions (<see cref="BotOrders"/>), and small talk (<see cref="BotTalk"/>,
/// Ro3Emu:SoloWorld:Chat). One bot speaks for all of them, a moment later, and each keeps quiet for a while after. They
/// answer real players only, never one another.
/// </summary>
internal sealed partial class BotBrain
{
    private const uint Whisper = 1, Group = 2;
    private const int MapChannel = 4, TeamChannel = 3, GuildChannel = 2;
    private const float Earshot = 12f;
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(8), QuietOnTheMap = TimeSpan.FromSeconds(45), StaysFor = TimeSpan.FromMinutes(10);
    private BotTalk? _talkCache;
    private BotTalk Talk => _talkCache ??= new BotTalk(services.Options.Value.SoloWorld.Language);
    private bool Chatty => services.Options.Value.SoloWorld.Chat;

    /// <summary>ChatService.Heard: a line a player sent, on his loop.</summary>
    internal void Overhear(GameSession speaker, SendTextChatMessageRequest line)
    {
        if (speaker.IsBot || speaker.Role is not { } role || director.Stopping) return;
        try
        {
            if (line.ChatType == Whisper)
            {
                if (long.TryParse(line.ReceiveId, out long to) && services.Sessions.ByRole(to) is { IsBot: true } bot)
                    Reply(bot, speaker, line, always: true);
                return;
            }
            switch (ChatService.ChannelType(line.ReceiveId))
            {
                case TeamChannel: ToTheParty(speaker, role.Id, line); break;
                case GuildChannel when speaker.Guild?.GuildId is > 0 and var guild:
                    if (OneOf(director.Online.Where(b => b.Guild?.GuildId == guild)) is { } mate) Reply(mate, speaker, line);
                    break;
                case MapChannel:
                    if (director.Online.Where(b => b.WorldScene == speaker.WorldScene && !IsAsleep(b) && Beside(b, speaker) <= Earshot).MinBy(b => Beside(b, speaker)) is { } near)
                        Reply(near, speaker, line, quiet: QuietOnTheMap);
                    break;
            }
        }
        catch (Exception e) { director.TurnFailed(speaker, e); } // the line itself went through
    }

    private static float Beside(GameSession a, GameSession b) => Distance(a.Position.X, a.Position.Z, b.Position.X, b.Position.Z);

    private static GameSession? OneOf(IEnumerable<GameSession> bots) => bots.ToArray() is { Length: > 0 } some ? some[Random.Shared.Next(some.Length)] : null;

    private void ToTheParty(GameSession speaker, long role, SendTextChatMessageRequest line)
    {
        var bots = director.Online.Where(b => b.Role is { } r && _parties.TryGetValue(r.Id, out var party) && party.Members.Contains(role)).ToArray();
        bool spoken = false;
        foreach (var bot in bots)
        {
            var duty = bot.GetSlot(Mind)?.Companion?.Duty ?? BotDuty.Damage;
            if (BotOrders.Read(line.Content, bot.Role?.Name ?? "", duty) is not { } order) continue;
            long target = speaker.Combat.LockTarget;
            loop.PostOn(bot, () => { Obey(bot, order, target); return Task.CompletedTask; });
            if (!spoken) Say(bot, Back(bot, speaker, line, order switch { BotOrder.Help => Talk.Orders, BotOrder.Leave => Talk.Bye, _ => Talk.Yes }), 0.6, 1.6);
            spoken = true;
        }
        if (!spoken && OneOf(bots) is { } one) Reply(one, speaker, line);
    }

    /// <summary>On the bot's loop: what it is told holds until it is told otherwise.</summary>
    private void Obey(GameSession bot, BotOrder order, long target)
    {
        if (bot.Role == null || bot.GetSlot(Mind) is not { Companion: { } c } mind) return;
        switch (order)
        {
            case BotOrder.Follow: (c.Hold, c.Stand) = (null, Formation.Loose); break;
            case BotOrder.Stay: (c.Hold, c.HoldUntil) = ((bot.Position.X, bot.Position.Z), TickNow + StaysFor); break;
            case BotOrder.Attack: (c.Passive, c.Focus) = (false, target); break;
            case BotOrder.Passive: (c.Passive, c.Focus, mind.Target) = (true, 0, null); break;
            case BotOrder.Save: c.Sparing = true; break;
            case BotOrder.AllOut: (c.Sparing, c.Passive) = (false, false); break;
            case BotOrder.Stack: (c.Hold, c.Stand) = (null, Formation.Close); break;
            case BotOrder.Spread: (c.Hold, c.Stand) = (null, Formation.Wide); break;
            case BotOrder.Tank: c.ToldDuty = c.Duty = BotDuty.Tank; break;
            case BotOrder.Damage: c.ToldDuty = c.Duty = BotDuty.Damage; break;
            case BotOrder.Free: (c.Hold, c.Stand, c.Passive, c.Sparing, c.Focus, c.ToldDuty) = (null, Formation.Loose, false, false, 0, null); break;
            case BotOrder.Leave: Send(bot, TeamService.TeamLeave, new Romsg.LeaveTeamReq { Guid = bot.Role.Id }); break;
        }
    }

    private void Reply(GameSession bot, GameSession speaker, SendTextChatMessageRequest line, bool always = false, TimeSpan? quiet = null)
    {
        if (!Chatty || bot.Role == null || bot.GetSlot(Mind) is not { } mind || TickNow < mind.NextTalk) return;
        string job = JobConfig.Get(services.Data, bot.Progress?.Career ?? 0)?.Name.FirstOrDefault() is > 0 and var name ? services.Data.Text(name) : "";
        if ((Talk.Answer(line.Content, bot.Progress?.Level ?? 1, job) ?? (always ? Talk.Lost : null)) is not { } answer) return;
        mind.NextTalk = TickNow + (always ? TimeSpan.FromSeconds(2) : quiet ?? Quiet);
        Say(bot, Back(bot, speaker, line, answer), 1.2, 3.5);
    }

    /// <summary>Something happened in its party: one line now and then, never two bots at once.</summary>
    private void Remark(GameSession bot, string line, double chance)
    {
        if (!Chatty || bot.Role is not { } role || bot.WorldState.UnitTeamId is not (> 0 and var team) || bot.GetSlot(Mind) is not { } mind
            || TickNow < mind.NextTalk || Random.Shared.NextDouble() >= chance) return;
        mind.NextTalk = TickNow + Quiet;
        var said = new SendTextChatMessageRequest
        { ReceiveId = services.Chat.TeamChannel(team), ChatType = Group, Content = line, ExtraParam = Extra(TeamChannel, Group, role.Id) };
        Say(bot, said, 1, 3);
    }

    private void Say(GameSession bot, SendTextChatMessageRequest line, double from, double to) => After(bot, from, to, () => services.Chat.SayAsync(bot, line));

    /// <summary>
    /// The answer to a line, where it was said. The client shows a line only with the parameters its own chat window sends
    /// (extra_param templateId 2; LC_ChatHelper.SaveAllChannelContent drops one without iChannelIndex), so the answer takes the
    /// speaker's, with the bot in his place.
    /// </summary>
    internal static SendTextChatMessageRequest Back(GameSession bot, GameSession speaker, SendTextChatMessageRequest line, string text)
    {
        long self = bot.Role?.Id ?? 0, other = speaker.Role?.Id ?? 0;
        bool plain = PlainLine().IsMatch(line.ExtraParam);
        string extra = plain ? Ids().Replace(line.ExtraParam, id => id.Groups[1].Value + (id.Groups[2].Value switch
        {
            "iRoleId" => self,
            _ => id.Groups[3].Value == "0" ? 0 : other,
        }).ToString(CultureInfo.InvariantCulture)) : Extra(ChatService.ChannelType(line.ReceiveId), line.ChatType, self);
        return new() { ReceiveId = line.ChatType == Whisper ? other.ToString(CultureInfo.InvariantCulture) : line.ReceiveId, ChatType = line.ChatType, Content = text, ExtraParam = extra };
    }

    private static string Extra(int channel, uint chatType, long role) =>
        $"{{\"templateId\":2,\"commonData\":{{\"iChannelIndex\":{channel},\"bIsExposed\":false,\"bIsCopy\":false"
        + $",\"eChatType\":{chatType},\"iRoleId\":{role},\"iUiWordTemplate\":0,\"iReplayTargetId\":0}}}}";

    [GeneratedRegex("\"templateId\"\\s*:\\s*2\\b")]
    private static partial Regex PlainLine();
    /// <summary>The ids in it; commonData can be an object or a string with its quotes escaped.</summary>
    [GeneratedRegex("((iRoleId|iReplayTargetId)\\\\?\"\\s*:\\s*\\\\?\"?)(\\d+)")]
    private static partial Regex Ids();
}
