using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1003, owner decision A (2026-12-03): a bot logged stuck on a known navmesh island inside a dungeon is moved back
    /// onto the connected mesh; no navmesh is changed. Krondon (region 61): every rc.5 dungeon RVR_FRONTIER_WAIT_LONG (26
    /// rows at 31399,35370 / 31354,35370 / 31421,35313) stood on one 4-polygon floor of navmesh-v1's zone061.nav that a
    /// reach flood from the way in (33013,31379,15704) never reaches; tools/navmesh/dfprobe found its points at x 31,310-
    /// 31,440, y 35,270-35,380, and the escape (31399,35235,15199) on the connected floor beside it, with a complete
    /// corridor to the way in. The audited terminal-pocket entry moves only a bot that is really on that floor. Tests only:
    /// not seen on the owner's PC yet.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_KrondonIsland1003
    {
        private static readonly Vector3[] LoggedSpots = { new(31399, 35370, 15199), new(31354, 35370, 15193), new(31421, 35313, 15206) };
        private static readonly Vector3 Escape = new(31399, 35235, 15199);
        private static readonly Vector3 WayIn = new(33013, 31379, 15704);

        /// <summary>Two components: the island (its probed footprint, 15,193-15,206) and Krondon's connected floor.</summary>
        private sealed class IslandMesh : PathfindingMgrBase
        {
            public static bool OnIsland(Vector3 p) =>
                p.X is >= 31310 and <= 31440 && p.Y is >= 35270 and <= 35380 && p.Z is >= 15180 and <= 15220;

            public override bool IsAvailable => true;
            public override bool HasNavmesh(Zone zone) => true;
            public override Vector3? GetClosestPoint(Zone zone, Vector3 position, float xRange, float yRange,
                float zRange, EDtPolyFlags[] filters) => position;

            public override PathfindingResult GetPathStraight(Zone zone, Vector3 from, Vector3 to,
                EDtPolyFlags[] filters, Span<WrappedPathfindingNode> nodes)
            {
                nodes[0] = new(from, EDtPolyFlags.Walk);
                if (OnIsland(from) != OnIsland(to))
                    return new(PathfindingStatus.NoPathFound, 1);
                nodes[1] = new(to, EDtPolyFlags.Walk);
                return new(PathfindingStatus.PathFound, 2);
            }
        }

        private static Region Region(ushort id)
        {
            var region = (Region)RuntimeHelpers.GetUninitializedObject(typeof(Region));
            typeof(Region).GetField("m_regionData", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(region, new RegionData { Id = id });
            var zone = new Zone(region, 61, "Krondon", 0, 0, 65536, 65536, 61, true, 0, false, 0, 0, 0, 0, 0);
            typeof(Region).GetField("m_zones", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(region, new List<Zone> { zone });
            return region;
        }

        [Test]
        public void EveryLoggedSpotIsMovedToTheConnectedFloor()
        {
            var mesh = new IslandMesh();
            Region krondon = Region(61);
            Assert.Multiple(() =>
            {
                Assert.That(IslandMesh.OnIsland(Escape), Is.False, "the escape is on the connected floor");
                Assert.That(IslandMesh.OnIsland(WayIn), Is.False, "the witness is the way in");
                foreach (Vector3 spot in LoggedSpots)
                {
                    Assert.That(IslandMesh.OnIsland(spot), Is.True, $"{spot} is on the island");
                    Assert.That(AutonomousRouteHotspotRepair.TryGetImmediateEscape(mesh, krondon, 61, spot, out Vector3 escape),
                        Is.True, $"{spot} is moved");
                    Assert.That(escape, Is.EqualTo(Escape));
                }
            });
        }

        [Test]
        public void OnlyTheIslandIsMoved()
        {
            var mesh = new IslandMesh();
            Region krondon = Region(61);
            Assert.Multiple(() =>
            {
                // Connected floor of the same room at the same height, inside the 120-unit circle (dfprobe: reached).
                Assert.That(AutonomousRouteHotspotRepair.TryGetImmediateEscape(mesh, krondon, 61,
                    new(31450, 35370, 15199), out _), Is.False, "a bot on the connected floor is never moved");
                Assert.That(AutonomousRouteHotspotRepair.TryGetImmediateEscape(mesh, krondon, 61,
                    new(31399, 35370, 15299), out _), Is.False, "outside the island's height band");
                Assert.That(AutonomousRouteHotspotRepair.TryGetImmediateEscape(mesh, krondon, 61,
                    new(31374, 35460, 15199), out _), Is.False, "outside the measured circle");
                Assert.That(AutonomousRouteHotspotRepair.TryGetImmediateEscape(mesh, Region(1), 1,
                    LoggedSpots[0], out _), Is.False, "the same coordinates in another region");
            });
        }
    }
}
