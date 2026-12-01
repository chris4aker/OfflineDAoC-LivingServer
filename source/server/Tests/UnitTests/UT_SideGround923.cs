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
///   on 200:6081, the Darkness Falls entrance's floor), never step onto listed side ground.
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
