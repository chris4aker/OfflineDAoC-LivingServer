using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1239 (part of #1073), owner decision 1 of 2026-12-16: a REMEMBERED stealther is an enemy that was stealthed when it left
    /// the board. A stealth-class enemy that merely ran out of range, an archer included, is not remembered and does not switch the
    /// stealth overlay on. Built from the real classes: real combatants with live gamebots (their stealth is the test bot's
    /// <c>TestStealthed</c>), the real sightings memory, the real read, the overlay trigger, the RVR_ENEMY_BUILD row and ledger step
    /// as RecordSightings makes them, and the leash's vanished-stealther check. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrRemembered1239 : DutyLeaseFixture
    {
        private const long Gap = RvrEnemyBuild.LogGapMilliseconds;
        // This fixture keeps its own keys (RvrFieldTestKit's counter seeds other fixtures' group rolls).
        private static long _nextKey = 9_390_000_000;

        private static RvrCombatant Albion(eCharacterClass characterClass, bool stealthed)
        {
            Bot bot = AsClass(Gamebot(realm: eRealm.Albion, objective: "RvR"), characterClass);
            bot.TestStealthed = stealthed;
            return new RvrCombatant
            {
                Living = bot,
                Key = System.Threading.Interlocked.Increment(ref _nextKey),
                Realm = eRealm.Albion, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50,
                TargetsGroup = true,
            };
        }

        private static void SetStealth(RvrCombatant head, bool stealthed) => ((Bot)head.Living).TestStealthed = stealthed;

        private static List<RvrCombatant> Others(int count) =>
            new[]
            {
                eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Sorcerer, eCharacterClass.Theurgist,
                eCharacterClass.Paladin, eCharacterClass.Minstrel, eCharacterClass.Mercenary, eCharacterClass.Mercenary,
            }.Take(count).Select(c => Albion(c, false)).ToList();

        private static RvrBuildRead ReadOf(List<RvrCombatant> board, RvrBuildSightings memory, long now) =>
            RvrEnemyBuild.Read(board, memory.Recent(now, 8));

        private static RvrFightBoard BoardOf(long built, params RvrCombatant[] enemies) =>
            RvrFightBoard.Build(built, 163, eRealm.Albion, Others(8).Select(c => c with { Living = null, Key = 0 }).ToList(), enemies);

        // ---- the count, the overlay trigger -----------------------------------------------------------------------------------

        [Test]
        public void A_visible_Scout_that_leaves_the_board_is_not_remembered_and_the_overlay_stays_off()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            RvrBuildRead read = ReadOf(others, memory, 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Recent(2_000, 8).Stealthers, Does.Contain(scout.Key), "it is still a sighting within the window");
                Assert.That(memory.Ran, Is.EquivalentTo(new[] { scout.Key }), "left in view: the ran mark");
                Assert.That(memory.Hidden, Is.Empty);
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(read.Counts.Stealthers, Is.Zero, "and it does not count towards a stealth group");
                Assert.That(RvrBuildCounter.OverlayTrigger(read), Is.EqualTo(RvrOverlayTrigger.None));
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.False);
            });
        }

        [Test]
        public void The_same_Scout_stealthed_when_it_leaves_is_remembered_for_30_seconds_from_its_last_sighting()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            long last = 1_000 + RvrEnemyBuild.SeenMilliseconds;
            RvrBuildRead gone = ReadOf(others, memory, 2_000);
            RvrBuildRead atEnd = ReadOf(others, memory.Note(others, last), last);
            RvrBuildRead over = ReadOf(others, memory.Note(others, last + 1), last + 1);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Hidden, Is.EquivalentTo(new[] { scout.Key }), "stealthed when it left: the hidden mark");
                Assert.That(memory.Ran, Is.Empty);
                Assert.That(gone.Counts.Remembered, Is.EqualTo(1));
                Assert.That(RvrBuildCounter.OverlayTrigger(gone), Is.EqualTo(RvrOverlayTrigger.Remembered));
                Assert.That(RvrBuildCounter.OverlayTrigger(atEnd), Is.EqualTo(RvrOverlayTrigger.Remembered), "up to the last second of the window");
                Assert.That(over.Counts.Remembered, Is.Zero, "past it");
                Assert.That(RvrBuildCounter.StealthOverlay(over), Is.False);
            });
        }

        [Test]
        public void A_stealthed_Scout_that_shows_itself_again_off_the_board_stays_remembered_for_the_rest_of_its_window()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            SetStealth(scout, false);   // it uncloaks, still out of the group's view
            RvrBuildRead later = ReadOf(others, memory.Note(others, 20_000), 20_000);
            Assert.Multiple(() =>
            {
                Assert.That(later.Counts.Remembered, Is.EqualTo(1), "the mark was made when it left; it is not read again");
                Assert.That(RvrBuildCounter.OverlayTrigger(later), Is.EqualTo(RvrOverlayTrigger.Remembered));
            });
        }

        [Test]
        public void A_Scout_visible_when_it_left_that_stealths_later_off_the_board_is_not_remembered()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            SetStealth(scout, true);   // it was not seen stealthing: it hides after it left
            RvrBuildSightings later = memory.Note(others, 3_000).Note(others, 20_000);
            RvrBuildRead read = ReadOf(others, later, 20_000);
            Assert.Multiple(() =>
            {
                Assert.That(later.Hidden, Is.Empty, "the first look off the board found it visible; no later look changes that");
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(RvrBuildCounter.OverlayTrigger(read), Is.EqualTo(RvrOverlayTrigger.None));
            });
        }

        [Test]
        public void An_enemy_listed_on_a_board_again_has_its_marks_cleared_and_is_looked_at_again_when_it_next_leaves()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: true);
            RvrBuildSightings gone = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            Assert.That(gone.Hidden, Does.Contain(scout.Key), "control: hidden after it left");
            // seen again, now visible: the hidden mark is cleared; it leaves visible: not remembered
            SetStealth(scout, false);
            RvrBuildSightings seenAgain = gone.Note(others.Append(scout).ToList(), 3_000);
            RvrBuildSightings ranOff = seenAgain.Note(others, 4_000);
            // and the other way round: a ran mark is cleared by a re-sighting too
            SetStealth(scout, true);
            RvrBuildSightings seenThird = ranOff.Note(others.Append(scout).ToList(), 5_000);
            RvrBuildSightings hidOff = seenThird.Note(others, 6_000);
            Assert.Multiple(() =>
            {
                Assert.That(seenAgain.Hidden, Is.Empty, "listed again: no hidden mark");
                Assert.That(seenAgain.Ran, Is.Empty);
                Assert.That(ranOff.Ran, Is.EquivalentTo(new[] { scout.Key }), "it left visible this time");
                Assert.That(ReadOf(others, ranOff, 4_000).Counts.Remembered, Is.Zero, "so it is not remembered (the old mark did not stand in for it)");
                Assert.That(seenThird.Ran, Is.Empty, "listed again: no ran mark");
                Assert.That(hidOff.Hidden, Is.EquivalentTo(new[] { scout.Key }));
                Assert.That(ReadOf(others, hidOff, 6_000).Counts.Remembered, Is.EqualTo(1), "and now it left stealthed");
            });
        }

        [Test]
        public void A_dead_marked_stealther_is_never_remembered_even_if_it_left_stealthed()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000);
            ((Bot)scout.Living).Alive = false;   // it dies as it leaves
            memory = memory.Note(others, 2_000);
            RvrBuildRead read = ReadOf(others, memory, 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Dead, Does.Contain(scout.Key));
                Assert.That(memory.Hidden, Is.Empty, "a dead one gets no hidden mark");
                Assert.That(read.Counts.Remembered, Is.Zero);
            });
        }

        [Test]
        public void A_stealther_noted_without_a_live_object_is_remembered_as_before_and_the_marks_are_keys_only()
        {
            List<RvrCombatant> others = Others(7).Select(c => c with { Living = null }).ToList();
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: false) with { Living = null };
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(ReadOf(others, memory, 2_000).Counts.Remembered, Is.EqualTo(1), "nothing to look at: counted as before");
                Assert.That(memory.Hidden, Is.Empty);
                Assert.That(memory.Ran, Is.Empty);
                // no game object is held by the marks: keys; the handles stay weak
                Assert.That(typeof(RvrBuildSightings).GetProperty(nameof(RvrBuildSightings.Hidden))!.PropertyType, Is.EqualTo(typeof(ImmutableHashSet<long>)));
                Assert.That(typeof(RvrBuildSightings).GetProperty(nameof(RvrBuildSightings.Ran))!.PropertyType, Is.EqualTo(typeof(ImmutableHashSet<long>)));
                Assert.That(typeof(RvrBuildSeen).GetProperty(nameof(RvrBuildSeen.Ran))!.PropertyType, Is.EqualTo(typeof(ImmutableHashSet<long>)));
                Assert.That(typeof(RvrBuildSightings).GetProperty(nameof(RvrBuildSightings.Lives))!.PropertyType.GetGenericArguments()[1],
                    Is.EqualTo(typeof(WeakReference<GameLiving>)));
            });
        }

        // ---- the marks live and die with the entry --------------------------------------------------------------------------------

        [Test]
        public void The_marks_are_pruned_with_the_entry_and_the_release_sweep_drops_them_and_makes_none()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant hider = Albion(eCharacterClass.Scout, stealthed: true), runner = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Concat(new[] { hider, runner }).ToList(), 1_000).Note(others, 2_000);
            Assert.That((memory.Hidden.Count, memory.Ran.Count), Is.EqualTo((1, 1)), "control: one of each");
            RvrBuildSightings inside = memory.Note(null, 1_000 + RvrEnemyBuild.SeenMilliseconds);
            RvrBuildSightings past = memory.Note(null, 1_001 + RvrEnemyBuild.SeenMilliseconds);
            // a release sweep (Note(null)) only forgets: it makes no mark for one never looked at
            RvrCombatant fresh = Albion(eCharacterClass.Scout, stealthed: true);
            RvrBuildSightings listed = RvrBuildSightings.Empty.Note([fresh], 1_000);
            RvrBuildSightings swept = listed.Note(null, 2_000);
            Assert.Multiple(() =>
            {
                Assert.That((inside.Hidden.Count, inside.Ran.Count), Is.EqualTo((1, 1)), "kept inside the window");
                Assert.That(past.Hidden, Is.Empty, "dropped with the entry");
                Assert.That(past.Ran, Is.Empty);
                Assert.That(swept.Hidden, Is.Empty, "the sweep looks at nobody");
                Assert.That(swept.Ran, Is.Empty);
            });
        }

        [Test]
        public void ReleaseIdleSightings_drops_the_marks_with_the_memory()
        {
            Bot leader = Gamebot(objective: "RvR");
            var group = new Group(leader);
            leader.Group = group;
            List<RvrCombatant> others = Others(7);
            RvrCombatant hider = Albion(eCharacterClass.Scout, stealthed: true);
            RvrEngagementRuntime.Runtime runtime = RvrEngagementRuntime.For(group);
            lock (runtime.Lock)
                runtime.BuildSightings = RvrBuildSightings.Empty.Note(others.Append(hider).ToList(), 1_000).Note(others, 2_000);
            RvrEngagementRuntime.ReleaseIdleSightings(1_001 + RvrEnemyBuild.SeenMilliseconds);
            lock (runtime.Lock)
                Assert.Multiple(() =>
                {
                    Assert.That(runtime.BuildSightings.IsEmpty, Is.True);
                    Assert.That(runtime.BuildSightings.Hidden, Is.Empty);
                    Assert.That(runtime.BuildSightings.Ran, Is.Empty);
                });
        }

        // ---- every reader of the count --------------------------------------------------------------------------------------------

        [Test]
        public void The_stealth_group_read_and_its_confidence_follow_the_count()
        {
            // two Infiltrators and five others on the board, a Scout that left: stealthed it makes three stealthers (a stealth group, eight seen); visible it does not
            List<RvrCombatant> board = new[] { eCharacterClass.Infiltrator, eCharacterClass.Infiltrator }.Select(c => Albion(c, true)).Concat(Others(5)).ToList();
            RvrCombatant hider = Albion(eCharacterClass.Scout, stealthed: true), runner = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildRead hiding = ReadOf(board, RvrBuildSightings.Empty.Note(board.Append(hider).ToList(), 1_000).Note(board, 2_000), 2_000);
            RvrBuildRead running = ReadOf(board, RvrBuildSightings.Empty.Note(board.Append(runner).ToList(), 1_000).Note(board, 2_000), 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(hiding.Counts.Remembered, Is.EqualTo(1));
                Assert.That(hiding.Counts.Stealthers, Is.EqualTo(3), "two on the board and the one that hid");
                Assert.That(hiding.Counts.SeenHeads, Is.EqualTo(8));
                Assert.That(hiding.Matches, Does.Contain(RvrGroupBuild.StealthGroup), "three stealthers is a stealth group");
                Assert.That(hiding.Confidence, Is.EqualTo(RvrBuildConfidence.High), "eight seen (the hider counts as a head seen)");
                Assert.That(running.Counts.Remembered, Is.Zero);
                Assert.That(running.Counts.Stealthers, Is.EqualTo(2));
                Assert.That(running.Counts.SeenHeads, Is.EqualTo(7));
                Assert.That(running.Matches, Does.Not.Contain(RvrGroupBuild.StealthGroup), "two of seven is no stealth group");
                Assert.That(running.Confidence, Is.EqualTo(RvrBuildConfidence.Medium), "seven seen");
            });
        }

        [Test]
        public void The_enemy_build_row_and_its_ledger_follow_the_remembered_count_through_the_runtime_step()
        {
            var runtime = new RvrEngagementRuntime.Runtime();
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: false);
            long now = 100_000, later = now + 3 * Gap, hidLater = later + 3 * Gap;
            RvrBuildRead none = default;
            RvrEngagementRuntime.BuildObservation first = RvrEngagementRuntime.RecordSightings(runtime, null,
                BoardOf(now, others.Append(scout).ToArray()), now, 8, eRealm.Albion, none, false, null);
            RvrEngagementRuntime.BuildObservation ranOff = RvrEngagementRuntime.RecordSightings(runtime, null,
                BoardOf(later, others.ToArray()), later, 8, eRealm.Albion, none, false, null);
            // the same Scout again, stealthed this time, then gone
            SetStealth(scout, true);
            RvrEngagementRuntime.RecordSightings(runtime, null, BoardOf(later + Gap, others.Append(scout).ToArray()), later + Gap, 8, eRealm.Albion, none, false, null);
            RvrEngagementRuntime.BuildObservation hid = RvrEngagementRuntime.RecordSightings(runtime, null,
                BoardOf(hidLater, others.ToArray()), hidLater, 8, eRealm.Albion, none, false, null);
            string ranRow = RvrEnemyBuild.Describe("4711", eRealm.Albion, 163, eRealm.Albion, ranOff.Read, ranOff.Step.Was, none, RvrSkillTier.Average, 0, 0);
            string hidRow = RvrEnemyBuild.Describe("4711", eRealm.Albion, 163, eRealm.Albion, hid.Read, hid.Step.Was, none, RvrSkillTier.Average, 0, 0);
            Assert.Multiple(() =>
            {
                Assert.That(ranOff.Read.Counts.Remembered, Is.Zero, "it ran off in view");
                Assert.That(ranRow, Does.Contain("remembered=0").And.Contain("stealthers=0"));
                Assert.That(ranOff.Read.Counts.Stealthers, Is.Zero, "and it is not counted as a stealther either");
                Assert.That(hid.Read.Counts.Remembered, Is.EqualTo(1), "it hid and left");
                Assert.That(hidRow, Does.Contain("remembered=1").And.Contain("stealthers=1"));
                Assert.That(hid.Step.Log, Is.True, "a stealther that left hidden changes the count: a row is written");
                Assert.That(first.Step.Log, Is.True);
            });
        }

        [Test]
        public void The_leashs_vanished_stealther_check_takes_a_runner_that_hid_after_it_left_as_it_takes_one_that_hid_before()
        {
            // #1247 (owner, 2026-12-17): a chase rule depends on what the chaser can see now, not on how the target left.
            List<RvrCombatant> others = Others(7);
            RvrCombatant hider = Albion(eCharacterClass.Scout, stealthed: true), runner = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Concat(new[] { hider, runner }).ToList(), 1_000).Note(others, 2_000);
            SetStealth(runner, true);   // the runner hides now, off the board: the leash's own check reads the live target, which says "stealthed"
            RvrBuildSeen seen = memory.Recent(2_000, 8);
            RvrFightBoard board = BoardOf(2_000, others.ToArray());
            Assert.Multiple(() =>
            {
                Assert.That(seen.Ran, Does.Contain(runner.Key), "control: the runner carries the ran mark");
                Assert.That(RvrChaseLeash.VanishedStealther(board, seen, hider.Key), Is.True, "stealthed when it left: vanished");
                Assert.That(RvrChaseLeash.VanishedStealther(board, seen, runner.Key), Is.True, "left in view, stealthed since: vanished all the same");
                Assert.That(RvrChaseLeash.VanishedStealther(board, RvrBuildSeen.None, hider.Key), Is.False, "not seen: no");
            });
        }

        private static RvrFightBoard PlanBoard(long built, RvrBuildSeen seen, params RvrCombatant[] enemies)
        {
            // a plan whose own leash percent is above the stealth-target one (50), so the stealth-target percent is what shows
            RvrCounterPlan plan = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, true) with { MeleeLeashScalePercent = 100, OtherLeashScalePercent = 100 };
            return BoardOf(built, enemies) with
            {
                Profile = RvrTacticsProfile.Field,
                State = new RvrGroupState { Counter = new RvrCounterRead(plan, seen, built - 1_000) },
            };
        }

        [Test]
        public void A_Scout_that_ran_off_visible_and_then_stealths_is_chased_on_the_stealth_target_leash_a_visible_or_dead_one_is_not()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant chaser = Albion(eCharacterClass.Mercenary, stealthed: false);
            RvrCombatant runner = Albion(eCharacterClass.Scout, stealthed: false), dead = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Concat(new[] { runner, dead }).ToList(), 1_000);
            ((Bot)dead.Living).Alive = false;   // this one dies as it leaves
            memory = memory.Note(others, 2_000);
            RvrBuildSeen seen = memory.Recent(2_000, 8);
            RvrFightBoard board = PlanBoard(5_000, seen);
            // the runner is looked at again, visible and listed on a board: the member's own percent
            RvrFightBoard listed = PlanBoard(5_000, seen, runner);
            Assert.That(seen.Ran, Does.Contain(runner.Key), "control: it left in view");
            int visibleOffBoard = RvrChaseLeash.LeashPercent(board, chaser.Living, runner.Key, false);
            SetStealth(runner, true);   // it hides after it ran
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.LeashPercent(board, chaser.Living, runner.Key, true), Is.EqualTo(50), "ran off visible, stealthed now: the stealth-target leash");
                Assert.That(visibleOffBoard, Is.EqualTo(100), "the same Scout still visible: the member's own percent");
                Assert.That(RvrChaseLeash.LeashPercent(listed, chaser.Living, runner.Key, true), Is.EqualTo(100), "listed on the board: never a vanished one");
                Assert.That(seen.Stealthers, Does.Not.Contain(dead.Key), "a dead-marked one is left out of the sightings");
                Assert.That(RvrChaseLeash.LeashPercent(board, chaser.Living, dead.Key, true), Is.EqualTo(100), "dead-marked: never");
                Assert.That(RvrChaseLeash.LeashPercent(PlanBoard(5_000, RvrBuildSeen.None), chaser.Living, runner.Key, true), Is.EqualTo(100), "not noted by the sightings: no");
            });
        }

        [Test]
        public void A_Ran_marked_Scout_still_does_not_count_as_remembered_and_does_not_switch_the_overlay_on_though_the_leash_takes_it()
        {
            List<RvrCombatant> others = Others(7);
            RvrCombatant scout = Albion(eCharacterClass.Scout, stealthed: false);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(others.Append(scout).ToList(), 1_000).Note(others, 2_000);
            SetStealth(scout, true);
            RvrBuildRead read = ReadOf(others, memory, 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.VanishedStealther(BoardOf(2_000, others.ToArray()), memory.Recent(2_000, 8), scout.Key), Is.True, "the leash takes it");
                Assert.That(read.Counts.Remembered, Is.Zero, "the count does not");
                Assert.That(read.Counts.Stealthers, Is.Zero);
                Assert.That(RvrBuildCounter.OverlayTrigger(read), Is.EqualTo(RvrOverlayTrigger.None), "and the overlay stays off");
            });
        }

        [Test]
        public void A_seen_set_without_a_ran_list_counts_every_off_board_stealther_as_before()
        {
            // the pure count's default: no Ran entry means today's rule (a seen set built by hand in other tests)
            List<RvrCombatant> others = Others(7);
            var seen = new RvrBuildSeen { Stealthers = ImmutableHashSet.Create(777L, 778L) };
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Count(others, seen).Remembered, Is.EqualTo(2));
                Assert.That(RvrEnemyBuild.Count(others, seen with { Ran = ImmutableHashSet.Create(778L) }).Remembered, Is.EqualTo(1));
            });
        }
    }
}
