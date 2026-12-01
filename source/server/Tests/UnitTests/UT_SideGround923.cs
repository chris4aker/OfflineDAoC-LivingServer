using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// #923 (owner decision 129A): the rest of region 200's side-ground rim networks is listed in AutonomousZoneSideGround, from
/// tools/navmesh/side_ground_sweep.py and seam_route_sim.py on navmesh-v1. On the set (navmesh job):
/// - every walkable area of region 200 that the seam file lists on a crossing and that is not its zone's main ground is either
///   listed or named in <see cref="AutonomousZoneSideGround.NotListed"/> with its reason, and every not-listed area is in the
///   seam file (a new mesh build renumbers the areas: this fails, and the sweep is run again);
/// - trips between main-ground points of all fourteen zones, and from the approach ground the sweep left off (the three camps
///   on 200:6081, the Darkness Falls entrance's floor), never step onto listed side ground;
/// - the runtime's ground read (listed crossings, else the nearest road anchor) puts some world rows on main ground onto
///   listed side ground (Druim Ligen's guards and trainers, camp mobs); a bot standing there is never moved (it walks).
/// That every listed area (the 8 of #845 and the 20 of #923) is valid on the set and gets a way off from the first, middle and
/// last crossing of each of its borders is UT_SideGround845's (it reads the whole list).
/// </summary>
[TestFixture, NonParallelizable, Explicit("Read-only installed side-ground checks (#923)")]
public class UT_SideGround923
{
    private const ushort RegionId = 200;

    /// <summary>One main-ground spawn of each zone of region 200 (navcomp on navmesh-v1, the set's clean world).</summary>
    private static readonly Vector3[] MainGround =
    [
        new(342868, 487710, 5419),  // 200 rat boy
        new(340120, 573066, 4934),  // 201 Cadalind
        new(300408, 660496, 5297),  // 202 moss sheerie
        new(242406, 459009, 5112),  // 203 vehement guardian
        new(310613, 727391, 5601),  // 204 irewood greenbark
        new(369119, 758387, 4888),  // 205 bog creeper
        new(405255, 541558, 5587),  // 206 fee lion
        new(320038, 440750, 5744),  // 207 siabra raider
        new(469464, 491813, 6012),  // 208 gan ceanach
        new(415901, 443399, 4104),  // 210 Huscarl
        new(337747, 376466, 3128),  // 211 rainbow sprite
        new(414298, 411359, 2659),  // 212 empyrean guardian
        new(443600, 291101, 6543),  // 214 grogan
        new(375926, 689108, 3962),  // 216 glimmer ardent
    ];

    /// <summary>Approach ground the sweep did not list: the 200:6081 camps and Hibernia's Darkness Falls entrance floor.</summary>
    private static readonly Vector3[] ApproachGround =
    [
        new(357691, 484451, 6865),  // 200:6081 Spackit
        new(357008, 484874, 6556),  // 200:6081 spraggon
        new(325269, 433985, 6872),  // 207 ZonePoint 87's floor (Hibernia's Darkness Falls entrance)
    ];

    private string _previous;
    private readonly List<Zone> _loaded = new();
    private SQLiteConnection _db;
    private Region _region;
    private Dictionary<(ushort Region, ushort Zone), AutonomousZoneSideGround.Entry[]> _active;

    [OneTimeSetUp]
    public void Load()
    {
        string root = Environment.GetEnvironmentVariable("OFFLINE_DAOC_NAV_ROOT");
        Assert.That(root, Is.Not.Null.And.Not.Empty);
        _previous = Environment.CurrentDirectory;
        InstalledDetour.Use(root);
        Environment.CurrentDirectory = root;
        AutonomousZoneSeams.SetForTests(null);
        _db = new SQLiteConnection($"Data Source={Path.GetFullPath("../data/opendaoc.sqlite3.db")};Read Only=True;Pooling=False;");
        _db.Open();
        _region = UT_AuditedDungeonInstalledMesh.BuildRegion(_db, RegionId, _loaded);
        _active = AutonomousZoneSideGround.Build(AutonomousZoneSideGround.Listed,
            entry => AutonomousZoneSideGround.ValidFor(entry, _region.Zones.FirstOrDefault(zone => zone.ID == entry.Zone)));
    }

    [OneTimeTearDown]
    public void Unload()
    {
        foreach (Zone zone in _loaded) LocalPathfindingMgr.UnloadNavMesh(zone);
        _db?.Dispose();
        if (_previous != null) Environment.CurrentDirectory = _previous;
    }

    private Zone ZoneAt(Vector3 p) => _region.GetZone((int)p.X, (int)p.Y);

    [Test]
    public void EveryNonMainSeamAreaIsListedOrExplained()
    {
        var seamAreas = new HashSet<(ushort Zone, int Area)>();
        foreach (Zone zone in _region.Zones)
            foreach (Zone other in _region.Zones)
            {
                if (zone == other) continue;
                foreach (AutonomousZoneSeams.Crossing c in AutonomousZoneSeams.For(RegionId, zone.ID, other.ID) ?? [])
                {
                    if (c.InsideArea >= 0) seamAreas.Add((zone.ID, c.InsideArea));
                    if (c.OutsideArea >= 0) seamAreas.Add((other.ID, c.OutsideArea));
                }
            }
        var nonMain = seamAreas.Where(a => AutonomousZoneSeams.MainArea(RegionId, a.Zone) != a.Area).ToHashSet();
        var listed = AutonomousZoneSideGround.Listed.Select(e => (e.Zone, e.Area)).ToHashSet();
        var explained = AutonomousZoneSideGround.NotListed.Select(e => (e.Zone, e.Area)).ToHashSet();
        TestContext.Out.WriteLine($"SIDE923 seamAreas={seamAreas.Count} nonMain={nonMain.Count} listed={listed.Count} notListed={explained.Count}");
        Assert.Multiple(() =>
        {
            foreach (var area in nonMain.OrderBy(a => a))
                Assert.That(listed.Contains(area) || explained.Contains(area), Is.True,
                    $"{area.Zone}:{area.Area} is non-main seam ground, neither listed nor explained (run tools/navmesh/side_ground_sweep.py)");
            foreach (var area in explained)
                Assert.That(nonMain, Does.Contain(area), $"{area.Zone}:{area.Area} (not listed) is non-main ground of the seam file");
            foreach (var area in listed)
                Assert.That(nonMain, Does.Contain(area), $"{area.Zone}:{area.Area} (listed) is non-main ground of the seam file");
        });
        Assert.That(_active.Values.Sum(list => list.Length), Is.EqualTo(AutonomousZoneSideGround.Listed.Length), "every entry is on");
    }

    /// <summary>The Druim Ligen rows (Hibernia's border keep) that the road-anchor read puts on the Connacht east rim
    /// (207:69404) and the Cruachan Gorge east rim (211:63772), while their navmesh area (navcomp) is main ground (#948's
    /// review). They must be among the rows checked below.</summary>
    private static readonly (string Name, Vector3 At)[] DruimLigen =
    [
        ("Keep Sentinel", new(334892, 419822, 5696)),
        ("Keep Sentinel", new(335545, 420531, 5696)),
        ("Sentinel", new(335039, 419701, 5696)),
        ("Goulc'hen", new(334809, 421006, 5864)),
        ("Master Ranger", new(335674, 420366, 5696)),
        ("Master Ranger", new(335737, 420535, 5696)),
        ("Master Eldritch", new(335123, 416126, 6672)),
    ];

    /// <summary>
    /// A spawn that hangs in the air over the rim: its floor straight below is listed side ground by navmesh area (navcomp:
    /// the melancholic fairy at 309046,744162,7610 is 519 above 204:73072, the Lough Gur south rim). A bot on that floor is
    /// on the rim, and its move to main ground is right.
    /// </summary>
    private static readonly Vector3[] OverTheRim = [new(309046, 744162, 7610)];

    /// <summary>
    /// A spawn with no floor under it, on the seam between main ground and a listed rim: the fee lion at 388606,546844,9116
    /// (zone 206) has 206's main ground (61486) about 64-100 south and the Valley of Bri Leith south rim (62333) about 64-100
    /// north, and roams 200 (#948's re-review). It is checked at its nearest floor, which must not move it.
    /// </summary>
    private static readonly (string Name, Vector3 At)[] OnASeam = [("fee lion", new(388606, 546844, 9116))];

    /// <summary>The floor a bot stands on at a spawn: the spawn's floor, else the floor straight below it (flying spawns).</summary>
    private static bool StandingFloor(IPathfindingMgr nav, Zone zone, Vector3 at, out Vector3 floor)
    {
        if (AutonomousNavigationSurface.TryFloor(nav, zone, at, out floor)) return true;
        Vector3? below = nav.GetClosestPoint(zone, at with { Z = at.Z - 512 }, 2, 2, 520, nav.DefaultFilters);
        if (below.HasValue && below.Value.Z <= at.Z + 8 &&
            Vector2.DistanceSquared(new(at.X, at.Y), new(below.Value.X, below.Value.Y)) <= 16)
        {
            floor = below.Value;
            return true;
        }
        // No floor under the spawn (a seam between two meshes' areas): the nearest floor around it, where it stands and roams.
        Vector3? nearest = nav.GetClosestPoint(zone, at, 256, 256, 512, nav.DefaultFilters);
        floor = nearest ?? at;
        return nearest.HasValue;
    }

    /// <summary>
    /// The runtime reads a bot's ground from listed crossings, else from its nearest road anchor, not from the navmesh area.
    /// No world row stands on listed side ground (the sweep, by navmesh area), so a bot on the floor of a Mob, ZonePoint
    /// target or BindPoint row of region 200 that reads as listed side ground is on main ground and must never be moved:
    /// the escape finds that it walks to the main-ground floor. The only exception is a spawn hanging over the rim
    /// (<see cref="OverTheRim"/>), whose floor is the rim itself: it is moved, onto main ground.
    /// </summary>
    [Test]
    public void WorldRowsReadAsSideGroundAreNeverMoved()
    {
        IPathfindingMgr nav = PathfindingProvider.LocalPathfindingMgr;
        var rows = new List<(string Name, Vector3 At)>();
        void Read(string sql)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add((r.GetValue(0).ToString(),
                    new(Convert.ToSingle(r.GetValue(1)), Convert.ToSingle(r.GetValue(2)), Convert.ToSingle(r.GetValue(3)))));
        }
        Read("SELECT Name, X, Y, Z FROM Mob WHERE Region = 200");
        Read("SELECT 'ZonePoint ' || Id, TargetX, TargetY, TargetZ FROM ZonePoint WHERE TargetRegion = 200");
        Read("SELECT 'BindPoint', X, Y, Z FROM BindPoint WHERE Region = 200");
        var checkedRows = new List<Vector3>();
        int noFloor = 0;
        Assert.Multiple(() =>
        {
            foreach (var (name, at) in rows)
            {
                Zone zone = ZoneAt(at);
                if (zone == null) continue;
                if (!StandingFloor(nav, zone, at, out Vector3 floor))
                {
                    if (AutonomousZoneSideGround.At(_active, RegionId, zone, at) != null)
                    {
                        noFloor++;
                        TestContext.Out.WriteLine($"SIDE923 row {name} at={at}: no floor within 256, reads as side ground");
                    }
                    continue;
                }
                var side = AutonomousZoneSideGround.At(_active, RegionId, zone, floor);
                if (side == null) continue;
                checkedRows.Add(at);
                bool moved = AutonomousZoneSideGround.TryEscapeFloor(_active, nav, RegionId, zone, floor, null, null,
                    out Vector3 escape, out _);
                TestContext.Out.WriteLine($"SIDE923 row {name} at={at} floor={floor} reads={side?.Name} ({side?.Area}) moved={moved} to={escape}");
                if (OverTheRim.Contains(at))
                {
                    Assert.That(moved, Is.True, $"{name} at {at}: its floor is the rim; it is moved");
                    Assert.That(AutonomousZoneRoads.AreaAt(zone, escape), Is.EqualTo(AutonomousZoneSeams.MainArea(RegionId, zone.ID)),
                        $"{name}: onto main ground");
                    continue;
                }
                Assert.That(moved, Is.False, $"{name} at {at} (floor {floor}) reads as {side?.Name} ({side?.Area}) and would be moved to {escape}");
            }
            foreach (var (name, at) in DruimLigen)
                Assert.That(checkedRows, Does.Contain(at), $"{name} at {at} (Druim Ligen) reads as side ground and is checked");
            foreach (Vector3 at in OverTheRim)
                Assert.That(checkedRows, Does.Contain(at), $"{at} is checked");
            foreach (var (name, at) in OnASeam)
                Assert.That(checkedRows, Does.Contain(at), $"{name} at {at} (on a seam, no floor under it) is checked at its nearest floor");
            Assert.That(noFloor, Is.Zero, "every row read as side ground is checked from a floor");
        });
        TestContext.Out.WriteLine($"SIDE923 rows={rows.Count} readAsSide={checkedRows.Count} noFloor={noFloor}");
    }

    [Test]
    public void MainGroundAndApproachTripsNeverStepOntoSideGround()
    {
        IPathfindingMgr nav = PathfindingProvider.LocalPathfindingMgr;
        int trips = 0, steps = 0;
        var starts = MainGround.Concat(ApproachGround).ToArray();
        Assert.Multiple(() =>
        {
            foreach (Vector3 from in starts)
                foreach (Vector3 to in starts)
                {
                    // Approach-to-approach trips are the sweep's too, but stay near; main ground to main ground is #845's
                    // test as well, over this wider set of zones.
                    Zone current = ZoneAt(from), destination = ZoneAt(to);
                    if (current == null || destination == null || current == destination) continue;
                    trips++;
                    Vector3 cursor = from;
                    for (int hop = 0; hop < 16 && current != destination; hop++)
                    {
                        if (!AutonomousZoneItinerary.TryNextStep(_region, current, destination, cursor, to, nav,
                                out AutonomousZoneBoundaryRouting.Step step))
                            break;
                        steps++;
                        Zone next = ZoneAt(step.Outside);
                        var side = AutonomousZoneSideGround.At(_active, RegionId, next, step.Outside);
                        Assert.That(side, Is.Null,
                            $"{from} -> {to}: hop {hop} steps from zone {current.ID} onto {side?.Name} at {step.Outside}");
                        if (side != null || next == null) break;
                        cursor = step.Outside;
                        current = next;
                    }
                }
        });
        TestContext.Out.WriteLine($"SIDE923 trips={trips} steps={steps}");
        Assert.That(steps, Is.GreaterThan(trips), "the trips were planned");
    }
}
