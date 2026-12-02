---
version: 1.2.3
section: RvR
---
- Gamebot groups in open-field fights now chain their crowd control. When an enemy's mez ends and it can't be mezzed
  again for a while, another member stuns it at once, then roots it when the stun ends, and a mezzer takes it back once
  it can be mezzed again. When an area mez on a group breaks, a member with an area stun (the Midgard Healer) stuns the
  pile first, but never where the stun would wake an enemy still mezzed or catch the kill target. A held enemy is never
  stunned out of its mez, the kill target is never held, and no enemy gets two controllers at once. The `RVR_CC_ASSIGN`
  row logs each hand-off as `action=chain` or `action=requeue` with `from=` and `to=` (#603).
