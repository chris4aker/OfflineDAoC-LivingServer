using System.Numerics;
using DOL.GS;
using DOL.GS.Keeps;

namespace DOL.AI.Brain
{
    /// <summary>
    /// Whether a keep guard sees an enemy autonomous gamebot (#1164). A bot has no client to answer the aggro line-of-sight
    /// request a player gets, so the server asks the navmesh (<see cref="IPathfindingMgr.HasLineOfSight"/>).
    /// </summary>
    public static class GuardBotSight
    {
        /// <summary>The guards that shoot or cast down from a wall: archers and casters (melee guards stay on the ground).</summary>
        public static bool IsRanged(GameKeepGuard guard) => guard is GuardArcher or GuardCaster;

        /// <summary>
        /// Pure. The navmesh ray from the guard's point to the bot's, as before. The ray runs along the walkable surface, so
        /// from a wall top it fails across the drop to the ground ("a guard on a wall ... has no walkable line to someone
        /// below it, though it can see them", <see cref="NavmeshSight"/>). So a ranged guard standing more than
        /// <see cref="NavmeshSight.SameFloorHeight"/> above the bot is taken to see it, the way its arrows already are
        /// (<see cref="BotCastSight.ShotBlockedWithoutChecker"/>). On the bot's own floor the ray decides, so a wall between
        /// them still blocks; a melee guard never gets the allowance.
        /// </summary>
        public static bool Sees(IPathfindingMgr nav, Zone zone, Vector3 guard, Vector3 bot, bool rangedGuard) =>
            nav.HasLineOfSight(zone, guard, bot, nav.DefaultFilters) ||
            rangedGuard && guard.Z - bot.Z > NavmeshSight.SameFloorHeight;
    }
}
