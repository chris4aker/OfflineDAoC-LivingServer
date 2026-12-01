---
version: 1.2.3
section: Bots and companions
---
- **Runemaster companions keep their group bladeturn chant up in a fight** (#879, #571). This applies to companions:
  hired and `/bot` companions and `/spawn` helpers. Autonomous gamebots outside a player's group are unchanged.
  - Before, the chant was kept up only between fights, so once it dropped mid-fight it stayed down until the fight
    ended.
  - It is never started near a boss that eats bladeturns (Legion), and a running chant ends there.
  - A hired Runemaster has a new AI Options row, **Group bladeturn**: Automatic (keeps a fifth of its power for other
    spells), Keep up when grouped, or Off.
  - `CompanionRunemasterBladeturn`, `UT_CompanionRunemasterBladeturn879`. **Tests only.**
