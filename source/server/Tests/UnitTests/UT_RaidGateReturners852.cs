using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using W = DOL.GS.RealmRaidReturnWave;
using G = DOL.GS.RealmRaidGateReturners;

namespace DOL.UnitTests
{
    /// <summary>
    /// #852 (rc.5 PC log, build e3e9016370dd, 2026-12-03): Aidon the Archwizard, fought as a route gate in the Hall of the Corrupt
    /// on the walk to Summoner's Hall, ran one attempt for 2,270 s (<c>engaged=64 fallen=64 deaths=526 rezzed=73 lowest=82</c>).
    /// The gate's #850 hold (tether, and 82A's five minutes without a new low) was worked out but never read: the way in and the
    /// raiders' views asked only the dungeon's own route, and only outside a gate. They now ask the route that is the raid's
    /// fight. Tests only: not yet seen on the owner's PC.
    /// </summary>
    [TestFixture]
    public class UT_RaidGateReturners852
    {
        [Test]
        public void OutsideAGateTheDungeonRouteDecidesAsBefore()
        {
            Assert.That(G.HeldBy(false, false, true), Is.True);
            Assert.That(G.HeldBy(false, false, false), Is.False);
            Assert.That(G.HeldBy(false, true, false), Is.False, "no gate: a stale gate hold is never read");
        }

        [Test]
        public void DuringAGateTheGatesAttemptDecides()
        {
            Assert.That(G.HeldBy(true, true, false), Is.True, "Aidon: no new low for five minutes holds the returners");
            Assert.That(G.HeldBy(true, false, true), Is.False, "the dungeon route's stale hold is not the gate's");
            Assert.That(G.HeldBy(true, false, false), Is.False);
        }

        [Test]
        public void AidonsAttemptReplayHoldsOnceThe82AClockRuns()
        {
            // His lowest was 82%: with no new low for five minutes inside his tether the gate holds (82A), and the way in reads it.
            bool gateHeld = DOL.GS.RealmRaidDungeonRoute.HoldsReturnersStalled(true, false, false, 5 * 60_000);
            Assert.That(gateHeld, Is.True);
            Assert.That(W.WhileReturnersHeld(W.Step.Go, 10, 4, G.HeldBy(true, gateHeld, false)), Is.EqualTo(W.Step.Gather));
        }

        [Test]
        public void TheWayInAndTheViewsAskTheActiveRoute()
        {
            string raid = Source("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs");
            Assert.That(raid, Does.Contain("bool held = RealmRaidGateReturners.HeldBy(raid.Transit != null, raid.Transit?.ReturnersHeld == true, route.ReturnersHeld);"));
            Assert.That(raid, Does.Contain("ActiveRoute(raid) is { } route && bot.CurrentRegionID == route.Region && route.HoldsReturner(bot)) return ReturnHoldView(raid, route);"));
            Assert.That(raid, Does.Not.Contain("bool held = raid.Transit == null && route.ReturnersHeld;"));
            // Review of #1015: a gate's hold never notes the dungeon route's walking wave as its returners.
            Assert.That(raid, Does.Contain("if (held && raid.Transit == null && raid.Walk is { } walking) route.NoteReturning("));
        }

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }
    }
}
