---
version: 1.2.3
section: RvR
---
- **No more waiting for a frontier porter inside a dungeon, and no stale warband holds** (#1003, parts 2 and 3). A gamebot
  sent to the frontier from inside a dungeon with no route out (Albion raiders left in Krondon) stood "Waiting for a
  frontier teleporter" where no porter ever comes; it now leaves the dungeon by its exit first. A warband's hold at the
  porter is now one hold only while it is renewed: a bot held once that left without boarding no longer carries that
  hold, hours old, to its next porter visit, and its warband waits its minute for the others again.
