---
version: 1.2.3
section: RvR
---
- **RvR kills of bots read like player kills** (#528). When an enemy realm kills a gamebot or a companion, the realm-coloured "X was just killed by Y." line goes out across the region, the same way a player's death does: to the victim's realm, the killer's realm when the killer is a player or a gamebot, and every realm when all-realm death messages are on. Enemy gamebots keep their masked names. Monster kills and same-realm deaths keep the short "X dies!" line nearby. To keep big fights readable, a region sends at most 8 of these lines at once and then one every 3 seconds; your own kills always get theirs, and the rest fall back to the nearby "X dies!" line.
