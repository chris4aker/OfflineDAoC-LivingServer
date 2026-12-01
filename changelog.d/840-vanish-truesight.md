---
version: 1.2.3
section: RvR
---
- **Vanish and True Sight follow the 1.65 rules, the same for players and gamebots** (#840; owner answer 74A).
  - **Vanish** is the instant escape: it hides you at once, even in combat and beside your attackers, and for its
    30 seconds hits don't uncover you. It no longer makes you invisible to everyone. Enemies close enough to see a
    stealther by the normal rules (detection range, Detect Hidden, See Hidden), and monsters and guards right beside
    you, can still find you.
  - **True Sight** sees a stealther who used Vanish, whoever is looking: a player on True Sight and a gamebot archer on
    True Sight both find a vanished Infiltrator, player or gamebot. Before, a gamebot on True Sight could not.
  - A gamebot Infiltrator's Vanish now hides it only from the enemy players who can't see it by those rules.
  - `StealthRules.SeeReach` and `StealthRules.TrueSightSees`, `UT_StealthRules`, `UT_RvrRealmActives531`. **Tests only.**
