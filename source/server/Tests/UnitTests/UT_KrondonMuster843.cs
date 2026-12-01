using System;
using System.IO;
using DOL.GS;
using NUnit.Framework;
using R = DOL.GS.RealmRaidDungeonRoute;

namespace DOL.UnitTests
{
    /// <summary>
    /// #843: the Krondon realm raid timed out after its first named kills (rc.2 twice, rc.3 once). rc.3 PC log (build
    /// 1226c04e6f56): after Lurfos the Herald the route went on to Orshom Brong and then Krevo Ricik, with all 101 raiders
    /// alive and inside, but each muster sat at 47-49 of 50. Orshom was set aside as stalled at 48 of 50, Krevo held at 49 of
    /// 50, and the raid's 60-minute stall clock ended the raid. Owner decision 2A (2026-11-29): a muster at 90% or more of its
    /// target for 10 minutes starts short, and one below keeps waiting until the stall rule ends it. A queued party's old post
    /// 1,500-2,500 from the muster was neither counted nor walked in from. Pure rules plus the route's wiring; tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_KrondonMuster843
    {
        private const long Minute = 60_000;

        // ---- 2A: the short-start floor and window --------------------------------------------------------------------------

        [Test]
        public void TheFloorIsNinetyPercentRoundedUp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.ShortMusterFloor(50), Is.EqualTo(45), "the owner's example: 45 of 50");
                Assert.That(R.ShortMusterFloor(70), Is.EqualTo(63));
                Assert.That(R.ShortMusterFloor(51), Is.EqualTo(46), "45.9 rounds up: never below 90%");
                Assert.That(R.ShortMusterFloor(8), Is.EqualTo(8), "7.2 rounds up to 8: a small muster needs all of it");
                Assert.That(R.ShortMusterFloor(0), Is.EqualTo(0));
            });
        }

        [Test]
        public void TheWindowIsShortButAtOrOverTheFloor()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.InShortWindow(47, 50), Is.True);
                Assert.That(R.InShortWindow(45, 50), Is.True, "45 of 50 is 90%");
                Assert.That(R.InShortWindow(44, 50), Is.False, "below 90%");
                Assert.That(R.InShortWindow(50, 50), Is.False, "full: the ordinary start");
                Assert.That(R.InShortWindow(0, 0), Is.False);
            });
        }

        // ---- 2A acceptance ---------------------------------------------------------------------------------------------------

        [Test]
        public void AMusterAt47Of50ForTenMinutesEngages()
        {
            var shortMuster = new R.ShortMuster();
            Assert.That(shortMuster.Observe(47, 50, 0), Is.False, "it has just reached 47");
            Assert.That(shortMuster.Observe(47, 50, 9 * Minute), Is.False, "nine minutes is not ten");
            Assert.That(shortMuster.Observe(47, 50, R.ShortMusterMilliseconds), Is.True, "ten minutes at 47 of 50: it engages");
        }

        [Test]
        public void AMusterAt44Of50KeepsWaitingUntilTheStallRuleEndsIt()
        {
            var shortMuster = new R.ShortMuster();
            var progress = new R.MusterProgress();
            for (long now = 0; now < R.MusterStalledMilliseconds; now += Minute)
            {
                Assert.That(shortMuster.Observe(44, 50, now), Is.False, $"never short at minute {now / Minute}");
                Assert.That(R.StallSetsAside(progress.Observe(44, 50, now), R.InShortWindow(44, 50)), Is.False,
                    $"still waiting at minute {now / Minute}");
            }
            long end = R.MusterStalledMilliseconds;
            Assert.That(shortMuster.Observe(44, 50, end), Is.False);
            Assert.That(R.StallSetsAside(progress.Observe(44, 50, end), R.InShortWindow(44, 50)), Is.True,
                "20 minutes with no gain: the stall rule sets it aside, as before");
        }

        [Test]
        public void TheStallDoesNotSetAsideAMusterInsideItsShortWindow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.StallSetsAside(stalled: true, inShortWindow: true), Is.False, "48 of 50 gets its ten minutes");
                Assert.That(R.StallSetsAside(stalled: true, inShortWindow: false), Is.True);
                Assert.That(R.StallSetsAside(stalled: false, inShortWindow: false), Is.False);
            });
        }

        [Test]
        public void LeavingTheWindowStopsTheClock()
        {
            var shortMuster = new R.ShortMuster();
            shortMuster.Observe(46, 50, 0);
            Assert.That(shortMuster.Observe(44, 50, 6 * Minute), Is.False, "a raider fell: below the floor");
            Assert.That(shortMuster.Since, Is.Null);
            Assert.That(shortMuster.Observe(45, 50, 7 * Minute), Is.False, "back in: a new ten minutes");
            Assert.That(shortMuster.Observe(45, 50, 16 * Minute), Is.False);
            Assert.That(shortMuster.Observe(45, 50, 17 * Minute), Is.True);
            shortMuster.Reset();
            Assert.That(shortMuster.Since, Is.Null, "a pull or a new target resets it");
        }

        // ---- the rc.3 Krondon timeline: the route goes on after the first named falls ------------------------------------

        /// <summary>
        /// rc.3, after Lurfos the Herald fell, the route mustered for the next named with 101 living raiders. The need is 70%
        /// (70) for 20 minutes and then half (50). The muster reached 48 at minute 5 and gained nobody after that. Before 2A the
        /// stall set it aside at minute 25 (20 minutes after its best) with 48 of 50. Now the short window opens at minute 20,
        /// when the need drops to 50, and the raid goes in at minute 30: the next named is fought.
        /// </summary>
        [Test]
        public void AfterTheFirstNamedFallsTheNextNamedsMusterAt48Of50Engages()
        {
            const int living = 101;
            var progress = new R.MusterProgress();
            var shortMuster = new R.ShortMuster();
            long? setAside = null, engaged = null, setAsideBefore2A = null;
            for (long now = 0; now <= 60 * Minute && engaged == null && setAside == null; now += Minute)
            {
                int mustered = now < 5 * Minute ? (int)(now / Minute) * 9 : 48;
                int needed = R.FinalMusterNeeded(living, now);
                bool stalled = progress.Observe(mustered, needed, now);
                if (stalled && setAsideBefore2A == null) setAsideBefore2A = now;
                bool shortStart = shortMuster.Observe(mustered, needed, now);
                if (R.StallSetsAside(stalled, R.InShortWindow(mustered, needed))) setAside = now;
                else if (mustered >= needed || shortStart) engaged = now;
            }
            Assert.Multiple(() =>
            {
                Assert.That(R.FinalMusterNeeded(living, 0), Is.EqualTo(70));
                Assert.That(R.FinalMusterNeeded(living, R.FinalMusterPatienceMilliseconds), Is.EqualTo(50), "the rc.3 log's 50");
                Assert.That(setAsideBefore2A, Is.EqualTo(25 * Minute), "rc.3: set aside at 48 of 50");
                Assert.That(setAside, Is.Null, "not set aside");
                Assert.That(engaged, Is.EqualTo(30 * Minute), "ten minutes at 48 of 50 after the need fell to 50: it engages");
            });
        }

        [Test]
        public void TheShortStartIsLogged()
        {
            string line = R.ShortMusterStartLine(51, "Orshom Brong", 48, 50, 101, 10 * Minute, 30 * Minute, 1);
            Assert.Multiple(() =>
            {
                Assert.That(line, Does.StartWith("REALM_EXPEDITION_SHORT_MUSTER_START region=51 target=\"Orshom Brong\""));
                Assert.That(line, Does.Contain("present=48 required=50 floor=45 living=101"));
                Assert.That(line, Does.Contain("shortMinutes=10.0 minutes=30.0 attempt=1"));
            });
        }

        // ---- the held party walks in ----------------------------------------------------------------------------------------

        [Test]
        public void AQueuedPartyOutsideTheMusterWalksInWhileTheRaidHolds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousRealmRaid.QueuedWalksToFront(2_000f, holding: true), Is.True,
                    "rc.3: an old post 2,000 from the muster was never counted (1,500) nor walked in from (2,500)");
                Assert.That(AutonomousRealmRaid.QueuedWalksToFront(1_000f, holding: true), Is.False, "counted where it stands");
                Assert.That(AutonomousRealmRaid.QueuedHoldApproachDistance, Is.LessThan(R.FinalMusterRadius),
                    "a party that stays is inside the muster's count");
                Assert.That(AutonomousRealmRaid.QueuedWalksToFront(2_000f, holding: false), Is.False, "outside a hold: as before");
                Assert.That(AutonomousRealmRaid.QueuedWalksToFront(2_600f, holding: false), Is.True);
            });
        }

        // ---- wiring ------------------------------------------------------------------------------------------------------

        private static string Source(string file)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "autonomous", file)))
                dir = Path.GetDirectoryName(dir);
            if (dir == null) Assert.Fail($"{file} not found above the test folder.");
            return File.ReadAllText(Path.Combine(dir, "GameServer", "bots", "autonomous", file));
        }

        [Test]
        public void TheRouteUsesTheShortStartAndTheStallGuard()
        {
            string route = Source("RealmRaidDungeonRoute.cs");
            int observe = route.IndexOf("StallSetsAside(progress.Observe(mustered, needed, now), shortWindow)", StringComparison.Ordinal);
            int stalled = route.IndexOf("else if (musterStalled)", StringComparison.Ordinal);
            int engage = route.IndexOf("if ((mustered >= needed || shortStart) && rested)", StringComparison.Ordinal);
            int finalEngage = route.IndexOf("REALM_EXPEDITION_FINAL_ENGAGE", engage < 0 ? 0 : engage, StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(observe, Is.GreaterThan(0), "the stall is guarded by the short window");
                Assert.That(stalled, Is.GreaterThan(observe), "the guard comes before the set-aside");
                Assert.That(engage, Is.GreaterThan(stalled), "the short start engages like a full muster");
                Assert.That(route.IndexOf("ShortMusterStartLine(", engage, StringComparison.Ordinal), Is.InRange(engage, finalEngage),
                    "the short start is logged before its FINAL_ENGAGE");
                Assert.That(route, Does.Contain("bool shortWindow = !_regrouping && InShortWindow(mustered, needed);"),
                    "a regroup after a wipe keeps its own rule");
                Assert.That(route, Does.Contain("bool shortStart = !_regrouping && _shortMuster.Observe(mustered, needed, now);"),
                    "the short start itself is never taken by a regroup after a wipe (2A is for a first muster)");
                Assert.That(route, Does.Contain("if (_regrouping) _shortMuster.Reset();"),
                    "a regroup never carries a short clock into the next muster");
            });
            string raid = Source("AutonomousRealmRaid.cs");
            Assert.That(raid, Does.Contain("QueuedWalksToFront(Vector3.Distance(destination, front), route.Hold)"));
        }
    }
}
