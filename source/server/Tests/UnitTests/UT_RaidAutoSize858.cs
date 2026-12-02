using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #858 (owner 2026-11-29, decisions 2A and 3A of 2026-12-01): each raid row's auto-size steers toward about two wins in
    /// three. One percent per raid row starting at 125%, carried on in the world's raid ledger; a win without the Special
    /// Forces -5 points, a loss +10, a win that needed the Special Forces +5; a time-out or stall that is a fault (no wipe,
    /// under strength, a failed rally, a restart) doesn't move it; never under 100% of the period size, never over twice it
    /// or the realm's 300. The period sizes (SuggestedBots) are not touched.
    /// </summary>
    [TestFixture]
    public class UT_RaidAutoSize858
    {
        private const string Win = "Boss defeated", Loss = "Defeated", TimedOut = "Timed out";
        private static readonly RealmRaidRecruitmentPolicy.SizingRules Rules = RealmRaidRecruitmentPolicy.SizingRules.Default;
        private static readonly RaidResult Helped = new(Win, WithSpecialForces: true);

        [SetUp]
        public void Reset()
        {
            AutonomousEpicSpecialForces.ResetForTests();
            RealmRaidRecord.ResetForTests();
        }

        [TearDown]
        public void Clean() => RealmRaidRecord.ResetForTests();

        /// <summary>The size after each result of <paramref name="results"/>, the start first.</summary>
        private static double[] Path(IReadOnlyList<RaidResult> results, RealmRaidRecruitmentPolicy.SizingRules rules) =>
            Enumerable.Range(0, results.Count + 1).Select(n => RealmRaidRecruitmentPolicy.SizePercentOf(results.Take(n), rules)).ToArray();

        [Test]
        public void TheOwnersStepsAreTheDefaults()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rules, Is.EqualTo(RealmRaidRecruitmentPolicy.RulesFromSettings()));
                Assert.That((Rules.StartPercent, Rules.WinTrimPercent, Rules.LossAddPercent, Rules.SpecialForcesWinAddPercent),
                    Is.EqualTo((125, 5, 10, 5)));
                Assert.That((Rules.SmallestPercent, Rules.LargestPercent), Is.EqualTo((100, 200)));
                // p * 5 = (1 - p) * 10: the size stops moving at p = 2/3.
                Assert.That(Rules.SettlesAt, Is.EqualTo(2.0 / 3).Within(1e-12));
                Assert.That(2.0 / 3 * -Rules.WinTrimPercent + 1.0 / 3 * Rules.LossAddPercent, Is.EqualTo(0).Within(1e-12));
            });
        }

        [Test]
        public void AWinLossAndSpecialForcesSequenceMovesTheSizeByTheExactSteps()
        {
            // A time-out after a wipe is a loss.
            RaidResult[] results = [Win, Win, Helped, Loss, TimedOut, Win, Helped, Win];
            Assert.That(Path(results, Rules), Is.EqualTo(new double[] { 125, 120, 115, 120, 130, 140, 135, 140, 135 }));
            var reasons = results.Select(RealmRaidRecruitmentPolicy.ReasonOf).ToArray();
            Assert.That(reasons, Is.EqualTo(new[]
            {
                RealmRaidRecruitmentPolicy.AutoSizeReason.Win, RealmRaidRecruitmentPolicy.AutoSizeReason.Win,
                RealmRaidRecruitmentPolicy.AutoSizeReason.WinWithSpecialForces, RealmRaidRecruitmentPolicy.AutoSizeReason.Loss,
                RealmRaidRecruitmentPolicy.AutoSizeReason.Loss, RealmRaidRecruitmentPolicy.AutoSizeReason.Win,
                RealmRaidRecruitmentPolicy.AutoSizeReason.WinWithSpecialForces, RealmRaidRecruitmentPolicy.AutoSizeReason.Win,
            }));
            // The same steps through the log row's move, from the size each raid ran at.
            var sizes = Path(results, Rules);
            for (int i = 0; i < results.Length; i++)
            {
                var move = RealmRaidRecruitmentPolicy.Move("epic-albion", results.Take(i), results[i] with { SizePercent = sizes[i] }, Rules, 100);
                Assert.That((move.Old, move.New), Is.EqualTo((sizes[i], sizes[i + 1])), $"result {i}");
                Assert.That(move.Moved, Is.True);
                Assert.That(move.Bound, Is.EqualTo("none"));
            }
            // The raid that recruits next: 135% of Caer Sidi's 100.
            Assert.That(RealmRaidRecruitmentPolicy.Size(100, results, Rules, periodSize: 100).Required, Is.EqualTo(135));
        }

        [Test]
        public void TheFloorIsThePeriodSizeAndTheCapTwiceItOrThreeHundred()
        {
            Assert.Multiple(() =>
            {
                double[] wins = Path(Enumerable.Repeat((RaidResult)Win, 12).ToArray(), Rules);
                Assert.That(wins.Take(6), Is.EqualTo(new double[] { 125, 120, 115, 110, 105, 100 }));
                Assert.That(wins.Skip(5), Is.All.EqualTo(100), "never under 100% of the period size (2A)");
                double[] losses = Path(Enumerable.Repeat((RaidResult)Loss, 12).ToArray(), Rules);
                Assert.That(losses.Take(9), Is.EqualTo(new double[] { 125, 135, 145, 155, 165, 175, 185, 195, 200 }));
                Assert.That(losses.Skip(8), Is.All.EqualTo(200), "never over twice the period size");
                // Special Forces wins climb to the cap too, and never past it.
                Assert.That(Path(Enumerable.Repeat(Helped, 20).ToArray(), Rules).Max(), Is.EqualTo(200));
                // Every period size: the floor is the period size, the cap twice it, never past 300.
                foreach (var definition in AutonomousRealmRaid.Definitions)
                {
                    int period = definition.SuggestedBots;
                    var low = RealmRaidRecruitmentPolicy.Size(period, Enumerable.Repeat((RaidResult)Win, 20).ToArray(), Rules, periodSize: period);
                    var high = RealmRaidRecruitmentPolicy.Size(period, Enumerable.Repeat((RaidResult)Loss, 20).ToArray(), Rules, periodSize: period);
                    Assert.That(low.Required, Is.EqualTo(period), definition.Id);
                    Assert.That(high.Required, Is.EqualTo(Math.Min(300, 2 * period)), definition.Id);
                    Assert.That(high.RecruitCap, Is.LessThanOrEqualTo(300), definition.Id);
                }
                // A period size of 160: the cap is the realm's 300 (187%), not 200%.
                var big = RealmRaidRecruitmentPolicy.Move("x", Enumerable.Repeat((RaidResult)Loss, 10), new RaidResult(Loss, false, 185), Rules, 160);
                Assert.That((big.Old, big.New, big.Bound), Is.EqualTo((185.0, 187.0, "cap")));
                Assert.That(RealmRaidRecruitmentPolicy.Size(160, Enumerable.Repeat((RaidResult)Loss, 20).ToArray(), Rules, periodSize: 160).Required,
                    Is.LessThanOrEqualTo(300));
                // A setting can't take the floor under 100% or the cap over 200%.
                var unsafeRules = new RealmRaidRecruitmentPolicy.SizingRules(67, 50, 300, 5, 125, 10, 5).Normalized();
                Assert.That((unsafeRules.SmallestPercent, unsafeRules.LargestPercent), Is.EqualTo((100, 200)));
                // At the floor a win stays there, and the row says so.
                var floor = RealmRaidRecruitmentPolicy.Move("x", [], new RaidResult(Win, false, 100), Rules, 100);
                Assert.That((floor.Old, floor.New, floor.Moved, floor.Bound), Is.EqualTo((100.0, 100.0, false, "floor")));
                var cap = RealmRaidRecruitmentPolicy.Move("x", [], new RaidResult(Loss, false, 195), Rules, 100);
                Assert.That((cap.Old, cap.New, cap.Moved, cap.Bound), Is.EqualTo((195.0, 200.0, true, "cap")));
            });
        }

        [TestCase(RealmEventRecordStore.TimedOutWithoutWipe)] // a stall that never wiped: a route fault (Marfach, 2026-11-05)
        [TestCase(RealmEventRecordStore.LostUnderStrength)]   // a muster that never filled (2026-11-11)
        [TestCase("Failed rally")]
        [TestCase("Route blocked")]
        [TestCase("Interrupted")]
        [TestCase("Stopped by player")]
        [TestCase("Encounter unavailable")]
        [TestCase("Ended (unconfirmed)")]
        public void ATimeOutOrStallThatIsAFaultDoesNotMoveIt(string fault)
        {
            const string id = "epic-midgard";
            RealmRaidRecord.SetResultsForTests(id, new RaidResult(Loss, false, 140));
            var before = RealmRaidRecord.GetResults(id);
            double size = RealmRaidRecruitmentPolicy.SizePercentOf(before, Rules);
            AutonomousEpicSpecialForces.RaidEnded(id, fault, sizePercent: size);
            Assert.Multiple(() =>
            {
                Assert.That(RealmRaidRecord.GetResults(id), Is.EqualTo(before), "not a result");
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf(RealmRaidRecord.GetResults(id), Rules), Is.EqualTo(size));
                var move = RealmRaidRecord.LastMove;
                Assert.That(move, Is.Not.Null, "its row is still written");
                Assert.That((move.Reason, move.Old, move.New, move.Moved), Is.EqualTo((RealmRaidRecruitmentPolicy.AutoSizeReason.NoResult, 150.0, 150.0, false)));
                Assert.That(RealmRaidRecruitmentPolicy.AutoSizeLine(move), Does.Contain("reason=no-result").And.Contain("moved=0"));
            });
            // The raid's end as the server records it: a time-out without a wipe, or a defeat under strength.
            Assert.That(AutonomousEpicSpecialForces.RecordOutcome(TimedOut, 0), Is.EqualTo(RealmEventRecordStore.TimedOutWithoutWipe));
            Assert.That(RealmEventRecordStore.RecordOutcome(Loss, underStrength: true), Is.EqualTo(RealmEventRecordStore.LostUnderStrength));
        }

        [Test]
        public void EveryAutomaticRaidsEndWritesItsRowWithTheRollingWinRate()
        {
            const string id = "dragon-hibernia";
            RaidResult[] earlier = [Loss, Win, Win, Loss, Win, Win, Loss];
            RealmRaidRecord.SetResultsForTests(id, earlier);
            double size = RealmRaidRecruitmentPolicy.SizePercentOf(earlier, Rules);
            Assert.That(size, Is.EqualTo(135));
            AutonomousEpicSpecialForces.JoinedForTests(id, 16);
            AutonomousEpicSpecialForces.RaidEnded(id, Win, sizePercent: size);
            var move = RealmRaidRecord.LastMove;
            Assert.Multiple(() =>
            {
                Assert.That((move.Reason, move.Old, move.New), Is.EqualTo((RealmRaidRecruitmentPolicy.AutoSizeReason.WinWithSpecialForces, 135.0, 140.0)));
                // The last six attempts: Win, Loss, Win, Win, Loss and this win with the Special Forces: four wins.
                Assert.That((move.RecentWins, move.RecentAttempts), Is.EqualTo((4, 6)));
                Assert.That(RealmRaidRecruitmentPolicy.AutoSizeLine(move), Is.EqualTo(
                    "REALM_RAID_AUTOSIZE event=dragon-hibernia old=135 new=140 moved=1 reason=win-special-forces bound=none " +
                    "outcome=\"Boss defeated\" winRate6=0.67 won6=4 attempts6=6 range=100-200"));
            });
            // A raid started from the launcher has no row and no result.
            RealmRaidRecord.ResetForTests();
            AutonomousEpicSpecialForces.RaidEnded(id, Loss, forced: true, sizePercent: 125);
            Assert.That(RealmRaidRecord.LastMove, Is.Null);
            // A fresh row: one attempt, 0.00 after a loss, 125 -> 135.
            AutonomousEpicSpecialForces.RaidEnded(id, Loss, sizePercent: 125);
            Assert.That(RealmRaidRecruitmentPolicy.AutoSizeLine(RealmRaidRecord.LastMove), Is.EqualTo(
                "REALM_RAID_AUTOSIZE event=dragon-hibernia old=125 new=135 moved=1 reason=loss bound=none " +
                "outcome=\"Defeated\" winRate6=0.00 won6=0 attempts6=1 range=100-200"));
        }

        /// <summary>A raid's chance to win by its size (a share of its period size): a logistic curve that wins 2 in 3 at
        /// <paramref name="twoInThreeAt"/>. A model, not a measurement.</summary>
        private static double WinChance(double percent, double twoInThreeAt, double steep = 0.0693) =>
            1 / (1 + Math.Exp(-steep * (percent - twoInThreeAt) - Math.Log(2)));

        private static (double WinRate, double MeanPercent, double[] Sizes) Simulate(Func<double, double> chance, int raids, int seed,
            double specialForcesShare = 0, double faultShare = 0)
        {
            var random = new Random(seed);
            var ledger = new List<RaidResult>();
            var sizes = new List<double>();
            int counted = 0, won = 0;
            double sum = 0;
            for (int raid = 0; raid < raids; raid++)
            {
                var sizing = RealmRaidRecruitmentPolicy.Size(100, RealmRaidRecord.CountedResults(ledger), Rules, periodSize: 100);
                sizes.Add(sizing.Percent);
                if (random.NextDouble() < faultShare) { ledger.Add(new RaidResult(RealmEventRecordStore.TimedOutWithoutWipe, false, sizing.RecordedPercent)); continue; }
                bool win = random.NextDouble() < chance(sizing.Percent);
                bool helped = win && random.NextDouble() < specialForcesShare;
                ledger.Add(new RaidResult(win ? Win : Loss, helped, sizing.RecordedPercent));
                if (raid >= raids / 5) { counted++; won += win ? 1 : 0; sum += sizing.Percent; }
            }
            return (won / (double)counted, sum / counted, sizes.ToArray());
        }

        // seed and the size the model wins 2 in 3 at (% of the period size)
        [TestCase(858, 125)]   // right at the start
        [TestCase(859, 140)]   // the overnight losses of 2026-11-05: about 140% needed
        [TestCase(860, 110)]
        [TestCase(861, 160)]
        public void ALongSeededSeriesSettlesNearTwoInThree(int seed, double twoInThreeAt)
        {
            var (rate, mean, sizes) = Simulate(p => WinChance(p, twoInThreeAt), 5000, seed, faultShare: 0.2);
            TestContext.WriteLine($"seed {seed}: won {rate:P1} at {mean:0.#}% on average (2 in 3 at {twoInThreeAt}%)");
            Assert.Multiple(() =>
            {
                Assert.That(rate, Is.InRange(0.63, 0.70), "about two in three");
                Assert.That(mean, Is.EqualTo(twoInThreeAt).Within(6), "around the size the model wins 2 in 3 at");
                Assert.That(sizes, Is.All.InRange(100.0, 200.0));
                double[] moves = sizes.Zip(sizes.Skip(1), (a, b) => Math.Abs(a - b)).ToArray();
                Assert.That(moves.Max(), Is.LessThanOrEqualTo(10 + 1e-9), "one step at most between raids");
            });
        }

        [Test]
        public void AtAFixedTrueWinChanceTheSizeDriftsTheWayThatBringsItBackToTwoInThree()
        {
            // A win chance that does not depend on the size: above 2/3 the size falls to the floor, below it climbs to the
            // cap, and at 2/3 itself it wanders with no drift (the expected step is 0).
            foreach (var (chance, end) in new[] { (0.9, 100.0), (0.4, 200.0) })
            {
                var (_, mean, _) = Simulate(_ => chance, 3000, 7, faultShare: 0.1);
                Assert.That(mean, Is.EqualTo(end).Within(8), $"a true win chance of {chance}");
            }
            var (rate, _, sizes) = Simulate(_ => 2.0 / 3, 20000, 11);
            double drift = (sizes[^1] - sizes[0]) / sizes.Length;
            Assert.Multiple(() =>
            {
                Assert.That(rate, Is.InRange(0.65, 0.68));
                Assert.That(Math.Abs(drift), Is.LessThan(0.01), "no drift at two in three");
            });
        }

        [Test]
        public void SpecialForcesWinsKeepTheSizeUpAndRaiseTheWinRateItSettlesAt()
        {
            // A win that needed the Special Forces adds 5 rather than trims 5 (3A), so with a share s of the wins helped the
            // size stops moving where p * ((1 - s) * -5 + s * 5) + (1 - p) * 10 = 0: p = 10 / (10 + 5 (1 - s) - 5 s). With no
            // help that is 2/3; with a third of the wins helped it is 6/7 (about 86%), with half of them 100% (the size only
            // climbs until the help is no longer needed). Pinned here because it is the owner's rule's own consequence.
            static double SettlesAt(double s) => Math.Min(1, 10 / (10 + 5 * (1 - s) - 5 * s));
            Assert.That(SettlesAt(0), Is.EqualTo(2.0 / 3).Within(1e-12));
            Assert.That(SettlesAt(1.0 / 3), Is.EqualTo(6.0 / 7).Within(1e-12));
            var (plainRate, plainMean, _) = Simulate(p => WinChance(p, 130), 5000, 31);
            var (helpedRate, helpedMean, _) = Simulate(p => WinChance(p, 130), 5000, 31, specialForcesShare: 1.0 / 3);
            TestContext.WriteLine($"plain: {plainRate:P1} at {plainMean:0.#}%; a third of wins helped: {helpedRate:P1} at {helpedMean:0.#}%");
            Assert.Multiple(() =>
            {
                Assert.That(plainRate, Is.EqualTo(SettlesAt(0)).Within(0.04));
                Assert.That(helpedRate, Is.EqualTo(SettlesAt(1.0 / 3)).Within(0.04));
                Assert.That(helpedMean, Is.GreaterThan(plainMean + 15), "the size sits higher (seed 31: 131.4% -> 150.8%)");
            });
        }

        [Test]
        public void TheSizeIsKeptInTheWorldsLedgerAndSurvivesARestart()
        {
            const string id = "epic-hibernia";
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ut-autosize-" + Guid.NewGuid().ToString("N"));
            string path = RealmEventRecordStore.PathIn(folder);
            try
            {
                // A session of raids: each ends with its row in the ledger, as AutonomousRealmRaid.End writes it.
                RaidResult[] session = [Win, Loss, Helped, Win, Loss, Loss];
                var rows = new List<RealmEventRecord>();
                var memory = new List<RaidResult>();
                int n = 0;
                foreach (RaidResult result in session)
                {
                    double size = RealmRaidRecruitmentPolicy.Size(100, memory, Rules, periodSize: 100).Percent;
                    string details = RealmEventRecordStore.WithRaidSize(RealmEventRecordStore.WithSpecialForces(
                        RealmEventRecordStore.WithWipes("The expedition ended.", result.Outcome == Loss ? 2 : 0), result.WithSpecialForces ? 16 : 0), size, 100);
                    rows.Add(new(Guid.NewGuid().ToString("N"), id, "Galladoria", "Epic dungeon", "Hibernia",
                        $"2026-12-01T10:{n:00}:00.0000000Z", $"2026-12-01T11:{n++:00}:00.0000000Z", "Ended", result.Outcome, details, 140, 130));
                    memory.Add(result with { SizePercent = size });
                    // A restart between raids leaves an Interrupted row: no result.
                    rows.Add(new(Guid.NewGuid().ToString("N"), id, "Galladoria", "Epic dungeon", "Hibernia",
                        $"2026-12-01T10:{n:00}:30.0000000Z", $"2026-12-01T11:{n:00}:30.0000000Z", "Ended", "Interrupted",
                        "Server stopped before the event reached a final outcome.", 100, 0));
                }
                RealmEventRecordStore.Save(path, rows);
                double beforeRestart = RealmRaidRecruitmentPolicy.Size(100, memory, Rules, periodSize: 100).Percent;
                Assert.That(beforeRestart, Is.EqualTo(Path(session, Rules).Last()));
                Assert.That(beforeRestart, Is.EqualTo(150), "125 -5 +10 +5 -5 +10 +10");
                // The restart: the record is read back from the ledger, as RealmRaidRecord.EnsureLoading does.
                var loaded = RealmRaidRecord.FromLedger(id, RealmEventRecordStore.SizedResults(path, id, RealmRaidRecord.LedgerRows, automaticOnly: true));
                Assert.Multiple(() =>
                {
                    Assert.That(loaded.Select(r => (r.Outcome, r.WithSpecialForces)), Is.EqualTo(session.Select(r => (r.Outcome, r.WithSpecialForces))));
                    Assert.That(RealmRaidRecruitmentPolicy.Size(100, loaded, Rules, periodSize: 100).Percent, Is.EqualTo(beforeRestart));
                    // Only the last row matters: it carries the size its raid ran at.
                    Assert.That(RealmRaidRecruitmentPolicy.Size(100, loaded.TakeLast(1).ToList(), Rules, periodSize: 100).Percent, Is.EqualTo(beforeRestart));
                });
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void AWorldFromAnOlderBuildCarriesOnFromItsStoredSize()
        {
            Assert.Multiple(() =>
            {
                // Its stored size (the size its last raid ran at, under the old -10/+20.3 rules) and that raid's step now.
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf([Win, Loss, new RaidResult(Loss, false, 145.3)], Rules),
                    Is.EqualTo(155.3).Within(1e-9));
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf([new RaidResult(Win, false, 160)], Rules), Is.EqualTo(155));
                // A stored size under the new floor (the old 70%) comes up to it.
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf([new RaidResult(Loss, false, 70)], Rules), Is.EqualTo(100));
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf([new RaidResult(Win, false, 75)], Rules), Is.EqualTo(100));
                // Rows from before sizes were stored (2026-11-05) replay from the start; no row at all: 125%.
                Assert.That(RealmRaidRecruitmentPolicy.SizePercentOf([Win, Win], Rules), Is.EqualTo(115));
                Assert.That(RealmRaidRecruitmentPolicy.Size(64, [], Rules, periodSize: 64).Percent, Is.EqualTo(125));
            });
        }

        [Test]
        public void ThePeriodSizesAreNotTouched()
        {
            // The auto-size moves around SuggestedBots; the raise rule (docs/RAID-SIZES.md) alone changes a period size.
            Assert.That(RaidPeriodSizes.Raises, Is.Empty);
            foreach (var definition in AutonomousRealmRaid.Definitions)
                Assert.That(RaidPeriodSizes.PeriodSize(definition.Id), Is.EqualTo(definition.SuggestedBots), definition.Id);
        }
    }
}
