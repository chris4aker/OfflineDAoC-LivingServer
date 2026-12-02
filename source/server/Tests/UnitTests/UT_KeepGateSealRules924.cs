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

        [Test]
        public void CaledonsGateTakesTheLineSquareToItsKeep()
        {
            const int caledon = KeepGateSeal.CaledonOuterGate, berkstead = 14078701;
            // The door's heading (0) faces +Y; its keep lies along +X, so Caledon's rule line is x = 1000.
            Vector2 keep = new(2500, 1000);
            Assert.That(KeepGateSeal.FacesKeepCentre(caledon), Is.True);
            Assert.That(KeepGateSeal.FacesKeepCentre(berkstead), Is.False);
            Assert.That(KeepGateSeal.RuleAxis(caledon, Door, 0, keep).X, Is.EqualTo(1).Within(1e-5));
            Assert.That(KeepGateSeal.RuleAxis(caledon, Door, 0, null).Y, Is.EqualTo(1).Within(1e-5), "no keep: the heading");
            Assert.That(KeepGateSeal.RuleAxis(berkstead, Door, 0, keep).Y, Is.EqualTo(1).Within(1e-5));

            // In from the side, along the door's own line: crosses the keep-facing line 100 from the spot.
            Vector3 a = new(800, 1100, 500), b = new(1200, 1100, 500);
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, a, b), Is.True);
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, b, a), Is.True, "either way");
            Assert.That(KeepGateSeal.StepBlockedBy(berkstead, Door, 0, keep, a, b), Is.False, "Berkstead's own line is not crossed");

            // The half-width is pinned: 230 from the spot blocks, 250 does not.
            Assert.That(KeepGateSeal.HalfWidth(caledon), Is.EqualTo(240));
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(800, 1230, 500), new(1200, 1230, 500)), Is.True);
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(800, 1250, 500), new(1200, 1250, 500)), Is.False);
            Assert.That(KeepGateSeal.Reach(caledon), Is.EqualTo(240));
            Assert.That(KeepGateSeal.Reach(berkstead), Is.EqualTo(KeepGateSeal.CrossingHalfWidth));

            // Standing at the gate and walking away, or along it on either side, never crosses.
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(950, 1000, 500), new(400, 1000, 500)), Is.False, "away, outside");
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(1150, 700, 500), new(1150, 1300, 500)), Is.False, "along, inside");
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(850, 700, 500), new(850, 1300, 500)), Is.False, "along, outside");
            Assert.That(KeepGateSeal.StepBlockedBy(caledon, Door, 0, keep, new(800, 1100, 900), new(1200, 1100, 900)), Is.False, "on the wall top");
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
