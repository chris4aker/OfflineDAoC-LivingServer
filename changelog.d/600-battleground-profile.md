---
version: 1.2.3
section: RvR
---
- **Gamebots fight as groups in the battlegrounds** (#600 step 2). Autonomous gamebots on a battleground wave (gathering
  for the wave, holding at the keep rally or storming the keep) now fight with their group's plan, as they do in the open
  field: one called target, crowd control that respects immunity, interrupts on casters, tanks guarding their healers,
  sizing up a fight and falling back to their guards when beaten. The wave still decides what they may fight: gatherers
  and rally holders take on only what comes at them, and the storm keeps its own gate and lord targets. Stormers fight on
  rather than retreat. New setting `rvr_bot_battleground_tactics` (on). Companions, the player's group, raids and keep
  fights are unchanged, and so are guards, lords and keeps.
