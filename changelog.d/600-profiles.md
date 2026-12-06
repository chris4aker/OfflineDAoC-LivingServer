---
version: 1.2.3
section: RvR
---
- **Fight profiles for gamebot group tactics** (#600 step 1). Groundwork only: no bot fights any differently yet.
  Autonomous gamebots now carry a fight profile: open field, battleground assault, keep attack, keep defence, the
  player's group, or off. Off covers realm raids, relic carriers, siege engine operators, companions and helpers. Only
  the open-field profile runs the group plan for now. Later steps turn on the battleground, keep and player's-group
  profiles, each with its own setting. The `RVR_FIGHT_BOARD` log line now has `profile=`. Guards, lords and keeps are
  unchanged.
