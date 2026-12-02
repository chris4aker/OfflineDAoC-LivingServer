using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS.Keeps;

namespace DOL.GS
{
    /// <summary>
    /// Issue #924 step 2 (owner decision 130A, 2026-12-01): shut keep gates are sealed in server code at runtime. No navmesh
    /// file changes. The re-measured probe (UT_KeepGateSeal924, walks from outside the walls) found two kinds of way past a
    /// shut outer gate:
    /// <list type="bullet">
    /// <item>the gate's opening has Door polygons beyond the 128-wide box <c>LocalPathfindingMgr.RegisterDoor</c> searches
    /// (Dun Bolg, Castle Myrddin): <see cref="GatePolys"/> takes every Door polygon across the gate's width
    /// (<see cref="MaxHalfWidth"/> each way along the wall), and <c>DoorMgr</c> adds them once every door is loaded;</item>
    /// <item>a shut door the navmesh has no Door polygon for (<c>DoorMgr.UnregisteredInNavmesh</c>, 35 at start-up, the relic
    /// gates among them): a walk that crosses it (<see cref="WalkCrossesDoor"/>) is treated as blocked by the live mover
    /// (<c>Pathfinder</c>) and the keep planners, as a registered shut gate is.</item>
    /// </list>
    /// Owner decision Q131 A adds the crossing rule at two registered gates the navmesh leaves open beside their polygons
    /// (<see cref="CrossingRuleDoorIds"/>).
    /// Per keep and reversible: <c>keep_gate_seal</c> off restores the old handling everywhere, and <c>keep_gate_seal_off</c>
    /// leaves keeps (KeepID) or single doors (door id) out. Restart to change the door polygons. What still leaks after this is
    /// a wall or gatehouse hole for the owner (130A): it is listed, never patched here.
    /// </summary>
    public static class KeepGateSeal
    {
        /// <summary>Spacing of the samples across the gate (game units).</summary>
        public const float Step = 32f;
        /// <summary>How far along the wall from the door's spot its Door polygons are looked for, each way.</summary>
        public const float MaxHalfWidth = 256f;
        /// <summary>How far through the gate (along its heading) they are looked for, each way.</summary>
        public const float HalfDepth = 64f;
        /// <summary>Columns along the wall with no Door polygon that end the gate on that side.</summary>
        public const int GapColumns = 2;
        /// <summary>Half extents of each sample box: a little over half a step, and RegisterDoor's box height.</summary>
        public static readonly Vector3 SampleHalfExtents = new(Step / 2 + 4, Step / 2 + 4, 128f);

        /// <summary>Half the width of the opening a walk must cross for an unregistered door to block it.</summary>
        public const float CrossingHalfWidth = 160f;
        /// <summary>Height window of that crossing (the door's Z, either way).</summary>
        public const float CrossingHeight = 200f;

        /// <summary>Whether the seal applies to this door: the switch is on, it is a keep door, and neither its keep nor the
        /// door is listed off.</summary>
        public static bool Seals(GameDoorBase door)
        {
            if (!ServerProperties.Properties.KEEP_GATE_SEAL || door is not GameKeepDoor keepDoor) return false;
            HashSet<int> off = OffIds(ServerProperties.Properties.KEEP_GATE_SEAL_OFF);
            if (off.Count == 0) return true;
            int? keepId = keepDoor.Component?.Keep?.KeepID;
            return !off.Contains(door.DoorId) && !(keepId.HasValue && off.Contains(keepId.Value));
        }

        private sealed record OffCache(string Raw, HashSet<int> Ids);
        private static volatile OffCache _off = new(string.Empty, []);

        /// <summary>The off list's ids, parsed once per value of the setting (cached by the string's reference).</summary>
        private static HashSet<int> OffIds(string raw)
        {
            OffCache cache = _off;
            if (ReferenceEquals(cache.Raw, raw ?? string.Empty)) return cache.Ids;
            var ids = new HashSet<int>();
            if (!string.IsNullOrWhiteSpace(raw))
                foreach (string token in raw.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(token, out int id)) ids.Add(id);
            _off = new OffCache(raw ?? string.Empty, ids);
            return ids;
        }

        /// <summary>
        /// Owner decision Q131 A (#924, 2026-12-01): registered gates whose opening the navmesh leaves walkable beside the
        /// Door polygons, so the crossing rule also holds there. Caer Berkstead (51) and Caer Caledon (31), outer gate 01.
        /// Each stays per keep and reversible through <c>keep_gate_seal_off</c>.
        /// </summary>
        public static readonly int[] CrossingRuleDoorIds = [14078701, 250000301];

        /// <summary>
        /// Caer Caledon's outer gate 01 (#924, Q131 A). The navmesh has a floor 62 below the gate's door polygons, through
        /// its gateway, and the probe's walks reach it along the outside of the wall from either side, so they never cross
        /// any one line through the gate: they turn in at it. So this gate takes the entry test (<see cref="EntryStep"/>):
        /// a walk that has been out at the gate's ring is blocked at the step that goes in past the ring
        /// (<see cref="EntryDepth"/> inside it) within <see cref="EntryRadius"/> of the gate's spot. Standing at the gate,
        /// walking away from it, walking along it inside or outside, and walks that start inside the walls all pass. Every
        /// other door takes the line test on its heading's line, <see cref="CrossingHalfWidth"/> each way.
        /// </summary>
        public const int CaledonOuterGate = 250000301;
        public const float EntryRadius = 200f, EntryDepth = 100f, EntryMargin = 30f;

        /// <summary>Whether the door takes the entry test (and has a keep to measure it from).</summary>
        public static bool TakesEntryTest(int doorId) => doorId == CaledonOuterGate;

        /// <summary>The farthest along the wall from a door's spot the crossing rule can block a step (the path bounding-box
        /// margin).</summary>
        public static float Reach(int doorId) => TakesEntryTest(doorId) ? EntryRadius : CrossingHalfWidth;

        /// <summary>The centre of a keep door's keep, if it has one.</summary>
        public static Vector2? KeepCentreOf(GameDoorBase door) =>
            door is GameKeepDoor { Component.Keep: { } keep } ? new Vector2(keep.X, keep.Y) : null;

        /// <summary>
        /// Whether one step of a walk is blocked by this door of the crossing rule. Call it for each step in order, with
        /// <paramref name="farthestOut"/> starting at 0 for each door and walk (the entry test keeps there how far from the
        /// keep's centre the walk has been). Allocates nothing.
        /// </summary>
        public static bool StepBlockedBy(GameDoorBase door, Vector3 a, Vector3 b, ref float farthestOut) =>
            StepBlockedBy(door.DoorId, new Vector3(door.X, door.Y, door.Z), door.Heading, KeepCentreOf(door), a, b, ref farthestOut);

        public static bool StepBlockedBy(int doorId, Vector3 door, ushort heading, Vector2? keepCentre, Vector3 a, Vector3 b,
            ref float farthestOut)
        {
            if (TakesEntryTest(doorId) && keepCentre is Vector2 centre)
                return EntryStep(a, b, door, centre, ref farthestOut);
            return SegmentCrossesDoor(a, b, door, heading);
        }

        /// <summary>Whether a whole walk is blocked by the door (<see cref="StepBlockedBy(int, Vector3, ushort, Vector2?, Vector3,
        /// Vector3, ref float)"/> over its steps).</summary>
        public static bool WalkBlockedBy(int doorId, Vector3 door, ushort heading, Vector2? keepCentre, IReadOnlyList<Vector3> walk)
        {
            float farthest = 0;
            for (int i = 0; i + 1 < walk.Count; i++)
                if (StepBlockedBy(doorId, door, heading, keepCentre, walk[i], walk[i + 1], ref farthest))
                    return true;
            return false;
        }

        /// <summary>
        /// The entry test for one step: the walk has been at least out at the gate's ring (its distance from the keep's
        /// centre, less <see cref="EntryMargin"/>), and this step goes in across the circle <see cref="EntryDepth"/> inside
        /// the ring at a point within <see cref="EntryRadius"/> of the gate's spot (2D) and <see cref="CrossingHeight"/> of
        /// its height. Allocates nothing.
        /// </summary>
        public static bool EntryStep(Vector3 a, Vector3 b, Vector3 door, Vector2 centre, ref float farthestOut)
        {
            Vector2 a2 = new(a.X, a.Y), b2 = new(b.X, b.Y), d2 = new(door.X, door.Y);
            float ra = Vector2.Distance(a2, centre), rb = Vector2.Distance(b2, centre);
            farthestOut = Math.Max(farthestOut, ra);
            float ring = Vector2.Distance(d2, centre), inner = ring - EntryDepth;
            if (farthestOut < ring - EntryMargin || ra < inner || rb >= inner)
                return false;
            // Where the step crosses the inner circle: |a + t(b - a) - centre| = inner, the root in [0, 1].
            Vector2 ab = b2 - a2, ac = a2 - centre;
            float qa = Vector2.Dot(ab, ab), qb = 2 * Vector2.Dot(ac, ab), qc = Vector2.Dot(ac, ac) - inner * inner;
            if (qa < 1e-6f) return false;
            float disc = qb * qb - 4 * qa * qc;
            float t = disc < 0 ? 0 : Math.Clamp((-qb - MathF.Sqrt(disc)) / (2 * qa), 0, 1);
            Vector2 crossing = a2 + ab * t;
            float z = a.Z + (b.Z - a.Z) * t;
            return Vector2.DistanceSquared(crossing, d2) <= EntryRadius * EntryRadius && Math.Abs(z - door.Z) <= CrossingHeight;
        }

        /// <summary>Whether the step crosses the door's own line (its heading, <see cref="CrossingHalfWidth"/>): only then is
        /// the door offered for passing by interaction (Pathfinder.TryUsePathDoor). A step the rule blocks without crossing
        /// that line is held or detoured, never moved through the door.</summary>
        public static bool StepCrossesOwnLine(GameDoorBase door, Vector3 a, Vector3 b) =>
            SegmentCrossesDoor(a, b, new Vector3(door.X, door.Y, door.Z), door.Heading);

        /// <summary>Whether the crossing rule holds at this door: the navmesh has no polygons for it, or Q131 lists it.</summary>
        public static bool NeedsCrossingRule(GameDoorBase door, bool unregistered) =>
            door != null && !door.CanBeOpenedViaInteraction && (unregistered || Array.IndexOf(CrossingRuleDoorIds, door.DoorId) >= 0) &&
            Seals(door);

        private static volatile Dictionary<ushort, GameDoorBase[]> _crossingDoors = new();
        private static volatile HashSet<GameDoorBase> _crossingSet = new();

        /// <summary>
        /// The doors the crossing rule covers, by region: built once all doors are loaded (DoorMgr.WidenKeepGates) and again
        /// when a door registers later, and swapped whole, so the live mover reads it without a lock. Empty while
        /// <c>keep_gate_seal</c> is off (read live).
        /// </summary>
        public static GameDoorBase[] CrossingDoors(ushort regionId) =>
            ServerProperties.Properties.KEEP_GATE_SEAL && _crossingDoors.TryGetValue(regionId, out GameDoorBase[] doors) ? doors : [];

        /// <summary>Whether the door is one the crossing rule covers (see <see cref="CrossingDoors"/>).</summary>
        public static bool IsCrossingDoor(GameDoorBase door) =>
            ServerProperties.Properties.KEEP_GATE_SEAL && door != null && _crossingSet.Contains(door);

        /// <summary>Replaces the crossing rule's doors (DoorMgr).</summary>
        public static void SetCrossingDoors(IEnumerable<GameDoorBase> doors)
        {
            var list = doors.Where(d => d != null).Distinct().ToList();
            _crossingSet = new HashSet<GameDoorBase>(list);
            _crossingDoors = list.GroupBy(d => d.CurrentRegionID).ToDictionary(g => g.Key, g => g.ToArray());
        }

        /// <summary>Whether <paramref name="offList"/> (KeepIDs or door ids, separated by commas, semicolons or spaces) names
        /// the keep or the door.</summary>
        public static bool IsListedOff(string offList, int? keepId, int doorId)
        {
            HashSet<int> ids = OffIds(offList);
            return ids.Contains(doorId) || keepId.HasValue && ids.Contains(keepId.Value);
        }

        /// <summary>The direction through a door, from its heading (0-4095).</summary>
        public static Vector2 ThroughAxis(ushort heading)
        {
            double angle = heading * (2 * Math.PI / 4096.0);
            return new Vector2((float)-Math.Sin(angle), (float)Math.Cos(angle));
        }

        /// <summary>The direction along the wall, across the door.</summary>
        public static Vector2 WallAxis(ushort heading)
        {
            Vector2 through = ThroughAxis(heading);
            return new Vector2(through.Y, -through.X);
        }

        /// <summary>
        /// The Door polygons across a gate: columns of samples along the wall, outward from the door's spot each way, each
        /// column <see cref="HalfDepth"/> deep through the gate. A side ends after <see cref="GapColumns"/> columns with no
        /// Door polygon, at <see cref="MaxHalfWidth"/>, or where a sample is nearer another door than this one (that door's
        /// opening). Polygons <paramref name="taken"/> by another door are left to it. Only new polygons are returned.
        /// </summary>
        public static List<ulong> GatePolys(Vector3 door, ushort heading, Func<Vector3, IReadOnlyList<ulong>> doorPolysAt,
            IReadOnlyCollection<ulong> already, Func<ulong, bool> taken = null, IReadOnlyList<Vector3> otherDoors = null)
        {
            var result = new List<ulong>();
            var seen = new HashSet<ulong>(already ?? []);
            Vector2 wall = WallAxis(heading), through = ThroughAxis(heading), at = new(door.X, door.Y);
            int depth = (int)(HalfDepth / Step), columns = (int)(MaxHalfWidth / Step);
            bool NearerOther(Vector2 p)
            {
                if (otherDoors == null) return false;
                float own = Vector2.DistanceSquared(p, at);
                foreach (Vector3 other in otherDoors)
                {
                    Vector2 o = new(other.X, other.Y);
                    if (Vector2.DistanceSquared(o, at) < 1) continue;
                    if (Vector2.DistanceSquared(p, o) < own && Math.Abs(other.Z - door.Z) < 2 * SampleHalfExtents.Z) return true;
                }
                return false;
            }
            // Whether the column had a Door polygon (any, taken or not), or null when it lies in another door's opening.
            bool? Column(int k)
            {
                bool any = false;
                for (int m = -depth; m <= depth; m++)
                {
                    Vector2 p = at + wall * (k * Step) + through * (m * Step);
                    if (NearerOther(p))
                    {
                        if (m == 0) return null;
                        continue;
                    }
                    foreach (ulong poly in doorPolysAt(new Vector3(p.X, p.Y, door.Z)))
                    {
                        any = true;
                        if (seen.Add(poly) && (taken == null || !taken(poly))) result.Add(poly);
                    }
                }
                return any;
            }
            Column(0);
            foreach (int side in new[] { 1, -1 })
            {
                int empty = 0;
                for (int k = 1; k <= columns && empty < GapColumns; k++)
                {
                    bool? found = Column(side * k);
                    if (found == null) break;
                    empty = found.Value ? 0 : empty + 1;
                }
            }
            return result;
        }

        /// <summary>
        /// Whether a walk crosses the door's opening: a step that goes from one side of the door to the other (along its
        /// heading) within <see cref="CrossingHalfWidth"/> of its spot along the wall and <see cref="CrossingHeight"/> of its
        /// height. A walk along the wall beside the door does not cross it.
        /// </summary>
        public static bool WalkCrossesDoor(IReadOnlyList<Vector3> walk, Vector3 door, ushort heading,
            float halfWidth = CrossingHalfWidth, float height = CrossingHeight)
        {
            if (walk == null) return false;
            for (int i = 0; i + 1 < walk.Count; i++)
                if (SegmentCrossesDoor(walk[i], walk[i + 1], door, heading, halfWidth, height))
                    return true;
            return false;
        }

        /// <summary>One step of <see cref="WalkCrossesDoor"/>; allocates nothing (the live mover calls it per path).</summary>
        public static bool SegmentCrossesDoor(Vector3 a, Vector3 b, Vector3 door, ushort heading,
            float halfWidth = CrossingHalfWidth, float height = CrossingHeight) =>
            SegmentCrossesLine(a, b, door, ThroughAxis(heading), halfWidth, height);

        /// <summary>Whether a step crosses the line through the door's spot square to <paramref name="through"/> (a unit
        /// vector), within <paramref name="halfWidth"/> of the spot along the line and <paramref name="height"/> of its
        /// height. Allocates nothing.</summary>
        public static bool SegmentCrossesLine(Vector3 a, Vector3 b, Vector3 door, Vector2 through, float halfWidth, float height)
        {
            Vector2 wall = new(through.Y, -through.X), at = new(door.X, door.Y);
            float sa = Vector2.Dot(new Vector2(a.X, a.Y) - at, through), sb = Vector2.Dot(new Vector2(b.X, b.Y) - at, through);
            if (sa == 0 && sb == 0 || sa > 0 && sb > 0 || sa < 0 && sb < 0) return false;
            float t = sa == sb ? 0 : sa / (sa - sb);
            Vector3 c = a + (b - a) * t;
            return Math.Abs(Vector2.Dot(new Vector2(c.X, c.Y) - at, wall)) <= halfWidth && Math.Abs(c.Z - door.Z) <= height;
        }
    }
}
