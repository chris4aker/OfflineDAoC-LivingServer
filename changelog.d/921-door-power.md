---
version: 1.2.3
section: RvR
---
- **Companions save their power on keep doors** (#921; owner decision 109A, 2026-12-01). A caster or healer companion
  (hired, `/spawn` or `/bot`) with an enemy keep door targeted casts no damage spells on it while it is below half power,
  under its "Save power" row: Automatic and Strict both keep the rest of the power for heals, crowd control and the
  guards (a door is never "finished" under 30% as a monster is); the old stored Off keeps casting. Crowd control, heals
  and buffs go on as before. Gamebots, players, hybrids, walls and every other target are unchanged; doors and guards
  are untouched. Read at the one cast check every path uses (`CompanionSpellOptions165.Blocks`).
