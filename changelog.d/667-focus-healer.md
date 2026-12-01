---
version: 1.2.3
section: Bots and companions
---
- **`/order focus`: go for their healer** (#667 step 3a). Your group attacks the nearest enemy healer it has noticed
  within its range of you (2,000, or 1,000 on `/defensive`) in the frontier, battlegrounds, Darkness Falls and the battle
  dungeons, as `/order attack` does on your own target, until the healer falls, your next order or the end of the fight.
  A healer standing under their guards or in a safe area is never picked. If they see no healer, one of them says so and nothing changes. Also `focus`, `focus healer`, `focus their healer`, `focus the healer`, `kill their healer` or
  `kill the healer` alone in `/group`.
  Logged as `GROUP_ORDER order=focus`.
