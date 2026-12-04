---
version: 1.2.3
section: Tests
---
- **The kite-back harness repeats by seed** (#972). The bots' gear draws when they are made, their idle, chat and
  exchange timers, the opening debuff pick and the group order's speaker now come from the bots' seeded random source in
  the test worlds (in game they stay unseeded, as before), so a harness scene with player-led bots plays the same way
  under its seed.
