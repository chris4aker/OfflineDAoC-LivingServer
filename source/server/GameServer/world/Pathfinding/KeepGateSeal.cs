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
        /// Caer Caledon's outer gate 01 (#924, Q131 A; #955 reviews). The navmesh walks this gate on two floors: the gate's
        /// own level and a floor 62 below its door polygons that runs under the gateway. Walks come along the outside of the
        /// wall on either floor and turn in at the gate, so no line through the gate separates in from out, and no distance
        /// from the keep's centre either (inside floors west of the gate lie 1,024-1,210 from it, outside ones 1,095 and
        /// on). So this gate takes the face test (<see cref="FaceStep"/>): its outer face on each floor, as a polyline in
        /// the gate's frame fitted to the re-review's floor grid round the gate (run 46797855456: every floor walled outward
        /// and open inward is inside, every floor the other way is outside). A step from outside the face to inside it, or
        /// across it inward on its floor, is blocked; nothing else is. Every other door takes the line test.
        /// </summary>
        public const int CaledonOuterGate = 250000301;

        /// <summary>Steps at least this far below the gate (its door's Z) are on the low floor; above it, the gate's level.</summary>
        public const float LowFloorBelow = 45f;

        /// <summary>The gate's frame: t along the wall (towards (r.Y, -r.X)), s towards the keep's centre r; game units. The
        /// inside of each face is to the left of its polyline. 40 to a grid step of the re-review's grid.</summary>
        private static readonly Vector2[] CaledonUpperFace = Face(
            (-9, -2.5f), (-6.5f, -2.5f), (-4.5f, 0.5f), (0.5f, 0.5f), (0.5f, 1.5f), (1.5f, 2.5f), (3.5f, 2.5f), (4.5f, 4.5f),
            (7.5f, 6.5f), (10.5f, 7.5f));
        private static readonly Vector2[] CaledonLowerFace = Face(
            (-9, -3.5f), (-7, -3.5f), (-6.5f, -2.5f), (-5, -1.5f), (0.5f, -1.5f), (1.5f, -0.5f), (2.5f, 0.5f), (3.5f, 1.5f),
            // Re-review 3: east of the gate the low floor's wall runs at s 2.5 from t 3.5 to 5.5 (inside floors at 32578,39059,
            // 32589,39027 and 32557,39016; outside ones at s 2 from t 4), then out to the old line.
            (3.5f, 1.5f), (5.5f, 1.5f), (5.5f, 4.5f), (7.5f, 5.5f), (10.5f, 6.5f));

        private static Vector2[] Face(params (float T, float S)[] grid) => grid.Select(p => new Vector2(p.T * 40, p.S * 40)).ToArray();

        /// <summary>Whether the door takes the face test.</summary>
        public static bool TakesFaceTest(int doorId) => doorId == CaledonOuterGate;

        /// <summary>The farthest along the wall from a door's spot the crossing rule can block a step (the path bounding-box
        /// margin).</summary>
        public static float Reach(int doorId) => TakesFaceTest(doorId) ? FaceReach : CrossingHalfWidth;

        /// <summary>The farthest any face vertex lies from the gate's spot (a bounding box this wide each way holds the whole
        /// face, whatever the gate's frame turns to).</summary>
        public static readonly float FaceReach = CaledonUpperFace.Concat(CaledonLowerFace).Max(v => v.Length());

        /// <summary>The centre of a keep door's keep, if it has one.</summary>
        public static Vector2? KeepCentreOf(GameDoorBase door) =>
            door is GameKeepDoor { Component.Keep: { } keep } ? new Vector2(keep.X, keep.Y) : null;

        /// <summary>
        /// Whether one step of a walk is blocked by this door of the crossing rule. Allocates nothing. (<paramref
        /// name="farthestOut"/> is kept for the callers' loop shape; the face test needs no state.)
        /// </summary>
        public static bool StepBlockedBy(GameDoorBase door, Vector3 a, Vector3 b, ref float farthestOut) =>
            StepBlockedBy(door.DoorId, new Vector3(door.X, door.Y, door.Z), door.Heading, KeepCentreOf(door), a, b, ref farthestOut);

        public static bool StepBlockedBy(int doorId, Vector3 door, ushort heading, Vector2? keepCentre, Vector3 a, Vector3 b,
            ref float farthestOut)
        {
            if (TakesFaceTest(doorId) && keepCentre is Vector2 centre)
                return FaceStep(a, b, door, centre);
            return SegmentCrossesDoor(a, b, door, heading);
        }

        /// <summary>Whether a whole walk is blocked by the door (<see cref="StepBlockedBy(int, Vector3, ushort, Vector2?, Vector3,
        /// Vector3, ref float)"/> over its steps).</summary>
        public static bool WalkBlockedBy(int doorId, Vector3 door, ushort heading, Vector2? keepCentre, IReadOnlyList<Vector3> walk)
        {
            float unused = 0;
            for (int i = 0; i + 1 < walk.Count; i++)
                if (StepBlockedBy(doorId, door, heading, keepCentre, walk[i], walk[i + 1], ref unused))
                    return true;
            return false;
        }

        /// <summary>
        /// Caledon's face test for one step: blocked when the step starts outside the face and ends inside it (each point
        /// judged on its own floor's face, so a drop from the gate's outer apron to the floor under the gateway counts), or
        /// when it crosses its floor's face inward. Points more than <see cref="CrossingHeight"/> from the gate's height, or
        /// beyond the face's ends along the wall, are not judged. Allocates nothing.
        /// </summary>
        public static bool FaceStep(Vector3 a, Vector3 b, Vector3 door, Vector2 centre)
        {
            Vector2 d2 = new(door.X, door.Y), r = centre - d2;
            if (r.LengthSquared() < 1) return false;
            r = Vector2.Normalize(r);
            Vector2 t = new(r.Y, -r.X);
            Vector2 pa = new(Vector2.Dot(new Vector2(a.X, a.Y) - d2, t), Vector2.Dot(new Vector2(a.X, a.Y) - d2, r));
            Vector2 pb = new(Vector2.Dot(new Vector2(b.X, b.Y) - d2, t), Vector2.Dot(new Vector2(b.X, b.Y) - d2, r));
            if (FaceSide(pa, a.Z - door.Z) == 1 && FaceSide(pb, b.Z - door.Z) == -1)
                return true;
            return CrossesFaceInward(CaledonUpperFace, pa, pb, a.Z - door.Z, b.Z - door.Z, upper: true) ||
                   CrossesFaceInward(CaledonLowerFace, pa, pb, a.Z - door.Z, b.Z - door.Z, upper: false);
        }

        /// <summary>1 outside the face of the point's floor, -1 inside, 0 not judged (too high or low, or past the face's
        /// ends). Outside is below the face along s: an odd number of face segments above the point.</summary>
        public static int FaceSide(Vector2 p, float dz)
        {
            if (Math.Abs(dz) > CrossingHeight) return 0;
            Vector2[] face = dz > -LowFloorBelow ? CaledonUpperFace : CaledonLowerFace;
            if (p.X < face[0].X || p.X >= face[^1].X) return 0;
            int above = 0;
            for (int i = 0; i + 1 < face.Length; i++)
            {
                Vector2 p0 = face[i], p1 = face[i + 1];
                if (p0.X == p1.X || p.X < Math.Min(p0.X, p1.X) || p.X >= Math.Max(p0.X, p1.X)) continue;
                float s = p0.Y + (p1.Y - p0.Y) * (p.X - p0.X) / (p1.X - p0.X);
                if (s > p.Y) above++;
            }
            return above % 2 == 1 ? 1 : -1;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        /// <summary>Whether the step (in the gate's frame) crosses the face from its right (outside) to its left (inside) at a
        /// height on the face's floor.</summary>
        private static bool CrossesFaceInward(Vector2[] face, Vector2 pa, Vector2 pb, float dza, float dzb, bool upper)
        {
            Vector2 e = pb - pa;
            for (int i = 0; i + 1 < face.Length; i++)
            {
                Vector2 p0 = face[i], d = face[i + 1] - p0, w = pa - p0;
                float den = Cross(d, e);
                if (Math.Abs(den) < 1e-6f) continue;
                float u = Cross(w, e) / den, v = Cross(w, d) / den;
                if (u < 0 || u > 1 || v < 0 || v > 1) continue;
                float dz = dza + (dzb - dza) * v;
                if (Math.Abs(dz) > CrossingHeight || dz > -LowFloorBelow != upper) continue;
                if (Cross(d, w) < 0 && Cross(d, pb - p0) > 0) return true;
            }
            return false;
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
