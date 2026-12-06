---
version: 1.2.3
section: Logs
---
- `SERVER_MEMORY`'s `botDetached=` and `petDetached=` now count in every session (#731). They used to read 0 unless the
  test-only memory census was switched on, so they couldn't show gamebots and pets held in memory after leaving the world.
