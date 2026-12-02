---
version: 1.2.3
section: RvR
---
- **Gamebot small strikes are built, not yet switched on** (#530 step 5c). A thinly held keep (one eight or fewer of its
  realm's gamebots nearby) can draw a strike of up to three eights instead of a full siege: a four-minute muster, no
  reinforcements once the fighting starts, logged as `kind=keep-strike` and kept in the realm event history as
  "Keep strike", outside the siege balance. How often a strike opens waits on an owner decision, so for now every attack
  is still a full siege.
