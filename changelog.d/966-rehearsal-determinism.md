---
version: 1.2.3
section: Tests
---
- **The battleground storm rehearsal repeats by seed again** (#966). Since level 15-35 gamebots play their RvR share in
  their battleground (#857), the storm's level-35 stormers were built with a goal they may no longer hold, so each drew a
  new one (some went off to PvE). They now hold the battleground goal, as in game, and the stand-in server has a keep
  manager of its own. The goal draw and the battleground roam pick also come from the bots' seeded random source in the
  rehearsal, so two runs of one seed give the same storm. No game change: outside the rehearsal those draws are unseeded,
  as before.
