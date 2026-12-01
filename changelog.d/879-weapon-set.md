---
version: 1.2.3
section: Bots and companions
---
- **Tanks specced for weapon and shield fight with the shield** (#879). This applies to every melee bot type: gamebots,
  and `/spawn`, `/bot` and hired companions. A bot with a shield it trained to half its level fights with weapon and
  shield, unless its two-hand line is trained above both its one-hand line and Shields.
  - Before, only the two weapon lines were compared. A Midgard tank (one Sword, Axe or Hammer line for both sets) or an
    Armsman with Polearm a little above Slash took the two-hander, however much Shields it had trained. Players had to
    take the two-hander out of a companion's inventory.
  - A two-handed build keeps its two-hander when its Shields is close to its two-hand line (the Paladin "Two-handed
    hybrid": Two Handed 39, Shields 42).
  - A hired companion's readied set, chosen by its player in the companion window, still comes first.
  - `BotWeaponSetPolicy.TrainedSet`, `UT_WeaponSetShields879`. **Tests only.**
