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
/// Issue #1130 (rc.6 overnight, build 4a90603267bf): 78 RVR_KEEP_ROUTE_FAILED "No connected exterior route" to keep 55 (Caer
/// Hurbury), 74 from Albion bots, from two region-1 pockets around 581k,364k (inside Caer Sursbrooke, the cells #854 pinned) and
/// 518k,368k (inside no keep). Read only, on the published navmesh set and its clean world:
/// <list type="number">
/// <item>for each Sursbrooke origin: the keep's outer-gate ring and whether the origin lies inside it, whether the outside anchor
/// is in the origin's zone, whether the real keep planner (<c>TryResolveAcrossZones</c> + <c>RvrKeepRoute.TryBuild</c>, Albion, every
/// door of the region passable) routes to Caer Hurbury from the floor, and what <c>AutonomousKeepPocketEscape.TryEscape</c> does;</item>
/// <item>for the 518k,368k area: a floor scan, the planner from each floor to Caer Hurbury, and for the floors that cannot route,
/// whether a floor straight above (within <see cref="AutonomousKeepPocketEscape.AboveReach"/>) can.</item>
/// </list>
/// Probe result (navmesh job, main f259086 + probe): the three Sursbrooke origins are pockets (no route to Hurbury) with the connected
/// floor 208 above (the #854 escape lands and routes). The 518k,368k area is Snowdonia (zone 12), the same zone as Hurbury's exterior
/// anchor: 21 of 97 sampled floors (z 9763-12551, x 518758-519536) cannot route and none has a floor above (8 of them, the shelf along x 518758 and its western edge, have a routing floor within reach), so the fix there is
/// <c>AutonomousKeepPocketEscape.TryStrandedEscape</c>: the nearest floor within 2048 flat with a way out as the planner asks it.
/// Env: OFFLINE_DAOC_NAV_ROOT (a folder with navmesh/ and lib/Detour.dll), OFFLINE_DAOC_DB_PATH (or ../data beside it).
/// </summary>
[TestFixture, Explicit("Read-only installed keep pocket probe (#1130)"), NonParallelizable]
public class UT_KeepPocket1130
{
    private const int Hurbury = 55, Sursbrooke = 54;
    private static readonly Vector3[] SursbrookeOrigins =
    [
        new(581984, 364832, 5840), new(581856, 365088, 5840), new(581731, 364754, 5849),
    ];

    private static bool Plans(IPathfindingMgr nav, Region region, Vector3 from, Vector3 keepCenter, out int queries)
    {
        var work = new RvrPlanningNavigation(nav);
        queries = 0;
        for (int slice = 0; slice < 4000; slice++)
        {
            work.BeginSlice();
            try
            {
                bool ok = AutonomousRvrApproach.TryResolveAcrossZones(work, region, eRealm.Albion, from, keepCenter, out Vector3 endpoint) &&
                          RvrKeepRoute.TryBuild(region, work, eRealm.Albion, from, endpoint, out _);
                queries = work.Queries;
                return ok;
            }
            catch (RvrPlanningNavigation.Yield) { }
            catch (RvrPlanningNavigation.Limit) { queries = work.Queries; return false; }
            finally { work.EndSlice(); }
        }
        queries = work.Queries;
        return false;
    }

    [Test]
    public void TheTwoCaerHurburyPocketsHaveAWayOut()
    {
        var failures = new List<string>();
        string root = Environment.GetEnvironmentVariable("OFFLINE_DAOC_NAV_ROOT");
        Assert.That(root, Is.Not.Null.And.Not.Empty, "set OFFLINE_DAOC_NAV_ROOT to a folder with navmesh/ and lib/");
        string previous = Environment.CurrentDirectory;
        var loaded = new List<Zone>();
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
            Region region = UT_AuditedDungeonInstalledMesh.BuildRegion(db, 1, loaded);
            var nav = PathfindingProvider.LocalPathfindingMgr;
            var zoneIds = region.Zones.Select(z => (int)z.ID).ToHashSet();

            Vector3 Center(int id)
            {
                using var q = db.CreateCommand();
                q.CommandText = $"select X,Y,Z from [Keep] where KeepID={id}";
                using var r = q.ExecuteReader();
                Assert.That(r.Read(), Is.True, $"keep {id}");
                return new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
            }
            Vector3 hurbury = Center(Hurbury), sursbrooke = Center(Sursbrooke);
            var doors = new List<(Vector3 At, ushort Heading, bool Postern)>();
            using (var q = db.CreateCommand())
            {
                q.CommandText = "select InternalID,X,Y,Z,Heading,IsPostern from Door";
                using var r = q.ExecuteReader();
                while (r.Read())
                    if (zoneIds.Contains(r.GetInt32(0) / 1000000))
                        doors.Add((new(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)), (ushort)r.GetInt32(4), r.GetInt32(5) != 0));
            }
            var allDoors = new AutonomousKeepApproachNavigation(nav, doors.Select(d => d.At).ToArray());
            var sursDoors = doors.Where(d => Math.Abs(d.At.X - sursbrooke.X) < 2500 && Math.Abs(d.At.Y - sursbrooke.Y) < 2500).ToList();
            var sursNav = new AutonomousKeepApproachNavigation(nav, sursDoors.Select(d => d.At).ToArray());
            bool haveGate = AutonomousKeepPocketEscape.TryOutsidePoint(sursbrooke, sursDoors, out Vector3 outsideRaw, out float ring);
            rows.Add($"S54 ring={(haveGate ? ring.ToString("0") : "none")} doors={sursDoors.Count}");

            // 1. The Sursbrooke origins.
            foreach (var at in SursbrookeOrigins)
            {
                Zone zone = region.GetZone((int)at.X, (int)at.Y);
                Zone outsideZone = haveGate ? region.GetZone((int)outsideRaw.X, (int)outsideRaw.Y) : null;
                Vector3? floor = zone == null ? null : nav.GetClosestPoint(zone, at, 64, 64, 64, nav.DefaultFilters);
                if (floor == null) { rows.Add($"O1 {at.X:0},{at.Y:0}: no floor (zone {(zone == null ? "none" : zone.ID.ToString())})"); continue; }
                bool planned = Plans(allDoors, region, floor.Value, hurbury, out int q1);
                Vector3? outside = haveGate && outsideZone == zone ? sursNav.GetClosestPoint(zone, outsideRaw, 96, 96, 512, nav.DefaultFilters) : null;
                string escape = "no-outside";
                string after = "";
                if (outside != null)
                {
                    bool ok = AutonomousKeepPocketEscape.TryEscape(sursNav, zone, at, outside.Value,
                        AutonomousKeepPocketEscape.FailuresBeforeEscape, out Vector3 landed);
                    escape = ok ? $"to z{landed.Z:0}(+{landed.Z - floor.Value.Z:0})" : "none";
                    if (ok) after = Plans(allDoors, region, landed, hurbury, out _) ? " lands-routes" : " lands-no-route";
                    if (!ok) failures.Add($"O1 {at.X:0},{at.Y:0}: no escape");
                    else if (after != " lands-routes") failures.Add($"O1 {at.X:0},{at.Y:0}: the landing floor does not route");
                }
                else failures.Add($"O1 {at.X:0},{at.Y:0}: no outside anchor in the origin's zone");
                if (planned) failures.Add($"O1 {at.X:0},{at.Y:0}: the origin routes (not a pocket)");
                rows.Add($"O1 {at.X:0},{at.Y:0}: floor z{floor.Value.Z:0} inside={AutonomousKeepPocketEscape.InsideWalls(sursbrooke, ring, at)} " +
                         $"sameZone={outsideZone == zone} plan={planned}({q1}q) escape={escape}{after}");
            }

            // 2. The 518k,368k area: a floor scan (every 192 over +-1536, every floor of a column) and the planner.
            var scanned = new List<(Vector3 F, bool Ok)>();
            for (float dx = -1536; dx <= 1536; dx += 192)
            for (float dy = -1536; dy <= 1536; dy += 192)
            {
                float x = 518000 + dx, y = 368000 + dy;
                Zone zone = region.GetZone((int)x, (int)y);
                if (zone == null) continue;
                var found = new List<Vector3>();
                for (float z = 1000; z <= 12000; z += 96)
                {
                    Vector3? f = nav.GetClosestPoint(zone, new(x, y, z), 16, 16, 48, nav.DefaultFilters);
                    if (f.HasValue && Vector2.Distance(new(f.Value.X, f.Value.Y), new(x, y)) <= 24 && found.All(o => Math.Abs(o.Z - f.Value.Z) >= 24))
                        found.Add(f.Value);
                }
                foreach (var f in found) scanned.Add((f, false));
            }
            Zone areaZone = region.GetZone(518000, 368000);
            rows.Add($"O2 zone={(areaZone == null ? "none" : $"{areaZone.ID} {areaZone.Description}")} floors={scanned.Count}");
            int ok2 = 0, bad2 = 0, escapes = 0, unrouted = 0;
            bool diagnosed = false;
            int shelfLanded = 0;
            var samples = new List<string>();
            // The target keep's exterior anchor, as the runtime step takes it (the outer gate's outside point, in the same zone).
            var hurDoors = doors.Where(d => Math.Abs(d.At.X - hurbury.X) < 2500 && Math.Abs(d.At.Y - hurbury.Y) < 2500).ToList();
            Assert.That(AutonomousKeepPocketEscape.TryOutsidePoint(hurbury, hurDoors, out Vector3 hurOutsideRaw, out _), Is.True, "Caer Hurbury's outer gate");
            Zone hurZone = region.GetZone((int)hurOutsideRaw.X, (int)hurOutsideRaw.Y);
            rows.Add($"O2 Hurbury anchor zone={(hurZone == null ? "none" : hurZone.ID.ToString())} sameZoneAsArea={hurZone == areaZone}");
            Assert.That(hurZone, Is.SameAs(areaZone), "Caer Hurbury's exterior anchor is in the 518k,368k zone");
            Vector3? hurOutside = allDoors.GetClosestPoint(hurZone, hurOutsideRaw, 96, 96, 512, nav.DefaultFilters);
            Assert.That(hurOutside, Is.Not.Null, "a floor outside Caer Hurbury's outer gate");
            // Plan from a bounded sample of floors (every 3rd) to keep the run short.
            for (int i = 0; i < scanned.Count; i += 3)
            {
                var f = scanned[i].F;
                if (Plans(allDoors, region, f, hurbury, out _)) { ok2++; continue; }
                bad2++;
                Zone zone = region.GetZone((int)f.X, (int)f.Y);
                bool landed = AutonomousKeepPocketEscape.TryStrandedEscape(allDoors, zone, f, hurbury, hurOutside.Value,
                    AutonomousKeepPocketEscape.FailuresBeforeEscape, out Vector3 landing);
                bool routes = landed && Plans(allDoors, region, landing, hurbury, out _);
                if (routes) escapes++;
                if (routes && Math.Abs(f.X - 518758) < 16 && f.Z < 10000) shelfLanded++;
                // The shelf floors along x 518758 (z 9763-9959, the rc.6 "518k,368k" origin) must land and route. The summit floors
                // east of them (x >= 518960, z 10.6k-12.5k) have no floor with a way out within the reach: reported, left to the retry.
                bool shelf = Math.Abs(f.X - 518758) < 16 && f.Z < 10000;
                if (!landed && !shelf) rows.Add($"O2 summit floor, no landing within {AutonomousKeepPocketEscape.StrandedReach}: {f.X:0},{f.Y:0},{f.Z:0}");
                if (!landed)
                {
                    if (shelf) failures.Add($"O2 {f.X:0},{f.Y:0},{f.Z:0}: no landing floor within {AutonomousKeepPocketEscape.StrandedReach}");
                    if (!diagnosed)
                    {
                        diagnosed = true;
                        var near = AutonomousKeepPocketEscape.NearbyFloors(allDoors, zone, f);
                        var leads = near.Where(c => AutonomousKeepPocketEscape.HasPlannedWayOut(allDoors, zone, c, hurbury, hurOutside.Value))
                            .OrderBy(c => Vector3.DistanceSquared(c, f)).ToList();
                        var nearestLead = leads.Count > 0 ? $"{leads[0].X:0},{leads[0].Y:0},{leads[0].Z:0} rank {near.OrderBy(c => Vector3.DistanceSquared(c, f)).ToList().IndexOf(leads[0])}" : "none";
                        bool corridorOnly = AutonomousZoneItinerary.HasCompleteCorridor(allDoors, zone, f, hurOutside.Value);
                        bool resolves = AutonomousRvrApproach.TryResolve(allDoors, zone, f, hurbury, out Vector3 approach);
                        rows.Add($"O2 diag-own corridor-to-anchor={corridorOnly} tryResolve={resolves}{(resolves ? $" approach={approach.X:0},{approach.Y:0},{approach.Z:0}" : "")}");
                        rows.Add($"O2 diag {f.X:0},{f.Y:0},{f.Z:0}: candidates={near.Count} withWayOut={leads.Count} nearest={nearestLead} flat-reach-ok={leads.Count(c => Vector2.Distance(new(c.X, c.Y), new(f.X, f.Y)) <= AutonomousKeepPocketEscape.StrandedReach)}");
                    }
                }
                else if (!routes) { unrouted++; rows.Add($"O2 landing {landing.X:0},{landing.Y:0},{landing.Z:0} from {f.X:0},{f.Y:0},{f.Z:0} has a corridor to the exterior anchor but the planner does not route"); }
                if (samples.Count < 4 && landed)
                    samples.Add($"{f.X:0},{f.Y:0},{f.Z:0}->{landing.X:0},{landing.Y:0},{landing.Z:0} (flat {Vector2.Distance(new(f.X, f.Y), new(landing.X, landing.Y)):0}, dz {landing.Z - f.Z:0}, routes {routes})");
            }
            if (shelfLanded < 4) failures.Add($"O2: only {shelfLanded} of the 4 shelf floors along x 518758 landed on a floor that routes");
            // A corridor to the anchor is the runtime's test, the planner the bot's: a few landings may still not plan (bounded: one in five).
            if (unrouted * 5 > Math.Max(1, bad2)) failures.Add($"O2: {unrouted} of {bad2} landing floors do not route");
            rows.Add($"O2 sampled routes={ok2} cutoff={bad2} landed-and-routes={escapes} e.g. {string.Join("; ", samples)}");
        }
        finally
        {
            foreach (var zone in loaded) LocalPathfindingMgr.UnloadNavMesh(zone);
            Environment.CurrentDirectory = previous;
        }
        foreach (string row in rows) { TestContext.Progress.WriteLine(row); TestContext.WriteLine(row); }
        string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary))
            File.AppendAllLines(summary, new[] { "### UT_KeepPocket1130 (#1130)", "```" }.Concat(rows).Append("```"));
        Assert.That(failures, Is.Empty, string.Join(" | ", failures) + " || " + string.Join(" | ", rows));
    }
}
