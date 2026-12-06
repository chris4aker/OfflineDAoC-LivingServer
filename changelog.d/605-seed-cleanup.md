---
version: 1.2.3
section: Tests
---
- **The RvR fight rehearsal runs with the shipped settings and repeats by seed** (#605). Its fight scenarios now run
  with gamebot perception and movement habits on, as in game, and the two-eights fight and the battleground storm
  assert that a second run on the same seed gives the same row; where two runs part, the test names the first event
  that differs. The melee style pick, the buff target pick and the circle and caster steps join the seeded fight path.
  No game change.
