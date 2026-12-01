---
version: 1.2.3
section: Bots and companions
---
- **Your group's tank peels for your healer and casters in RvR** (#664 step 3a). In the frontier, the battlegrounds and
  Darkness Falls, a tank in your group now sees an enemy bot or its pet hitting a groupmate in melee (before, only
  monsters counted). It pulls the enemy off your group's healer first, then off a caster, then off you, then the
  nearest, puts Guard and Intercept on the member actually being hit (the healer before a caster), keeps Protect on the
  healer, and slams the attacker it pulled off with a stun style when it has one ready. It never chases past the group's
  leash from you. PvE, gamebots outside your group and the setting `bot_companion_rvr_engage` (off) keep the old peel.
  Log: `RVR_PEEL` with `group=player`.
