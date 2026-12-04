---
version: 1.2.3
section: The server
---
- **Each gamebot's personality and skill tier are saved where the launcher can read them** (#1084). Every status save of
  an autonomous gamebot now writes its personality type, its five traits (curiosity, risk, sociability, patience,
  chattiness, 0-9) and its current skill tier (Casual, Average or Veteran) into three new columns of
  `offline_world_bots`: `PersonalityType`, `PersonalityTraits` ("c,r,s,p,ch") and `SkillTier`. The launcher's roster
  shows them, so it never copies the server's formulas. A world from an earlier build gets the columns at the next
  start, empty until each bot is next saved. Companions' rows stay empty. Nothing in play changes. **Tests only.**
