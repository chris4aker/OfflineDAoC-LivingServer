---
version: 1.2.3
section: Bosses
---
- **Raids keep their healers in power** (#860 item 6; owner decision 90A, 2026-12-01). In realm raids, warbands, a
  player's companion raid and the epic encounters:
  - Minstrels and Bards switch to their power-regeneration song while a healer of their party is short of power. Skalds
    have no power chant in the era lines.
  - Necromancers send their Deathsight Gift through the servant to the raid healer lowest on power (under 60%). Each
    keeps 30% of its own power.
  - A healer under 30% power heals only raiders under 50% health until its power is back to 50%.
  - New log row `RAID_HEALER_POWER`, once a minute per region: Gifts and their power, givers, receivers, power songs
    started, healers entering triage, and heals held. No boss and no raid size changed. `UT_RaidHealerPower860`.
    **Tests only.**
