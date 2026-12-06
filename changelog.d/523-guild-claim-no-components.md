---
version: 1.2.3
section: RvR
---
- **Bot guilds claim the frontier keeps their realm takes again** (#523). A captured keep tried no claim when it had no
  keep components, and none of the frontier keeps has any, so no bot guild ever claimed one and no skipped claim was
  logged. The claim tries now start for every captured keep (`BOT_GUILD_CLAIM` or `BOT_GUILD_CLAIM_SKIPPED reason=`),
  under the same claim rules as before.
