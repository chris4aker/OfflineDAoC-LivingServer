---
version: 1.2.3
section: Fixes
---
- **38 hidden crafting recipes can be made again** (#1006; tests only). rc.5 hid 40 recipes at every start, and 38 of them
  made a statless product. Each is the Midgard or Hibernian copy (`…2` or `…3`) of an item the world also holds without the
  suffix, and its level, armour or damage, speed, hands, damage type and armour or weapon kind were all 0. Examples are the
  adamantium to arcanium svarkedja set, the wyvernskin padded vest, the dwarven great swords and the arcanite maces. A
  one-time repair at start (`craft-products-1.2.3`) copies those six fields from the unsuffixed twin, only while all six
  are still 0 and the twin has the same slot, realm and model. Each row is logged as `CRAFT_PRODUCT_REPAIRED`. The two
  Hibernian recipes with no ingredients (a cold tincture and footed broadhead arrows) stay hidden. `UT_CraftProductTwinRepair1006`.
