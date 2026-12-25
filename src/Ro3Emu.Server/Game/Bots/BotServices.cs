using Microsoft.Extensions.Options;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>The game services a bot's brain acts through (emotes, the AOI, its attack, combat, its casts' checks, buffs, its
/// party, map changes and friends), handed over as one.</summary>
public sealed record BotServices(EmojiService Emoji, World Aoi, SkillService Skills, CombatService Combat, GameData Data,
    SkillCastingService Casting, BuffService Buffs, TeamService Teams, SceneService Scenes, SessionRegistry Sessions, Micro.FriendService Friends,
    DungeonMatchService Matches, StallsService Stalls, MailService Mail, CharacterService Character,
    IOptions<ServerOptions> Options);
