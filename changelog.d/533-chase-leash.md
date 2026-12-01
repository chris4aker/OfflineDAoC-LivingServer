---
version: 1.2.3
section: RvR
---
- **Bot groups stop chasing a runner** (#533 step 1). A gamebot that chases a fleeing enemy now measures its leash
  from its group's healers, or from where the fight began, instead of from the group's own centre, which ran with the
  chasers so an eight could follow one runner forever. A chase also has a time limit by skill (about 10 s for veterans,
  15 s for average groups, 25 s for casual ones, longer for bold bots), and ends at once near an enemy keep, tower or
  portal keep, where its guards would join in. Companions in a player's group follow the same rule in the frontier and
  battlegrounds. Guards are unchanged, and a bot that is being hit still fights back.
