---
version: 1.2.3
section: Fixes
---
- **Gamebots and companions get the resists on their gear** (#1176, reported in #1175). Their armour's resists counted as 0, against both spells and melee, and their resist buffs had no player cap, because the server read them as monsters. They now follow your rules: resists from gear up to the usual cap, and resist buffs capped as yours are. Bots take less damage from spells and weapons than before, in RvR and in raids.
