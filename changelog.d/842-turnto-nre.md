---
version: 1.2.3
section: The server
---
- **A stealthed gamebot is no longer pulled out of the world by a monster that heard it** (#842). When a monster heard a hidden gamebot and turned to look at the same moment as its earlier turn was running out, the server hit an error and removed the stealthed bot. Turning an NPC is now safe when it's started from someone else's action: the monster still turns toward the hider for ten seconds and then turns back. The same fix covers merchants, trainers and other NPCs that turn to face you when you talk to them.
