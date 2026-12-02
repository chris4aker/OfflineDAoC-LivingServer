using System.Diagnostics;
using System.Linq;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #599 step 5b: the RvR fight rehearsal's scenario 8 (#520): the realm's zerg of three eights (24) meets the other realm's
    /// battlegroup of two eights (16) with the shipped settings. What this asserts is the harness: both forces formed at their
    /// sizes, their support rosters never mix, the services threw nothing, and the same seed gives the same row and the same trace (#605 step 1).
    /// The row (the shared calls, the first CC and deaths, the called share, the realm abilities, kills, and step 6's cross-group
    /// CC and mez-break counts) is printed, not judged. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_RvrForceRehearsal599
    {
        private const int Seed = 520;

        [Test]
        public void Scenario8_TheZergMeetsABattlegroup_TwentyFourVersusSixteen()
        {
            var clock = Stopwatch.StartNew();
            Util.DiagDraws.Clear(); Util.DiagOn = true;
            RvrForceRehearsal.ZergVsBattlegroupResult first = RvrForceRehearsal.ZergVsBattlegroup(Seed);
            var d1 = Util.DiagDraws.ToList(); Util.DiagDraws.Clear();
            foreach (string line in first.Detail)
                TestContext.Out.WriteLine("  " + line);
            TestContext.Out.WriteLine(first.Row);
            TestContext.Out.WriteLine($"  (wall time {clock.Elapsed.TotalSeconds:0.0}s)");
            TestContext.Progress.WriteLine(first.Row);
            RvrForceRehearsal.ZergVsBattlegroupResult again = RvrForceRehearsal.ZergVsBattlegroup(Seed);
            var d2 = Util.DiagDraws.ToList(); Util.DiagOn = false;
            int k = 0; while (k < d1.Count && k < d2.Count && d1[k] == d2[k]) k++;
            TestContext.Progress.WriteLine($"DIAG draws first={d1.Count} again={d2.Count} part at {k}");
            for (int j = System.Math.Max(0, k - 3); j < k + 6; j++)
            {
                if (j < d1.Count) TestContext.Progress.WriteLine($"DIAG1 {j}: {d1[j]}");
                if (j < d2.Count) TestContext.Progress.WriteLine($"DIAG2 {j}: {d2[j]}");
            }
            string parted = RvrFightRecorder.FirstDifference(first.Trace, again.Trace);
            TestContext.Out.WriteLine(again.Row == first.Row ? "  repeat (same seed): same row" : "  repeat (same seed): differs:\n" + again.Row);
            TestContext.Out.WriteLine("  repeat (same seed): " + (parted ?? $"same trace ({first.Trace.Count} lines)"));
            TestContext.Progress.WriteLine(again.Row == first.Row ? "  repeat: same row" : "  repeat: " + again.Row);
            Assert.Multiple(() =>
            {
                Assert.That(first.Albion.Id, Does.StartWith("zerg-albion-"), "72 free: Albion's three eights form the realm's zerg: " + first.Row);
                Assert.That(first.Albion.Members, Has.Count.EqualTo(3), "three groups, the one beyond the battlegroup's link included");
                Assert.That(first.Albion.Heads, Is.EqualTo(24));
                Assert.That(first.Midgard.Id, Does.StartWith("bgrp-midgard-"), "16 free, under the floor: Midgard's two eights form a battlegroup: " + first.Row);
                Assert.That(first.Midgard.Members, Has.Count.EqualTo(2), "two groups");
                Assert.That(first.Midgard.Heads, Is.EqualTo(16));
                Assert.That(first.Albion.RosterSizes, Is.EqualTo(new[] { 24 }), "every Albion bot shares one roster of 24");
                Assert.That(first.Midgard.RosterSizes, Is.EqualTo(new[] { 16 }), "every Midgard bot shares one roster of 16");
                Assert.That(first.Albion.OtherRealmInRosters, Is.Zero, "no Midgard bot in an Albion roster");
                Assert.That(first.Midgard.OtherRealmInRosters, Is.Zero, "no Albion bot in a Midgard roster");
                Assert.That(first.Row, Does.Contain(" xgroup_cc_dupes=Alb:").And.Contain(" xgroup_mez_breaks=Alb:"),
                    "the row has step 6's evidence");
                Assert.That(first.Errors + again.Errors, Is.Zero, "no service threw");
            });
            // #605 step 1: the same seed, the same fight. The row alone can stay the same while the fight drifts (a combat-movement
            // draw put back on Random.Shared moved a bot by 50 units and left this row unchanged on PR #990's mutation run), so the
            // trace (every cast, hit, death, and each living's spot once a second) must match too.
            Assert.That(again.Row, Is.EqualTo(first.Row),
                $"the same seed gives the same row; {parted ?? "the traces are the same"}\nfirst: {first.Row}\nagain: {again.Row}");
            Assert.That(parted, Is.Null, $"the same seed gives the same trace\nfirst: {first.Row}");
        }
    }
}
