# Bots as companions

In-process players (`Ro3Emu:SoloWorld:Bots`) stand in the towns and hunt on the fields. This page covers what they do
with a real player (`Ro3Emu:SoloWorld:Companions`). None of it is the original game's: every rule, distance and time
here is *(inferred)*, ours.

## Saying yes

A bot has no client, so `BotChannel.Heard` hands `BotBrain.Social` the messages that would open a window there. It answers
after a moment with the client's own request, through the same handler.

| It is sent | It answers |
|---|---|
| party invitation (42005) | 42006, agreed |
| guild invitation (32238) | 32239, accepted |
| friend application (`FriendService.Applied`) | `accept` |
| dungeon ready check (42033) | 30406, once per check |
| matchmaking ready check (82636), of a dungeon or an event | 82637, once per check |
| rally (42010), resurrection offer (31012) | 42011, 31009 |
| map change (70010) | 30005, the map is loaded |

## Gear and looks

`BotSeeder.Outfit` looks a bot over at every login, bots made earlier too. With `Ro3Emu:SoloWorld:StrongGear` (default) it
wears the best pieces for its level and job: quality 3 below level 20, 4 below 40, then 5; strengthened to 75-100% of what
its level allows and refined to about +4 to +6 at level 50 and +8 to +10 at 99. `Ro3Emu:SoloWorld:Costumes` (default 0.5)
is the share of bots that wear a costume, each its own, of pieces up to `CostumeMaxQuality` (3): rare looks stay the players'.
Bots do not sell their equipment in stalls.

## Joining players who look for people

`BotBrain.Hiring` sends free bots (no party, on an open map), the closest in level first and a healer among them:

- **Matchmaking.** When a player's search for a five-person boss is still short after 10 s, the missing bots queue for it
  (`DungeonMatchService.Short`). They leave the party after the run. A search with only bots left in it ends.
- **Recruitment** (42034). They apply for the free places (42014); the leader decides, unless his party admits everyone.

An event that takes the leader's whole party takes his bots: Rift Crisis, Mock Battle, Survivor Battle and Dragon Coffin
Island. As in a dungeon, a bot's own level and unlocks are not asked for. In such a room bots also fight the other side's
players.

## In a party

The captain is the leader, or the first real member when a bot leads (it hands the lead over). A companion decides about
every 0.3 s, the first of these that applies:

1. **Evade** (`BotBrain.Evade`). A boss's cast marks its area on `BossSkillRuntime.Marked`; the bot tests itself against the
   same geometry as the hit and walks to the nearest safe spot, and does not walk back in before the hit. A healer, a ranged
   fighter or anyone below 30% HP steps back from monsters at its side. It also keeps off the grounds that hurt
   (`MvpFieldUnit.DangerRadius`). For a raid boss's trial see below.
2. **Catch up.** Beyond 20 m it drops its target and runs after the captain; beyond 45 m, or without a way for 12 s, it is
   put beside him.
3. **Support** (`BotBrain.Support`). Raise the dead, heal whoever is below 75% HP (area heals first when three are), renew
   missing buffs on every member.
4. **Fight.** The captain's target, then what he engaged, then what attacks the party; in a dungeon also what stands within
   12 m of him. It starts no fight on an open map.
5. **Keep** its own place beside the captain.

`BotSkillBook` sorts every active skill the bot learned, not only the six on its bar: by the client's auto battle tree
(`_kAutoAttackAI`), else by its row. A skill that neither strikes nor helps an ally (a stance, a stealth, a teleport) is
left out. `SkillCastingService.BotMayCast` checks each cast before it is sent. A healer keeps 40% of its SP for the party.

It runs after its captain however far he is. It is put some steps from him, and walks up, only when it got nowhere for 12 s
or is still more than 45 m behind after a minute (a quarter of that in a room). When he leaves the map it first goes to where
he did (at most 20 s) and comes in where he came in; called from another map it comes in 14 m from him. A dungeon takes it in by the ready check; `DungeonService.Admission` does not ask a
bot for the quests, level or season conditions its leader has to meet. When the captain leaves the room, so does the bot.
Dead, it waits 8 s for a resurrection, up to 25 s while a bot nearby can raise it, and then asks for the map's own revive.
Healers raise real players first, then heal who is below 40% HP, then raise bots. Where the whole party shares a count of
revives, bots get one only while one is left for every real player.

When the captain leaves the party and only bots remain, each leaves it within ten seconds; when he only went offline, after two
minutes. A bot without a party, kicked or not, leaves the dungeon it is in (dead or
alive; the way out revives it) and goes back to where it joined.

## Stalls

`Ro3Emu:SoloWorld:Stalls` bots (default 8, 0 turns it off) keep a stall in the towns that allow one (`StallsMapID`:
Prontera). Opening, fee, tax, sale and mail are the ordinary stall's ([trade and stalls](trade-stalls.md)). A bot sells what
it carries; up to six kinds are filled up from the list of the game's own system stalls (`StallSystemItem`). It asks
`StallPricePercent` (default 200) of the highest price a player may ask for the item, so bots undercut nobody and their goods
cannot be sold on at a profit in a stall or the trading house. Those goods and a missing fee are created for it, and what players pay goes to the bot: this
changes the realm's economy.

`StallNames` (one is picked for each stall, at most `StallNameMaxLength` characters, 24) and `StallGoods` choose the names
and goods; then a bot sells only those. An item players cannot sell
in a stall is left out, with a warning at the start. The GM command `!finditem` and the panel's item search show the ids.

```json
"Ro3Emu": {
  "SoloWorld": {
    "Bots": 100,
    "Stalls": 5,
    "StallPricePercent": 200,
    "StallNames": ["Acid Shop", "Cheap potions"],
    "StallGoods": [{ "Item": 12345, "Count": 20 }, { "Item": 23456, "Count": 5 }]
  }
}
```

A stall already open keeps its name and goods until it is sold out or its seven days are over.

## Orders and talk

A player writes in the party chat, in Malay or English (`BotOrders`); a short line only, so ordinary talk is not taken for an
order. "healer tunggu" or a bot's name first gives it to that one; "semua" or "bot" to all.

| Line | The bots |
|---|---|
| `tunggu`, `stay` / `ikut`, `follow` | stay where they stand (at most 10 minutes) / follow again |
| `serang`, `attack` | attack the speaker's target first |
| `jangan serang`, `passive` | do not fight; they still heal |
| `jimat skill`, `save skill` / `guna semua skill`, `all out` | keep skills with a cooldown from 15 s / use everything |
| `rapat`, `stack` / `sebar`, `spread` | stand on the captain / 7 m round him |
| `jadi tank`, `be tank` / `jadi dps`, `be dps` | take that part |
| `bebas`, `reset` | forget all of these |
| `balik`, `leave party` | leave the party |
| `arahan`, `commands` | one bot lists them |

With `Ro3Emu:SoloWorld:Chat` bots also answer a greeting, a thank-you, a question for their level or job in the party, guild,
whisper and, near by, the map channel, and say a word when they join, fall or win. The lines are fixed (`BotTalk`, `Language`
"ms" or "en"). Asked whether it is a bot, a bot says yes. The client shows a line only with the parameters of its own chat
window, so an answer takes over the speaker's.

## Parts in a party

`BotBrain.Duties`: a bot that can heal others is the healer. One bot of the swordsman lines is the tank, unless a real
Crusader is there: it opens a fight in a room (the others wait up to 3 s), goes for what is after somebody else, and provokes
it. The others hit what the captain hits, else what the tank hits. Hired bots bring a healer and a tank where the group has none.

## Raid trials

`BotTrials` plays a raid boss's trial by its rule (`RaidTrial.Rule`), whichever boss: it leaves lanes, circles, sweeps, beams
and charges, spreads when marked, shares objects to stand in or collect among the bots, takes cover, brings a shield to the
trapped, kills the right object and takes a needed colour. A Compose trial's order is the leader's: they stay on him.

## Growth

`GrowthPerDay` (1; 0 off): a level a day up to 50, every second day up to 80, then every fourth, with the job, skills and gear
of the level. The age counts from the creation of the realm's first bot, so nothing new is stored; a bot far behind catches up
three levels at a login or an hourly check. A level gained by its own fights is never taken.

## Events and guilds

`BotBrain.Service`. After 10 s of a player's search bots fill Survivor Battle and Dragon Coffin Island, only when enough are free
for the whole match, and a Mock Battle up to `MockBattleSize` (30). In the room each fights for itself.

Bots of a player's guild, at most `GuildHelpers` (20) of the free ones, come when he uses Guild Rally or the Guild
Challenge's muster, to the Bonfire Party he attends, and into the Guild League or siege battle he enters. They stay at his side
as companions and leave when he does.

## Limits

- Compose trials and scripted dungeons with their own rules (the whale, the melody boss) are played by staying with the captain.
- In Survivor Battle bots do not loot, shop or upgrade. In guild battles they fight, but take no objectives of their own and
  sign up no guild. The territory world and the Adventure Group ritual are not played.
- Party EXP is shared with bots as with any member (`Ro3Emu:PartyExpShare`).

## Settings

`Ro3Emu__SoloWorld__Companions__AcceptParty`, `__AcceptGuild`, `__AcceptFriends` and
`__JoinSearches`, all `true` by default, and
`Ro3Emu__SoloWorld__StrongGear`, `__Costumes`, `__CostumeMaxQuality`, `__Chat`, `__Language`, `__GrowthPerDay`, `__GuildHelpers`,
`__MockBattleSize`, `__Stalls`, `__StallPricePercent`, `__StallNames__0` and `__StallGoods__0__Item`. They do nothing
while `Ro3Emu__SoloWorld__Bots` is 0.
