---
version: 1.2.3
section: Bots and companions
---
- **Gamebot parties no longer pull purple monsters on the road to their camp** (#536, rc.5; tests only). #987 held a party
  below 50 to its band's con cap (orange to its lowest member, red for a full eight) at the camp, and in rc.5 only 5
  grouped deaths were to the party's own camp monster. On the way there, though, the leader's look-ahead still judged a
  monster by its con to the leader and pulled up to red when there was no way around: purple to the party's lower members
  (an eight of levels 20-24 died to level 29-32 tidal grips in Munin Sound). Now a party never opens a route pull above
  its pull ceiling: it goes around, else gives the camp up (at most once per 10 minutes), else walks on.
  `AUTONOMOUS_ROUTE_THREAT` gains `aboveCeiling` (the ceiling, or `no`). Solo bots, level-50 parties and realm raids are
  unchanged. `UT_GroupRoutePullCeiling536`.
