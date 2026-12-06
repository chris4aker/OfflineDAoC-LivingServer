---
version: 1.2.3
section: Tests
---
- **`UT_BattlegroundKeepStorm855` passes when run alone** (#1041). `TheHastenerIsNoGuardTheStormCanFight` makes keep guards,
  which runs `GameObject`'s type initializer; under a narrow `--filter` no server was set up, the initializer threw on
  `GameServer.Database` and every later `GameObject` test in the run failed with it. The fixture now gives every test a
  server with an empty database (`EpicTestServerScope`). Only the test changed.
