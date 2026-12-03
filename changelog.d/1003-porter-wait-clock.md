---
version: 1.2.3
section: RvR
---
- **The frontier porter wait counts only at the porter** (#1003, part 1). A gamebot holding its ticket and still walking to
  a distant porter was counted as waiting there, so `RVR_FRONTIER_WAIT_LONG` named bots 4,500 to 250,000 units away. The
  wait now starts within 1,000 units of the porter; on the way the bot's status reads "Walking to" its porter.
