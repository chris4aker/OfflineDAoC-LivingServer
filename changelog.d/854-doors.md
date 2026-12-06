---
version: 1.2.3
section: Tests
---
- **Keep pockets probe** (#854): a navmesh-job test, `UT_KeepPocket854`, pins where the Albion keep-route failures at Caer Erasleigh and Caer Sursbrooke start. They start on small mesh pockets under the keep's connected floor, not at the two doors the navmesh has no polygons for: registering those doors would flag nothing, and no door is in reach from the pockets. Every frontier keep's pockets are listed in the test log. No server change.
