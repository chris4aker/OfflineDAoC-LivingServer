---
version: 1.2.3
section: Bosses
---
- **`/epictest` play tests gather like forced raids** (#412, owner decision A, 2026-12-03; tests only). A play test's raid
  leaves its hub and goes in from its staging by the forced-raid rule: everyone it needs, or 70% after 15 minutes, or half
  (at least 24) after 30, counted from when it left the hub. Before, it waited on the automatic raid's 75-minute late start
  while its status line promised the forced rule (rc.5: Caer Sidi held at 79 of 80 for an hour). The status line and the
  start notice now state the rule. A play test's battle keeps the automatic stall clock. `UT_PlaytestGathering412`.
