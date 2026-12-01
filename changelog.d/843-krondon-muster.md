---
version: 1.2.3
section: Bosses
---
- **Dungeon realm raids no longer stall one or two raiders short of a muster** (#843; owner decision 2A, 2026-11-29). Krondon's raid could kill its first named bosses and then wait at the next muster at 47-49 of the 50 it needed, until it timed out. A muster that stands at 90% or more of its target for ten minutes now goes in short (45 of 50), and the server log notes it as `REALM_EXPEDITION_SHORT_MUSTER_START`. A muster below 90% waits and is set aside as before. While the raid holds at a muster, a party with no free post now walks to the muster point. Before, it waited at its post from the last fight, where the muster didn't count it.
