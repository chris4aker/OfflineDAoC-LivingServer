using System;
using System.Collections.Generic;
using System.Numerics;
using DOL.GS.Keeps;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 3e, <c>/order retreat</c> (owner answer 123A, 2026-12-01: "retreat to the nearest keep or tower the realm
    /// holds that has a route; otherwise the portal keep"):
    /// - the destination (<see cref="PickRetreatKeep"/>): the nearest keep or tower of the player's realm in his region
    ///   that his group can walk to, else his realm's portal keep in the region; none: one bot says so, nothing changes;
    /// - every obeying bot drops the fight, puts its pets on follow, sprints and runs there (the gamebots' own retreat,
    ///   BotBrain.Retreat, with the order as its plan: one route request, a second if it stopped short);
    /// - on the way it fights back only when it can't get away (rooted, or below half health and being hit), as regroup;
    /// - it ends when every obeying bot is within <see cref="RetreatArrival"/> of the destination, after
    ///   <see cref="RetreatMilliseconds"/>, or at the next order (not at the fight's end: running is how it ends).
    ///
    /// Period: "kill and then run like hell to somewhere else"; groups ran at two healers dead, a second enemy group or a
    /// zerg in view; "Do not chase enemy to Alb TK... you WILL die": the keep's guards cover a group that runs home (FH Jan
    /// and Aug 2003): docs/research/rvr-field-1.2/ERA-RESEARCH.md 6, docs/rvr-audit-1.2.3/reference.md 3.7. Pure rules here;
    /// the brain side is the retreat in BotBrain.Retreat. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>The retreat ends after this long (planned on #667: arrival, 60 s, or the next order).</summary>
        public const long RetreatMilliseconds = 60_000;

        /// <summary>A bot this close to the destination has arrived. A design value.</summary>
        public const int RetreatArrival = 600;

        /// <summary>The answer when the realm holds no keep to fall back to in the region.</summary>
        public const string NoKeepLine = "We hold no keep to fall back to here.";

        /// <summary>One keep or tower as the retreat pick sees it.</summary>
        public readonly record struct RetreatKeep(string Name, Vector3 Point, bool Ours, bool Portal, int Distance, bool Routed);

        /// <summary>
        /// 123A: the nearest keep or tower of the realm with a route (not the portal keep), else the realm's portal keep (the
        /// nearest of them); -1: none. Pure.
        /// </summary>
        public static int PickRetreatKeep(IReadOnlyList<RetreatKeep> keeps)
        {
            int best = -1, portal = -1;
            for (int i = 0; i < keeps.Count; i++)
            {
                RetreatKeep keep = keeps[i];
                if (!keep.Ours) continue;
                if (keep.Portal)
                {
                    if (portal < 0 || keep.Distance < keeps[portal].Distance) portal = i;
                }
                else if (keep.Routed && (best < 0 || keep.Distance < keeps[best].Distance))
                    best = i;
            }
            return best >= 0 ? best : portal;
        }

        /// <summary>The retreat's end: everyone there, or <see cref="RetreatMilliseconds"/>. Pure.</summary>
        public static string RetreatEnds(bool arrived, long sinceGiven) =>
            arrived ? "arrived" : sinceGiven >= RetreatMilliseconds ? "timeout" : null;

        /// <summary>On the way a bot fights back only when it can't get away (regroup's rule, <see cref="MayFight(GroupOrder, bool, bool, bool, bool, int)"/>). Pure.</summary>
        public static bool RetreatFightsBack(bool hitsMe, bool cannotMove, int healthPercent) =>
            MayFight(GroupOrder.Regroup, back: false, hitsMe, hitsGroup: false, cannotMove, healthPercent) && hitsMe;

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>
        /// Tests only: replaces the region's keeps as the pick sees them (the fight harness has no keep manager). Null in the
        /// game: the keeps and towers of the player's region (<see cref="RetreatKeepsOf"/>).
        /// </summary>
        public static Func<GamePlayer, IReadOnlyList<RetreatKeep>> RetreatKeeps;

        /// <summary>The keeps and towers of the player's region, each with a walkable point at it and whether his group has
        /// a route there. His realm's keeps and towers are checked nearest first and the checks stop at the first with a
        /// route (the one <see cref="PickRetreatKeep"/> takes): the ones past it count as without one (review of #958).</summary>
        private static List<RetreatKeep> RetreatKeepsOf(GamePlayer player)
        {
            var keeps = new List<RetreatKeep>();
            if (GameServer.KeepManager == null || player.CurrentRegion == null) return keeps;
            IPathfindingMgr nav = PathfindingProvider.Instance;
            var from = new Vector3(player.X, player.Y, player.Z);
            var ours = new List<(AbstractGameKeep Keep, int Distance)>();
            foreach (AbstractGameKeep keep in GameServer.KeepManager.GetKeepsOfRegion(player.CurrentRegionID))
            {
                if (keep == null) continue;
                var centre = new Vector3(keep.X, keep.Y, keep.Z);
                int distance = (int)Vector3.Distance(from, centre);
                if (keep.Realm == player.Realm && !keep.IsPortalKeep)
                    ours.Add((keep, distance));
                else
                    keeps.Add(new RetreatKeep(keep.Name, centre, keep.Realm == player.Realm, keep.IsPortalKeep, distance, false));
            }
            ours.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            bool found = false;
            foreach ((AbstractGameKeep keep, int distance) in ours)
            {
                var centre = new Vector3(keep.X, keep.Y, keep.Z);
                Vector3 point = centre;
                bool routed = false;
                if (!found && nav.IsAvailable && player.CurrentRegion.GetZone(keep.X, keep.Y) is { } zone && nav.HasNavmesh(zone) &&
                    nav.GetClosestPoint(zone, centre, 1_500, 1_500, 4_096, nav.DefaultFilters) is Vector3 floor)
                {
                    point = floor;
                    routed = found = AutonomousRvrRally.HasRoute(player.CurrentRegion, nav, player.Realm, from, floor);
                }
                keeps.Add(new RetreatKeep(keep.Name, point, true, false, distance, routed));
            }
            return keeps;
        }

        /// <summary>The player's retreat as the bots' retreat plan, while the order runs; else null.</summary>
        public static BotGroupRetreat.Order RetreatFor(GameBot bot)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out _);
            if (order != GroupOrder.Retreat || leader == null || !States.TryGetValue(leader, out State state)) return null;
            lock (state) return state.Retreat;
        }

        /// <summary>Every obeying bot is within <see cref="RetreatArrival"/> of the destination.</summary>
        private static bool AllArrived(GamePlayer player, BotGroupRetreat.Order retreat)
        {
            if (retreat == null) return false;
            var point = new Point3D((int)retreat.Point.X, (int)retreat.Point.Y, (int)retreat.Point.Z);
            foreach (GameBot bot in Obeying(player))
                if (bot.CurrentRegionID != retreat.Region || !bot.IsWithinRadius(point, RetreatArrival))
                    return false;
            return true;
        }
    }
}
