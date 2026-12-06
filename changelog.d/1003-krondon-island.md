---
version: 1.2.3
section: Bots and companions
---
- **Gamebots no longer stand stuck on a floor of Krondon that leads nowhere** (#1003, owner decision A; tests only). A
  small floor in the thrawn ogre ceorl room joins nothing else on Krondon's walking map: every one of rc.5's 26 long
  frontier waits from a dungeon was a bot standing on it. That floor is now an audited pocket. A bot whose route fails
  there is moved to the room's connected floor beside it (the existing short hop, checked against the installed map each
  time) and goes on through the real exit. A bot on the connected floor is never moved, and the walking map itself is
  unchanged. `UT_KrondonIsland1003`.
