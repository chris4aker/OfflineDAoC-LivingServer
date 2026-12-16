using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1232 (part of #1073), the follow-ups from the re-check of #1231 (review 6332902656): a killed stealther's old strike
    /// does not come back (item 6), the "later sighting" rule is tested so it can fail (item 7, in UT_RvrStealthOverlay1230),
    /// and SERVER_DEPARTED_SWEEP reports what the sightings sweep released (item 9). Built from the real classes. Tests only:
    /// nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrFollowUps1232 : DutyLeaseFixture
    {
        // This fixture keeps its own keys (RvrFieldTestKit's counter seeds other fixtures' group rolls).
        private static long _nextKey = 6_700_000_000;

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, bool striking = false) => new()
        {
            Living = AsClass(Gamebot(realm: realm, objective: "RvR"), characterClass),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50,
            TargetsGroup = true, Attacking = striking,
        };

        private static void Kill(RvrCombatant enemy) => ((Bot)enemy.Living).Alive = false;
        private static void Revive(RvrCombatant enemy) => ((Bot)enemy.Living).Alive = true;

        private static List<RvrCombatant> Skeleton(int count = 7) =>
            new[]
            {
                eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Sorcerer, eCharacterClass.Theurgist,
                eCharacterClass.Paladin, eCharacterClass.Minstrel, eCharacterClass.Mercenary,
            }.Take(count).Select(c => Head(eRealm.Albion, c)).ToList();

        // ---- item 6: a killed stealther's old strike does not come back -------------------------------------------------------

        [TestCase(eCharacterClass.Nightshade, TestName = "an assassin")]
        [TestCase(eCharacterClass.Ranger, TestName = "an archer (its strike is the bonuses', not the overlay's)")]
        public void A_stealther_killed_after_striking_and_revived_and_seen_again_without_striking_brings_no_old_strike_back(eCharacterClass characterClass)
        {
            RvrCombatant striker = Head(eRealm.Albion, characterClass, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(Skeleton().Append(striker).ToList(), 1_000);
            Assert.That(memory.Recent(1_000, 8).StealthStrikes, Is.EquivalentTo(new[] { striker.Key }), "it struck");
            Kill(striker);
            memory = memory.Note(Skeleton(), 2_000);
            Assert.That(memory.Dead, Is.EquivalentTo(new[] { striker.Key }), "the death is marked");
            Revive(striker);
            striker = striker with { Attacking = false };
            List<RvrCombatant> back = Skeleton().Append(striker).ToList();
            memory = memory.Note(back, 10_000);
            RvrBuildSeen seen = memory.Recent(10_000, 8);
            RvrBuildRead read = RvrEnemyBuild.Read(back, seen);
            RvrCounterPlan plan = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, true);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Dead, Is.Empty, "listed again: counts again");
                Assert.That(seen.Stealthers, Does.Contain(striker.Key), "it is seen");
                Assert.That(seen.StealthStrikes, Is.Empty, "no Strike from before its death");
                Assert.That(seen.AssassinStrikes, Is.Empty);
                Assert.That(read.Counts.SeenStrikes, Is.Zero);
                Assert.That(read.Counts.SeenAssassinStrikes, Is.Zero);
                Assert.That(RvrBuildCounter.OverlayTrigger(read), Is.Not.EqualTo(RvrOverlayTrigger.Strike), "no Strike trigger");
                Assert.That(RvrCounterBonus.Kill(plan, striker, seen), Is.EqualTo(RvrCounterBonus.Kill(plan, striker, RvrBuildSeen.None)),
                    "no striking-stealther kill bonus from the old strike");
                Assert.That(RvrCounterBonus.Hold(plan, striker, seen), Is.Zero, "and no hold bonus");
            });
        }

        [Test]
        public void The_same_stealther_striking_again_after_the_revive_is_a_fresh_strike()
        {
            RvrCombatant striker = Head(eRealm.Albion, eCharacterClass.Nightshade, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(Skeleton().Append(striker).ToList(), 1_000);
            Kill(striker);
            memory = memory.Note(Skeleton(), 2_000);
            Revive(striker);
            memory = memory.Note(Skeleton().Append(striker).ToList(), 10_000);
            RvrBuildSeen seen = memory.Recent(10_000, 8);
            Assert.Multiple(() =>
            {
                Assert.That(seen.StealthStrikes, Is.EquivalentTo(new[] { striker.Key }));
                Assert.That(seen.AssassinStrikes, Is.EquivalentTo(new[] { striker.Key }));
            });
        }

        [Test]
        public void The_death_found_by_the_sweep_with_no_board_drops_the_strike_too()
        {
            RvrCombatant striker = Head(eRealm.Albion, eCharacterClass.Nightshade, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(Skeleton().Append(striker).ToList(), 1_000);
            Kill(striker);
            memory = memory.Note(null, 2_000);
            Revive(striker);
            memory = memory.Note(Skeleton().Append(striker with { Attacking = false }).ToList(), 10_000);
            RvrBuildSeen seen = memory.Recent(10_000, 8);
            Assert.Multiple(() =>
            {
                Assert.That(seen.StealthStrikes, Is.Empty);
                Assert.That(seen.AssassinStrikes, Is.Empty);
            });
        }

        [Test]
        public void A_living_stealthers_strike_is_kept_when_it_only_leaves_the_board()
        {
            RvrCombatant striker = Head(eRealm.Albion, eCharacterClass.Nightshade, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(Skeleton().Append(striker).ToList(), 1_000).Note(Skeleton(), 2_000);
            RvrBuildSeen seen = memory.Recent(2_000, 8);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Dead, Is.Empty);
                Assert.That(seen.StealthStrikes, Is.EquivalentTo(new[] { striker.Key }), "alive and out of view: the strike stays");
                Assert.That(seen.AssassinStrikes, Is.EquivalentTo(new[] { striker.Key }));
            });
        }

        // ---- item 9: SERVER_DEPARTED_SWEEP says what the sightings sweep released -------------------------------------------------

        [Test]
        public void The_sweep_row_reports_the_sightings_released()
        {
            Assert.That(DepartedReferenceSweep.Describe(15, 120, 0, 42, 3, 7),
                Is.EqualTo("SERVER_DEPARTED_SWEEP sweeps=15 livings=120 failures=0 totalMs=42 boards=3 sightings=7"));
        }

        [Test]
        public void ReleaseIdleSightings_counts_the_group_whose_memory_it_released_and_the_row_reads_that_count()
        {
            Bot leader = Gamebot(objective: "RvR");
            var group = new Group(leader);
            leader.Group = group;
            RvrCombatant lurker = Head(eRealm.Albion, eCharacterClass.Nightshade);
            RvrEngagementRuntime.Runtime runtime = RvrEngagementRuntime.For(group);
            lock (runtime.Lock)
                runtime.BuildSightings = RvrBuildSightings.Empty.Note([lurker], 1_000);
            long later = 1_000 + RvrEnemyBuild.SeenMilliseconds + 1;
            int released = RvrEngagementRuntime.ReleaseIdleSightings(later);
            bool emptied;
            lock (runtime.Lock)
                emptied = runtime.BuildSightings.IsEmpty;
            Assert.Multiple(() =>
            {
                Assert.That(released, Is.GreaterThanOrEqualTo(1), "this group's memory was released and counted");
                Assert.That(emptied, Is.True);
                Assert.That(RvrEngagementRuntime.ReleaseIdleSightings(later), Is.Zero, "nothing left to release");
            });
            string sweep = ReadSource("Managers/GameLoop/DepartedReferenceSweep.cs");
            Assert.That(sweep, Does.Contain("_sightings += RvrEngagementRuntime.ReleaseIdleSightings(GameLoop.GameLoopTime);"));
            Assert.That(sweep, Does.Contain("Log.Info(Describe(ReportMinutes / IntervalMinutes, _livings, _failures, _ticks * 1000 / Stopwatch.Frequency, _boards, _sightings));"),
                "the arguments are in Describe's order: boards, then sightings");
            Assert.That(sweep, Does.Contain("_sightings = 0;"), "the report period starts again");
        }

        private static string ReadSource(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root above the test directory");
            return File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", relative));
        }
    }
}
