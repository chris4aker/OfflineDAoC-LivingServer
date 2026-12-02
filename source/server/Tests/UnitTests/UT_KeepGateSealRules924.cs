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

        /// <summary>Caledon's entry test: the gate at Door, its keep 1,200 behind it along +Y (the ring 1,200, the inner circle
        /// 1,100 from the centre).</summary>
        private static bool Caledon(params Vector3[] walk) =>
            KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, Door, 0, new Vector2(1000, 2200), walk);

        [Test]
        public void CaledonsGateBlocksAWalkThatGoesInAtIt()
        {
            Assert.That(KeepGateSeal.TakesEntryTest(KeepGateSeal.CaledonOuterGate), Is.True);
            Assert.That(KeepGateSeal.TakesEntryTest(14078701), Is.False, "Berkstead takes the line test");
            Assert.That(Caledon(new(1000, 800, 500), new(1000, 1200, 500)), Is.True, "straight in");
            // Along the outside of the wall, then in at the gate: never crosses the door's own line (y = 1000).
            Assert.That(Caledon(new(600, 1020, 500), new(1000, 1020, 500), new(1050, 1150, 500)), Is.True, "along, then in");
            Assert.That(KeepGateSeal.WalkCrossesDoor([new(600, 1020, 500), new(1000, 1020, 500), new(1050, 1150, 500)], Door, 0), Is.False,
                "the line test misses it");
            Assert.That(Caledon(new(1150, 800, 500), new(1150, 1200, 500)), Is.True, "in, 150 beside the spot");
            Assert.That(Caledon(new(1000, 880, 500), new(1000, 1300, 500)), Is.True, "from where an attacker stands at the gate");
        }

        [Test]
        public void CaledonsGatePassesWalksThatDoNotGoInAtIt()
        {
            Assert.That(Caledon(new(1000, 880, 500), new(1000, 300, 500)), Is.False, "standing at the gate, walking away");
            Assert.That(Caledon(new(600, 1150, 500), new(1400, 1150, 500)), Is.False, "inside, along the gate");
            Assert.That(Caledon(new(1000, 1150, 500), new(1300, 1600, 500)), Is.False, "from just inside, further in");
            Assert.That(Caledon(new(600, 850, 500), new(1400, 850, 500)), Is.False, "outside, along the wall");
            Assert.That(Caledon(new(1300, 800, 500), new(1300, 1200, 500)), Is.False, "in, 300 beside the spot: not this gate");
            Assert.That(Caledon(new(1000, 800, 900), new(1000, 1200, 900)), Is.False, "on the wall top");
            Assert.That(Caledon(new(1000, 1200, 500), new(1000, 800, 500)), Is.False, "out through it (the entry test is one way)");
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, Door, 0, null, [new(1300, 800, 500), new(1300, 1200, 500)]),
                Is.False, "no keep: the line test, and 300 beside the spot is past its 160");
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, Door, 0, null, [new(1150, 800, 500), new(1150, 1200, 500)]),
                Is.True, "no keep: the line test, 150 beside the spot");
        }

        [Test]
        public void TheEntryTestsSizesArePinned()
        {
            Assert.That(KeepGateSeal.EntryRadius, Is.EqualTo(200));
            Assert.That(KeepGateSeal.EntryDepth, Is.EqualTo(100));
            Assert.That(KeepGateSeal.EntryMargin, Is.EqualTo(30));
            Assert.That(KeepGateSeal.Reach(KeepGateSeal.CaledonOuterGate), Is.EqualTo(200));
            Assert.That(KeepGateSeal.Reach(14078701), Is.EqualTo(KeepGateSeal.CrossingHalfWidth));
            // The radius: the step goes in 186 from the spot (blocked) and 232 from it (not).
            Assert.That(Caledon(new(1150, 800, 500), new(1150, 1200, 500)), Is.True);
            Assert.That(Caledon(new(1200, 800, 500), new(1200, 1200, 500)), Is.False);
            // The margin: a walk that never got out to the ring less 30 is not blocked.
            Assert.That(Caledon(new(1000, 1040, 500), new(1000, 1200, 500)), Is.False, "from 1,160 out");
            Assert.That(Caledon(new(1000, 1020, 500), new(1000, 1200, 500)), Is.True, "from 1,180 out");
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
