---
version: 1.2.3
section: Bots and companions
---
- **A gamebot Runemaster in your group keeps the group bladeturn chant up in a fight too** (#571, owner decision 137B;
  #879). Before, only companions did; a gamebot that joined a real player's group put the chant back up only between
  fights.
  - The same rules as for companions: never started near a boss that eats bladeturns (Legion), a running chant is never
    recast (a recast would end it), and a fifth of its power stays back for other spells.
  - Gamebots outside a player's group are unchanged.
  - `CompanionRunemasterBladeturn.Manages`, `UT_CompanionRunemasterBladeturn879`. **Tests only.**
