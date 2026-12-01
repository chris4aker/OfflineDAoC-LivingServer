using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// Issue #924 step 1a, evidence only: do shut keep gates seal the keep on the published navmesh set? Read only: the
/// meshes are loaded into this process, door polygons are flagged here as the server does, and no file is written.
/// For every keep of the clean world (frontier and battlegrounds) from its Keep and Door rows:
/// <list type="bullet">
/// <item>registration: the Door polygons <c>LocalPathfindingMgr.RegisterDoor</c> finds for each door (it takes at most
/// 12 in a 64x64x128 box around the door's spot, and the doors register shut, in load order, as at start-up);</item>
/// <item>the seal: every door shut (as <c>UpdateDoorFlags</c> flags it) and a path with
/// <c>BlockingDoorAvoidanceFilters</c> from outside each outer gate and postern to the lord's floor and the inner guards'
/// floors, and from the far side of each inner gate to the lord's floor. A complete path is a leak, printed with where it
/// crosses into the keep;</item>
/// <item>the same with only the outer gates shut (inner gates open; posterns stay shut, as the server keeps them);</item>
/// <item>the open check: every door open, the same paths complete.</item>
/// </list>
/// One row per keep goes to the test log (TestContext.Progress, so the navmesh job's log shows it), the trx and, in
/// GitHub Actions, the job summary. The test asserts only what must hold whatever the evidence says: every frontier keep
/// is probed and its interior is reached from outside with the gates open. Leaks are evidence for step 2 (#924), not a
/// failure here.
/// Env: OFFLINE_DAOC_NAV_ROOT (a folder with navmesh/ and lib/Detour.dll), OFFLINE_DAOC_DB_PATH (or ../data beside it).
/// </summary>
[TestFixture, Explicit("Read-only installed keep gate seal probe (#924)"), NonParallelizable]
public class UT_KeepGateSeal924
{
    private const int MaxDoorPolys = 12; // LocalPathfindingMgr.RegisterDoor's MAX_DOOR_POLYS
    private const int MaxTargetsPerKeep = 12;
    private static readonly int[] FrontierRegions = [1, 100, 200];

    private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
    private sealed class Server : GameServer { protected override IObjectDatabase DataBaseImpl => Empty; }

    private sealed class ProbeDoor : GameDoorBase
    {
        public override int X { get; set; }
        public override int Y { get; set; }
        public override int Z { get; set; }
        public override ushort Heading { get; set; }
        public override Region CurrentRegion { get; set; }
        public override eDoorState State { get; set; } = eDoorState.Closed;
        public int Id;
        public bool Postern;
        public bool Outer;
        public float Distance;
        public int Reach;      // Door polygons RegisterDoor took (at most 12)
        public int BoxTotal;   // Door polygons in the same box, uncapped (up to 64)
        public bool Registered;
        public Vector3 At => new(X, Y, Z);
        public string Label => $"{Id % 100:00}{(Postern ? "p" : Outer ? "o" : "i")}";
    }

    private sealed record Start(ProbeDoor Door, Vector3 Floor);
    private sealed record Target(string Kind, Vector3 Floor);

    [Test]
    public void EveryKeepGateSealIsMeasured()
    {
        string root = Environment.GetEnvironmentVariable("OFFLINE_DAOC_NAV_ROOT");
        Assert.That(root, Is.Not.Null.And.Not.Empty, "set OFFLINE_DAOC_NAV_ROOT to a folder with navmesh/ and lib/");
        string previous = Environment.CurrentDirectory;
        var previousServer = GameServer.Instance;
        var previousNav = PathfindingProvider.Instance;
        GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
        var loaded = new List<Zone>();
        var allDoors = new List<ProbeDoor>();
        var rows = new List<string>();
        var failures = new List<string>();
        int frontierProbed = 0;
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
            PathfindingProvider.SetPathfindingMgr(nav);
            MethodInfo nearest = typeof(LocalPathfindingMgr).GetMethod("GetNearestPolys", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(nearest, Is.Not.Null, "LocalPathfindingMgr.GetNearestPolys (RegisterDoor's polygon search)");

            var zoneRegion = new Dictionary<int, int>();
            var zoneRows = new Dictionary<int, (string Name, int Region, int X, int Y, int W, int H)>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select ZoneID,Name,RegionID,OffsetX,OffsetY,Width,Height from Zones";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    zoneRows[r.GetInt32(0)] = (r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6));
                    zoneRegion[r.GetInt32(0)] = r.GetInt32(2);
                }
            }
            var keeps = new List<(int Id, string Name, int Region, Vector3 Center, int Realm)>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select KeepID,Name,Region,X,Y,Z,Realm from [Keep] order by Region,KeepID";
                using var r = q.ExecuteReader();
                while (r.Read()) keeps.Add((r.GetInt32(0), r.GetString(1), r.GetInt32(2), new(r.GetInt32(3), r.GetInt32(4), r.GetInt32(5)), r.GetInt32(6)));
            }
            var doorRows = new List<(int Id, Vector3 At, ushort Heading, bool Postern, int Region)>();
            using (var q = db.CreateCommand())
            {
                // Load order: the server registers doors as it reads them, each shut, and a polygon one door took (now
                // BlockingDoor) is not found by the next door's search.
                q.CommandText = "select InternalID,X,Y,Z,Heading,IsPostern from Door order by rowid";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    int id = r.GetInt32(0);
                    if (!zoneRegion.TryGetValue(id / 1000000, out int region)) continue;
                    doorRows.Add((id, new(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)), (ushort)r.GetInt32(4), r.GetInt32(5) != 0, region));
                }
            }
            var regions = new Dictionary<int, Region>();
            Region RegionOf(int id)
            {
                if (regions.TryGetValue(id, out Region region)) return region;
                region = (Region)RuntimeHelpers.GetUninitializedObject(typeof(Region));
                typeof(Region).GetField("m_regionData", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(region, new RegionData { Id = (ushort)id });
                var zones = new List<Zone>();
                typeof(Region).GetField("m_zones", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(region, zones);
                foreach (var (zid, z) in zoneRows.Where(kv => kv.Value.Region == id).Select(kv => (kv.Key, kv.Value)))
                    zones.Add(new Zone(region, (ushort)zid, z.Name, z.X * 8192, z.Y * 8192, z.W * 8192, z.H * 8192, (ushort)zid, false, 0, false, 0, 0, 0, 0, 0));
                return regions[id] = region;
            }
            void EnsureMesh(Zone zone)
            {
                if (zone == null || nav.HasNavmesh(zone)) return;
                LocalPathfindingMgr.LoadNavMesh(zone);
                if (nav.HasNavmesh(zone)) loaded.Add(zone);
            }

            // Every door near a keep, per keep (a door belongs to the nearest keep of its region within 2500).
            var keepDoors = keeps.ToDictionary(k => k.Id, _ => new List<(int Id, Vector3 At, ushort Heading, bool Postern)>());
            foreach (var d in doorRows)
            {
                var owner = keeps.Where(k => k.Region == d.Region && Math.Abs(k.Center.X - d.At.X) < 2500 && Math.Abs(k.Center.Y - d.At.Y) < 2500)
                    .OrderBy(k => Vector2.DistanceSquared(new(k.Center.X, k.Center.Y), new(d.At.X, d.At.Y))).ToList();
                if (owner.Count > 0) keepDoors[owner[0].Id].Add((d.Id, d.At, d.Heading, d.Postern));
            }

            // Registration, in load order, every door shut (keep doors start closed: GameKeepDoor.LoadFromDatabase).
            var doorsByKeep = keeps.ToDictionary(k => k.Id, _ => new List<ProbeDoor>());
            foreach (var d in doorRows)
            {
                var keep = keeps.FirstOrDefault(k => keepDoors[k.Id].Any(x => x.Id == d.Id));
                if (keep.Name == null) continue;
                Region region = RegionOf(keep.Region);
                Zone zone = region.GetZone((int)d.At.X, (int)d.At.Y);
                EnsureMesh(zone);
                var door = (ProbeDoor)RuntimeHelpers.GetUninitializedObject(typeof(ProbeDoor));
                door.CurrentRegion = region; door.Id = d.Id; door.X = (int)d.At.X; door.Y = (int)d.At.Y; door.Z = (int)d.At.Z;
                door.Heading = d.Heading; door.Postern = d.Postern; door.State = eDoorState.Closed;
                door.Distance = Vector2.Distance(new(d.At.X, d.At.Y), new(keep.Center.X, keep.Center.Y));
                if (zone != null && nav.HasNavmesh(zone))
                {
                    door.Reach = ((ulong[])nearest.Invoke(null, [zone, door.At, new[] { EDtPolyFlags.Door, (EDtPolyFlags)0 }, MaxDoorPolys])).Length;
                    door.BoxTotal = ((ulong[])nearest.Invoke(null, [zone, door.At, new[] { EDtPolyFlags.Door, (EDtPolyFlags)0 }, 64])).Length;
                    door.Registered = nav.RegisterDoor(door);
                }
                doorsByKeep[keep.Id].Add(door);
                allDoors.Add(door);
            }

            var nodes = new WrappedPathfindingNode[1024];
            foreach (var keep in keeps)
            {
                var doors = doorsByKeep[keep.Id];
                string name = $"{keep.Name} ({keep.Id})";
                bool frontier = FrontierRegions.Contains(keep.Region);
                bool portal = keep.Name.Contains("Portal", StringComparison.OrdinalIgnoreCase);
                if (doors.Count == 0)
                {
                    rows.Add(Row(keep.Region, name, "0", "-", "n/a", "n/a", "-", "no Door rows near the keep"));
                    if (frontier && !portal) failures.Add($"{name}: no Door rows");
                    continue;
                }
                Region region = RegionOf(keep.Region);
                Zone zone = region.GetZone((int)keep.Center.X, (int)keep.Center.Y);
                EnsureMesh(zone);
                if (zone == null || !nav.HasNavmesh(zone))
                {
                    rows.Add(Row(keep.Region, name, Describe(doors), Registration(doors), "n/a", "n/a", "-", $"no navmesh for zone {zone?.ID}"));
                    if (frontier && !portal) failures.Add($"{name}: no navmesh");
                    continue;
                }
                float ring = AutonomousKeepGateGoals.OuterGateRing(doors.Select(d => (d.Distance, !d.Postern)));
                foreach (var d in doors) d.Outer = !d.Postern && AutonomousKeepGateGoals.IsOuterGate(d.Distance, ring);
                float courtyard = AutonomousKeepGateGoals.CourtyardRadius(ring);

                var targets = Targets(db, nav, zone, keep.Region, keep.Center, courtyard);
                var outerStarts = doors.Where(d => d.Outer || d.Postern).Select(d => StartBeyond(nav, zone, d, keep.Center)).Where(s => s != null).ToList();
                var innerStarts = doors.Where(d => !d.Outer && !d.Postern).Select(d => StartBeyond(nav, zone, d, keep.Center)).Where(s => s != null).ToList();
                if (targets.Count == 0 || outerStarts.Count == 0)
                {
                    string why = targets.Count == 0 ? "no lord or inner guard floor" : "no floor outside any outer gate";
                    rows.Add(Row(keep.Region, name, Describe(doors), Registration(doors), "n/a", "n/a", "-", why));
                    if (frontier && !portal) failures.Add($"{name}: {why}");
                    if (frontier && !portal) frontierProbed++;
                    continue;
                }
                // Pairs: outside an outer gate or postern to every target; beyond an inner gate to the lord only.
                var pairs = new List<(Start From, Target To)>();
                foreach (var s in outerStarts) foreach (var t in targets) pairs.Add((s, t));
                foreach (var s in innerStarts) foreach (var t in targets.Where(t => t.Kind == "lord")) pairs.Add((s, t));

                // Open check: every door open.
                SetDoors(nav, doors, _ => false);
                var openPairs = pairs.Where(p => CompletePath(nav, zone, p.From.Floor, p.To.Floor, nav.DefaultFilters, nodes, out _)).ToList();
                int openOuter = openPairs.Count(p => p.From.Door.Outer || p.From.Door.Postern);

                // The seal, every door shut; then only the outer gates (and the always-shut posterns).
                SetDoors(nav, doors, _ => true);
                var allShutLeaks = Leaks(nav, zone, openPairs, doors, keep.Center, ring, nodes);
                SetDoors(nav, doors, d => d.Outer || d.Postern);
                var outerShutLeaks = Leaks(nav, zone, openPairs.Where(p => p.From.Door.Outer || p.From.Door.Postern).ToList(), doors, keep.Center, ring, nodes);
                SetDoors(nav, doors, _ => false);

                string crossing = allShutLeaks.Concat(outerShutLeaks).Distinct().FirstOrDefault() ?? "-";
                int extra = allShutLeaks.Concat(outerShutLeaks).Distinct().Count() - 1;
                if (extra > 0) crossing += $" (+{extra} more)";
                rows.Add(Row(keep.Region, name, Describe(doors), Registration(doors),
                    allShutLeaks.Count > 0 ? $"yes ({allShutLeaks.Count})" : "no",
                    outerShutLeaks.Count > 0 ? $"yes ({outerShutLeaks.Count})" : "no",
                    $"{openPairs.Count}/{pairs.Count}", crossing));
                foreach (string leak in allShutLeaks) TestContext.WriteLine($"  LEAK all-shut {name}: {leak}");
                foreach (string leak in outerShutLeaks) TestContext.WriteLine($"  LEAK outer-shut {name}: {leak}");
                if (frontier && !portal)
                {
                    frontierProbed++;
                    if (openOuter == 0) failures.Add($"{name}: no interior floor reached from outside with every gate open");
                }
            }

            Emit(rows);
            Assert.That(frontierProbed, Is.EqualTo(27), "the 27 frontier keeps (#924)");
            Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            // Back to the file's flags before the meshes go (nothing was written).
            foreach (var d in allDoors.Where(d => d.Registered)) { d.State = eDoorState.Open; PathfindingProvider.LocalPathfindingMgr.UpdateDoorFlags(d); }
            foreach (var zone in loaded) LocalPathfindingMgr.UnloadNavMesh(zone);
            Environment.CurrentDirectory = previous;
            GameServer.LoadTestDouble(previousServer);
            PathfindingProvider.SetPathfindingMgr(previousNav);
        }
    }

    /// <summary>Doors' states as the scenario asks; open doors are flagged first, so a polygon two doors share ends shut
    /// when either door is shut.</summary>
    private static void SetDoors(IPathfindingMgr nav, List<ProbeDoor> doors, Func<ProbeDoor, bool> shut)
    {
        foreach (var d in doors) d.State = shut(d) ? eDoorState.Closed : eDoorState.Open;
        foreach (var d in doors.Where(d => d.Registered && d.State == eDoorState.Open)) nav.UpdateDoorFlags(d);
        foreach (var d in doors.Where(d => d.Registered && d.State == eDoorState.Closed)) nav.UpdateDoorFlags(d);
    }

    /// <summary>The pairs that still complete: each a leak, with where its walk first enters the outer gate ring.</summary>
    private static List<string> Leaks(IPathfindingMgr nav, Zone zone, List<(Start From, Target To)> pairs, List<ProbeDoor> doors,
        Vector3 center, float ring, WrappedPathfindingNode[] nodes)
    {
        var leaks = new List<string>();
        foreach (var (origin, goal) in pairs)
        {
            if (!CompletePath(nav, zone, origin.Floor, goal.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var walk)) continue;
            leaks.Add($"from {origin.Door.Label} to {goal.Kind}: {Crossing(walk, doors, center, ring)}");
        }
        return leaks;
    }

    /// <summary>
    /// Where a walk crosses into the keep: its first point inside the outer gate ring less 50, the nearest door to it
    /// and whether it walks a polygon still flagged Door (a door polygon RegisterDoor did not take) or passes a shut door
    /// that has no polygons at all (unregistered).
    /// </summary>
    private static string Crossing(List<(Vector3 At, EDtPolyFlags Flags)> walk, List<ProbeDoor> doors, Vector3 center, float ring)
    {
        Vector2 c = new(center.X, center.Y);
        int index = walk.FindIndex(w => Vector2.Distance(new(w.At.X, w.At.Y), c) < ring - 50);
        var at = index >= 0 ? walk[index].At : walk[^1].At;
        var near = doors.OrderBy(d => Vector2.DistanceSquared(new(d.X, d.Y), new(at.X, at.Y))).First();
        float nearDist = Vector2.Distance(new(near.X, near.Y), new(at.X, at.Y));
        var points = walk.Select(w => w.At).ToList();
        var unregistered = doors.Where(d => !d.Registered && d.State == eDoorState.Closed && AutonomousRelicShrine.WalkPassesDoor(points, d.At)).Select(d => d.Label).ToList();
        bool doorPoly = walk.Any(w => (w.Flags & EDtPolyFlags.Door) != 0);
        string kind = unregistered.Count > 0 ? $"through unregistered door {string.Join("+", unregistered)}"
            : doorPoly ? "over an unflagged Door polygon (gate wider than its registered polygons)"
            : nearDist <= 300 ? "beside a gate, no door polygon (wall/gatehouse geometry)"
            : "around the gates (wall hole?)";
        return $"{(int)at.X},{(int)at.Y},{(int)at.Z} near door {near.Label} ({nearDist:0}) {kind}";
    }

    /// <summary>
    /// The walk from start to end with these filters reaches the end (within 48, as AutonomousZoneItinerary's corridor
    /// check counts it), following partial results up to 16 times; the walk's points and the polygon flags they carry.
    /// </summary>
    private static bool CompletePath(IPathfindingMgr nav, Zone zone, Vector3 start, Vector3 end, EDtPolyFlags[] filters,
        WrappedPathfindingNode[] nodes, out List<(Vector3 At, EDtPolyFlags Flags)> walk)
    {
        walk = new() { (start, 0) };
        var visited = new List<Vector3> { start };
        for (int segment = 0; segment < 16; segment++)
        {
            var result = nav.GetPathStraight(zone, start, end, filters, nodes);
            if (result.NodeCount < 1 || result.NodeCount > nodes.Length) return false;
            for (int i = 0; i < result.NodeCount; i++) walk.Add((nodes[i].Position, nodes[i].Flags));
            Vector3 last = nodes[result.NodeCount - 1].Position;
            if (Vector3.DistanceSquared(last, end) <= 48 * 48)
            {
                if (result.Status == PathfindingStatus.PathFound) return true;
                if (result.Status != PathfindingStatus.PartialPathFound) return false;
                if (Vector2.DistanceSquared(new(last.X, last.Y), new(end.X, end.Y)) <= 8 * 8) return true;
                Vector3? moved = nav.GetMoveAlongSurface(zone, last, end, filters);
                return moved == null || Vector2.DistanceSquared(new(moved.Value.X, moved.Value.Y), new(end.X, end.Y)) <= 8 * 8;
            }
            if (result.Status != PathfindingStatus.PartialPathFound) return false;
            if (visited.Any(v => Vector3.DistanceSquared(v, last) < 1)) return false;
            visited.Add(last);
            start = last;
        }
        return false;
    }

    /// <summary>
    /// A floor on the far side of the door from the keep's centre: along the door's heading (either way), 250-900 out,
    /// farther from the centre than the door by 100, within 300 in height, not on a shut door polygon.
    /// </summary>
    private static Start StartBeyond(IPathfindingMgr nav, Zone zone, ProbeDoor door, Vector3 center)
    {
        double angle = door.Heading * (2 * Math.PI / 4096.0);
        var axis = new Vector2((float)-Math.Sin(angle), (float)Math.Cos(angle));
        var away = new Vector2(door.X - center.X, door.Y - center.Y);
        if (Vector2.Dot(axis, away) < 0) axis = -axis;
        foreach (float distance in new[] { 250f, 400f, 600f, 900f })
        foreach (var direction in new[] { axis, away.LengthSquared() > 1 ? Vector2.Normalize(away) : axis })
        {
            var raw = new Vector3(door.X + direction.X * distance, door.Y + direction.Y * distance, door.Z);
            Vector3? floor = nav.GetClosestPoint(zone, raw, 96, 96, 512, nav.BlockingDoorAvoidanceFilters);
            if (!floor.HasValue || Math.Abs(floor.Value.Z - door.Z) > 300) continue;
            if (Vector2.Distance(new(floor.Value.X, floor.Value.Y), new(center.X, center.Y)) < door.Distance + 100) continue;
            return new Start(door, floor.Value);
        }
        return null;
    }

    /// <summary>The lord's floor and the inner guards' floors (keep guards in the courtyard, not archers), deduplicated.</summary>
    private static List<Target> Targets(SQLiteConnection db, IPathfindingMgr nav, Zone zone, int region, Vector3 center, float courtyard)
    {
        var lords = new List<Target>();
        var guards = new List<Target>();
        using var q = db.CreateCommand();
        q.CommandText = "select X,Y,Z,ClassType from Mob where Region=@r and abs(X-@x)<2500 and abs(Y-@y)<2500 and ClassType like 'DOL.GS.Keeps.Guard%' order by rowid";
        q.Parameters.AddWithValue("@r", region); q.Parameters.AddWithValue("@x", center.X); q.Parameters.AddWithValue("@y", center.Y);
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            var p = new Vector3(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
            string type = r.GetString(3);
            bool lord = type.EndsWith("GuardLord", StringComparison.Ordinal);
            if (!lord && (type.Contains("Archer", StringComparison.Ordinal) || type.EndsWith("GuardMerchant", StringComparison.Ordinal))) continue;
            if (!lord && Vector2.Distance(new(p.X, p.Y), new(center.X, center.Y)) > courtyard) continue;
            if (p.X < zone.XOffset || p.X >= zone.XOffset + zone.Width || p.Y < zone.YOffset || p.Y >= zone.YOffset + zone.Height) continue;
            Vector3? floor = nav.GetClosestPoint(zone, p, 64, 64, 64, nav.DefaultFilters) ?? nav.GetClosestPoint(zone, p, 128, 128, 256, nav.DefaultFilters);
            if (!floor.HasValue) continue;
            var list = lord ? lords : guards;
            if (list.Any(t => Vector2.Distance(new(t.Floor.X, t.Floor.Y), new(floor.Value.X, floor.Value.Y)) < 150 && Math.Abs(t.Floor.Z - floor.Value.Z) < 100)) continue;
            list.Add(new Target(lord ? "lord" : $"guard@{(int)floor.Value.X},{(int)floor.Value.Y},{(int)floor.Value.Z}", floor.Value));
        }
        return lords.Concat(guards).Take(MaxTargetsPerKeep).ToList();
    }

    private static string Describe(List<ProbeDoor> doors) =>
        $"{doors.Count} ({doors.Count(d => d.Outer)} outer, {doors.Count(d => !d.Outer && !d.Postern)} inner, {doors.Count(d => d.Postern)} postern)";

    /// <summary>"registered/doors" and each door's share of the 12 (label:taken/12, + when the box holds more).</summary>
    private static string Registration(List<ProbeDoor> doors) =>
        $"{doors.Count(d => d.Registered)}/{doors.Count} [" + string.Join(" ", doors.OrderBy(d => d.Id).Select(d =>
            $"{d.Label}:{d.Reach}/{MaxDoorPolys}{(d.BoxTotal > d.Reach ? $"+{d.BoxTotal - d.Reach}" : "")}{(d.Registered ? "" : "!")}")) + "]";

    private static string Row(int region, string keep, string doors, string registered, string allShut, string outerShut, string open, string crossingText) =>
        $"| {region} | {keep} | {doors} | {registered} | {LeakOf(allShut, outerShut)} | {allShut} | {outerShut} | {open} | {crossingText} |";

    private static string LeakOf(string allShut, string outerShut) =>
        allShut.StartsWith("yes") || outerShut.StartsWith("yes") ? "yes" : allShut == "n/a" ? "n/a" : "no";

    private static void Emit(List<string> rows)
    {
        var table = new StringBuilder();
        table.AppendLine("### #924 keep gate seal probe (UT_KeepGateSeal924)");
        table.AppendLine();
        table.AppendLine("Door labels: NN = door index, o outer gate, i inner gate, p postern; taken/12 = Door polygons RegisterDoor took " +
                         "(+n more in its box), ! = unregistered. all-shut / outer-shut: leaking paths (outer-shut keeps posterns shut, as the server does). " +
                         "open: paths complete with every door open / paths tried.");
        table.AppendLine();
        table.AppendLine("| region | keep | doors | registered | leak | all-shut | outer-shut | open | where |");
        table.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (string row in rows) table.AppendLine(row);
        string text = table.ToString();
        foreach (string line in text.Split('\n')) TestContext.Progress.WriteLine("KEEPGATE924 " + line.TrimEnd('\r'));
        TestContext.WriteLine(text);
        string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary))
            try { File.AppendAllText(summary, text + Environment.NewLine); }
            catch (IOException) { }
        string output = Environment.GetEnvironmentVariable("OFFLINE_DAOC_PROOF_OUT");
        if (!string.IsNullOrEmpty(output))
            try { File.WriteAllText(Path.ChangeExtension(output, null) + "-keepgate924.md", text); }
            catch (IOException) { }
    }
}
