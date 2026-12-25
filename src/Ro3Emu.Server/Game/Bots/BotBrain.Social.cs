using Google.Protobuf;
using Romsg;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// How a bot answers the messages that would open a window on a client (<see cref="BotChannel.Heard"/>): a party or guild
/// invitation, the party's dungeon ready check, a rally, a resurrection offer and a map change. It answers with the
/// client's own requests through the same handlers. That it always agrees, and how long it takes, is ours (inferred).
/// </summary>
internal sealed partial class BotBrain
{
    private CompanionOptions Agrees => services.Options.Value.SoloWorld.Companions;

    /// <summary>From now on the bot hears what its client would be sent.</summary>
    internal void Listen(GameSession bot)
    {
        if (bot.Channel is BotChannel ears) ears.Heard = (id, body) => Hear(bot, id, body);
    }

    private void Hear(GameSession bot, uint id, IMessage body)
    {
        switch (body)
        {
            case SwitchSceneLineResp { Result: 0 } change when id == MsgId.SwitchSceneLine:
                // The client loads the map and reports it (30005); the room or line it was told of is the session's own.
                Answer(bot, 0.5, 1.2, MsgId.SceneLoaded, new SceneLoadedReq { SceneId = change.SceneEntry });
                break;
            case NotifyInvitee invite when Agrees.AcceptParty:
                Answer(bot, 1, 2.5, TeamService.TeamInviteeResp,
                    new InviteeResp { TeamId = invite.TeamTotalSimpleInfo.Info.TeamId, IsAgree = true, InviteGuid = invite.InviteGuid });
                break;
            case GuildInviteNtf invite when Agrees.AcceptGuild:
                Answer(bot, 1, 3, GuildService.InviteAck, new GuildInviteAckReq { GuildID = invite.Info.Guid, Token = invite.Token, Accept = true });
                break;
            case TeamEnterReadyQueueNotify { Cancel: false } check when Asked(bot, check):
                Answer(bot, 0.5, 1.5, DungeonService.Confirm, new ConfirmTeamDungeonReq { IsAgree = true });
                break;
            case MatchReadyNotify check when id == DungeonMatchService.ReadyNotify && Asked(bot, check):
                if (services.Matches.WantsEntry(check.MatchEntryId) && bot.GetSlot(Mind) is { Companion: null } alone) alone.Matched = true; // the party to come is a match's
                Answer(bot, 0.5, 2, DungeonMatchService.Ready,
                    new MatchReadyReq { MatchEntryId = check.MatchEntryId, PlayerId = bot.Role?.Id ?? 0, IsReady = true });
                break;
            case DungeonResultNotify: Remark(bot, BotTalk.Won, 0.35); break;
            case CancelMatchNotify or FailMatchNtf when bot.GetSlot(Mind) is { } mind:
                mind.HiredUntil = TimeSpan.Zero;
                mind.Matched = false;
                break;
            case RallyTeamNotify rally when Agrees.AcceptParty:
                Answer(bot, 0.5, 1.5, TeamService.TeamRallyResponse,
                    new RallyTeamMemberResponse { RallyType = rally.RallyType, IsAgree = true, InviteGuid = rally.OperGuid });
                break;
            case GuildConveneNtf call when id == GuildWartimeService.ConveneNotify:
                Heed(bot, call.PlayerId, GuildWartimeService.ConfirmConvene, new ConfirmConveneReq { Token = call.Token });
                break;
            case DungeonCallMemberNtf muster when id == GuildChallengeService.CallMembersNotify:
                Heed(bot, muster.UId, DungeonService.Enter, new EnterDungeonReq { SceneEntry = muster.SceneEntryID });
                break;
            case EntityReliveReceiveInviteNotify offer:
                Remark(bot, BotTalk.Thanks, 0.4);
                Answer(bot, 0.5, 1.5, WorldCoreService.ReliveAccept,
                    new EntityReliveInviteAcceptReq { SourceEntityID = offer.SourceEntityID, IsAccept = true });
                break;
        }
    }

    /// <summary>Whether the ready check still waits for this bot. Every member's answer sends the list again, so it answers once.</summary>
    private bool Asked(GameSession bot, TeamEnterReadyQueueNotify check) => bot.Role is { } role
        && check.ReadyQueue.TryGetValue(role.Id, out bool ready) && !ready && AnswersNow(bot);

    /// <summary>The same for a matchmaking ready check (82636), of a dungeon or of an event the party queued for.</summary>
    private bool Asked(GameSession bot, MatchReadyNotify check) => bot.Role is { } role
        && check.ReadyInfos.Any(i => i.PlayerId == role.Id && i.Status == MatchReadyStatus.None) && AnswersNow(bot);

    private bool AnswersNow(GameSession bot)
    {
        if (!Agrees.AcceptParty || bot.GetSlot(Mind) is not { } mind || TickNow < mind.ReadyAnswerUntil) return false;
        mind.ReadyAnswerUntil = TickNow + TimeSpan.FromSeconds(2);
        return true;
    }

    /// <summary>A friend application (FriendService.Applied): accepted a little later, if it is one of our bots'.</summary>
    internal void FriendApplied(long target, long applicant)
    {
        if (!Agrees.AcceptFriends || services.Sessions.ByRole(target) is not { IsBot: true, Account: { } account } bot) return;
        After(bot, 1, 3, () => services.Friends.AcceptForAsync(account, target, applicant));
    }

    /// <summary>A step of a bot's growth (BotSeeder), when nobody needs it; it writes as an answer does.</summary>
    internal void Grow(GameSession bot, Func<Task> step) => After(bot, 0, 60, () => Free(bot)
        ? loop.OnSessionAsync(bot, _ => step()) : Task.CompletedTask);

    private void Answer(GameSession bot, double from, double to, uint id, IMessage request)
    {
        byte[] answer = request.ToByteArray();
        After(bot, from, to, () => messages.HandleAsync(bot, id, answer));
    }

    /// <summary>
    /// Runs an answer after a moment on the bot's loop, outside any role scope (as <see cref="Send"/>). Unlike a fight's
    /// requests it also reaches a sleeping bot: what it writes is then the answer's, not a sleeping bot's.
    /// </summary>
    private void After(GameSession bot, double from, double to, Func<Task> answer)
    {
        var delay = TimeSpan.FromSeconds(from + Random.Shared.NextDouble() * (to - from));
        loop.PostOnWorld(() =>
        {
            loop.Schedule(delay, () => { loop.PostOn(bot, () => AnswerAsync(bot, answer)); return Task.CompletedTask; });
            return Task.CompletedTask;
        });
    }

    private async Task AnswerAsync(GameSession bot, Func<Task> answer)
    {
        if (bot.Role is not { } role || director.Stopping) return;
        accounts.MarkBotAwake(role.Id);
        try { await answer(); }
        finally { if (IsAsleep(bot)) accounts.MarkBotAsleep(role.Id); }
    }
}
