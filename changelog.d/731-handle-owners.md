---
version: 1.2.3
section: Tools
---
- **Handle owner row** (#731; owner decision 75A, 2026-11-28; logging only, no gameplay change, counts only).
  `SERVER_HANDLE_OWNERS`, on in every session: every 30 minutes, right after `SERVER_COLLECTION_CENSUS` and off the
  game loop, the process's handles set against the owners that can hold them. The OS side (Windows): the handle count,
  the Event handles by kind (auto-reset, manual-reset, signaled) and the File handles. The `Lock` wait events found
  within two fields of every world object and region, each counted once and matched against the OS Event list, with
  the Lock fields holding the most. The kernel wait handles, client sockets and `Process` objects the server makes,
  counted where they are made and disposed. Then timers, threads, lock contentions and pending finalizers, and
  `eventsUnowned=`, the Events that no world-object Lock or server wait handle explains. `SERVER_HANDLE_CENSUS` (every
  10 minutes) now also gives the Event handles by kind (`eventKinds=`).
