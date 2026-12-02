using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Issue #924 step 2 (owner decision 130A): the keep gate seal's rules without a navmesh. The per-keep off list, the
    /// crossing test the live mover uses for doors the navmesh does not know, and the gate-width polygon search on a fake
    /// mesh. Tests only; the navmesh measure is UT_KeepGateSeal924 in the navmesh job.
    /// </summary>
    [TestFixture]
    public class UT_KeepGateSealRules924
    {
        [Test]
        public void TheOffListNamesKeepsOrDoors()
        {
            Assert.That(KeepGateSeal.IsListedOff("", 52, 14078403), Is.False);
            Assert.That(KeepGateSeal.IsListedOff(null, 52, 14078403), Is.False);
            Assert.That(KeepGateSeal.IsListedOff("52", 52, 14078403), Is.True, "a keep id");
            Assert.That(KeepGateSeal.IsListedOff("14078403", 52, 14078403), Is.True, "a door id");
            Assert.That(KeepGateSeal.IsListedOff(" 51 ; 53,  14078404 ", 52, 14078403), Is.False, "other keeps and doors");
            Assert.That(KeepGateSeal.IsListedOff("x, 52", 52, 14078403), Is.True, "junk is skipped");
            Assert.That(KeepGateSeal.IsListedOff("52", null, 14078403), Is.False, "a door without a keep matches only its id");
        }

        [Test]
        public void TheWallRunsAcrossTheWayThrough()
        {
            foreach (ushort heading in new ushort[] { 0, 512, 1024, 2048, 3090, 4095 })
            {
                Vector2 through = KeepGateSeal.ThroughAxis(heading), wall = KeepGateSeal.WallAxis(heading);
                Assert.That(Vector2.Dot(through, wall), Is.EqualTo(0).Within(1e-5), $"heading {heading}");
                Assert.That(wall.Length(), Is.EqualTo(1).Within(1e-5));
            }
            // Heading 0: through the door is +Y, so the wall runs along X.
            Assert.That(KeepGateSeal.ThroughAxis(0).Y, Is.EqualTo(1).Within(1e-5));
            Assert.That(Math.Abs(KeepGateSeal.WallAxis(0).X), Is.EqualTo(1).Within(1e-5));
        }

        private static readonly Vector3 Door = new(1000, 1000, 500);

        [Test]
        public void AWalkThroughTheOpeningCrossesTheDoor()
        {
            // Heading 0: the opening runs along X; through it is along Y.
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 500), new(1000, 1200, 500)], Door, 0), Is.True, "straight through");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1100, 800, 500), new(1100, 1200, 500)], Door, 0), Is.True, "through, off centre");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 500), new(1000, 1000, 500), new(1000, 1200, 500)], Door, 0), Is.True,
                "a corner on the door's line");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 520), new(1000, 1200, 480)], Door, 0), Is.True, "a little height");
        }

        [Test]
        public void AWalkBesideOrAboveTheDoorDoesNotCrossIt()
        {
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1300, 800, 500), new(1300, 1200, 500)], Door, 0), Is.False, "past the opening");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(800, 980, 500), new(1200, 980, 500)], Door, 0), Is.False, "along the wall");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 500), new(1000, 990, 500)], Door, 0), Is.False, "stops short");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 900), new(1000, 1200, 900)], Door, 0), Is.False, "on the wall top");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(1000, 800, 500)], Door, 0), Is.False, "one point");
            Assert.That(KeepGateSeal.WalkCrossesDoor(null, Door, 0), Is.False);
        }

        [Test]
        public void TheSegmentTestMatchesTheWalkTest()
        {
            Vector3 a = new(1000, 800, 500), b = new(1000, 1200, 500), c = new(1300, 1200, 500);
            Assert.That(KeepGateSeal.SegmentCrossesDoor(a, b, Door, 0), Is.True);
            Assert.That(KeepGateSeal.SegmentCrossesDoor(b, a, Door, 0), Is.True, "either way through");
            Assert.That(KeepGateSeal.SegmentCrossesDoor(new(1300, 800, 500), c, Door, 0), Is.False);
            Assert.That(KeepGateSeal.SegmentCrossesDoor(a, b, Door, 0, halfWidth: 160, height: 1), Is.True);
            Assert.That(KeepGateSeal.SegmentCrossesDoor(new(1000, 800, 520), new(1000, 1200, 520), Door, 0, height: 10), Is.False);
        }

        // Caer Caledon's gate 01 as the world has it (door 250000301 at 32673,39237,3783, heading 2665; keep 31's centre).
        private static readonly Vector3 CaledonGate = new(32673, 39237, 3783);
        private static readonly Vector2 CaledonKeep = new(33089, 38271);
        private static bool Caledon(params Vector3[] walk) =>
            KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, CaledonGate, 2665, CaledonKeep, walk);

        /// <summary>#955 re-review 2: the nine floors inside the walls just behind the gate (run 46797855456), z 3722; re-review 3:
        /// three more east of it (run 46809748107).</summary>
        public static readonly Vector3[] CaledonInsideFloors =
        [
            new(32836, 39264, 3722), new(32820, 39300, 3722), new(32803, 39332, 3722), new(32783, 39284, 3722), new(32767, 39321, 3722),
            new(32746, 39269, 3722), new(32733, 39304, 3722), new(32710, 39253, 3722), new(32677, 39234, 3722),
            new(32578, 39059, 3722), new(32589, 39027, 3722), new(32557, 39016, 3722),
        ];

        [Test]
        public void CaledonsGateTakesTheFaceTest()
        {
            Assert.That(KeepGateSeal.TakesFaceTest(KeepGateSeal.CaledonOuterGate), Is.True);
            Assert.That(KeepGateSeal.TakesFaceTest(14078701), Is.False, "Berkstead takes the line test");
            Assert.That(KeepGateSeal.Reach(KeepGateSeal.CaledonOuterGate), Is.EqualTo(KeepGateSeal.FaceReach));
            Assert.That(KeepGateSeal.FaceReach, Is.EqualTo(516).Within(1), "the upper face's far end, (420, 300) in the gate's frame");
            Assert.That(KeepGateSeal.Reach(14078701), Is.EqualTo(KeepGateSeal.CrossingHalfWidth));
        }

        [Test]
        public void CaledonsInsideFloorsWalkToTheKeepPastTheShutGate()
        {
            Vector3 keep = new(CaledonKeep.X, CaledonKeep.Y, 3722);
            foreach (Vector3 floor in CaledonInsideFloors)
                Assert.That(Caledon(floor, keep), Is.False, $"{floor} is inside the walls");
            Assert.That(Caledon(new(32836, 39264, 3722), new(32677, 39234, 3722)), Is.False, "along the low floor inside");
            Assert.That(Caledon(new(32741, 39179, 3786), new(CaledonKeep.X, CaledonKeep.Y, 3786)), Is.False, "the gate's level, inside");
        }

        [Test]
        public void CaledonsShutGateBlocksWalksThatGetIn()
        {
            Assert.That(Caledon(new(32584, 39242, 3722), new(32768, 39105, 3721)), Is.True, "from the outside floor at 1,095 from the centre");
            Assert.That(Caledon(new(32539, 39113, 3721), new(32665, 39219, 3721), new(32768, 39105, 3721)), Is.True,
                "along the outside of the wall, then in under the gate");
            Assert.That(Caledon(new(32768, 39315, 3785), new(32768, 39337, 3721)), Is.True, "down from the gate's outer apron to the floor under it");
            Assert.That(Caledon(new(32521, 39084, 3723), new(32578, 39059, 3722)), Is.True, "east of the gate: outside floor to the inside one beyond the wall");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(32768, 39315, 3785), new(32768, 39337, 3721)], CaledonGate, 2665), Is.False,
                "the door's own line misses that one");
            // A long step from past the face's end along the wall (not judged as a point) still crosses the face inward.
            Assert.That(KeepGateSeal.FaceSide(new(455, -265), -61), Is.Zero);
            Assert.That(Caledon(new(32150, 39300, 3722), new(32768, 39105, 3721)), Is.True, "across the face from past its end");
        }

        [Test]
        public void CaledonsShutGatePassesWalksOutside()
        {
            Assert.That(Caledon(new(32646, 39400, 3725), new(32583, 39547, 3720)), Is.False, "walking away from the gate");
            Assert.That(Caledon(new(32694, 39290, 3779), new(32615, 39473, 3722)), Is.False, "from the gate's apron, away");
            Assert.That(Caledon(new(32615, 39473, 3722), new(32882, 39763, 3713)), Is.False, "along the outer face");
            Assert.That(Caledon(new(32768, 39337, 3721), new(32768, 39315, 3785)), Is.False, "out: the face test is one way");
            Assert.That(Caledon(new(32584, 39242, 4105), new(32768, 39105, 4105)), Is.False, "on the wall top");
        }

        [Test]
        public void TheFaceSidesFollowTheFloors()
        {
            // The same spot is outside on the gate's level and inside on the floor under it (the gateway's two floors).
            Vector2 p = new(-120, -34);
            Assert.That(KeepGateSeal.FaceSide(p, 2), Is.EqualTo(1), "gate level: outside the face");
            Assert.That(KeepGateSeal.FaceSide(p, -62), Is.EqualTo(-1), "low floor: inside");
            Assert.That(KeepGateSeal.FaceSide(new(0, -200), -62), Is.EqualTo(1));
            Assert.That(KeepGateSeal.FaceSide(new(0, 200), 2), Is.EqualTo(-1));
            Assert.That(KeepGateSeal.FaceSide(new(500, 0), 2), Is.Zero, "past the face's ends");
            Assert.That(KeepGateSeal.FaceSide(new(420, 0), 2), Is.Zero, "at the face's last t");
            Assert.That(KeepGateSeal.FaceSide(new(0, 0), 300), Is.Zero, "too high");
            Assert.That(KeepGateSeal.LowFloorBelow, Is.EqualTo(45));
        }

        [Test]
        public void WithNoKeepCaledonFallsBackToTheLineTest()
        {
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, Door, 0, null, [new(1150, 800, 500), new(1150, 1200, 500)]),
                Is.True, "150 beside the spot");
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, Door, 0, null, [new(1300, 800, 500), new(1300, 1200, 500)]),
                Is.False, "300 beside the spot");
        }

        [Test]
        public void OnlyACrossingOfTheDoorsOwnLineIsOfferedForPassing()
        {
            var door = (GameDoor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameDoor));
            door.X = 1000; door.Y = 1000; door.Z = 500; door.Heading = 0;
            Assert.That(KeepGateSeal.StepCrossesOwnLine(door, new(1000, 800, 500), new(1000, 1200, 500)), Is.True);
            Assert.That(KeepGateSeal.StepCrossesOwnLine(door, new(1200, 800, 500), new(1200, 1200, 500)), Is.False, "200 beside it");
            Assert.That(KeepGateSeal.StepCrossesOwnLine(door, new(800, 1100, 500), new(1200, 1100, 500)), Is.False, "along it");
        }

        /// <summary>A fake mesh: Door polygons on a grid of 32-wide cells, each cell its own polygon id.</summary>
        private static Func<Vector3, IReadOnlyList<ulong>> Cells(Func<int, int, bool> door)
        {
            return point =>
            {
                var found = new List<ulong>();
                Vector3 h = KeepGateSeal.SampleHalfExtents;
                for (int cx = (int)Math.Floor((point.X - h.X) / 32); cx <= (int)Math.Floor((point.X + h.X) / 32); cx++)
                for (int cy = (int)Math.Floor((point.Y - h.Y) / 32); cy <= (int)Math.Floor((point.Y + h.Y) / 32); cy++)
                    if (door(cx, cy)) found.Add((ulong)((cx + 10000) * 100000 + cy + 10000));
                return found;
            };
        }

        private static int CellX(ulong poly) => (int)(poly / 100000) - 10000;

        [Test]
        public void TheSearchTakesTheWholeGateAndStopsAtItsEnds()
        {
            // A gate 320 wide along X (cells 26..36 at row y 31) round the door at 1000,1000.
            var mesh = Cells((x, y) => y == 31 && x >= 26 && x <= 36);
            var polys = KeepGateSeal.GatePolys(Door, 0, mesh, []);
            Assert.That(polys.Select(CellX).OrderBy(x => x), Is.EqualTo(Enumerable.Range(26, 11)), "every cell of the opening");

            // A second Door strip beyond a gap belongs to something else: cell 37 lies within MaxHalfWidth (about 200 from the
            // door), so only the two-empty-columns rule stops the search before it.
            var gapped = Cells((x, y) => y == 31 && (x >= 29 && x <= 33 || x == 37));
            Assert.That(Math.Abs(37 * 32 + 16 - Door.X), Is.LessThan(KeepGateSeal.MaxHalfWidth), "the strip is within reach");
            Assert.That(KeepGateSeal.GatePolys(Door, 0, gapped, []).Select(CellX), Has.No.Member(37), "after two empty columns");
        }

        [Test]
        public void TheSearchLeavesOtherDoorsTheirPolygons()
        {
            var mesh = Cells((x, y) => y == 31 && x >= 20 && x <= 42);
            // Taken by another door already.
            ulong taken = mesh(new(1000 + 4 * 32, 1000, 500)).First();
            var polys = KeepGateSeal.GatePolys(Door, 0, mesh, [], p => p == taken);
            Assert.That(polys, Has.No.Member(taken));
            // Another door 192 along the wall: nothing past half way to it.
            var near = KeepGateSeal.GatePolys(Door, 0, mesh, [], null, [new(1192, 1000, 500)]);
            Assert.That(near.Select(CellX).Max(), Is.LessThanOrEqualTo(34), "stops at the other door's opening");
            Assert.That(near.Select(CellX).Min(), Is.LessThanOrEqualTo(25), "the other side is still searched");
            // Polygons the door already holds are not returned again.
            var again = KeepGateSeal.GatePolys(Door, 0, mesh, polys);
            Assert.That(again.Intersect(polys), Is.Empty);
        }

        [Test]
        public void TheSearchIsBounded()
        {
            var endless = Cells((x, y) => y == 31);
            var polys = KeepGateSeal.GatePolys(Door, 0, endless, []);
            float reach = KeepGateSeal.MaxHalfWidth + KeepGateSeal.SampleHalfExtents.X + 32;
            Assert.That(polys.Select(p => Math.Abs(CellX(p) * 32 + 16 - Door.X)).Max(), Is.LessThanOrEqualTo(reach));
        }
    }
}
