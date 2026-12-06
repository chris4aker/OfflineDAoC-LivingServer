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

        /// <summary>Pure: the navmesh ray from the guard's point to the bot's.</summary>
        public static bool Sees(IPathfindingMgr nav, Zone zone, Vector3 guard, Vector3 bot, bool rangedGuard) =>
            nav.HasLineOfSight(zone, guard, bot, nav.DefaultFilters);
    }
}
