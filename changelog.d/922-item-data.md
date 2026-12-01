---
version: 1.2.3
section: Fixes
---
- **Period item corrections** (#922; owner decision 98A follow-on, 2026-12-01; `UT_PeriodItemDataRepair922`). **Tests
  only.** A one-time repair at start (`PeriodItemDataRepair`, recorded as `item-data-1.2.3` in
  `living_server_world_repairs`, log `ITEM_DATA_CORRECTED`) corrects world item rows, each only while it still holds the
  broken value. Fresh installs get it at their first start. Sources per row on #922.
  - Hibernia's rowan, heartwood and runewood reinforced tower shields are Large shields, like every other tower shield
    (Prima 2002, p.361).
  - Crafted black, blue and rust enamel apply their colour, and Midgard's second-tier green cloth dye applies green, not
    royal teal.
  - Droom's leather Mushroom Cap has its 10-charge health regeneration (8 for 10 minutes; a new spell 311340), and Droom
    drops the leather and chain caps (its loot table was empty).
  - Guthlac Great Shield's charge works (Physical Health Buffer); the Warshadow staves of the Void, Mentalism and the
    Enchantments have their 331 cold, spirit and heat charges.
  - Pico's Exquisite Avernal Malison Quarterstaff, the Gilded Sea Spear and Guardian's Bow wear as normal weapons
    (condition and durability were 1).
  - Nokkvi's Vile Slayer has its 64 damage-over-time proc, as its dropped copy does; seven procs and five charges that
    named a spell the world doesn't have are cleared.
  - Classic quest gear the quests tell you to wear can be worn: Thane's Blood's charm, the bandit tunic, the Ring av den
    Dode, the tomte tooth earring, Morvalt's finger bone charm, the druid's necklace and the finished Skalklan amulet.
