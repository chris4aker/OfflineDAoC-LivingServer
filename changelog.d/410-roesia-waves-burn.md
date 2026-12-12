---
version: 1.3
section: Bosses
---
- **Raiders who fall come back in waves, and a fight fed one raider at a time is broken off** (#410). In a boss fight the raid
  is already committed to, raiders returning from a death now wait at the muster until a whole party of them stands there
  (or the fight ends, or every living raider is on the way back, or eight minutes pass), then only that wave goes in together,
  rebuffed; raiders who fall after that start the next wave. If fewer than a whole party
  is fighting the boss for a minute and the boss has gone five minutes without a new low, the raid breaks off, lets the boss reset, regroups at the muster and pulls again, at
  most three times for an encounter, and without using one of its tries. Summoner Roesia is burned: every 15 seconds the raid
  puts the non-healers around her on her, while fewer than half of them are on her. Her cure, her numbers and her script are
  unchanged. New log rows: `RAID_RETURN_WAVE`, and `how="trickle"` on `REALM_EXPEDITION_ATTEMPT_ENDED`.
