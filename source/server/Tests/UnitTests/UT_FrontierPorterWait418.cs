using System.Collections.Generic;
using DOL.GS;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// Issue #418: some gamebots waited at frontier teleporters until the 15-minute watchdog moved them on. A bot picked the
    /// nearest porter by straight distance even when no medallion merchant stood beside it, and then declined the trip every
    /// turn ("Waiting for a frontier teleporter"). It now picks the nearest porter that sells its ticket. Every wait past five
    /// minutes is logged (RVR_FRONTIER_WAIT_LONG) with what holds it. Tests only: not seen on the owner's PC yet.
    /// </summary>
    [TestFixture]
    public class UT_FrontierPorterWait418
    {
        private static readonly (string Porter, double Distance)[] TwoBorderKeeps =
        {
            ("Druim Cain porter", 4_000),     // nearer, nobody sells the ticket beside it
            ("Druim Ligen porter", 95_000),   // farther, the medallion merchant beside it
        };

        [Test]
        public void TheNearestPorterThatSellsTheTicketIsChosen()
        {
            var asked = new List<string>();
            string chosen = AutonomousFrontierTransport.ChoosePorter(TwoBorderKeeps, porter =>
            {
                asked.Add(porter);
                return porter == "Druim Ligen porter";
            });
            Assert.Multiple(() =>
            {
                Assert.That(chosen, Is.EqualTo("Druim Ligen porter"));
                Assert.That(asked, Is.EqualTo(new[] { "Druim Cain porter", "Druim Ligen porter" }), "asked nearest first");
            });
        }

        [Test]
        public void TheNearestIsKeptWhenItSellsTheTicket()
        {
            var asked = new List<string>();
            string chosen = AutonomousFrontierTransport.ChoosePorter(TwoBorderKeeps, porter => { asked.Add(porter); return true; });
            Assert.Multiple(() =>
            {
                Assert.That(chosen, Is.EqualTo("Druim Cain porter"));
                Assert.That(asked, Has.Count.EqualTo(1), "no merchant search past the first porter that sells it");
            });
        }

        [Test]
        public void WithNoMerchantAnywhereTheNearestIsKeptAsBefore() =>
            Assert.That(AutonomousFrontierTransport.ChoosePorter(TwoBorderKeeps, _ => false), Is.EqualTo("Druim Cain porter"));

        [Test]
        public void NoPorterInTheRegionChoosesNone() =>
            Assert.That(AutonomousFrontierTransport.ChoosePorter(new (string, double)[0], _ => true), Is.Null);

        [Test]
        public void TheOrderGivenDoesNotMatterOnlyTheDistance() =>
            Assert.That(AutonomousFrontierTransport.ChoosePorter(new[] { ("far", 9_000.0), ("near", 100.0) }, _ => true),
                Is.EqualTo("near"));

        // ---- RVR_FRONTIER_WAIT_LONG --------------------------------------------------------------------------------------

        [Test]
        public void AWaitContinuesOnlyWhileItsTurnsFollowEachOther() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousFrontierTransport.WaitContinues(0, 10_000), Is.False, "the first turn starts a wait");
            Assert.That(AutonomousFrontierTransport.WaitContinues(10_000, 11_000), Is.True);
            Assert.That(AutonomousFrontierTransport.WaitContinues(10_000, 10_000 + AutonomousFrontierTransport.WaitGapMilliseconds), Is.True);
            Assert.That(AutonomousFrontierTransport.WaitContinues(10_000, 10_001 + AutonomousFrontierTransport.WaitGapMilliseconds), Is.False,
                "a gap (it left, fought, or went elsewhere) starts a new wait");
        });

        [Test]
        public void ALongWaitIsLoggedTwiceBeforeTheWatchdog()
        {
            long since = 1_000, last = 0, reports = 0;
            long watchdog = since + (long)AutonomousStuckWatchdog.StuckThreshold.TotalMilliseconds;
            for (long now = since; now < watchdog; now += 1_000)
            {
                if (!AutonomousFrontierTransport.LongWaitReportDue(since, last, now)) continue;
                last = now;
                reports++;
            }
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousFrontierTransport.LongWaitReportDue(since, 0, since + 299_000), Is.False, "not inside the slowest wait that works");
                Assert.That(AutonomousFrontierTransport.LongWaitReportDue(since, 0, since + 300_000), Is.True);
                Assert.That(reports, Is.EqualTo(2), "at 5 and 10 minutes, before the 15-minute watchdog");
                Assert.That(AutonomousFrontierTransport.LongWaitMilliseconds,
                    Is.GreaterThanOrEqualTo(2 * 120_000L + AutonomousFrontierTransport.WarbandWaitMilliseconds).And.LessThan((long)AutonomousStuckWatchdog.StuckThreshold.TotalMilliseconds));
            });
        }

        // ---- The boarding circle (reopened on rc.3: 34 of 57 long waits outside the circle) ------------------------------

        private static bool InsideCircle(System.Numerics.Vector3 porter, System.Numerics.Vector3 bot) =>
            System.Numerics.Vector3.Distance(porter, bot) <= AutonomousFrontierTransport.BoardingRadius;

        /// <summary>
        /// The farthest a bot can stand from its spot when the walk counts as there (IssuePath's arrival rule: 48 in 2D, 96 in
        /// height), pushed straight away from the porter.
        /// </summary>
        private static System.Numerics.Vector3 WorstArrival(System.Numerics.Vector3 porter, System.Numerics.Vector3 spot)
        {
            var flat = System.Numerics.Vector2.Normalize(new(spot.X - porter.X, spot.Y - porter.Y));
            float dz = spot.Z >= porter.Z ? 96 : -96;
            return new(spot.X + flat.X * 48, spot.Y + flat.Y * 48, spot.Z + dz);
        }

        [Test]
        public void TheArrivalRuleCanEndOutsideTheCircleAtTheOldSpotLimit()
        {
            // A spot the old rule accepted (3D 431 <= 450) under a porter on a dais 100 above the floor.
            var porter = new System.Numerics.Vector3(0, 0, 100);
            var spot = new System.Numerics.Vector3(420, 0, 0);
            var bot = WorstArrival(porter, spot);
            Assert.Multiple(() =>
            {
                Assert.That(System.Numerics.Vector3.Distance(porter, spot), Is.LessThanOrEqualTo(450), "the old limit took it");
                Assert.That(AutonomousWorldBotController.IsRouteDestinationReached(bot, spot), Is.True, "the walk counts as there");
                Assert.That(InsideCircle(porter, bot), Is.False, "and the bot can't board: notReady=outside-circle");
                Assert.That(AutonomousFrontierTransport.WaitingSpotFits(porter, spot), Is.False, "the new limit refuses that spot");
            });
        }

        [Test]
        public void EverySpotTheNewLimitAcceptsBoardsFromAnyArrival()
        {
            var porter = new System.Numerics.Vector3(1000, 2000, 300);
            int accepted = 0;
            for (int id = 1; id <= 2000; id++)
            foreach (float dz in new[] { -250f, -100f, 0f, 100f, 250f })
            {
                var offset = AutonomousFrontierTransport.WaitingOffset(id, id % 8);
                var spot = new System.Numerics.Vector3(porter.X + offset.X, porter.Y + offset.Y, porter.Z + dz);
                if (!AutonomousFrontierTransport.WaitingSpotFits(porter, spot)) continue;
                accepted++;
                Assert.That(InsideCircle(porter, WorstArrival(porter, spot)), Is.True, $"bot {id} dz {dz}");
            }
            Assert.That(accepted, Is.GreaterThan(5000), "level spots and modest height differences still fit");
        }

        [Test]
        public void TheRingStaysInsideTheSpotLimitOnLevelGround() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousFrontierTransport.WaitingSpotMaxDistance, Is.EqualTo(390));
            Assert.That(AutonomousFrontierTransport.WaitingRingOuter + 32,
                Is.LessThanOrEqualTo(AutonomousFrontierTransport.WaitingSpotMaxDistance), "outer ring plus the 32-unit floor snap");
            Assert.That(AutonomousFrontierTransport.WaitingSpotMaxDistance + 107,
                Is.LessThanOrEqualTo(AutonomousFrontierTransport.BoardingRadius), "spot limit plus the arrival slack");
            Assert.That(AutonomousFrontierTransport.WaitingSpotFits(System.Numerics.Vector3.Zero, new(150, 0, 0)), Is.False,
                "still clear of the porter itself");
        });

        [Test]
        public void ASpotIsGivenUpOnlyWhenTheBotCannotBoardFromIt() => Assert.Multiple(() =>
        {
            long since = 50_000;
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(true, true, 0, since), Is.False, "inside the circle: stays");
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(true, false, since, since + 120_000), Is.False,
                "inside the circle, however long: the warband or the ceremony holds it, not the spot");
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(false, true, since, since), Is.True,
                "at the spot and outside: at once");
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(false, false, since,
                since + AutonomousFrontierTransport.OutsideCircleGiveUpMilliseconds - 1), Is.False, "still walking to it");
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(false, false, since,
                since + AutonomousFrontierTransport.OutsideCircleGiveUpMilliseconds), Is.True, "30 s at the porter and not in");
            Assert.That(AutonomousFrontierTransport.GiveUpWaitingSpot(false, false, 0, since + 600_000), Is.False,
                "not yet at the porter (no wait counted)");
        });

        [Test]
        public void TheGiveUpsLeaveTimeToBoardBeforeTheLongWaitRow() =>
            // three spots at 30 s each, then the floor beside the porter, then the slowest departure that works (~4 min),
            // all inside the 5-minute RVR_FRONTIER_WAIT_LONG mark
            Assert.That(AutonomousFrontierTransport.WaitingSpotTries * AutonomousFrontierTransport.OutsideCircleGiveUpMilliseconds,
                Is.LessThanOrEqualTo(120_000));
    }
}
