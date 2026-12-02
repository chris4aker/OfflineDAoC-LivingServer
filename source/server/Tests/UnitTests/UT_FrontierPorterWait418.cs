using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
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

        // ---- The controller's spot sequence (review of #986: the wiring had no test) -------------------------------------

        /// <summary>A ring that hands out spot <c>attempt * 10</c> on X, and records which attempt each search started from.</summary>
        private sealed class FakeRing
        {
            public readonly List<int> AskedFrom = new();
            public bool Has = true;
            public bool Find(int first, out Vector3 point, out int used)
            {
                AskedFrom.Add(first);
                used = first + 1; // the ring skips one unusable angle
                point = new Vector3(used * 10, 0, 0);
                return Has;
            }
        }

        private static readonly Vector3 Floor = new(-1, -1, 0);
        private static bool FloorFinder(out Vector3 point) { point = Floor; return true; }
        private static bool NoFloor(out Vector3 point) { point = default; return false; }

        [Test]
        public void AGivenUpSpotIsNeverHandedBackAndThreeMovesEndOnTheFloor()
        {
            var ring = new FakeRing();
            var spots = new AutonomousFrontierWaitingSpots();
            long now = 1_000;
            spots.BeginTurn(now);
            Assert.That(spots.Find(ring.Find, FloorFinder), Is.True);
            Assert.That(spots.Spot, Is.EqualTo(new Vector3(10, 0, 0)));
            for (int move = 1; move <= AutonomousFrontierTransport.WaitingSpotTries; move++)
            {
                now += 1_000;
                spots.BeginTurn(now);
                Assert.That(spots.GiveUpIfOutside(false, true, true, now, ring.Find, FloorFinder), Is.True, $"move {move}");
            }
            Assert.Multiple(() =>
            {
                Assert.That(ring.AskedFrom, Is.EqualTo(new[] { 0, 2, 4 }), "each search starts after the attempt last used");
                Assert.That(spots.Moves, Is.EqualTo(3));
                Assert.That(spots.OnFloor, Is.True, "after three moves: beside the porter");
                Assert.That(spots.Spot, Is.EqualTo(Floor));
                Assert.That(spots.GiveUpIfOutside(false, true, true, now + 60_000, ring.Find, FloorFinder), Is.False,
                    "the floor is never given up");
            });
        }

        [Test]
        public void ARingWithNoSpotFallsToTheFloorAndAPorterWithNeitherLeavesNoSpot()
        {
            var ring = new FakeRing { Has = false };
            var spots = new AutonomousFrontierWaitingSpots();
            Assert.That(spots.Find(ring.Find, FloorFinder), Is.True);
            Assert.That(spots.OnFloor, Is.True);
            Assert.That(spots.Find(ring.Find, NoFloor), Is.False);
            Assert.That(spots.Spot, Is.Null);
        }

        [Test]
        public void TheOutsideClockCountsOnlyAtThePorterAndRestartsAfterAGap()
        {
            var ring = new FakeRing();
            var spots = new AutonomousFrontierWaitingSpots();
            long t = 10_000;
            spots.BeginTurn(t);
            spots.Find(ring.Find, FloorFinder);
            Assert.That(spots.GiveUpIfOutside(false, false, false, t, ring.Find, FloorFinder), Is.False, "still walking in");
            Assert.That(spots.OutsideSince, Is.Zero);
            spots.GiveUpIfOutside(false, true, false, t, ring.Find, FloorFinder);
            Assert.That(spots.OutsideSince, Is.EqualTo(t));
            // it leaves for a fight for 40 s, then comes back: the 30-s clock starts again, no move is spent
            long back = t + 40_000;
            spots.BeginTurn(back);
            Assert.That(spots.OutsideSince, Is.Zero);
            Assert.That(spots.GiveUpIfOutside(false, true, false, back, ring.Find, FloorFinder), Is.False);
            Assert.That(spots.GiveUpIfOutside(false, true, false,
                back + AutonomousFrontierTransport.OutsideCircleGiveUpMilliseconds, ring.Find, FloorFinder), Is.True);
            Assert.That(spots.Moves, Is.EqualTo(1));
            // a new trip to the same porter after more than five minutes away starts afresh
            spots.BeginTurn(back + AutonomousFrontierTransport.OutsideCircleGiveUpMilliseconds + AutonomousFrontierTransport.LongWaitMilliseconds + 1);
            Assert.That(spots.Moves, Is.Zero);
            Assert.That(spots.Spot, Is.Null);
        }

        [Test]
        public void InsideTheCircleASpotIsKept()
        {
            var ring = new FakeRing();
            var spots = new AutonomousFrontierWaitingSpots();
            spots.Find(ring.Find, FloorFinder);
            Assert.That(spots.GiveUpIfOutside(true, true, true, 900_000, ring.Find, FloorFinder), Is.False);
            Assert.That(spots.Moves, Is.Zero);
        }

        [Test]
        public void FloorSpotsAreSpreadPerBotBesideThePorter()
        {
            var points = new HashSet<Vector3>();
            for (int id = 1; id <= 2000; id++)
            {
                Vector3 offset = AutonomousFrontierTransport.FloorOffset(id);
                Assert.That(offset.Length(), Is.InRange(AutonomousFrontierTransport.FloorRingInner - 0.1f,
                    AutonomousFrontierTransport.FloorRingOuter + 0.1f));
                points.Add(offset);
            }
            Assert.Multiple(() =>
            {
                Assert.That(points.Count, Is.EqualTo(2000), "no shared endpoint at the NPC");
                Assert.That(AutonomousFrontierTransport.FloorOffset(7, 1), Is.Not.EqualTo(AutonomousFrontierTransport.FloorOffset(7)));
                Assert.That(AutonomousFrontierTransport.FloorSpotFits(Vector3.Zero, new(100, 0, 50)), Is.True);
                Assert.That(AutonomousFrontierTransport.FloorSpotFits(Vector3.Zero, new(10, 0, 0)), Is.False, "on the porter's model");
                Assert.That(AutonomousFrontierTransport.FloorSpotFits(Vector3.Zero, new(150, 0, -380)), Is.False, "under a dais, past the limit");
            });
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

        [Test]
        public void TheControllerRunsTheSpotSequenceBeforeItWalks()
        {
            string controller = Source("source/server/GameServer/bots/autonomous/AutonomousWorldBotController.FrontierTransport.cs");
            int method = controller.IndexOf("private bool TryFrontierTransport(", StringComparison.Ordinal);
            int begin = controller.IndexOf("_frontierSpots.BeginTurn(GameLoop.GameLoopTime);", method, StringComparison.Ordinal);
            int giveUp = controller.IndexOf("if (MoveFrontierWaitingSpotIfOutside(bot) &&", method, StringComparison.Ordinal);
            int walk = controller.IndexOf("IssuePath(bot,_frontierSpots.Spot.Value);", method, StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(method, Is.GreaterThanOrEqualTo(0));
                Assert.That(begin, Is.GreaterThan(method), "each turn at the porter is counted");
                Assert.That(giveUp, Is.GreaterThan(begin), "the give-up check runs every turn");
                Assert.That(walk, Is.GreaterThan(giveUp), "before the walk to the spot");
                Assert.That(controller, Does.Contain("if (!_frontierSpots.GiveUpIfOutside(bot.IsWithinRadius(_frontierPorter, AutonomousFrontierTransport.BoardingRadius), bot.IsWithinRadius(_frontierPorter, AutonomousFrontierTransport.WaitingApproachRadius), atSpot,"),
                    "inside = the boarding circle, near = the approach radius");
                Assert.That(controller, Does.Contain("_frontierSpots.Find(FrontierRing(bot), FrontierFloor(bot));"));
                Assert.That(controller, Does.Contain("bool atSpot = Vector3.Distance(here, spot) <= 40 || IsRouteDestinationReached(here, spot);"),
                    "a bot the walk stopped up to ~107 off its spot is at it (the rc.3 case): it gives the spot up at once");
                Assert.That(controller, Does.Contain("AutonomousFrontierTransport.TryPorterFloor(PathfindingProvider.Instance, porter.CurrentZone, new(porter.X, porter.Y, porter.Z), bot.Realm, bot.DatabaseID, out point)"),
                    "the floor spot is per bot");
            });
        }

        [Test]
        public void TheRingReportsTheAttemptThatGaveTheSpot()
        {
            var asked = new List<int>();
            Vector3? Candidate(int attempt) { asked.Add(attempt); return attempt >= 6 ? new Vector3(attempt, 0, 0) : null; }
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousFrontierTransport.FirstFittingAttempt(4, Candidate, out Vector3 point, out int used), Is.True);
                Assert.That(used, Is.EqualTo(6), "attempts 4 and 5 were refused: the spot came from 6");
                Assert.That(point, Is.EqualTo(new Vector3(6, 0, 0)));
                Assert.That(asked, Is.EqualTo(new[] { 4, 5, 6 }));
                Assert.That(AutonomousFrontierTransport.FirstFittingAttempt(-3, Candidate, out _, out int fromZero), Is.True);
                Assert.That(fromZero, Is.EqualTo(6));
                Assert.That(AutonomousFrontierTransport.FirstFittingAttempt(0, _ => null, out _, out int none), Is.False);
                Assert.That(none, Is.EqualTo(-1));
                Assert.That(AutonomousFrontierTransport.FirstFittingAttempt(0, a => a == 8 ? Vector3.One : null, out _, out _), Is.False,
                    "eight attempts only");
            });
        }

        [Test]
        public void TheRealRingSearchUsesTheAttemptLoop()
        {
            string transport = Source("source/server/GameServer/bots/autonomous/AutonomousFrontierTransport.cs");
            Assert.That(transport, Does.Contain("return FirstFittingAttempt(firstAttempt, attempt => { Vector3? floor = nav.GetClosestPoint(zone, center + WaitingOffset(botId, attempt), 32, 32, 96, nav.DefaultFilters);"));
            Assert.That(transport, Does.Contain("}, out point, out attemptUsed);"));
        }
    }
}
