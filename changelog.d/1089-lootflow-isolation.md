---
version: 1.2.3
section: Tests
---
- **Loot tests run on their own** (#1089): `UT_AutonomousLootFlow` sets up the loggers its bot registration writes to, so the class passes when run alone, not only inside the full suite.
