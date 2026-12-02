---
version: 1.2.3
section: Tools
---
- **Route recovery report** (#766 step 1; tooling, no game change). `source/tools/route_recovery_report.py` reads a
  server.log and splits `AUTONOMOUS_ROUTE_RECOVERY` and `RVR_KEEP_ROUTE_FAILED` by region and 8,192-unit cell, and by
  what came before for the same gamebot within 3 minutes (a sight back-off, a battlegroup or zerg trail, a tour hand-off,
  a keep route, a death or release, a door-cap or crew release, a side-ground escape). It also gives per-keep failure
  counts with their origin cells, a histogram of the sight-hold lengths (`RVR_SIGHT_RESUME heldSeconds=`) by skill tier,
  and the sight back-offs before each stuck-15m recovery. Rates are per hour and per 1,000 `RVR_DECIDE` rows; each
  build is reported on its own, and player names are masked. Tests: `source/tools/tests/test_route_recovery_report.py`.
