---
version: 1.2.3
section: Bots and companions
---
- **Your group handles enemy pets class by class in RvR** (#664 step 3b). In the frontier, the battlegrounds and
  Darkness Falls, a pet hitting your group no longer drags the whole group onto it. A Necromancer's pet is the
  Necromancer's body, so your group kills it, and ranks it as a caster when it picks a target itself. Any other pet
  (Theurgist, Animist, Bonedancer, Enchanter, Cabalist, Spiritmaster, Hunter and the like) is fought only by the bot it
  is hitting and by the tank peeling it (Theurgist pets and Animist turrets included); the rest of the group goes for
  the pet's owner when they can see him within their range from you and he isn't under his realm's guards or in a safe
  area, or stays on its own target. Your own target or attack order still comes first. PvE, gamebots
  outside your group and the setting `bot_companion_rvr_engage` (off) keep the old behaviour. Log:
  `COMPANION_RVR_ENGAGE` with `call=owner why=pet`.
