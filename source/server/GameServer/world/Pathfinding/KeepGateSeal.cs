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
            return !IsListedOff(ServerProperties.Properties.KEEP_GATE_SEAL_OFF, keepDoor.Component?.Keep?.KeepID, door.DoorId);
        }

        /// <summary>Whether <paramref name="offList"/> (KeepIDs or door ids, separated by commas, semicolons or spaces) names
        /// the keep or the door.</summary>
        public static bool IsListedOff(string offList, int? keepId, int doorId)
        {
            if (string.IsNullOrWhiteSpace(offList)) return false;
            foreach (string token in offList.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(token, out int id)) continue;
                if (id == doorId || keepId.HasValue && id == keepId.Value) return true;
            }
            return false;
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
            if (walk == null || walk.Count < 2) return false;
            Vector2 wall = WallAxis(heading), through = ThroughAxis(heading), at = new(door.X, door.Y);
            for (int i = 0; i + 1 < walk.Count; i++)
            {
                Vector3 a = walk[i], b = walk[i + 1];
                float sa = Vector2.Dot(new Vector2(a.X, a.Y) - at, through), sb = Vector2.Dot(new Vector2(b.X, b.Y) - at, through);
                if (sa == 0 && sb == 0 || sa > 0 && sb > 0 || sa < 0 && sb < 0) continue;
                float t = sa == sb ? 0 : sa / (sa - sb);
                Vector3 c = a + (b - a) * t;
                if (Math.Abs(Vector2.Dot(new Vector2(c.X, c.Y) - at, wall)) <= halfWidth && Math.Abs(c.Z - door.Z) <= height)
                    return true;
            }
            return false;
        }

        /// <summary>The first shut door of <paramref name="doors"/> the walk crosses, or null.</summary>
        public static GameDoorBase CrossedShutDoor(IReadOnlyList<Vector3> walk, IEnumerable<GameDoorBase> doors)
        {
            foreach (GameDoorBase door in doors)
                if (door.State == eDoorState.Closed && WalkCrossesDoor(walk, new Vector3(door.X, door.Y, door.Z), door.Heading))
                    return door;
            return null;
        }

        /// <summary>The doors the navmesh does not know in this region that the seal covers, open or shut (the state is read
        /// when the walk is checked).</summary>
        public static List<GameDoorBase> UnregisteredDoors(ushort regionId)
        {
            if (!ServerProperties.Properties.KEEP_GATE_SEAL) return [];
            var doors = new List<GameDoorBase>();
            foreach (GameDoorBase door in DoorMgr.UnregisteredInNavmesh)
                if (door.CurrentRegionID == regionId && !door.CanBeOpenedViaInteraction && Seals(door))
                    doors.Add(door);
            return doors;
        }
    }
}
