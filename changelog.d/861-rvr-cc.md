---
version: 1.2.3
section: RvR
---
- Gamebot crowd controllers in open-field fights now pick an enemy they can reach. A Sorcerer, Healer or Bard no longer
  stands idle on a mez job against a healer at the back of the enemy group while another enemy is within range. The
  `RVR_CC_ASSIGN` row now logs the kind of control each job was given (mez, stun or root, not `None`) and every first
  cast. A fight's `firstCcS` counts casts only (#861).
