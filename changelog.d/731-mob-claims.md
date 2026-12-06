---
version: 1.2.3
section: The server
---
- **Long sessions use less memory** (#731). A gamebot that logged out for a break could stay in memory for the rest of the
  session, together with its items and pets, if it had been the last to pull a monster nobody pulled again. It is now
  released when it logs out. The monsters bots fight over no longer each keep a small system resource (a Windows
  handle) open for the whole session.
