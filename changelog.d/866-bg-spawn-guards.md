---
version: 1.2.3
section: RvR
---
- **Battleground spawn keeps are guarded** (#866; FarmVibes, 2026-11-30; tests only). The realms' spawn keeps in
  Abermenai, Murdaigean and Caledonia had no guards, so an enemy could walk up to a realm's spawn and farm players and
  gamebots as they came back. They now have the guards Thidranki's spawn keeps have: Master Wizards on the walls, two
  guards on the ground and a hastener, at portal keep strength. Upstream places a battleground's spawn guards as world
  rows (a battleground's keep pieces load only their doors) and has them for Thidranki only; the four battlegrounds share
  one map, so Thidranki's layout fits the other three. A one-time start-up repair (`BattlegroundPortalGuards`, recorded
  in `living_server_world_repairs`) adds them to any battleground spawn keep that has no guard, so new worlds and worlds
  from earlier builds both get them; Thidranki and a keep a GM has already guarded are left alone. Owner decisions on
  #866 (2026-12-04): 2A (mirror Thidranki), 3A (the three missing battlegrounds), 4A (below).
  `UT_BattlegroundPortalGuards866`.
- **Gamebots release to their battleground spawn keep** (#866 4A; owner, 2026-12-04; tests only). A gamebot that dies in a
  battleground now releases to its realm's spawn keep there, as a player does, so it stays in the fight; before, a solo
  gamebot or a bot-only group went back to its capital, and only a gamebot in a player's group came back to the spawn.
  Above the battleground's level cap it still goes to its capital. `UT_BotGroupRelease`.
