---
version: 1.2.3
section: Tests
---
- **RvR fight randomness can be seeded in tests** (#605). The gamebots' strafe and circle habits, frontier perception
  scan, roam picks, engagement relays and after-the-kill emotes now draw from one source that a test's seeded scope
  controls, from its own generator so the scope's other rolls don't shift. In game the draws stay unseeded as before.
  No game change.
