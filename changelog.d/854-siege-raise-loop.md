---
version: 1.2.3
section: RvR
---
- **Siege healers stop re-casting the same raise** (#854). A gamebot healer at a siege waits until no enemy is targeting it before it starts raising a fallen realm-mate. Before, a healer that an enemy had targeted would start the raise, break it off at once and start it again every few seconds on the same body. A raise that is broken off leaves that body to another healer for 15 seconds. Two healers no longer raise the same body at once.
