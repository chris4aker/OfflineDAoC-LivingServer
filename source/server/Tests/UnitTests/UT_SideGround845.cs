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
/// #845: the listed side ground of region 200 (AutonomousZoneSideGround) on the installed meshes, seams and roads (navmesh-v1,
/// byte-identical to the owner's) and the set's clean world:
/// - every listed area is the area its witness anchor stands on, and none is its zone's main ground;
/// - from listed crossings at both ends and the middle of each border of each area (where a bot steps onto it), the side-ground
///   escape finds a main-ground floor with a way on, within its reach, that the bot cannot walk to;
/// - from the September captures (the Lough Derg four by exit 167, Sheeroe A and B), the escape floor's route reaches the goal:
///   edge 167's source, and Cuuldurach;
/// - trips between main-ground points of the zones around these rims never step onto listed side ground.
/// </summary>
[TestFixture, NonParallelizable, Explicit("Read-only installed side-ground checks (#845)")]
public class UT_SideGround845
{
    private const ushort RegionId = 200;

    private static readonly Vector3 LoughDergArrival = new(332733, 485215, 5215);
    private static readonly Vector3 InnisCarthaigHub = new(334820, 719979, 4296);

    private static readonly Vector3[] LoughDergCaptures =
    [
        new(330492, 483420, 7493), new(330845, 483364, 7356), new(330807, 483361, 7381), new(330511, 483418, 7467),
    ];

    private static readonly Vector3[] SheeroeCaptures = [new(352160, 680000, 7224), new(352160, 679872, 7315)];

    /// <summary>Main-ground points (spawns on each zone's main area, navcomp on navmesh-v1) around the rims.</summary>
    private static readonly Vector3[] MainGround =
    [
        new(376250, 521703, 5704),  // 200 curmudgeon poacher
        LoughDergArrival,           // 200 Tir na Nog exit 19 arrival
        new(346575, 589505, 4721),  // 201 annoying lucradan
        new(296620, 621300, 5442),  // 202 Chief Gaeth
        new(295936, 682438, 5997),  // 204 irewood sapling
        new(355473, 742888, 5859),  // 205 alp luachra
        InnisCarthaigHub,           // the dragon-hibernia hub
        new(311478, 469870, 5200),  // 207 Sentinel
        new(366995, 653639, 3433),  // 216 glimmerling
        new(408646, 706432, 2965),  // 216 Cuuldurach
        new(251469, 475662, 6495),  // 203 mist wraith
        new(444635, 544610, 7035),  // 206 mad changeling
        new(333246, 364808, 6964),  // 211 hillock changeling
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
    public void EveryListedAreaIsSideGroundOnTheSet()
    {
        Assert.Multiple(() =>
        {
            foreach (var entry in AutonomousZoneSideGround.Listed)
            {
                Zone zone = _region.Zones.FirstOrDefault(z => z.ID == entry.Zone);
                TestContext.Out.WriteLine($"SIDE845 entry {entry.Name} zone={entry.Zone} area={entry.Area} " +
                    $"main={AutonomousZoneSeams.MainArea(RegionId, entry.Zone)} witnessArea={(zone == null ? null : AutonomousZoneRoads.AreaAt(zone, entry.Witness))}");
                Assert.That(AutonomousZoneSideGround.ValidFor(entry, zone), Is.True,
                    $"{entry.Name}: the witness stands on area {entry.Area}, which is not zone {entry.Zone}'s main ground");
            }
            Assert.That(_active.Values.Sum(list => list.Length), Is.EqualTo(AutonomousZoneSideGround.Listed.Length), "every entry is on");
        });
    }

    /// <summary>The listed crossings onto each area: the first, middle and last of each border (inside points).</summary>
    private IEnumerable<(AutonomousZoneSideGround.Entry Entry, Zone Zone, ushort Other, Vector3 Point)> CrossingSamples()
    {
        foreach (var entry in AutonomousZoneSideGround.Listed)
        {
            Zone zone = _region.Zones.First(z => z.ID == entry.Zone);
            foreach (Zone other in _region.Zones)
            {
                if (!AutonomousZoneItinerary.TryGetSharedEdge(zone, other, out AutonomousZoneItinerary.Edge edge)) continue;
                var listed = AutonomousZoneSeams.For(RegionId, zone.ID, other.ID)?.Where(c => c.InsideArea == entry.Area).ToArray();
                if (listed == null || listed.Length == 0) continue;
                foreach (int i in new[] { 0, listed.Length / 2, listed.Length - 1 }.Distinct())
                {
                    var c = listed[i];
                    Vector3 inside = edge.Vertical
                        ? new(edge.Border - edge.Direction * 64, c.Along, c.InsideZ)
                        : new(c.Along, edge.Border - edge.Direction * 64, c.InsideZ);
                    yield return (entry, zone, other.ID, inside);
                }
            }
        }
    }

    [Test]
    public void EveryListedAreaGetsAWayOff()
    {
        IPathfindingMgr nav = PathfindingProvider.LocalPathfindingMgr;
        int samples = 0;
        var areas = new HashSet<int>();
        Assert.Multiple(() =>
        {
            foreach (var (entry, zone, other, point) in CrossingSamples())
            {
                samples++;
                areas.Add(entry.Area);
                Vector3 floor = AutonomousNavigationSurface.TryFloor(nav, zone, point, out Vector3 f) ? f
                    : nav.GetClosestPoint(zone, point, 64, 64, 256, nav.DefaultFilters) ?? point;
                var at = AutonomousZoneSideGround.At(_active, RegionId, zone, floor);
                bool escaped = AutonomousZoneSideGround.TryEscapeFloor(_active, nav, RegionId, zone, floor, null, null,
                    out Vector3 escape, out _);
                int? escapeArea = escaped ? AutonomousZoneRoads.AreaAt(zone, escape) : null;
                TestContext.Out.WriteLine($"SIDE845 crossing {entry.Name} {zone.ID}>{other} at={floor} side={at?.Area} escaped={escaped} " +
                    $"to={escape} area={escapeArea} distance={Vector2.Distance(new(floor.X, floor.Y), new(escape.X, escape.Y)):0}");
                Assert.That(at?.Area, Is.EqualTo(entry.Area), $"{entry.Name} {zone.ID}>{other} {floor}: read as listed side ground");
                if (!escaped)
                {
                    // No move: the bot must then walk to the main ground itself (the escape is refused when it can).
                    string why = WhyNoEscape(nav, zone, floor, out bool walks);
                    TestContext.Out.WriteLine($"SIDE845 no-escape {entry.Name} {zone.ID}>{other} {floor}: {why}");
                    Assert.That(walks, Is.True, $"{entry.Name} {zone.ID}>{other} {floor}: a main-ground floor to leave for, or a walk to one ({why})");
                    continue;
                }
                Assert.That(escapeArea, Is.EqualTo(AutonomousZoneSeams.MainArea(RegionId, zone.ID)),
                    $"{entry.Name} {zone.ID}>{other} {floor}: the escape floor {escape} is on the main ground");
                Assert.That(AutonomousRendezvousNavigation.HasLocalExit(nav, zone, escape), Is.True,
                    $"{entry.Name} {zone.ID}>{other}: the escape floor {escape} leads on");
                Assert.That(Vector2.Distance(new(floor.X, floor.Y), new(escape.X, escape.Y)),
                    Is.LessThanOrEqualTo(AutonomousZoneSideGround.EscapeReach), $"{entry.Name}: within reach");
            }
        });
        TestContext.Out.WriteLine($"SIDE845 samples={samples} areas={areas.Count}");
        Assert.That(areas.Count, Is.EqualTo(AutonomousZoneSideGround.Listed.Length), "samples on every listed area");
    }

    /// <summary>The escape's steps for a point where it found nothing, and whether the bot walks to a main-ground anchor.</summary>
    private static string WhyNoEscape(IPathfindingMgr nav, Zone zone, Vector3 floor, out bool walks)
    {
        walks = false;
        var anchors = new List<Vector3>();
        int? main = AutonomousZoneSeams.MainArea(RegionId, zone.ID);
        int count = main == null ? 0 : AutonomousZoneRoads.NearestAnchorsOfArea(zone, floor, main.Value,
            AutonomousZoneSideGround.EscapeReach, AutonomousZoneSideGround.EscapeCandidates, anchors);
        var parts = new List<string> { $"anchors={count}" };
        foreach (Vector3 anchor in anchors)
        {
            bool onFloor = AutonomousNavigationSurface.TryFloor(nav, zone, anchor, out Vector3 candidate);
            bool exit = onFloor && AutonomousRendezvousNavigation.HasLocalExit(nav, zone, candidate);
            bool walk = onFloor && AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, floor, candidate, true);
            walks |= walk;
            parts.Add($"{anchor} floor={onFloor} exit={exit} walk={walk}");
        }
        return string.Join("; ", parts);
    }

    [Test]
    public void TheSeptemberCapturesReachTheirGoalsFromTheEscapeFloor()
    {
        IPathfindingMgr nav = PathfindingProvider.LocalPathfindingMgr;
        Vector3 source;
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = "SELECT SourceX,SourceY,SourceZ FROM ZonePoint WHERE Id=167";
            using var r = cmd.ExecuteReader();
            Assert.That(r.Read(), Is.True, "ZonePoint 167 exists");
            source = new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
        }
        var home = DragonLairPlacement.Home(eRealm.Hibernia);
        Vector3 cuuldurach = new(home.X, home.Y, home.Z);
        Assert.Multiple(() =>
        {
            foreach (Vector3 capture in LoughDergCaptures.Concat(SheeroeCaptures))
            {
                Zone zone = ZoneAt(capture);
                Vector3 start = InstalledBotRoute.Start(nav, zone, capture);
                Zone startZone = ZoneAt(start);
                bool lough = LoughDergCaptures.Contains(capture);
                bool escaped = AutonomousZoneSideGround.TryEscapeFloor(_active, nav, RegionId, startZone, start, lough ? source : cuuldurach,
                    ZoneAt(lough ? source : cuuldurach), out Vector3 escape, out var side);
                Assert.That(escaped, Is.True, $"{capture}: an escape floor from {start} (side {side?.Name})");
                if (!escaped) continue;
                Vector3 goal = cuuldurach;
                if (lough)
                {
                    bool approach = AutonomousZonePointApproach.TryResolve(nav, startZone, escape, source, 112, out goal);
                    Assert.That(approach, Is.True, $"{capture}: an approach to edge 167's source from the escape floor {escape}");
                    if (!approach) continue;
                }
                bool walk = InstalledBotRoute.Itinerary(_region, nav, escape, goal, out string trace);
                TestContext.Out.WriteLine($"SIDE845 capture {capture} start={start} side={side?.Name} escape={escape} goal={goal} walk={walk}: {trace}");
                Assert.That(walk, Is.True, $"{capture}: the bot's route from the escape floor {escape} reaches {goal}: {trace}");
            }
        });
    }

    [Test]
    public void MainGroundTripsNeverStepOntoSideGround()
    {
        IPathfindingMgr nav = PathfindingProvider.LocalPathfindingMgr;
        int trips = 0, steps = 0;
        Assert.Multiple(() =>
        {
            foreach (Vector3 from in MainGround)
                foreach (Vector3 to in MainGround)
                {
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
        TestContext.Out.WriteLine($"SIDE845 trips={trips} steps={steps}");
        Assert.That(steps, Is.GreaterThan(trips), "the trips were planned");
    }
}
