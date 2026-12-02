---
version: 1.2.3
section: RvR
---
- **Gamebots no longer wait outside a frontier porter's circle** (#418, reopened on rc.3; tests only). In rc.3, 34 of the
  57 waits past five minutes at a frontier porter (`RVR_FRONTIER_WAIT_LONG`, 30 of them ten minutes or more) had a bot
  outside the 500-unit boarding circle. A bot waited at a spot up to 450 units from the porter, and its walk counted as
  there within 48 units across and 96 in height, so it could stop past 500 and never board until the 15-minute watchdog
  moved it. Waiting spots now sit at most 390 units from the porter (the ring is 220-350 across, was 220-410), and a bot
  at its porter that stands at its spot, or has been there 30 s, and is still outside the circle takes another spot;
  after three it waits on the floor beside the porter. `RVR_FRONTIER_WAIT_LONG` gains `spotMoves=`.
  `UT_FrontierPorterWait418`.
