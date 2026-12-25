using Microsoft.Extensions.Options;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>The game services a bot's brain acts through (emotes, the AOI, its attack, combat, its casts' checks, buffs, its
/// party, map changes, friends and the chat), handed over as one.</summary>
public sealed record BotServices(EmojiService Emoji, World Aoi, SkillService Skills, CombatService Combat, GameData Data,
    SkillCastingService Casting, BuffService Buffs, TeamService Teams, SceneService Scenes, SessionRegistry Sessions, Micro.FriendService Friends,
    DungeonMatchService Matches, StallsService Stalls, MailService Mail, CharacterService Character, ChatService Chat, DungeonCatalog Catalog,
    TimedBattleService Events, CasualBattleService MockBattle, GuildCampfireService Campfire, GuildLeagueService League,
    IOptions<ServerOptions> Options)
{
    /// <summary>The guild battles bots follow their guild's players into.</summary>
    internal Func<long, bool>[] Wars => [scene => scene == League.MainScene || scene == League.SubScene, scene => scene == SiegeService.SiegeScene];
}
