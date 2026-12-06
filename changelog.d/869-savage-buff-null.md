---
version: 1.2.3
section: Fixes
---
- **A Savage companion no longer vanishes when its target dies mid-buff** (#869). The Savage health-cost buff check read
  the bot's target twice; when the target died and was cleared between the two reads, the brain threw and the server
  removed the bot from the world. It now reads the target once.
