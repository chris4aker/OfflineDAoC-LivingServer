---
version: 1.2.3
section: Tests
---
- **`UT_RaidRoesiaLoop850` passes when run alone** (#1019). Two of its tests reached the route's log lines without a logger
  set up and threw a NullReferenceException under a narrow `--filter`. The fixture now gives every test a log capture for
  `RealmRaidDungeonRoute`. Only the test changed.
