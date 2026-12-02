---
version: 1.2.3
section: Bots and companions
---
- **Gamebot parties no longer pull the purple monsters at their camp** (#536, reopened on rc.3; tests only). #552 set a
  party's camp band in con steps (at most orange to its lowest member, red for a full eight), but only when the camp was
  planned: a camp qualified on one in-band level, and at the camp the party pulled any monster of the camp's name, highest
  level first, so a level-12 party sent to an orange krigsman pulled the purple one beside it. In rc.3, 808 of 1,527
  grouped deaths below level 50 (53%) were still to purple monsters. A party below 50 now pulls only up to its band's con
  cap against its lowest member (read live, so a lower-level joiner lowers it at once; one step less after a wipe), and
  among camps at its level it prefers those with no spawn above that cap. With nothing it may pull left, the camp is empty
  and the party moves on as from any empty camp. Solo bots, level-50 parties and realm raids are unchanged.
  `UT_GroupCampPullCap536`.
