---
version: 1.2.3
section: Bots and companions
---
- **Gamebot parties below level 17 form only with levels they can hunt together** (#536, owner decision 1A; tests only).
  Parties still form within five levels of the leader, but at low levels five levels can leave a party with nothing to
  hunt: a level 1 with a level 6 has no monster that is at most orange to the 1 and not grey to the 6. In rc.5 such
  parties lost 17 of 26 deaths to purple monsters. Now a bot joins a forming party, or fills an open seat, only while
  the party keeps a level it can hunt (a real player in the party counts: a bot fills an open seat beside you only if
  the party still has a level you can all hunt): within one level of the leader at levels 3-7, two at 2 and 8, three at
  1 and 9-15, four at 16, and five as before from 17 up. `UT_GroupLevelSpread536`.
