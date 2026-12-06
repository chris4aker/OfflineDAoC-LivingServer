using System;
using System.Numerics;
using DOL.GS.ServerProperties;

namespace DOL.GS
{
    public enum RouteThreatAction { Ignore, Pull, Detour, Retarget }

    /// <summary>
    /// Route threat awareness for gamebots walking through open zones. Bots used to react to
    /// aggro only: walking to a distant camp they strolled into aggressive monsters on the way
    /// and casters died in melee. On 2026-10-03..05, 55-71% of solo attempts that had a death
    /// died before reaching their camp. Now a travelling bot (solo, or a group leader) looks a
    /// short way down its real route every few seconds and, for the first aggressive monster
    /// whose aggro range crosses it: pulls it on its own terms when it is an even fight (casters
    /// open from spell range instead of being jumped), goes around it when it is too strong or
    /// part of a pack, and as a last resort gives up the camp. Dungeons keep their own corridor
    /// logic (GuardDungeonTravel).
    /// </summary>
    public static class AutonomousRouteThreatPolicy
    {
        [ServerProperty("autonomous", "bot_route_threat_awareness",
            "Gamebots look ahead along their route in open zones and pull, avoid or route around aggressive monsters before walking into them.", true)]
        public static bool Enabled = true;

        public const int ScanMilliseconds = 2_500;
        public const float LookAhead = 1_500f;
        public const int ScanRadius = 1_800;
        public const int MeleeMargin = 80;
        public const int RangedMargin = 220;
        public const int DetourClearance = 120;
        /// <summary>Monsters this close to the destination are the camp itself; camp work handles them.</summary>
        public const float CampSkipRadius = 700f;
        public const int MaxDetoursPerThreat = 2;
        public const long RetargetCooldownMilliseconds = 10 * 60_000;

        /// <summary>
        /// What to do about the first threat on the route. An even fight is pulled; a strong
        /// monster or a pack is avoided when a way around exists (at most twice per monster);
        /// otherwise a manageable one is pulled anyway, and only a hopeless one makes the bot
        /// give up the camp (at most once per 10 minutes, else it carries on as before).
        /// Solo bots (2026-10-18 play logs, 6,579 route pulls in a day): 34-54% of solo bots that
        /// pulled an orange on the way were dead within 150 seconds, and 21-27% after a yellow,
        /// against 7-18% for green and blue. So a solo bot goes around a yellow when it can, and
        /// gives up the camp rather than fight an orange (a single orange is still fought when it
        /// may not give up again yet). A <paramref name="cautious"/> solo bot (one that died in the
        /// last half hour) treats a yellow like an orange.
        /// </summary>
        /// <param name="aboveCeiling">1.2.3 (#536, rc.5): the monster is above the party's pull ceiling (the con band's cap
        /// against its <b>lowest</b> member, <see cref="AutonomousGroupCampBand.PullCeiling"/>). Con here is to the leader, and
        /// a party pulled up to red to it on the road: purple to its lower members. Such a monster is never pulled: the party
        /// goes around it, else gives the camp up, else walks on, as for any monster it can't manage. Parties only.</param>
        public static RouteThreatAction Decide(ConColor con, bool grouped, int packSize, bool bossLike,
            bool detourAvailable, int detoursSoFar, bool mayRetarget, bool cautious = false, bool aboveCeiling = false)
        {
            // A grey monster is no threat (and in DAoC rarely aggroes); lower cons are fought in
            // bigger packs. Run 7 (2026-10-06): 14% of give-ups were greys 6+ levels below the
            // bot and many more were green or blue packs of three to five.
            if (con <= ConColor.GREY && !bossLike)
                return RouteThreatAction.Ignore;
            bool canDetour = detourAvailable && detoursSoFar < MaxDetoursPerThreat;
            if (!grouped && !bossLike)
            {
                ConColor felt = cautious && con == ConColor.YELLOW ? ConColor.ORANGE : con;
                int easySolo = felt <= ConColor.GREEN ? 3 : felt <= ConColor.BLUE ? 2 : 0;
                int fightableSolo = felt <= ConColor.GREEN ? 5 : felt <= ConColor.BLUE ? 3 : felt <= ConColor.ORANGE ? 1 : 0;
                if (packSize <= easySolo)
                    return RouteThreatAction.Pull;
                if (canDetour)
                    return RouteThreatAction.Detour;
                if (felt == ConColor.YELLOW && packSize <= 1)
                    return RouteThreatAction.Pull;
                if (felt == ConColor.ORANGE && mayRetarget)
                    return RouteThreatAction.Retarget;
                if (packSize <= fightableSolo)
                    return RouteThreatAction.Pull;
                return mayRetarget ? RouteThreatAction.Retarget : RouteThreatAction.Ignore;
            }
            if (grouped && aboveCeiling)
                return canDetour ? RouteThreatAction.Detour
                    : mayRetarget ? RouteThreatAction.Retarget : RouteThreatAction.Ignore;
            int easyPack = grouped ? con <= ConColor.BLUE ? 5 : 3
                : con <= ConColor.GREEN ? 3 : con <= ConColor.BLUE ? 2 : 1;
            int manageablePack = grouped ? con <= ConColor.BLUE ? 6 : 4
                : con <= ConColor.GREEN ? 5 : con <= ConColor.BLUE ? 3 : 2;
            bool easy = !bossLike && (grouped
                ? con <= ConColor.ORANGE && packSize <= easyPack
                : con <= ConColor.YELLOW && packSize <= easyPack);
            if (easy)
                return RouteThreatAction.Pull;
            if (canDetour)
                return RouteThreatAction.Detour;
            bool manageable = !bossLike && (grouped
                ? con <= ConColor.RED && packSize <= manageablePack
                : con <= ConColor.ORANGE && packSize <= manageablePack);
            if (manageable)
                return RouteThreatAction.Pull;
            return mayRetarget ? RouteThreatAction.Retarget : RouteThreatAction.Ignore;
        }

        /// <summary>
        /// The point on the route (within the look-ahead) nearest to a position, and the route's
        /// horizontal direction there.
        /// </summary>
        public static bool NearestOnRoute(ReadOnlySpan<Vector3> route, Vector3 position, float lookAhead,
            out Vector3 point, out Vector2 direction)
        {
            point = default;
            direction = default;
            float best = float.MaxValue, travelled = 0;
            for (int i = 1; i < route.Length && travelled < lookAhead; i++)
            {
                Vector3 start = route[i - 1], delta = route[i] - start;
                float length = delta.Length();
                if (length < 0.01f) continue;
                float available = Math.Min(length, lookAhead - travelled);
                float t = Math.Clamp(Vector3.Dot(position - start, delta) / (length * length), 0, available / length);
                Vector3 nearest = start + delta * t;
                float d = Vector3.DistanceSquared(nearest, position);
                if (d < best)
                {
                    best = d;
                    point = nearest;
                    Vector2 flat = new(delta.X, delta.Y);
                    direction = flat.LengthSquared() > 0.01f ? Vector2.Normalize(flat) : Vector2.UnitY;
                }
                travelled += length;
            }
            return best < float.MaxValue;
        }

        /// <summary>
        /// The two sidestep points that keep a bot outside a monster's aggro range: beside the
        /// monster, perpendicular to the route, at aggro range plus margin plus clearance.
        /// </summary>
        public static (Vector3 Left, Vector3 Right) DetourPoints(Vector3 threat, Vector2 routeDirection,
            float aggroRange, int margin, float floorZ) =>
            (DetourPoint(threat, routeDirection, aggroRange, margin, floorZ, 1, 0),
             DetourPoint(threat, routeDirection, aggroRange, margin, floorZ, -1, 0));

        /// <summary>
        /// A sidestep point on one side of the monster (side +1 or -1), shifted along the route by
        /// <paramref name="alongFraction"/> times the sidestep distance (negative = before it).
        /// </summary>
        public static Vector3 DetourPoint(Vector3 threat, Vector2 routeDirection, float aggroRange, int margin,
            float floorZ, int side, float alongFraction)
        {
            Vector2 perpendicular = new(-routeDirection.Y, routeDirection.X);
            float distance = aggroRange + margin + DetourClearance;
            return new(threat.X + (perpendicular.X * side + routeDirection.X * alongFraction) * distance,
                       threat.Y + (perpendicular.Y * side + routeDirection.Y * alongFraction) * distance, floorZ);
        }

        /// <summary>The fractions along the route tried for each side, most direct first.</summary>
        public static readonly float[] DetourAlongFractions = [0f, -0.5f, 0.5f, -1f];

        /// <summary>
        /// Pure rule: both straight legs of a detour (start to sidestep, sidestep to the route
        /// past the monster) stay at least <paramref name="radius"/> from it horizontally.
        /// </summary>
        public static bool LegsClear(Vector3 start, Vector3 sidestep, Vector3 rejoin, Vector3 threat, float radius) =>
            SegmentDistance2D(start, sidestep, threat) >= radius && SegmentDistance2D(sidestep, rejoin, threat) >= radius;

        /// <summary>Bots as people WP4 (owner decision 7): no wrong road within this distance of an aggressive monster far above the bot.</summary>
        public const float WrongRoadThreatRadius = 1_500f;

        /// <summary>A monster more than this many levels above the bot counts for a wrong road.</summary>
        public const int WrongRoadLevelMargin = 2;

        /// <summary>
        /// Bots as people WP4: whether a wrong leg from <paramref name="from"/> to <paramref name="to"/> passes within 1,500
        /// units of an aggressive monster more than 2 levels above the bot (owner decision 7). Pure.
        /// </summary>
        public static bool WrongLegThreatened(Vector3 from, Vector3 to, int botLevel, int monsterLevel, bool aggressive, Vector3 monster) =>
            aggressive && monsterLevel > botLevel + WrongRoadLevelMargin && SegmentDistance2D(from, to, monster) <= WrongRoadThreatRadius;

        /// <summary>
        /// Bots as people WP4: whether a walk that owns the bot (tagging along, a wrong road) must hand it back because today's
        /// guard would act on this monster: anything but a grey that is yellow or worse to the bot, a boss, or a pack the guard
        /// would go around or give the camp up for (Decide for a solo bot). Green and blue singles the guard would only pull are
        /// walked past, as a bot walking today's route does when it may not pull. Pure.
        /// </summary>
        public static bool WayWalkMustYield(ConColor con, int packSize, bool bossLike)
        {
            if (con <= ConColor.GREY && !bossLike)
                return false;
            if (bossLike || con >= ConColor.YELLOW)
                return true;
            return Decide(con, false, packSize, false, true, 0, true) is RouteThreatAction.Detour or RouteThreatAction.Retarget;
        }

        public static float SegmentDistance2D(Vector3 a, Vector3 b, Vector3 p)
        {
            Vector2 a2 = new(a.X, a.Y), b2 = new(b.X, b.Y), p2 = new(p.X, p.Y), ab = b2 - a2;
            float lengthSquared = ab.LengthSquared();
            float t = lengthSquared < 0.01f ? 0 : Math.Clamp(Vector2.Dot(p2 - a2, ab) / lengthSquared, 0, 1);
            return Vector2.Distance(a2 + ab * t, p2);
        }
    }
}
