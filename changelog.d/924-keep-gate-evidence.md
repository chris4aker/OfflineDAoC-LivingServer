---
version: 1.2.3
section: Tests
---
- **Keep gate seal evidence** (#924, step 1; no gameplay or navmesh change). A navmesh-job probe,
  `UT_KeepGateSeal924`, measures every keep's gates on the published navmesh set: how many Door polygons each door
  registers, whether a walk from outside reaches the lord's and inner guards' floors with every gate shut or only the
  outer gates shut (a leak, with where it crosses), and that the same walks complete with the gates open; one row per keep
  in the job's log and summary. `source/tools/keep_gate_log_scan.py` reads server logs, read only, for unregistered
  doors, closed-door holds, keep route failures and restarts, and stormers inside a shut gate, per keep, as a markdown
  table or JSON with player names masked.
