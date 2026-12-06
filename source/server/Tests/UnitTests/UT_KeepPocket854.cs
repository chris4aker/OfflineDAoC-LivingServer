using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// Issue #854, the door-registration question: were Albion's own-keep RVR_KEEP_ROUTE_FAILED rows of rc.3 (build
/// 1226c04e6f56) caused by the two doors with no navmesh polygons beside them, 14078403 (Caer Erasleigh postern 03p) and
/// 14078603 (Caer Sursbrooke keep door 03i)? Read only, on the published navmesh set and its clean world:
/// <list type="bullet">
/// <item>each pinned rc.3 origin stands on a mesh pocket: a floor with no complete corridor
/// (<c>AutonomousZoneItinerary.HasCompleteCorridor</c>, the planner's check) to the outside of its keep's outer gate, while
/// the floor straight above it (within <see cref="AboveReach"/>) has one. No door is registered here, so every Door
/// polygon stays walkable: the most open state the mesh can be in, every gate open;</item>
/// <item>the two doors take no Door polygon at start-up: the ones in <c>LocalPathfindingMgr.RegisterDoor</c>'s box are
/// already held by the twin door beside each (Erasleigh 04p, Sursbrooke 04p) that loads first, so registering them would
/// flag nothing new (registration only switches existing Door polygons between Door and BlockingDoor; it never joins
/// mesh);</item>
/// <item>no door of the keep is within the door-use window of the pocket floor (<c>GameKeepDoor.TryTraverse</c>: 192;
/// <c>AutonomousRvrTravel.TraverseFriendlyDoor</c> and <c>Pathfinder.TryUsePathDoor</c>: 160 in height), so a bot there
/// has no way off;</item>
/// <item>a survey, report only: per frontier keep, the floors inside its walls with no corridor out and a connected floor
/// within <see cref="AboveReach"/> above. One row per keep in the log; its counts are evidence, not asserted.</item>
/// </list>
/// Env: OFFLINE_DAOC_NAV_ROOT (a folder with navmesh/ and lib/Detour.dll), OFFLINE_DAOC_DB_PATH (or ../data beside it).
/// </summary>
[TestFixture, Explicit("Read-only installed keep pocket probe (#854)"), NonParallelizable]
public class UT_KeepPocket854
{
    /// <summary>How far above a pocket floor the connected floor may lie (the rc.3 pockets: 192).</summary>
    public const float AboveReach = 260;
    /// <summary>GameKeepDoor.TryTraverse: WorldMgr.INTERACT_DISTANCE.</summary>
    private const float TraverseReach = WorldMgr.INTERACT_DISTANCE;
    /// <summary>AutonomousRvrTravel.TraverseFriendlyDoor and Pathfinder.TryUsePathDoor: the door within 160 in height.</summary>
    private const float TraverseHeight = 160;
    private const int RegisterDoorPolys = 12; // LocalPathfindingMgr.RegisterDoor's MAX_DOOR_POLYS
    private static readonly int[] FrontierRegions = [1, 100, 200];

    /// <summary>The rc.3 origins (64-unit cells of the #854 from=/target= comment, plus 32 to the cell's middle).</summary>
    private static readonly (int Keep, string Name, Vector3 At, int Door, int Rows)[] Pinned =
    [
        (52, "Caer Erasleigh courtyard cell 621120,370560 z 6112 (61 rows, 8 bots, to Benowyc)", new(621152, 370592, 6128), 14078403, 61),
        (54, "Caer Sursbrooke cell 581952,364800 z 5824 (21 rows, to Hurbury)", new(581984, 364832, 5840), 14078603, 21),
        (54, "Caer Sursbrooke cell 581824,365056 z 5824 (20 rows, to Hurbury)", new(581856, 365088, 5840), 14078603, 20),
    ];

    private sealed record KeepRow(int Id, string Name, int Region, Vector3 Center);
    private sealed record DoorRow(int Id, Vector3 At, ushort Heading, bool Postern, int Region, long Order);
    private sealed record ZoneRow(int Id, string Name, int Region, int X, int Y, int W, int H);

    [Test]
    public void KeepRouteFailuresBesideTheUnregisteredDoorsStartOnMeshPockets()
    {
        string root = Environment.GetEnvironmentVariable("OFFLINE_DAOC_NAV_ROOT");
        Assert.That(root, Is.Not.Null.And.Not.Empty, "set OFFLINE_DAOC_NAV_ROOT to a folder with navmesh/ and lib/");
        string previous = Environment.CurrentDirectory;
        var loaded = new List<Zone>();
        var failures = new List<string>();
        var rows = new List<string>();
        try
        {
            InstalledDetour.Use(root);
            Environment.CurrentDirectory = root;
            string databasePath = Environment.GetEnvironmentVariable("OFFLINE_DAOC_DB_PATH");
            if (string.IsNullOrEmpty(databasePath))
                databasePath = Path.GetFullPath(Path.Combine(root, "..", "data", "opendaoc.sqlite3.db"));
            using var db = new SQLiteConnection($"Data Source={databasePath};Read Only=True;Pooling=False;");
            db.Open();
            var nav = PathfindingProvider.LocalPathfindingMgr;
            MethodInfo nearest = typeof(LocalPathfindingMgr).GetMethod("GetNearestPolys", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(nearest, Is.Not.Null, "LocalPathfindingMgr.GetNearestPolys (RegisterDoor's polygon search)");

            var zoneRows = new List<ZoneRow>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select ZoneID,Name,RegionID,OffsetX,OffsetY,Width,Height from Zones";
                using var r = q.ExecuteReader();
                while (r.Read())
                    zoneRows.Add(new(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3) * 8192, r.GetInt32(4) * 8192,
                        r.GetInt32(5) * 8192, r.GetInt32(6) * 8192));
            }
            var zones = new Dictionary<int, Zone>();
            Zone ZoneAt(int region, Vector3 p)
            {
                var row = zoneRows.FirstOrDefault(z => z.Region == region && p.X >= z.X && p.X < z.X + z.W && p.Y >= z.Y && p.Y < z.Y + z.H);
                if (row == null) return null;
                if (!zones.TryGetValue(row.Id, out Zone zone))
                {
                    zone = new Zone(null, (ushort)row.Id, row.Name, row.X, row.Y, row.W, row.H, (ushort)row.Id, false, 0, false, 0, 0, 0, 0, 0);
                    zones[row.Id] = zone;
                    LocalPathfindingMgr.LoadNavMesh(zone);
                    if (nav.HasNavmesh(zone)) loaded.Add(zone);
                }
                return nav.HasNavmesh(zone) ? zone : null;
            }

            var keeps = new List<KeepRow>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select KeepID,Name,Region,X,Y,Z from [Keep] where Region in (1,100,200) and Name not like '%Portal%' order by Region,KeepID";
                using var r = q.ExecuteReader();
                while (r.Read()) keeps.Add(new(r.GetInt32(0), r.GetString(1), r.GetInt32(2), new(r.GetInt32(3), r.GetInt32(4), r.GetInt32(5))));
            }
            var doorRows = new List<DoorRow>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select InternalID,X,Y,Z,Heading,IsPostern,rowid from Door order by rowid";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    int id = r.GetInt32(0);
                    var zone = zoneRows.FirstOrDefault(z => z.Id == id / 1000000);
                    if (zone == null) continue;
                    doorRows.Add(new(id, new(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)), (ushort)r.GetInt32(4), r.GetInt32(5) != 0, zone.Region, r.GetInt64(6)));
                }
            }
            // A door belongs to the nearest keep of its region within 2500 (as UT_KeepGateSeal924).
            var doorsOf = keeps.ToDictionary(k => k.Id, _ => new List<DoorRow>());
            foreach (var d in doorRows)
            {
                var owner = keeps.Where(k => k.Region == d.Region && Math.Abs(k.Center.X - d.At.X) < 2500 && Math.Abs(k.Center.Y - d.At.Y) < 2500)
                    .OrderBy(k => Vector2.DistanceSquared(new(k.Center.X, k.Center.Y), new(d.At.X, d.At.Y))).FirstOrDefault();
                if (owner != null) doorsOf[owner.Id].Add(d);
            }

            // The outer gate: the keep's door farthest from its centre that is not a postern. Its outside anchor: the floor
            // 300 beyond it on the side away from the keep.
            bool TryOutside(KeepRow keep, out Zone zone, out Vector3 anchor, out DoorRow gate, out float ring)
            {
                zone = null; anchor = default; ring = 0;
                gate = doorsOf[keep.Id].Where(d => !d.Postern)
                    .OrderByDescending(d => Vector2.Distance(new(d.At.X, d.At.Y), new(keep.Center.X, keep.Center.Y))).FirstOrDefault();
                if (gate == null) return false;
                ring = Vector2.Distance(new(gate.At.X, gate.At.Y), new(keep.Center.X, keep.Center.Y));
                double angle = gate.Heading * (2 * Math.PI / 4096);
                var a = new Vector3((float)(gate.At.X - Math.Sin(angle) * 300), (float)(gate.At.Y + Math.Cos(angle) * 300), gate.At.Z);
                var b = new Vector3((float)(gate.At.X + Math.Sin(angle) * 300), (float)(gate.At.Y - Math.Cos(angle) * 300), gate.At.Z);
                var c = new Vector2(keep.Center.X, keep.Center.Y);
                var raw = Vector2.Distance(new(a.X, a.Y), c) > Vector2.Distance(new(b.X, b.Y), c) ? a : b;
                zone = ZoneAt(keep.Region, raw);
                if (zone == null) return false;
                Vector3? floor = nav.GetClosestPoint(zone, raw, 96, 96, 512, nav.DefaultFilters);
                if (floor == null) return false;
                anchor = floor.Value;
                return true;
            }

            // Every floor under a spot between two heights (24 apart or more).
            List<Vector3> Floors(Zone zone, float x, float y, float zLow, float zHigh)
            {
                var found = new List<Vector3>();
                for (float z = zLow; z <= zHigh; z += 64)
                {
                    Vector3? f = nav.GetClosestPoint(zone, new(x, y, z), 16, 16, 40, nav.DefaultFilters);
                    if (f == null || Vector2.Distance(new(f.Value.X, f.Value.Y), new(x, y)) > 24) continue;
                    if (found.All(o => Math.Abs(o.Z - f.Value.Z) >= 24)) found.Add(f.Value);
                }
                return found;
            }

            // 1. The pinned rc.3 origins.
            foreach (var pin in Pinned)
            {
                var keep = keeps.Single(k => k.Id == pin.Keep);
                Assert.That(TryOutside(keep, out Zone zone, out Vector3 anchor, out DoorRow gate, out _), Is.True, $"{keep.Name}: outer gate anchor");
                Assert.That(ZoneAt(keep.Region, pin.At), Is.SameAs(zone), $"{pin.Name}: the origin and the gate anchor share a zone");
                Vector3? floor = nav.GetClosestPoint(zone, pin.At, 64, 64, 64, nav.DefaultFilters);
                Assert.That(floor, Is.Not.Null, $"{pin.Name}: a floor at the origin");
                bool pocketOut = AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, floor.Value, anchor);
                var above = Floors(zone, floor.Value.X, floor.Value.Y, floor.Value.Z + 24, floor.Value.Z + AboveReach)
                    .Where(f => AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, f, anchor)).ToList();
                // Registration as at start-up: the doors register in load order (Door rowid), each shut, and a polygon an
                // earlier door took (then BlockingDoor) is not found by a later door's search.
                ulong[] Box(DoorRow d) => (ulong[])nearest.Invoke(null, [zone, d.At, new[] { EDtPolyFlags.Door, (EDtPolyFlags)0 }, 64]);
                var taken = new Dictionary<ulong, int>();
                foreach (var d in doorsOf[keep.Id].OrderBy(d => d.Order))
                    foreach (ulong poly in Box(d).Where(p => !taken.ContainsKey(p)).Take(RegisterDoorPolys))
                        taken[poly] = d.Id;
                var pinDoor = doorsOf[keep.Id].Single(d => d.Id == pin.Door);
                var inBox = Box(pinDoor);
                int ownTake = inBox.Count(p => taken.TryGetValue(p, out int holder) && holder == pin.Door);
                var holders = inBox.Where(taken.ContainsKey).Select(p => taken[p]).Where(h => h != pin.Door).Distinct().ToList();
                int free = inBox.Count(p => !taken.ContainsKey(p));
                var usable = doorsOf[keep.Id].Where(d => Vector3.Distance(d.At, floor.Value) <= TraverseReach &&
                    Math.Abs(d.At.Z - floor.Value.Z) <= TraverseHeight).Select(d => d.Id).ToList();
                var nearestDoor = doorsOf[keep.Id].OrderBy(d => Vector3.Distance(d.At, floor.Value)).First();
                string row = $"PIN {pin.Name}: floor {floor.Value.X:0},{floor.Value.Y:0},{floor.Value.Z:0.0}; corridor out {(pocketOut ? "yes" : "no")}; " +
                    $"connected floor above {(above.Count > 0 ? $"{above[0].Z:0.0} (+{above[0].Z - floor.Value.Z:0})" : "none")}; " +
                    $"door {pin.Door}: Door polygons in RegisterDoor's box {inBox.Length}, its own at start-up {ownTake}, held by earlier doors " +
                    $"{(holders.Count > 0 ? string.Join(",", holders) : "none")}, free {free}; " +
                    $"nearest door {nearestDoor.Id} ({Vector2.Distance(new(nearestDoor.At.X, nearestDoor.At.Y), new(floor.Value.X, floor.Value.Y)):0} flat, " +
                    $"dz {nearestDoor.At.Z - floor.Value.Z:0}); usable doors {usable.Count}";
                rows.Add(row);
                if (pocketOut) failures.Add($"{pin.Name}: the floor has a corridor out of the keep (not a pocket)");
                if (above.Count == 0) failures.Add($"{pin.Name}: no connected floor within {AboveReach} above");
                // Registering this door would flag nothing new: its box's Door polygons, if any, are already held (and flagged
                // with their state) by a door that registered before it.
                if (ownTake != 0 || free != 0) failures.Add($"{pin.Name}: door {pin.Door} takes {ownTake} Door polygons at start-up, {free} free");
                // ...and the doorway is registered: its Door polygons exist and a door that loaded first holds them.
                if (inBox.Length == 0 || holders.Count == 0) failures.Add($"{pin.Name}: door {pin.Door}'s doorway has no Door polygon held by an earlier door");
                if (usable.Count != 0) failures.Add($"{pin.Name}: doors {string.Join(",", usable)} are within the door-use window");
            }

            // 2. The survey, report only.
            int surveyed = 0, withPockets = 0;
            foreach (var keep in keeps.Where(k => FrontierRegions.Contains(k.Region)))
            {
                if (!TryOutside(keep, out Zone zone, out Vector3 anchor, out DoorRow gate, out float ring))
                {
                    rows.Add($"SURVEY {keep.Name} ({keep.Id}): no outer gate anchor, not surveyed");
                    continue;
                }
                surveyed++;
                int cells = 0, pocketCells = 0;
                var samples = new List<string>();
                float inside = ring - 60, step = 128;
                for (float dx = -inside; dx <= inside; dx += step)
                for (float dy = -inside; dy <= inside; dy += step)
                {
                    if (dx * dx + dy * dy > inside * inside) continue;
                    float x = keep.Center.X + dx, y = keep.Center.Y + dy;
                    if (ZoneAt(keep.Region, new(x, y, 0)) != zone) continue;
                    var floors = Floors(zone, x, y, keep.Center.Z - 600, keep.Center.Z + 1400).OrderBy(f => f.Z).ToList();
                    if (floors.Count < 2) { cells++; continue; }
                    cells++;
                    var reach = floors.Select(f => AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, f, anchor)).ToList();
                    for (int i = 0; i < floors.Count; i++)
                    {
                        if (reach[i]) continue;
                        bool connectedAbove = false;
                        for (int j = 0; j < floors.Count; j++)
                            if (reach[j] && floors[j].Z > floors[i].Z && floors[j].Z - floors[i].Z <= AboveReach) connectedAbove = true;
                        if (!connectedAbove) continue;
                        pocketCells++;
                        if (samples.Count < 3) samples.Add($"{floors[i].X:0},{floors[i].Y:0},{floors[i].Z:0}");
                    }
                }
                if (pocketCells > 0) withPockets++;
                rows.Add($"SURVEY {keep.Name} ({keep.Id}, region {keep.Region}): {cells} cells inside the walls, {pocketCells} pocket floors" +
                         (samples.Count > 0 ? $" (e.g. {string.Join("; ", samples)})" : ""));
            }
            rows.Add($"SURVEY: {surveyed} frontier keeps surveyed, {withPockets} with a pocket floor under a connected floor");
            foreach (string row in rows) { TestContext.Progress.WriteLine(row); TestContext.WriteLine(row); }
            string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
            if (!string.IsNullOrEmpty(summary))
                File.AppendAllLines(summary, new[] { "### UT_KeepPocket854 (#854)", "```" }.Concat(rows).Append("```"));
            Assert.That(surveyed, Is.GreaterThanOrEqualTo(24), "the frontier keeps are surveyed");
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }
        finally
        {
            foreach (var zone in loaded) LocalPathfindingMgr.UnloadNavMesh(zone);
            Environment.CurrentDirectory = previous;
        }
    }
    /// <summary>
    /// Q 854-D1 = A (owner, 2026-12-02): a gamebot stranded on the Caer Erasleigh pocket (the first pinned rc.3 origin)
    /// is not moved after one failure; after two, <c>AutonomousKeepPocketEscape.TryEscape</c> (the runtime step, with the
    /// keep's outside point from <c>TryOutsidePoint</c> as at runtime) lands it on the connected floor straight above,
    /// within 260, and from there it has a complete corridor out of the keep.
    /// </summary>
    [Test]
    public void StrandedBotAtTheErasleighPocketLandsOnTheConnectedFloorAndRoutesOut()
    {
        string root = Environment.GetEnvironmentVariable("OFFLINE_DAOC_NAV_ROOT");
        Assert.That(root, Is.Not.Null.And.Not.Empty, "set OFFLINE_DAOC_NAV_ROOT to a folder with navmesh/ and lib/");
        string previous = Environment.CurrentDirectory;
        Zone zone = null;
        try
        {
            InstalledDetour.Use(root);
            Environment.CurrentDirectory = root;
            string databasePath = Environment.GetEnvironmentVariable("OFFLINE_DAOC_DB_PATH");
            if (string.IsNullOrEmpty(databasePath))
                databasePath = Path.GetFullPath(Path.Combine(root, "..", "data", "opendaoc.sqlite3.db"));
            using var db = new SQLiteConnection($"Data Source={databasePath};Read Only=True;Pooling=False;");
            db.Open();
            var nav = PathfindingProvider.LocalPathfindingMgr;
            var pin = Pinned[0];
            Vector3 center;
            int region;
            using (var q = db.CreateCommand())
            {
                q.CommandText = $"select Region,X,Y,Z from [Keep] where KeepID={pin.Keep}";
                using var r = q.ExecuteReader();
                Assert.That(r.Read(), Is.True, "Caer Erasleigh's keep row");
                region = r.GetInt32(0);
                center = new(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
            }
            ZoneRow zoneRow = null;
            var zoneRegion = new Dictionary<int, int>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select ZoneID,Name,RegionID,OffsetX,OffsetY,Width,Height from Zones";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    var z = new ZoneRow(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3) * 8192, r.GetInt32(4) * 8192,
                        r.GetInt32(5) * 8192, r.GetInt32(6) * 8192);
                    zoneRegion[z.Id] = z.Region;
                    if (z.Region == region && pin.At.X >= z.X && pin.At.X < z.X + z.W && pin.At.Y >= z.Y && pin.At.Y < z.Y + z.H)
                        zoneRow = z;
                }
            }
            Assert.That(zoneRow, Is.Not.Null, "the pocket's zone");
            var doors = new List<(Vector3 At, ushort Heading, bool Postern)>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select InternalID,X,Y,Z,Heading,IsPostern from Door";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    if (!zoneRegion.TryGetValue(r.GetInt32(0) / 1000000, out int doorRegion) || doorRegion != region) continue;
                    var at = new Vector3(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
                    if (Math.Abs(at.X - center.X) < 2500 && Math.Abs(at.Y - center.Y) < 2500)
                        doors.Add((at, (ushort)r.GetInt32(4), r.GetInt32(5) != 0));
                }
            }
            zone = new Zone(null, (ushort)zoneRow.Id, zoneRow.Name, zoneRow.X, zoneRow.Y, zoneRow.W, zoneRow.H, (ushort)zoneRow.Id,
                false, 0, false, 0, 0, 0, 0, 0);
            LocalPathfindingMgr.LoadNavMesh(zone);
            Assert.That(nav.HasNavmesh(zone), Is.True, "the pocket's zone has a navmesh");

            Assert.That(AutonomousKeepPocketEscape.TryOutsidePoint(center, doors, out Vector3 outsideRaw, out float ring), Is.True,
                "Caer Erasleigh's outer gate");
            Assert.That(AutonomousKeepPocketEscape.InsideWalls(center, ring, pin.At), Is.True, "the pocket lies inside the walls");
            Vector3? outside = nav.GetClosestPoint(zone, outsideRaw, 96, 96, 512, nav.DefaultFilters);
            Assert.That(outside, Is.Not.Null, "a floor outside the outer gate");
            Vector3? pocket = nav.GetClosestPoint(zone, pin.At, 64, 64, 64, nav.DefaultFilters);
            Assert.That(pocket, Is.Not.Null, "the pocket floor");
            Assert.That(AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, pocket.Value, outside.Value), Is.False,
                "the stranded bot has no way out from the pocket");

            Assert.That(AutonomousKeepPocketEscape.TryEscape(nav, zone, pin.At, outside.Value, 1, out _), Is.False,
                "one failure: not moved yet");
            Assert.That(AutonomousKeepPocketEscape.TryEscape(nav, zone, pin.At, outside.Value,
                AutonomousKeepPocketEscape.FailuresBeforeEscape, out Vector3 landed), Is.True, "two failures: moved up");
            string row = $"ESCAPE {pin.Name}: pocket {pocket.Value.X:0},{pocket.Value.Y:0},{pocket.Value.Z:0.0} -> " +
                         $"{landed.X:0},{landed.Y:0},{landed.Z:0.0} (+{landed.Z - pocket.Value.Z:0}); ring {ring:0}";
            TestContext.Progress.WriteLine(row);
            TestContext.WriteLine(row);
            Assert.That(landed.Z - pocket.Value.Z, Is.GreaterThan(AutonomousKeepPocketEscape.MinimumRise)
                .And.LessThanOrEqualTo(AutonomousKeepPocketEscape.AboveReach), "straight up, within 260");
            Assert.That(Vector2.Distance(new(landed.X, landed.Y), new(pocket.Value.X, pocket.Value.Y)),
                Is.LessThanOrEqualTo(AutonomousKeepPocketEscape.FlatReach), "at the same spot");
            Assert.That(AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, landed, outside.Value), Is.True,
                "from the landing floor the bot routes out of the keep");
        }
        finally
        {
            if (zone != null) LocalPathfindingMgr.UnloadNavMesh(zone);
            Environment.CurrentDirectory = previous;
        }
    }
}
