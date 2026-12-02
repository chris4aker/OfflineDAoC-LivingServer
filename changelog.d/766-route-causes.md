---
version: 1.2.3
section: RvR
---
- **Groups regroup where they actually stand** (#766). After a fight, a gamebot group with no retreat point used to meet at the average of everyone's position, often a ridge or hilltop nobody could walk to, or a spot halfway to a member who had released to the portal keep. Its members kept pathing there and gave up their goals. The group now meets where most of its members stand. A member that can't walk to the meeting point rests where it is.
- **A stranded army leader hands over** (#766). When the leader of a marching siege army can't find its own way to the keep, it now hands the lead to a marcher who can, so the column no longer keeps walking toward a spot it can't reach.
- **Defenders come down off the walls before travelling** (#766). A gamebot standing on a keep wall or tower top, or otherwise off the walkable ground, now steps to the nearest walkable floor before it plans a route to a keep. Before, it retried the same impossible route from the wall for hours.
- **Solo gamebots no longer wait out a larger enemy group forever** (#766). A lone gamebot that backed off from a bigger group now waits about 2 to 4 minutes, depending on its skill, and a hidden stealther up to about 5. Then it moves on, and it still never walks into them: if any part of its way leads through those enemies, it gives that destination up, a keep it was heading for included, leaves it alone for a few minutes, and falls back toward its own keep, portal keep or milegate, or else away from them.
