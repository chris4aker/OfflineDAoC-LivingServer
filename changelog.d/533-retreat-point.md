---
version: 1.2.3
section: RvR
---
- **A beaten bot group runs to its guards** (#533 step 2). When an open-field gamebot group loses a fight in the
  frontier, it now runs to the nearest friendly keep, tower, portal keep or its own realm's milegate that it can walk
  to, instead of sprinting in a straight line into lakes, rocks or the winners' keep. With none in reach it runs back the
  way it came, then to a nearby bindstone, and only then straight away. On the run its members ask for a fresh path
  every 3 seconds along the way, so they no longer walk into walls after the first stretch. Keep defenders and siege
  fighters are unchanged: a group losing a siege still fights on. `RVR_RETREAT` gains `toKind=`, `toName=`,
  `routePoints=` and `routesTried=`.
