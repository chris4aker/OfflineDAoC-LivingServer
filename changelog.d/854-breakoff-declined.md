---
version: 1.2.3
section: Logs
---
- **`RVR_DEFENSE_BREAKOFF_DECLINED`** (#854): when a warband defending one keep stays although its realm defends another,
  one budgeted row names the other defence and the first condition that refused (`source-reaction`, `source-holds-relic`,
  `target-reaction`, `target-not-started`, `target-held`, `source-thin` or `join-refused`) with the defenders, caps and
  what the source must keep. rc.5 had 60 second-siege moments and no defence-to-defence breakoff, with nothing logged why.
