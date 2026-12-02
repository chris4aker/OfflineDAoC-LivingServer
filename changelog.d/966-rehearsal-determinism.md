---
version: 1.2.3
section: Tests
---
- **The battleground storm rehearsal repeats by seed again** (#966). Since level 15-35 gamebots play their RvR share in
  their battleground (#857), a level-35 stormer loaded with the RvR goal draws a new goal when it is built; that draw and
  the battleground roam pick now come from the bots' seeded random source in the rehearsal, so two runs of one seed give
  the same storm. No game change: outside the rehearsal the draws are unseeded, as before.
