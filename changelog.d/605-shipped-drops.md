---
version: 1.2.3
section: Tests
---
- **The RvR rehearsal catches a goal that threw, and its battleground eights hold a goal they may hold** (#605, review of
  #967). "No service threw" now also counts the gamebot goal runner's "Autonomous goal execution failed" lines, which the
  storm's keep-manager error had slipped past; every rehearsal world's stand-in server now has an empty keep manager from
  the start, so no scenario's gamebots hit that error. With their goal turns running, the goal's own draws (the frontier
  objective, camp and patrol picks, the breather, the matchmaking pause, the objective assignments) come from the bots'
  seeded random source in the test worlds, so the fights still repeat by seed; in game they stay unseeded, as before. The
  level-35 Midgard eights of scenarios 4 and 7 are built on the Battleground goal (a level-35 bot may not hold RvR since
  #857) instead of redrawing their goal when they load.
