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
        public int Added;      // Door polygons the seal added across the gate (#924 step 2)
        public Vector3 At => new(X, Y, Z);
        public Vector2 KeepCentre;
        public string Label => $"{Id % 100:00}{(Postern ? "p" : Outer ? "o" : "i")}";
    }

    /// <summary>Where a probed walk starts: beyond a door (Door set), or an outside anchor (Door null).</summary>
    private sealed record Start(ProbeDoor Door, Vector3 Floor, string Label)
    {
        public bool Outside(Vector3 center, float ring) => Vector2.Distance(new(Floor.X, Floor.Y), new(center.X, center.Y)) >= ring;
    }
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
                door.KeepCentre = new(keep.Center.X, keep.Center.Y);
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
            // Each keep's walks, measured on the doors as registered at start-up (before), then again after the step-2 seal
            // (#924, 130A): every door widened across its gate (LocalPathfindingMgr.WidenDoor, as DoorMgr.WidenKeepGates does),
            // and a walk across a shut door with no polygons blocked (KeepGateSeal.WalkCrossesDoor, as Pathfinder does).
            var plans = new List<KeepPlan>();
            foreach (var keep in keeps)
            {
                var doors = doorsByKeep[keep.Id];
                var plan = new KeepPlan(keep.Id, $"{keep.Name} ({keep.Id})", keep.Region, keep.Center, doors,
                    FrontierRegions.Contains(keep.Region) && !keep.Name.Contains("Portal", StringComparison.OrdinalIgnoreCase));
                plans.Add(plan);
                if (doors.Count == 0) { plan.Why = "no Door rows near the keep"; continue; }
                Region region = RegionOf(keep.Region);
                Zone zone = region.GetZone((int)keep.Center.X, (int)keep.Center.Y);
                EnsureMesh(zone);
                if (zone == null || !nav.HasNavmesh(zone)) { plan.Why = $"no navmesh for zone {zone?.ID}"; continue; }
                plan.Zone = zone;
                float ring = plan.Ring = AutonomousKeepGateGoals.OuterGateRing(doors.Select(d => (d.Distance, !d.Postern)));
                foreach (var d in doors) d.Outer = !d.Postern && AutonomousKeepGateGoals.IsOuterGate(d.Distance, ring);
                float courtyard = AutonomousKeepGateGoals.CourtyardRadius(ring);
                var targets = Targets(db, nav, zone, keep.Region, keep.Center, courtyard);
                // A walk counts as from outside only when it starts outside the outer gate ring. Step 1 also started beyond
                // every postern, but the keeps' posterns open from the keep building into the courtyard and onto the wall
                // walk, so those starts were inside the walls (1,003 of step 1's 1,081 "leaks"); they are counted and left
                // out. Outside anchors on the open ground round the walls are added.
                var doorStarts = doors.Where(d => d.Outer || d.Postern).Select(d => StartBeyond(nav, zone, d, keep.Center)).Where(s => s != null).ToList();
                var outerStarts = doorStarts.Where(s => s.Outside(keep.Center, ring)).ToList();
                plan.WallStarts = doorStarts.Count - outerStarts.Count;
                SetDoors(nav, doors, _ => true);
                var anchors = OutsideAnchors(nav, zone, keep.Center, ring, doors.Where(d => d.Outer).Select(d => d.Z).DefaultIfEmpty((int)keep.Center.Z).First(), nodes);
                SetDoors(nav, doors, _ => false);
                plan.Anchors = anchors.Count;
                plan.AnchorStarts = anchors;
                outerStarts.AddRange(anchors);
                var innerStarts = doors.Where(d => !d.Outer && !d.Postern).Select(d => StartBeyond(nav, zone, d, keep.Center)).Where(s => s != null).ToList();
                if (targets.Count == 0 || outerStarts.Count == 0)
                {
                    plan.Why = targets.Count == 0 ? "no lord or inner guard floor" : "no floor outside any outer gate";
                    continue;
                }
                foreach (var st in outerStarts) foreach (var t in targets) plan.Outside.Add((st, t));
                foreach (var st in innerStarts) foreach (var t in targets.Where(t => t.Kind == "lord")) plan.Inner.Add((st, t));
                Measure(nav, plan, nodes, plan.Before, crossingRule: false);
            }

            // The seal, in load order, every door knowing the doors round it (as at the end of DoorMgr.Init).
            int widened = 0, addedPolys = 0;
            foreach (var d in allDoors)
            {
                if (d.CurrentZone == null || !nav.HasNavmesh(d.CurrentZone)) continue;
                var others = allDoors.Where(o => o != d && o.CurrentRegion == d.CurrentRegion && Vector2.Distance(new(o.X, o.Y), new(d.X, d.Y)) < 1000)
                    .Select(o => o.At).ToList();
                int added = nav.WidenDoor(d, others);
                if (added > 0) { widened++; addedPolys += added; d.Added = added; }
                d.Registered = nav.DoorPolyCount(d) > 0;
            }
            TestContext.Progress.WriteLine($"KEEPGATE924 seal: {widened} doors widened, {addedPolys} Door polygons added, {allDoors.Count(d => !d.Registered)} doors still with none");
            foreach (var plan in plans.Where(p => p.Why == null))
                Measure(nav, plan, nodes, plan.After, crossingRule: true);

            foreach (var plan in plans)
            {
                if (plan.Why != null)
                {
                    rows.Add(Row(plan.Region, plan.Name, plan.Doors.Count == 0 ? "0" : Describe(plan.Doors), plan.Doors.Count == 0 ? "-" : Registration(plan.Doors),
                        "n/a", "n/a", "n/a", "-", plan.Why));
                    if (plan.Frontier) failures.Add($"{plan.Name}: {plan.Why}");
                    if (plan.Frontier && plan.Doors.Count > 0 && plan.Zone != null) frontierProbed++;
                    continue;
                }
                var after = plan.After;
                var remaining = after.AllShut.Concat(after.OuterShut).Distinct().ToList();
                string where = remaining.Count == 0 ? "-" : remaining[0] + (remaining.Count > 1 ? $" (+{remaining.Count - 1} more)" : "");
                rows.Add(Row(plan.Region, plan.Name, Describe(plan.Doors), Registration(plan.Doors),
                    $"{Count(plan.Before.AllShut)} / {Count(plan.Before.OuterShut)}",
                    $"{Count(after.AllShut)} / {Count(after.OuterShut)}",
                    $"{Count(plan.Before.Inner)} / {Count(after.Inner)}",
                    $"{plan.Before.Open}+{after.Open}/{2 * (plan.Outside.Count + plan.Inner.Count)}", where));
                TestContext.WriteLine($"  STARTS {plan.Name}: {plan.Outside.Select(p => p.From).Distinct().Count()} outside ({plan.Anchors} anchors), " +
                                      $"{plan.WallStarts} door starts inside the walls left out, {plan.Inner.Select(p => p.From).Distinct().Count()} beyond inner gates");
                foreach (var (stage, m) in new[] { ("before", plan.Before), ("after", after) })
                {
                    foreach (string leak in m.AllShut) TestContext.WriteLine($"  LEAK {stage} all-shut {plan.Name}: {leak}");
                    foreach (string leak in m.OuterShut) TestContext.WriteLine($"  LEAK {stage} outer-shut {plan.Name}: {leak}");
                    foreach (string leak in m.Inner) TestContext.WriteLine($"  LEAK {stage} inner-gate {plan.Name}: {leak}");
                }
                TestContext.WriteLine($"  ROUND {plan.Name}: {after.Round} walks round the outside, {after.RoundBlocked} blocked by the crossing rule");
                if (after.GridInside + after.GridOutside > 0)
                    TestContext.WriteLine($"  GRID {plan.Name}: {after.GridInside} inside floors ({after.GridUnclassed} of them by their walk), {after.GridOutside} outside floors within 200 of the gate, {after.GridWrong.Count} wrong");
                TestContext.WriteLine($"  FACE {plan.Name}: {after.Face} walks along a Q131 gate (outer face and inside), {after.FaceBlocked} blocked");
                TestContext.WriteLine($"  SIEGE {plan.Name}: before {plan.Before.SiegeLordComplete}/{plan.Before.SiegeLord}, after {after.SiegeLordComplete}/{after.SiegeLord} " +
                                      "outside walks to the lord complete with the gates open and the posterns shut");
                if (plan.Frontier)
                {
                    frontierProbed++;
                    if (plan.Before.OpenOuter == 0) failures.Add($"{plan.Name}: no interior floor reached from outside with every gate open");
                }
                // Every probed keep, battlegrounds included (#955 review, 3b): the seal keeps every open-gate walk, every
                // siege walk, and leaves no way in from outside past a shut gate (130A and Q131 A); the inner-gate stair walks
                // (Q132 A, not changed yet) may not grow.
                if (after.Open < plan.Before.Open) failures.Add($"{plan.Name}: the seal broke open-gate walks ({after.Open} of {plan.Before.Open} still complete)");
                if (after.SiegeLordComplete < after.SiegeLord)
                    failures.Add($"{plan.Name}: with the gates open and the posterns shut, {after.SiegeLord - after.SiegeLordComplete} of {after.SiegeLord} outside walks to the lord fail");
                if (after.AllShut.Count + after.OuterShut.Count > 0)
                    failures.Add($"{plan.Name}: {after.AllShut.Count} / {after.OuterShut.Count} walks from outside past a shut gate after the seal: {after.AllShut.Concat(after.OuterShut).First()}");
                if (after.FaceBlocked > 0)
                    failures.Add($"{plan.Name}: the crossing rule blocks {after.FaceBlocked} of {after.Face} walks along a Q131 gate that never pass it");
                if (plan.Doors.Any(d => KeepGateSeal.CrossingRuleDoorIds.Contains(d.Id)) && after.Face == 0)
                    failures.Add($"{plan.Name}: no walk along its Q131 gate could be measured (the control would prove nothing)");
                if (after.GridWrong.Count > 0)
                    failures.Add($"{plan.Name}: the floor grid round its face-test gate: {string.Join("; ", after.GridWrong.Take(12))}");
                if (plan.Doors.Any(d => KeepGateSeal.TakesFaceTest(d.Id)) && (after.GridInside < 9 || after.GridOutside == 0))
                    failures.Add($"{plan.Name}: the floor grid checked {after.GridInside} inside and {after.GridOutside} outside floors (too few to prove anything)");
                if (after.RoundBlocked > 0)
                    failures.Add($"{plan.Name}: the crossing rule blocks {after.RoundBlocked} of {after.Round} walks round the keep outside the walls");
                if (after.Inner.Count > plan.Before.Inner.Count)
                    failures.Add($"{plan.Name}: inner-gate walks grew from {plan.Before.Inner.Count} to {after.Inner.Count}");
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

    private sealed class Measured
    {
        public List<string> AllShut = new(), OuterShut = new(), Inner = new();
        public int Open, OpenOuter, SiegeLord, SiegeLordComplete, Round, RoundBlocked, Face, FaceBlocked;
        public int GridInside, GridOutside, GridUnclassed;
        public List<string> GridWrong = new();
    }

    private sealed class KeepPlan(int id, string name, int region, Vector3 center, List<ProbeDoor> doors, bool frontier)
    {
        public int Id = id, Region = region, WallStarts, Anchors;
        public string Name = name, Why;
        public Vector3 Center = center;
        public List<ProbeDoor> Doors = doors;
        public bool Frontier = frontier;
        public Zone Zone;
        public float Ring;
        public List<(Start From, Target To)> Outside = new(), Inner = new();
        public List<Start> AnchorStarts = new();
        public Measured Before = new(), After = new();
    }

    private static string Count(List<string> leaks) => leaks.Count == 0 ? "0" : leaks.Count.ToString();

    /// <summary>
    /// One keep's walks: with every door open (each must complete), every door shut (outside starts to every target, inner
    /// gate starts to the lord), and only the outer gates and posterns shut (outside starts). A complete walk with doors shut
    /// is a leak; with <paramref name="crossingRule"/>, one across a shut door that has no polygons is blocked, as the
    /// live mover blocks it.
    /// </summary>
    private static void Measure(LocalPathfindingMgr nav, KeepPlan plan, WrappedPathfindingNode[] nodes, Measured into, bool crossingRule)
    {
        var doors = plan.Doors;
        SetDoors(nav, doors, _ => false);
        var openOutside = plan.Outside.Where(p => CompletePath(nav, plan.Zone, p.From.Floor, p.To.Floor, nav.DefaultFilters, nodes, out _)).ToList();
        var openInner = plan.Inner.Where(p => CompletePath(nav, plan.Zone, p.From.Floor, p.To.Floor, nav.DefaultFilters, nodes, out _)).ToList();
        into.Open = openOutside.Count + openInner.Count;
        into.OpenOuter = openOutside.Count;
        SetDoors(nav, doors, _ => true);
        into.AllShut = Leaks(nav, plan.Zone, openOutside, doors, plan.Center, plan.Ring, nodes, crossingRule);
        into.Inner = Leaks(nav, plan.Zone, openInner, doors, plan.Center, plan.Ring, nodes, crossingRule);
        SetDoors(nav, doors, d => d.Outer || d.Postern);
        into.OuterShut = Leaks(nav, plan.Zone, openOutside, doors, plan.Center, plan.Ring, nodes, crossingRule);
        // Walking round the keep outside the walls, every gate shut: the walks between neighbouring anchors that stay outside
        // the ring must not be blocked by the crossing rule (a gate's side-entry disc must not catch walks past the gate).
        SetDoors(nav, doors, _ => true);
        for (int i = 0; i < plan.AnchorStarts.Count; i++)
        {
            Start a = plan.AnchorStarts[i], b = plan.AnchorStarts[(i + 1) % plan.AnchorStarts.Count];
            if (a == b || !CompletePath(nav, plan.Zone, a.Floor, b.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var round)) continue;
            if (round.Any(w => Vector2.Distance(new(w.At.X, w.At.Y), new(plan.Center.X, plan.Center.Y)) < plan.Ring - 50)) continue;
            into.Round++;
            if (crossingRule && CrossingRuleBlocks(round, doors)) into.RoundBlocked++;
        }
        // #955 re-review: walks along each Q131 gate, every gate shut. Floors on its outer face (150 out along the rule's
        // axis) and behind it inside the walls (250 in), at the gate and 300 either way along the wall; walks between
        // neighbours that stay on their side must not be blocked (a rule that holds walks near the gate, not through it,
        // fails here).
        foreach (var gate in doors.Where(d => KeepGateSeal.CrossingRuleDoorIds.Contains(d.Id)))
        {
            // Through the gate: towards the keep's centre for the face test, the door's heading for the line test.
            Vector2 axis = KeepGateSeal.TakesFaceTest(gate.Id) ? Vector2.Normalize(gate.KeepCentre - new Vector2(gate.X, gate.Y))
                : KeepGateSeal.ThroughAxis(gate.Heading), wall = new(axis.Y, -axis.X);
            if (Vector2.Dot(axis, gate.KeepCentre - new Vector2(gate.X, gate.Y)) < 0) { axis = -axis; wall = -wall; }
            foreach (float depth in new[] { -150f, 250f })
            {
                var floors = new List<Vector3>();
                foreach (float along in new[] { -300f, 0f, 300f })
                {
                    Vector2 p = new Vector2(gate.X, gate.Y) + axis * depth + wall * along;
                    Vector3? floor = nav.GetClosestPoint(plan.Zone, new(p.X, p.Y, gate.Z), 64, 64, 256, nav.BlockingDoorAvoidanceFilters);
                    if (floor.HasValue && Math.Sign(Vector2.Dot(new Vector2(floor.Value.X, floor.Value.Y) - new Vector2(gate.X, gate.Y), axis)) == Math.Sign(depth))
                        floors.Add(floor.Value);
                }
                for (int i = 0; i + 1 < floors.Count; i++)
                {
                    if (!CompletePath(nav, plan.Zone, floors[i], floors[i + 1], nav.BlockingDoorAvoidanceFilters, nodes, out var face)) continue;
                    if (face.Any(w => Math.Sign(Vector2.Dot(new Vector2(w.At.X, w.At.Y) - new Vector2(gate.X, gate.Y), axis)) != Math.Sign(depth))) continue;
                    into.Face++;
                    if (crossingRule && CrossingRuleBlocks(face, doors)) into.FaceBlocked++;
                }
            }
        }
        // #955 re-review 2: the floor grid round each face-test gate (Caer Caledon's), as the reviewer's run 46797855456 drew
        // it. Every floor on a 40 grid of 400 either way, on both floors, walks to the lord with the outer gates and posterns
        // shut. A floor walled outward and open inward (navmesh sight 160 each way, square to the keep and along the door) is
        // inside: its walk must pass. One the other way within 200 of the gate is outside: its walk must stay blocked.
        if (crossingRule)
            foreach (var gate in doors.Where(d => KeepGateSeal.TakesFaceTest(d.Id)))
            {
                var lord = plan.Outside.Select(p => p.To).FirstOrDefault(t => t.Kind == "lord") ?? plan.Inner.Select(p => p.To).FirstOrDefault();
                if (lord == null) { into.GridWrong.Add("no lord floor"); break; }
                Vector2 g = new(gate.X, gate.Y), radial = Vector2.Normalize(gate.KeepCentre - g), tang = new(radial.Y, -radial.X);
                Vector2 head = KeepGateSeal.ThroughAxis(gate.Heading);
                if (Vector2.Dot(head, radial) < 0) head = -head;
                SetDoors(nav, doors, d => d.Outer || d.Postern);
                var floors = new List<Vector3>();
                for (int ix = -10; ix <= 10; ix++)
                for (int iy = -10; iy <= 10; iy++)
                {
                    Vector2 p = g + tang * (ix * 40) + radial * (iy * 40);
                    foreach (float zOff in new[] { -62f, 0f })
                    {
                        Vector3? f = nav.GetClosestPoint(plan.Zone, new(p.X, p.Y, gate.Z + zOff), 20, 20, 40, nav.BlockingDoorAvoidanceFilters);
                        if (f.HasValue && Vector2.Distance(new(f.Value.X, f.Value.Y), p) <= 20 && !floors.Any(o => Vector3.DistanceSquared(o, f.Value) < 4))
                            floors.Add(f.Value);
                    }
                }
                foreach (Vector3 f in floors)
                {
                    Vector2 f2 = new(f.X, f.Y);
                    bool Los(Vector2 dir)
                    {
                        Vector2 q = f2 + dir * 160;
                        Vector3? qf = nav.GetClosestPoint(plan.Zone, new(q.X, q.Y, f.Z), 24, 24, 48, nav.BlockingDoorAvoidanceFilters);
                        return qf.HasValue && Vector2.Distance(new(qf.Value.X, qf.Value.Y), q) < 24 &&
                               nav.HasLineOfSight(plan.Zone, f + new Vector3(0, 0, 8), qf.Value + new Vector3(0, 0, 8), nav.BlockingDoorAvoidanceFilters);
                    }
                    bool inside = Los(radial) && !Los(-radial) && Los(head) && !Los(-head);
                    bool outside = !Los(radial) && Los(-radial) && !Los(head) && Los(-head) && Vector2.Distance(f2, g) <= 200;
                    if (!CompletePath(nav, plan.Zone, f, lord.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var walk)) continue;
                    if (!inside && !outside)
                    {
                        // Re-review 3: a floor the sight rays can't class is inside when its walk to the lord never comes
                        // within 200 of the gate and never gets farther from the keep's centre than it starts: it reaches
                        // the keep without the gateway, so it must pass.
                        float startR = Vector2.Distance(f2, gate.KeepCentre);
                        inside = walk.All(w => Vector2.Distance(new(w.At.X, w.At.Y), g) > 200 &&
                                               Vector2.Distance(new(w.At.X, w.At.Y), gate.KeepCentre) <= startR + 1);
                        if (!inside) continue;
                        into.GridUnclassed++;
                    }
                    bool blocked = CrossingRuleBlocks(walk, doors);
                    if (inside) into.GridInside++; else into.GridOutside++;
                    if (inside == blocked)
                        into.GridWrong.Add($"{(inside ? "inside" : "outside")} floor {f.X:0},{f.Y:0},{f.Z:0} {(blocked ? "blocked" : "not blocked")}");
                }
                // The floors the re-reviews found held (they must be among the inside floors that pass).
                foreach (Vector3 named in UT_KeepGateSealRules924.CaledonInsideFloors)
                {
                    Vector3? f = nav.GetClosestPoint(plan.Zone, named, 20, 20, 40, nav.BlockingDoorAvoidanceFilters);
                    if (!f.HasValue) { into.GridWrong.Add($"no floor at {named}"); continue; }
                    if (!CompletePath(nav, plan.Zone, f.Value, lord.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var walk))
                        into.GridWrong.Add($"no walk from {named}");
                    else if (CrossingRuleBlocks(walk, doors))
                        into.GridWrong.Add($"inside floor {named} blocked");
                }
            }
        // The siege state: every gate open or broken, the posterns shut as the server keeps them, the crossing rule on.
        // Every outside walk to the lord that completes with all doors open must still complete (#955 review, 3c).
        SetDoors(nav, doors, d => d.Postern);
        var lordWalks = openOutside.Where(p => p.To.Kind == "lord").ToList();
        into.SiegeLord = lordWalks.Count;
        into.SiegeLordComplete = lordWalks.Count(p => CompletePath(nav, plan.Zone, p.From.Floor, p.To.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var walk) &&
                                                       !(crossingRule && CrossingRuleBlocks(walk, doors)));
        SetDoors(nav, doors, _ => false);
    }

    /// <summary>Whether the #924 crossing rule blocks the walk, as Pathfinder does: it crosses a shut door that has no
    /// polygons or that Q131 lists (KeepGateSeal.CrossingRuleDoorIds).</summary>
    private static bool CrossingRuleBlocks(List<(Vector3 At, EDtPolyFlags Flags)> walk, List<ProbeDoor> doors)
    {
        return doors.Any(d => (!d.Registered || KeepGateSeal.CrossingRuleDoorIds.Contains(d.Id)) && d.State == eDoorState.Closed &&
                              KeepGateSeal.WalkBlockedBy(d.Id, d.At, d.Heading, d.KeepCentre, walk.Select(w => w.At).ToList()));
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
        Vector3 center, float ring, WrappedPathfindingNode[] nodes, bool crossingRule)
    {
        var leaks = new List<string>();
        foreach (var (origin, goal) in pairs)
        {
            if (!CompletePath(nav, zone, origin.Floor, goal.Floor, nav.BlockingDoorAvoidanceFilters, nodes, out var walk)) continue;
            if (crossingRule && CrossingRuleBlocks(walk, doors)) continue;
            leaks.Add($"from {origin.Label} to {goal.Kind}: {Crossing(walk, doors, center, ring)}");
            // OFFLINE_DAOC_KEEPGATE_WALKS: append every leaking walk, point by point, for a local look at the crossing.
            string dump = Environment.GetEnvironmentVariable("OFFLINE_DAOC_KEEPGATE_WALKS");
            if (!string.IsNullOrEmpty(dump))
                File.AppendAllText(dump, $"WALK {leaks[^1]}{Environment.NewLine}" + string.Concat(walk.Select(w =>
                    $"   {(int)w.At.X},{(int)w.At.Y},{(int)w.At.Z} {w.Flags} r={Vector2.Distance(new(w.At.X, w.At.Y), new(center.X, center.Y)):0}{Environment.NewLine}")));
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
        return $"{(int)at.X},{(int)at.Y},{(int)at.Z} near door {near.Label} ({nearDist:0}, dz {at.Z - near.Z:0}) {kind}";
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
            return new Start(door, floor.Value, door.Label);
        }
        return null;
    }

    /// <summary>
    /// Floors outside the walls: 16 directions round the keep, 500 beyond the outer gate ring, on the mesh within 600 of
    /// the outer gate's height. A floor counts only when, with every gate shut, it walks out to 1,200 beyond the ring in
    /// the same direction without coming inside the ring (so it is open ground, not a pocket or a wall top).
    /// </summary>
    private static List<Start> OutsideAnchors(IPathfindingMgr nav, Zone zone, Vector3 center, float ring, int gateZ, WrappedPathfindingNode[] nodes)
    {
        var anchors = new List<Start>();
        Vector2 c = new(center.X, center.Y);
        for (int i = 0; i < 16; i++)
        {
            double angle = i * Math.PI / 8;
            var dir = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
            Vector2 near = c + dir * (ring + 500), far = c + dir * (ring + 1200);
            Vector3? floor = nav.GetClosestPoint(zone, new(near.X, near.Y, gateZ), 160, 160, 600, nav.BlockingDoorAvoidanceFilters);
            Vector3? farFloor = nav.GetClosestPoint(zone, new(far.X, far.Y, gateZ), 160, 160, 800, nav.BlockingDoorAvoidanceFilters);
            if (!floor.HasValue || !farFloor.HasValue || !zone.IsPointInZone(floor.Value) || !zone.IsPointInZone(farFloor.Value)) continue;
            if (Vector2.Distance(new(floor.Value.X, floor.Value.Y), c) < ring + 200) continue;
            if (!CompletePath(nav, zone, floor.Value, farFloor.Value, nav.BlockingDoorAvoidanceFilters, nodes, out var walk)) continue;
            if (walk.Any(w => Vector2.Distance(new(w.At.X, w.At.Y), c) < ring)) continue;
            anchors.Add(new Start(null, floor.Value, $"out{i * 225 / 10:000}"));
        }
        return anchors;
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
            $"{d.Label}:{d.Reach}/{MaxDoorPolys}{(d.BoxTotal > d.Reach ? $"+{d.BoxTotal - d.Reach}" : "")}{(d.Added > 0 ? $" w+{d.Added}" : "")}{(d.Registered ? "" : "!")}")) + "]";

    private static string Row(int region, string keep, string doors, string registered, string before, string after, string inner, string open, string crossingText) =>
        $"| {region} | {keep} | {doors} | {registered} | {before} | {after} | {inner} | {open} | {crossingText} |";

    private static void Emit(List<string> rows)
    {
        var table = new StringBuilder();
        table.AppendLine("### #924 keep gate seal probe (UT_KeepGateSeal924)");
        table.AppendLine();
        table.AppendLine("Door labels: NN = door index, o outer gate, i inner gate, p postern; taken/12 = Door polygons RegisterDoor took " +
                         "(+n more in its box), w+n = polygons the seal added across the gate, ! = no polygons. Leaks are complete walks " +
                         "with doors shut from outside the walls (outer gate ring) to the lord or an inner guard: all-shut / outer-shut " +
                         "(posterns shut, inner gates open), before the step-2 seal and after it. inner: walks from beyond an inner gate " +
                         "to the lord with every door shut, before / after. open: walks complete with every door open, before + after / tried.");
        table.AppendLine();
        table.AppendLine("| region | keep | doors | registered | before (all / outer) | after (all / outer) | inner (before / after) | open | where it still leaks |");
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
