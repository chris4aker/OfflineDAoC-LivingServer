---
version: 1.2.3
section: Fixes
---
- **Server memory no longer grows with every bot break** (#865). A gamebot that logged out for a break (or on its schedule)
  stayed in memory after it came back as a fresh copy: other bots' buff memory, an idle RvR fight board and the deleted
  copy's own memory kept the old copies alive, about 175 an hour. Bots now forget deleted bots and pets they buffed, a
  deleted bot lets go of everyone it remembers, and an RvR fight board nobody used for ten minutes is dropped. Bots keep
  their bonds, items and progress across a break, as before.
