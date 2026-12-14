using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1230 (part of #1073): the stealth overlay's trigger and plumbing. A strike by one stealther switches the overlay on, a
    /// dead stealther does not hold it, the RVR_COUNTER_PLAN row says which trigger holds (<c>overlay=</c>), RVR_ENEMY_BUILD is
    /// written when stealthers come and go under an unchanged read, and the sightings are recorded and read in one critical
    /// section. Built from the real classes: real combatants with live objects (a gamebot from DutyLeaseTestKit, so a
    /// DutyLeaseFixture), real reads, the real sightings memory, the real plan table and, for the group, the real
    /// RvrEngagementRuntime.Observe. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrStealthOverlay1230 : DutyLeaseFixture
    {
        private const long Gap = RvrEnemyBuild.LogGapMilliseconds;
        // This fixture keeps its own keys (RvrFieldTestKit's counter seeds other fixtures' group rolls; see UT_RvrCounterBonus).
        private static long _nextKey = 8_950_000_000;

        private bool _field, _sizeUp, _disengage, _regroup, _groupRetreat;

        [SetUp]
        public void SwitchesOn()
        {
            BotDutyLeases.Clear();
            (_field, _sizeUp, _disengage, _regroup, _groupRetreat) = (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_SIZE_UP,
                Properties.RVR_BOT_DISENGAGE, Properties.RVR_BOT_REGROUP, BotGroupRetreat.Enabled);
            Properties.RVR_BOT_FIELD_TACTICS = Properties.RVR_BOT_SIZE_UP = Properties.RVR_BOT_DISENGAGE = Properties.RVR_BOT_REGROUP = true;
            BotGroupRetreat.Enabled = true;
        }

        [TearDown]
        public void RestoreSwitches()
        {
            (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_SIZE_UP, Properties.RVR_BOT_DISENGAGE, Properties.RVR_BOT_REGROUP,
                BotGroupRetreat.Enabled) = (_field, _sizeUp, _disengage, _regroup, _groupRetreat);
            BotDutyLeases.Clear();
        }

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0, bool striking = false) => new()
        {
            Living = Gamebot(realm: realm, objective: "RvR"),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50,
            X = x, TargetsGroup = true, Attacking = striking,
        };

        private static RvrCombatant Albion(eCharacterClass characterClass, bool striking = false) => Head(eRealm.Albion, characterClass, 0, striking);

        private static void Kill(RvrCombatant enemy) => ((Bot)enemy.Living).Alive = false;

        private static List<RvrCombatant> Skeleton(int count = 8) =>
            new[]
            {
                eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Sorcerer, eCharacterClass.Theurgist,
                eCharacterClass.Paladin, eCharacterClass.Minstrel, eCharacterClass.Mercenary, eCharacterClass.Mercenary,
            }.Take(count).Select(c => Albion(c)).ToList();

        private static RvrBuildRead ReadOf(List<RvrCombatant> board, RvrBuildSightings memory, long now) =>
            RvrEnemyBuild.Read(board, memory.Recent(now, 8));

        // ---- a dead stealther is not remembered and not a striker ---------------------------------------------------------

        [Test]
        public void A_strike_by_X_then_X_dies_switches_the_overlay_off_at_the_next_board_when_nothing_else_holds()
        {
            RvrCombatant striker = Albion(eCharacterClass.Infiltrator, striking: true);
            List<RvrCombatant> board = Skeleton(7).Append(striker).ToList();
            List<RvrCombatant> after = Skeleton(7);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board, 1_000);
            RvrBuildRead alive = ReadOf(board, memory, 1_000);
            Kill(striker);
            RvrBuildRead dead = ReadOf(after, memory.Note(after, 2_000), 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(RvrBuildCounter.OverlayTrigger(alive), Is.EqualTo(RvrOverlayTrigger.Strike));
                Assert.That(dead.Counts.SeenStrikes, Is.Zero, "a striker since killed is not a strike");
                Assert.That(dead.Counts.Remembered, Is.Zero, "and not a remembered stealther");
                Assert.That(RvrBuildCounter.StealthOverlay(dead), Is.False);
            });
        }

        [Test]
        public void An_enemy_archer_on_the_board_that_dies_does_not_switch_the_overlay_on()
        {
            RvrCombatant archer = Albion(eCharacterClass.Scout);
            List<RvrCombatant> board = Skeleton(7).Append(archer).ToList();
            List<RvrCombatant> after = Skeleton(7);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board, 1_000);
            Kill(archer);
            RvrBuildRead read = ReadOf(after, memory.Note(after, 2_000), 2_000);
            Assert.Multiple(() =>
            {
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.False);
            });
        }

        [Test]
        public void A_stealther_that_vanishes_alive_holds_the_overlay_for_30_seconds_from_its_last_sighting_and_not_longer()
        {
            RvrCombatant lurker = Albion(eCharacterClass.Nightshade);
            List<RvrCombatant> skeleton = Skeleton();
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(skeleton.Append(lurker).ToList(), 1_000);
            long last = 1_000 + RvrEnemyBuild.SeenMilliseconds;
            RvrBuildRead lastSecond = ReadOf(skeleton, memory.Note(skeleton, last), last);
            RvrBuildRead pastIt = ReadOf(skeleton, memory.Note(skeleton, last + 1), last + 1);
            Assert.Multiple(() =>
            {
                Assert.That(RvrBuildCounter.OverlayTrigger(lastSecond), Is.EqualTo(RvrOverlayTrigger.Remembered));
                Assert.That(RvrBuildCounter.StealthOverlay(pastIt), Is.False);
            });
        }

        [Test]
        public void A_stealther_that_vanishes_alive_after_a_strike_holds_the_overlay_as_remembered_and_its_strike_ends_with_the_window()
        {
            RvrCombatant striker = Albion(eCharacterClass.Shadowblade, striking: true);
            List<RvrCombatant> board = Skeleton(7).Append(striker).ToList();
            List<RvrCombatant> after = Skeleton(7);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board, 1_000);
            RvrBuildRead gone = ReadOf(after, memory.Note(after, 5_000), 5_000);
            long end = 1_000 + RvrEnemyBuild.SeenMilliseconds + 1;
            RvrBuildRead over = ReadOf(after, memory.Note(after, end), end);
            Assert.Multiple(() =>
            {
                Assert.That(gone.Counts.SeenStrikes, Is.EqualTo(1), "alive: still a strike");
                Assert.That(RvrBuildCounter.OverlayTrigger(gone), Is.EqualTo(RvrOverlayTrigger.Remembered), "remembered comes before strike");
                Assert.That(RvrBuildCounter.OverlayTrigger(over), Is.EqualTo(RvrOverlayTrigger.None));
            });
        }

        [Test]
        public void A_stealther_that_died_and_is_seen_alive_again_counts_again()
        {
            RvrCombatant lurker = Albion(eCharacterClass.Nightshade);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(Skeleton().Append(lurker).ToList(), 1_000);
            Kill(lurker);
            Assert.That(memory.Recent(2_000, 8).Stealthers, Is.Empty, "dead");
            ((Bot)lurker.Living).Alive = true;
            Assert.That(memory.Recent(2_000, 8).Stealthers, Is.EquivalentTo(new[] { lurker.Key }), "alive again");
        }

        [Test]
        public void A_dead_striker_is_left_out_of_the_strikes_but_a_living_one_beside_it_stays()
        {
            RvrCombatant dead = Albion(eCharacterClass.Infiltrator, striking: true);
            RvrCombatant living = Albion(eCharacterClass.Infiltrator, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note([dead, living], 1_000);
            Kill(dead);
            RvrBuildSeen seen = memory.Recent(1_500, 8);
            Assert.Multiple(() =>
            {
                Assert.That(seen.StealthStrikes, Is.EquivalentTo(new[] { living.Key }));
                Assert.That(seen.Stealthers, Is.EquivalentTo(new[] { living.Key }));
            });
        }

        [Test]
        public void The_live_object_is_kept_only_while_the_stealthers_sighting_is_fresh()
        {
            RvrCombatant lurker = Albion(eCharacterClass.Nightshade);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note([lurker], 1_000);
            RvrBuildSightings later = memory.Note([], 1_001 + RvrEnemyBuild.SeenMilliseconds);
            Assert.Multiple(() =>
            {
                Assert.That(memory.Lives.ContainsKey(lurker.Key), Is.True);
                Assert.That(later.Lives, Is.Empty);
                Assert.That(later.IsEmpty, Is.True);
            });
        }

        // ---- the log rows ---------------------------------------------------------------------------------------------------

        [Test]
        public void The_counter_plan_row_names_the_trigger_that_holds_in_the_order_group_remembered_strike()
        {
            RvrBuildRead plain = RvrEnemyBuild.Read(Skeleton(), new RvrBuildSeen { OurHeads = 8 });
            RvrBuildRead remembered = plain with { Counts = plain.Counts with { Remembered = 1 } };
            RvrBuildRead strike = plain with { Counts = plain.Counts with { SeenStrikes = 1 } };
            RvrBuildRead both = plain with { Counts = plain.Counts with { Remembered = 1, SeenStrikes = 1 } };
            RvrBuildRead group = both with { Matches = both.Matches.Add(RvrGroupBuild.StealthGroup) };
            string Row(RvrBuildRead read)
            {
                RvrCounterStep step = RvrCounterBonus.Track(RvrCounterLedger.Empty, read, RvrGroupBuild.Balanced, 10_000);
                return RvrCounterBonus.Describe("4711", step.Next.Key, step.Next.Plan, 0);
            }
            Assert.Multiple(() =>
            {
                Assert.That(Row(plain), Does.EndWith(" unlogged=0 overlay=none"));
                Assert.That(Row(remembered), Does.EndWith(" unlogged=0 overlay=remembered"));
                Assert.That(Row(strike), Does.EndWith(" unlogged=0 overlay=strike"));
                Assert.That(Row(both), Does.EndWith(" unlogged=0 overlay=remembered"), "remembered before strike");
                Assert.That(Row(group), Does.EndWith(" unlogged=0 overlay=group"), "group before both");
                Assert.That(Row(strike), Does.StartWith("RVR_COUNTER_PLAN group=4711 ours=Balanced theirs=Balanced source=\"None +stealth overlay\""),
                    "the row's earlier fields are as they were");
            });
        }

        [Test]
        public void Stealthers_coming_and_going_under_an_unchanged_read_are_logged_with_the_same_gap_and_skipped_count()
        {
            RvrBuildStep first = RvrEnemyBuild.Track(RvrBuildLedger.Empty, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000, stealthers: 0, remembered: 0);
            RvrBuildStep same = RvrEnemyBuild.Track(first.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000 + 5 * Gap, 0, 0);
            RvrBuildStep came = RvrEnemyBuild.Track(first.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000 + 5 * Gap, stealthers: 1, remembered: 0);
            RvrBuildStep tooSoon = RvrEnemyBuild.Track(came.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000 + 5 * Gap + Gap - 1, stealthers: 1, remembered: 1);
            RvrBuildStep flickered = RvrEnemyBuild.Track(tooSoon.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000 + 5 * Gap + Gap - 1, stealthers: 1, remembered: 0);
            RvrBuildStep went = RvrEnemyBuild.Track(tooSoon.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Medium, 10_000 + 6 * Gap, stealthers: 1, remembered: 1);
            Assert.Multiple(() =>
            {
                Assert.That(first.Log, Is.True);
                Assert.That(same.Log, Is.False, "nothing changed");
                Assert.That(came.Log, Is.True, "a stealther came under an unchanged build and confidence");
                Assert.That(came.Was, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(tooSoon.Log, Is.False, "inside the gap");
                Assert.That(tooSoon.Next.Unlogged, Is.EqualTo(1), "counted");
                Assert.That(flickered.Log, Is.False, "back to the logged read inside the gap");
                Assert.That(went.Log, Is.True, "written when the gap is over, if the read still differs");
                Assert.That(went.Unlogged, Is.EqualTo(1), "with the changes skipped since");
            });
        }

        [Test]
        public void The_enemy_build_row_is_still_written_on_a_change_of_build_or_confidence_and_not_on_going_unknown()
        {
            RvrBuildStep first = RvrEnemyBuild.Track(RvrBuildLedger.Empty, RvrGroupBuild.Balanced, RvrBuildConfidence.Low, 10_000);
            RvrBuildStep build = RvrEnemyBuild.Track(first.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.Low, 10_000 + Gap);
            RvrBuildStep confidence = RvrEnemyBuild.Track(build.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.High, 10_000 + 2 * Gap);
            RvrBuildStep unknown = RvrEnemyBuild.Track(confidence.Next, RvrGroupBuild.Unknown, RvrBuildConfidence.Low, 10_000 + 3 * Gap, stealthers: 2);
            Assert.Multiple(() =>
            {
                Assert.That(build.Log, Is.True);
                Assert.That(confidence.Log, Is.True);
                Assert.That(unknown.Log, Is.False);
            });
        }

        // ---- through the real group: ObserveBuild with a real gamebot group ------------------------------------------------

        private static List<RvrCombatant> BombEnemies() =>
        [
            Head(eRealm.Hibernia, eCharacterClass.Enchanter, 3_000), Head(eRealm.Hibernia, eCharacterClass.Enchanter, 3_050),
            Head(eRealm.Hibernia, eCharacterClass.Enchanter, 3_100), Head(eRealm.Hibernia, eCharacterClass.Druid, 3_150),
        ];

        private static List<RvrCombatant> OurEight() => Skeleton().Select(c => c with { Living = null, Key = 0 }).ToList();

        private static (Bot Leader, Group Group) GamebotGroup()
        {
            Bot leader = Gamebot(objective: "RvR");
            leader.Region = 163;
            var group = new Group(leader);
            leader.Group = group;
            return (leader, group);
        }

        private static RvrFightBoard BoardOf(Group group, IEnumerable<RvrCombatant> enemies, long built, RvrTacticsProfile profile = RvrTacticsProfile.Field) =>
            RvrFightBoard.Build(built, 163, eRealm.Albion, OurEight(), enemies) with
            {
                State = RvrFightBoards.StateOf(group), Profile = profile,
                Plan = RvrFightPlan.Neutral(built, RvrGroupState.Empty) with { Stance = RvrStance.Engage, StanceSince = 1_000_000 },
            };

        [Test]
        public void A_strike_inside_a_bomb_group_read_gives_the_bomb_group_plan_with_the_overlay_and_its_striking_stealther_bonuses()
        {
            (Bot leader, Group group) = GamebotGroup();
            try
            {
                long now = GameLoop.GameLoopTime + 1_000;
                RvrCombatant striker = Head(eRealm.Hibernia, eCharacterClass.Nightshade, 3_200, striking: true);
                List<RvrCombatant> enemies = BombEnemies().Append(striker).ToList();
                RvrEngagementRuntime.Observe(leader, BoardOf(group, enemies, now), now);
                RvrCounterRead published = RvrFightBoards.StateOf(group).Counter;
                Assert.Multiple(() =>
                {
                    Assert.That(published.IsNone, Is.False, "published");
                    Assert.That(published.Plan.Source, Is.EqualTo("BombGroup/default +stealth overlay"), "the BombGroup plan, with the marker");
                    Assert.That(published.Plan.SeenBomberKillBonus, Is.EqualTo(RvrBuildCounter.BombGroupBomberKill), "still the BombGroup plan");
                    Assert.That(published.Seen.StealthStrikes, Is.EquivalentTo(new[] { striker.Key }));
                    Assert.That(RvrCounterBonus.Kill(published.Plan, striker, published.Seen),
                        Is.EqualTo(RvrBuildCounter.StrikingStealtherKill + KitKill(published.Plan, striker)), "the striking stealther's kill bonus");
                    Assert.That(RvrCounterBonus.Hold(published.Plan, striker, published.Seen), Is.EqualTo(RvrBuildCounter.StrikingStealtherHold));
                });
            }
            finally
            {
                RvrFightBoards.Forget(group);
            }
        }

        // The plan's kit-tag points for the enemy (none for a BombGroup plan against a Nightshade): what Kill adds besides the strike.
        private static int KitKill(RvrCounterPlan plan, RvrCombatant enemy) =>
            RvrCounterBonus.Kill(plan, enemy, RvrBuildSeen.None);

        [Test]
        public void The_striker_dies_and_the_next_board_has_the_bomb_group_plan_without_the_overlay()
        {
            (Bot leader, Group group) = GamebotGroup();
            try
            {
                long now = GameLoop.GameLoopTime + 1_000;
                RvrCombatant striker = Head(eRealm.Hibernia, eCharacterClass.Nightshade, 3_200, striking: true);
                List<RvrCombatant> bombers = BombEnemies();
                RvrEngagementRuntime.Observe(leader, BoardOf(group, bombers.Append(striker).ToList(), now), now);
                Assert.That(RvrFightBoards.StateOf(group).Counter.Plan.Source, Is.EqualTo("BombGroup/default +stealth overlay"));
                Kill(striker);
                RvrEngagementRuntime.Observe(leader, BoardOf(group, bombers, now + 1_000), now + 1_000);
                RvrCounterRead after = RvrFightBoards.StateOf(group).Counter;
                Assert.Multiple(() =>
                {
                    Assert.That(after.Plan.Source, Is.EqualTo("BombGroup/default"), "the overlay is off at the next board");
                    Assert.That(after.Seen.StealthStrikes, Is.Empty);
                    Assert.That(RvrCounterBonus.Kill(after.Plan, striker, after.Seen), Is.Zero,
                        "no striking-stealther bonus for the dead");
                    Assert.That(RvrCounterBonus.Hold(after.Plan, striker, after.Seen), Is.Zero);
                });
            }
            finally
            {
                RvrFightBoards.Forget(group);
            }
        }

        [Test]
        public void An_archer_that_dies_in_a_bomb_group_fight_does_not_bring_the_overlay_on()
        {
            (Bot leader, Group group) = GamebotGroup();
            try
            {
                long now = GameLoop.GameLoopTime + 1_000;
                RvrCombatant archer = Head(eRealm.Hibernia, eCharacterClass.Ranger, 3_200);
                List<RvrCombatant> bombers = BombEnemies();
                RvrEngagementRuntime.Observe(leader, BoardOf(group, bombers.Append(archer).ToList(), now), now);
                Kill(archer);
                RvrEngagementRuntime.Observe(leader, BoardOf(group, bombers, now + 1_000), now + 1_000);
                Assert.That(RvrFightBoards.StateOf(group).Counter.Plan.Source, Is.EqualTo("BombGroup/default"));
            }
            finally
            {
                RvrFightBoards.Forget(group);
            }
        }

        [Test]
        public void Companions_and_the_players_group_get_no_plan_whatever_is_seen_and_a_strike_does_not_change_that()
        {
            foreach (RvrTacticsProfile profile in new[] { RvrTacticsProfile.Off, RvrTacticsProfile.PlayerGroup })
            {
                (Bot leader, Group group) = GamebotGroup();
                try
                {
                    long now = GameLoop.GameLoopTime + 1_000;
                    RvrCombatant striker = Head(eRealm.Hibernia, eCharacterClass.Nightshade, 3_200, striking: true);
                    RvrEngagementRuntime.Observe(leader, BoardOf(group, BombEnemies().Append(striker).ToList(), now, profile), now);
                    Assert.Multiple(() =>
                    {
                        Assert.That(RvrFightBoards.StateOf(group).Counter.IsNone, Is.True, profile.ToString());
                        Assert.That(RvrCounterBonus.Of(BoardOf(group, BombEnemies(), now, profile)).IsNone, Is.True, profile + " read");
                    });
                }
                finally
                {
                    RvrFightBoards.Forget(group);
                }
            }
        }

        [Test]
        public void A_lone_strike_alone_gives_a_plan_only_to_an_autonomous_gamebot_group()
        {
            (Bot leader, Group group) = GamebotGroup();
            try
            {
                long now = GameLoop.GameLoopTime + 1_000;
                RvrCombatant striker = Head(eRealm.Hibernia, eCharacterClass.Nightshade, 3_200, striking: true);
                // One assassin on a board of otherwise ordinary heads: the read is Balanced, so the table says None, and the overlay
                // lays the stealth counters on top of it.
                List<RvrCombatant> enemies = new[] { eCharacterClass.Hero, eCharacterClass.Bard, eCharacterClass.Druid, eCharacterClass.Warden,
                    eCharacterClass.Champion, eCharacterClass.Animist }.Select(c => Head(eRealm.Hibernia, c, 3_000)).Append(striker).ToList();
                RvrEngagementRuntime.Observe(leader, BoardOf(group, enemies, now), now);
                RvrCounterRead published = RvrFightBoards.StateOf(group).Counter;
                Assert.Multiple(() =>
                {
                    Assert.That(published.IsNone, Is.False);
                    Assert.That(published.Plan.Source, Does.EndWith(RvrBuildCounter.OverlaySourceMarker));
                    Assert.That(published.Plan.StrikingStealtherKillBonus, Is.EqualTo(RvrBuildCounter.StrikingStealtherKill));
                });
            }
            finally
            {
                RvrFightBoards.Forget(group);
            }
        }

        // ---- the critical section (a source pin: the interleaving itself needs two game threads) --------------------------

        [Test]
        public void Source_pin_ObserveBuild_records_and_reads_the_sightings_in_one_critical_section_with_the_game_reads_before_it()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root above the test directory");
            string code = File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "bots", "autonomous", "RvrEngagementRuntime.cs"));
            int start = code.IndexOf("private static void ObserveBuild(", StringComparison.Ordinal);
            int end = code.IndexOf("private static bool CounterAllowed", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            Assert.That(end, Is.GreaterThan(start));
            string body = code.Substring(start, end - start);
            System.Text.RegularExpressions.Match section = System.Text.RegularExpressions.Regex.Match(body, @"lock \(runtime\.Lock\)\s*\{(?<inside>.*?)\n        \}", System.Text.RegularExpressions.RegexOptions.Singleline);
            // the first lock of the method only reads the "between fights" test; the critical section is the one that notes
            System.Text.RegularExpressions.MatchCollection locks = System.Text.RegularExpressions.Regex.Matches(body, @"lock \(runtime\.Lock\)");
            Assert.That(locks.Count, Is.EqualTo(2), "one short read of the between-fights test, one critical section");
            int sectionStart = body.IndexOf("Note(board.Enemies", StringComparison.Ordinal);
            Assert.That(sectionStart, Is.GreaterThan(0));
            string tail = body.Substring(body.LastIndexOf("lock (runtime.Lock)", sectionStart, StringComparison.Ordinal));
            string inside = tail.Substring(0, tail.IndexOf("LogCounter(", StringComparison.Ordinal));
            Assert.Multiple(() =>
            {
                Assert.That(section.Success, Is.True);
                Assert.That(inside, Does.Contain("runtime.BuildSightings.Note(board.Enemies"), "the record starts from the memory as it is under the lock");
                Assert.That(inside, Does.Contain("runtime.BuildSightings = sightings"), "and is stored in the same section");
                Assert.That(inside, Does.Contain(".Recent("), "and the snapshot for the board is read in the same section");
                Assert.That(inside, Does.Contain("StoreCounter("), "and the plan made from it is published in the same section, so publishes stay in order");
                Assert.That(inside, Does.Not.Contain("CastSeenOf("), "no game read under the lock");
                Assert.That(inside, Does.Not.Contain("Log."), "nothing is logged under the lock");
                Assert.That(body.IndexOf("CastSeenOf(", StringComparison.Ordinal), Is.LessThan(sectionStart), "the casts are read before it");
            });
        }
    }
}
