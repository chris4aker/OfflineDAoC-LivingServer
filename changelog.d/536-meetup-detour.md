---
version: 1.2.3
section: Bots and companions
---
- **Gamebots walking to their party's meetup go around monsters far above them** (#536, owner decision 2A; tests only).
  Only a travelling party leader looked ahead on its route; a member walking alone to the meetup didn't look at all, and
  in rc.5 that walk cost 68 deaths to purple monsters (56 at levels 1-9). Now a member walking to its formation point goes
  around an aggressive monster above its party's pull ceiling (orange to the party's lowest member, red for eight) when
  there is a way around. It never pulls and never gives anything up: with no way around it walks on as before.
  New log row `AUTONOMOUS_MEETUP_THREAT_DETOUR`. `UT_MeetupThreatDetour536`.
