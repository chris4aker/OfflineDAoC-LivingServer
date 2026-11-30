---
version: 1.2.3
section: RvR
---
- **Training dummies no longer uncover stealthers** (#856). The damage-test dummy at the frontier portal keeps
  ("Total: 0 DPS: 0") was uncovering hidden players and bots that passed it. Now only NPCs that fight (monsters,
  town guards and keep guards) uncover a stealther. Guards are unchanged.
- **Gamebots on a raid or a battleground assault spot stealthers again** (#856). Enemy gamebots outside their open-field
  tactics (on a realm raid or a battleground assault, carrying a relic, crewing an engine) never rolled to notice a
  stealthed enemy right beside them. They now use the same close-range stealth rule as every other gamebot.
