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
is the share of bots that wear a costume, each its own. Bots do not sell their equipment in stalls.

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
   (`MvpFieldUnit.DangerRadius`). While a raid boss runs a scripted trial the bot does not know its answer, so it stays right
   on the captain and shares his place.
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

## Limits

- Raid trials are survived by staying with the captain, not solved: one that wants players apart, or each at a place of
  his own, can go wrong with bots.
- In Survivor Battle bots do not loot, shop or upgrade. An event queue is not filled up with bots, only dungeon
  matchmaking. Guild wars, the territory world and the Adventure Group ritual are not played.
- Party EXP is shared with bots as with any member (`Ro3Emu:PartyExpShare`).

## Settings

`Ro3Emu__SoloWorld__Companions__AcceptParty`, `__AcceptGuild`, `__AcceptFriends` and
`__JoinSearches`, all `true` by default, and
`Ro3Emu__SoloWorld__StrongGear`, `__Costumes`, `__Stalls`, `__StallPricePercent`, `__StallNames__0` and `__StallGoods__0__Item`. They do nothing
while `Ro3Emu__SoloWorld__Bots` is 0.
