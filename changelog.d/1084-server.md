---
version: 1.2.3
section: The server
---
- **Each gamebot's personality and skill tier are saved where the launcher can read them** (#1084). The server keeps one
  row per autonomous gamebot in a new table, `offline_bot_roster_profile`: `BotId`, `PersonalityType`,
  `PersonalityTraits` (curiosity, risk, sociability, patience, chattiness, 0-9, as "c,r,s,p,ch"), `SkillTier` (Casual,
  Average or Veteran) and `UpdatedUtc`. It is written from the bot's status save, only when a value changes, so the
  launcher's roster never copies the server's formulas. A gamebot has no row until it is next saved; companions have
  none. `offline_world_bots` is unchanged. Nothing in play changes.
