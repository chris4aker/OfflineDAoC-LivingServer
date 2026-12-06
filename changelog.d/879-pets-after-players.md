---
version: 1.2.3
section: Bots and companions
---
- **Companions buff the players before their pets** (#879). This applies to companions of every kind and to gamebots
  grouped with a player.
  - A pet now gets a buff only once no player, companion or gamebot of the group within reach still lacks a buff that
    buffer can give.
  - Before, pets came last for each buff, but a buffer went one buff at a time. Once everyone had its top buff, a pet
    took that buff and the concentration it costs before a player got the next one.
  - A group-wide buff still lands on everyone at once, and a caster's own pet buffs are unchanged.
  - `BotBuffTargetPolicy.PetMayTake`, `UT_PetsAfterCharacters879`. **Tests only.**
