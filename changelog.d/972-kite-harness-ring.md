---
version: 1.2.3
section: Tests
---
- **The kite-back harness starts every run from the same layout** (#972). `UT_GroupOrdersKite667Harness` failed now and
  then because, in the scene's first tick, the player's group set off for their follow-formation slots, whose offsets
  come from the bot's name through `string.GetHashCode` (`AutonomousFormation.For`), which .NET seeds differently in
  every process. Each test process therefore kited from another layout, stable within the process, and now and then a
  caster or the healer opened too little gap. The harness now stops the group's brains and that walk after the first
  tick and checks that every member stands on its ring spot. No game change.
