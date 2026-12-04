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
  from earlier builds both get them; Thidranki and a keep a GM has already guarded are left alone.
  `UT_BattlegroundPortalGuards866`.
