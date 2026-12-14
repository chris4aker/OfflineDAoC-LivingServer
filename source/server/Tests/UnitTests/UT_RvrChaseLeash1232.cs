using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1232 (part of #1073): the chase leash reads the counter plan. Built from the real classes: real plans from
    /// <see cref="RvrBuildCounter.For"/>, real boards, the real <see cref="RvrChaseLeash.LeashPercent"/>,
    /// <see cref="RvrEngagement.ChaseLeash(RvrSkillTier, double, int)"/> and
    /// <see cref="RvrChaseLeash.TimeLimitMilliseconds(RvrSkillTier, double, int)"/>. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrChaseLeash1232 : DutyLeaseFixture
    {
        private static long _nextKey = 6_600_000_000;

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0) => new()
        {
            Living = DutyLeaseTestKit.Gamebot(realm: realm, objective: "RvR"),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50, X = x,
        };

        private static RvrFightBoard Board(IEnumerable<RvrCombatant> members, IEnumerable<RvrCombatant> enemies, RvrCounterPlan plan,
            RvrBuildSeen seen = null, RvrTacticsProfile profile = RvrTacticsProfile.Field, long builtAt = 5_000, long confirmedAt = 4_000)
        {
            RvrFightBoard board = RvrFightBoard.Build(builtAt, 51, eRealm.Albion, members, enemies);
            return board with
            {
                Profile = profile,
                State = new RvrGroupState { Counter = new RvrCounterRead(plan, seen ?? RvrBuildSeen.None, confirmedAt) },
            };
        }

        private static List<RvrCombatant> Ours(RvrCombatant chaser) =>
            [chaser, Head(eRealm.Albion, eCharacterClass.Cleric, -300), Head(eRealm.Albion, eCharacterClass.Sorcerer, -400)];

        private static readonly RvrSkillTier[] Tiers = [RvrSkillTier.Casual, RvrSkillTier.Average, RvrSkillTier.Veteran];
        private static readonly double[] Boldnesses = [0, 0.5, 1.0];

        private static RvrBuildSeen Stealthers(params RvrCombatant[] heads) =>
            new() { Stealthers = heads.Select(h => h.Key).ToImmutableHashSet() };

        // ---- the integer arithmetic ------------------------------------------------------------------------------------------

        [Test]
        public void Scale_rounds_half_up_in_integers_and_100_percent_returns_the_value_itself()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.Scale(2_000, 50), Is.EqualTo(1_000));
                Assert.That(RvrChaseLeash.Scale(1_500, 150), Is.EqualTo(2_250));
                Assert.That(RvrChaseLeash.Scale(25, 50), Is.EqualTo(13), "12.5 rounds up");
                Assert.That(RvrChaseLeash.Scale(24, 50), Is.EqualTo(12));
                Assert.That(RvrChaseLeash.Scale(15_000L, 50), Is.EqualTo(7_500L));
                foreach (int value in new[] { 0, 1, 7, 99, 12_345, 2_147_483_647 })
                {
                    Assert.That(RvrChaseLeash.Scale(value, 100), Is.EqualTo(value), "100 percent is the value itself: " + value);
                    Assert.That(RvrChaseLeash.Scale((long)value * 7, 100), Is.EqualTo((long)value * 7));
                    Assert.That(RvrChaseLeash.Scale(value, 0), Is.EqualTo(value), "no percent below 1 is set by a plan: left as it is");
                }
            });
        }

        // ---- the table, each row, a melee and a non-melee member -------------------------------------------------------------

        public static IEnumerable<TestCaseData> Rows()
        {
            yield return new TestCaseData(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, 50, 50).SetName("TankTrain default");
            yield return new TestCaseData(RvrGroupBuild.TankTrain, RvrGroupBuild.TankTrain, 100, 100).SetName("TankTrain mirror");
            yield return new TestCaseData(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, 50, 50).SetName("BombGroup default");
            yield return new TestCaseData(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, 100, 100).SetName("BombGroup tanks dive");
            yield return new TestCaseData(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, 150, 100).SetName("RangedCasters push");
            yield return new TestCaseData(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, 100, 100).SetName("RangedCasters hold");
            yield return new TestCaseData(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, 100, 100).SetName("StealthGroup row, a visible target");
        }

        [TestCaseSource(nameof(Rows))]
        public void Each_row_scales_the_distance_and_the_time_by_the_same_percent_for_a_melee_and_a_non_melee_member(
            RvrGroupBuild ours, RvrGroupBuild theirs, int melee, int other)
        {
            RvrCounterPlan plan = RvrBuildCounter.For(ours, theirs, false);
            foreach ((eCharacterClass characterClass, int expected, string word) in new[]
                     {
                         (eCharacterClass.Mercenary, melee, "melee"), (eCharacterClass.Armsman, melee, "tank"),
                         (eCharacterClass.Cleric, other, "healer"), (eCharacterClass.Sorcerer, other, "caster"),
                     })
            {
                RvrCombatant chaser = Head(eRealm.Albion, characterClass);
                RvrCombatant runner = Head(eRealm.Midgard, eCharacterClass.Thane, 800);
                RvrFightBoard board = Board(Ours(chaser), [runner], plan);
                int percent = RvrChaseLeash.LeashPercent(board, chaser.Living, runner.Key);
                Assert.That(percent, Is.EqualTo(expected), $"{theirs} {word}");
                Assert.Multiple(() =>
                {
                    foreach (RvrSkillTier tier in Tiers)
                        foreach (double boldness in Boldnesses)
                        {
                            Assert.That(RvrEngagement.ChaseLeash(tier, boldness, percent),
                                Is.EqualTo(RvrEngagement.ChaseLeash(tier, boldness) * expected / 100), $"distance {theirs} {word} {tier} {boldness}");
                            Assert.That(RvrChaseLeash.TimeLimitMilliseconds(tier, boldness, percent),
                                Is.EqualTo(RvrChaseLeash.TimeLimitMilliseconds(tier, boldness) * expected / 100), $"time {theirs} {word} {tier} {boldness}");
                        }
                });
            }
        }

        [Test]
        public void A_member_that_is_not_melee_by_role_gets_the_other_percent_and_one_not_on_the_board_too()
        {
            RvrCounterPlan plan = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false);
            RvrCombatant runner = Head(eRealm.Midgard, eCharacterClass.Runemaster, 800);
            Assert.Multiple(() =>
            {
                foreach ((eCharacterClass characterClass, int expected) in new[]
                         {
                             (eCharacterClass.Armsman, 150), (eCharacterClass.Mercenary, 150), (eCharacterClass.Paladin, 150),
                             (eCharacterClass.Cleric, 100), (eCharacterClass.Sorcerer, 100), (eCharacterClass.Scout, 100),
                             (eCharacterClass.Infiltrator, 100), (eCharacterClass.Minstrel, 100),
                         })
                {
                    RvrCombatant chaser = Head(eRealm.Albion, characterClass);
                    Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(chaser), [runner], plan), chaser.Living, runner.Key), Is.EqualTo(expected),
                        characterClass + " role " + chaser.Role);
                }
                RvrCombatant stranger = Head(eRealm.Albion, eCharacterClass.Mercenary);
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(Head(eRealm.Albion, eCharacterClass.Armsman)), [runner], plan),
                    stranger.Living, runner.Key), Is.EqualTo(100), "a chaser that is not on the board is everyone else");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(stranger), [runner], plan), null, runner.Key), Is.EqualTo(100), "no chaser");
            });
        }

        // ---- None, companions, the player's group: today's values exactly ----------------------------------------------------

        [Test]
        public void None_a_missing_plan_a_stale_plan_and_a_companion_or_player_group_board_give_exactly_todays_leash()
        {
            RvrCounterPlan real = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false);
            RvrCombatant melee = Head(eRealm.Albion, eCharacterClass.Mercenary);
            RvrCombatant healer = Head(eRealm.Albion, eCharacterClass.Cleric);
            RvrCombatant runner = Head(eRealm.Midgard, eCharacterClass.Thane, 800);
            var boards = new Dictionary<string, RvrFightBoard>
            {
                ["None plan"] = Board(Ours(melee), [runner], RvrBuildCounter.None),
                ["no counter at all"] = RvrFightBoard.Build(5_000, 51, eRealm.Albion, Ours(melee), [runner]),
                ["a plan the group has not confirmed for over the window"] =
                    Board(Ours(melee), [runner], real, builtAt: 5_000 + RvrEnemyBuild.SeenMilliseconds + 1, confirmedAt: 5_000),
                ["a companion's or helper's board (Off)"] = Board(Ours(melee), [runner], real, profile: RvrTacticsProfile.Off),
                ["a player's group board"] = Board(Ours(melee), [runner], real, profile: RvrTacticsProfile.PlayerGroup),
            };
            Assert.Multiple(() =>
            {
                foreach ((string name, RvrFightBoard board) in boards)
                    foreach (RvrCombatant chaser in new[] { melee, healer })
                    {
                        int percent = RvrChaseLeash.LeashPercent(board, chaser.Living, runner.Key);
                        Assert.That(percent, Is.EqualTo(100), name);
                        foreach (RvrSkillTier tier in Tiers)
                            foreach (double boldness in Boldnesses)
                            {
                                Assert.That(RvrEngagement.ChaseLeash(tier, boldness, percent), Is.EqualTo(RvrEngagement.ChaseLeash(tier, boldness)), name);
                                Assert.That(RvrChaseLeash.TimeLimitMilliseconds(tier, boldness, percent),
                                    Is.EqualTo(RvrChaseLeash.TimeLimitMilliseconds(tier, boldness)), name);
                            }
                    }
                Assert.That(RvrChaseLeash.LeashPercent(null, melee.Living, runner.Key), Is.EqualTo(100), "no board");
            });
        }

        [Test]
        public void A_plan_at_100_percent_on_a_mixed_board_changes_nothing_for_any_member()
        {
            RvrCounterPlan plan = RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, false);
            List<RvrCombatant> members =
            [
                Head(eRealm.Albion, eCharacterClass.Armsman), Head(eRealm.Albion, eCharacterClass.Mercenary), Head(eRealm.Albion, eCharacterClass.Cleric),
                Head(eRealm.Albion, eCharacterClass.Sorcerer), Head(eRealm.Albion, eCharacterClass.Scout), Head(eRealm.Albion, eCharacterClass.Infiltrator),
            ];
            RvrCombatant runner = Head(eRealm.Midgard, eCharacterClass.Runemaster, 800);
            RvrFightBoard board = Board(members, [runner], plan);
            Assert.Multiple(() =>
            {
                foreach (RvrCombatant member in members)
                    Assert.That(RvrChaseLeash.LeashPercent(board, member.Living, runner.Key), Is.EqualTo(100), member.Class.ToString());
            });
        }

        // ---- the stealth-target percent ---------------------------------------------------------------------------------------

        [Test]
        public void The_stealth_target_percent_applies_to_a_vanished_living_stealther_only()
        {
            RvrCounterPlan overlaid = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, true);
            RvrCombatant melee = Head(eRealm.Albion, eCharacterClass.Mercenary);
            RvrCombatant healer = Head(eRealm.Albion, eCharacterClass.Cleric);
            RvrCombatant vanished = Head(eRealm.Midgard, eCharacterClass.Shadowblade, 800);
            RvrCombatant visible = Head(eRealm.Midgard, eCharacterClass.Nightshade, 800);
            RvrCombatant other = Head(eRealm.Midgard, eCharacterClass.Thane, 800);
            Assert.That(overlaid.StealthTargetLeashScalePercent, Is.EqualTo(50), "the overlay's own stealth-target percent");
            Assert.That(overlaid.MeleeLeashScalePercent, Is.EqualTo(50), "the TankTrain default's melee leash, left as it is");
            // The TankTrain default's 50 is already as low: use plans whose own percent is higher than the stealth one.
            RvrCounterPlan roomy = overlaid with { MeleeLeashScalePercent = 100, OtherLeashScalePercent = 100 };
            RvrBuildSeen seen = Stealthers(vanished, visible);
            RvrFightBoard board = Board(Ours(melee), [visible, other], roomy, seen);
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.VanishedStealther(board, seen, vanished.Key), Is.True, "remembered, not listed");
                Assert.That(RvrChaseLeash.LeashPercent(board, melee.Living, vanished.Key), Is.EqualTo(50), "vanished living stealther, melee");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(healer), [visible], roomy, seen), healer.Living, vanished.Key), Is.EqualTo(50),
                    "vanished living stealther, not melee");
                Assert.That(RvrChaseLeash.LeashPercent(board, melee.Living, visible.Key), Is.EqualTo(100), "a visible stealther (listed): the member's own percent");
                Assert.That(RvrChaseLeash.VanishedStealther(board, seen, visible.Key), Is.False);
                Assert.That(RvrChaseLeash.LeashPercent(board, melee.Living, other.Key), Is.EqualTo(100), "not a stealther at all");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [other], roomy, RvrBuildSeen.None), melee.Living, vanished.Key), Is.EqualTo(100),
                    "not remembered (a dead stealther is left out of the sightings: RvrBuildSightings.Recent)");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [], roomy, seen), melee.Living, vanished.Key), Is.EqualTo(50),
                    "an empty board: the remembered stealther is gone");
                Assert.That(RvrChaseLeash.VanishedStealther(board, null, vanished.Key), Is.False, "no sightings");
            });
        }

        [Test]
        public void The_stealth_target_percent_replaces_the_members_own_only_when_it_is_lower()
        {
            RvrCombatant melee = Head(eRealm.Albion, eCharacterClass.Mercenary);
            RvrCombatant healer = Head(eRealm.Albion, eCharacterClass.Cleric);
            RvrCombatant vanished = Head(eRealm.Midgard, eCharacterClass.Infiltrator, 800);
            RvrBuildSeen seen = Stealthers(vanished);
            // The casters-push melee 150 becomes 50 on a vanished stealther; the others' 100 becomes 50.
            RvrCounterPlan push = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false) with { StealthTargetLeashScalePercent = 50 };
            // A member's own percent already lower than the stealth-target one stays.
            RvrCounterPlan lowOwn = push with { MeleeLeashScalePercent = 30, OtherLeashScalePercent = 30 };
            // Equal: nothing to replace. No stealth-target percent (100): the member's own.
            RvrCounterPlan equalOwn = push with { MeleeLeashScalePercent = 50, OtherLeashScalePercent = 50 };
            RvrCounterPlan noStealthPercent = push with { StealthTargetLeashScalePercent = 100 };
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [], push, seen), melee.Living, vanished.Key), Is.EqualTo(50), "150 becomes 50");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(healer), [], push, seen), healer.Living, vanished.Key), Is.EqualTo(50), "100 becomes 50");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [], lowOwn, seen), melee.Living, vanished.Key), Is.EqualTo(30), "own lower stays");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(healer), [], lowOwn, seen), healer.Living, vanished.Key), Is.EqualTo(30), "own lower stays, other");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [], equalOwn, seen), melee.Living, vanished.Key), Is.EqualTo(50), "equal");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [], noStealthPercent, seen), melee.Living, vanished.Key), Is.EqualTo(150),
                    "a plan with no stealth-target percent leaves the push's 150");
            });
        }

        [Test]
        public void The_real_stealth_rows_and_the_overlay_give_the_approved_percents_for_a_vanished_stealther()
        {
            RvrCombatant melee = Head(eRealm.Albion, eCharacterClass.Mercenary);
            RvrCombatant healer = Head(eRealm.Albion, eCharacterClass.Cleric);
            RvrCombatant vanished = Head(eRealm.Midgard, eCharacterClass.Nightshade, 800);
            RvrCombatant visible = Head(eRealm.Midgard, eCharacterClass.Thane, 800);
            RvrBuildSeen seen = Stealthers(vanished);
            Assert.Multiple(() =>
            {
                // StealthGroup row: the row's own 100 for the visible target, 50 once the stealther has vanished.
                RvrCounterPlan row = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], row, seen), melee.Living, visible.Key), Is.EqualTo(100));
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], row, seen), melee.Living, vanished.Key), Is.EqualTo(50));
                // The overlay on the casters row: the push is cancelled, melee 100 (not 150), and a vanished stealther 50.
                RvrCounterPlan pushOverlay = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, true);
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], pushOverlay, seen), melee.Living, visible.Key), Is.EqualTo(100), "push cancelled");
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], pushOverlay, seen), melee.Living, vanished.Key), Is.EqualTo(50));
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(healer), [visible], pushOverlay, seen), healer.Living, vanished.Key), Is.EqualTo(50));
                // The overlay on a bomb group dive row (100): a vanished stealther 50, a visible target 100.
                RvrCounterPlan diveOverlay = RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, true);
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], diveOverlay, seen), melee.Living, visible.Key), Is.EqualTo(100));
                Assert.That(RvrChaseLeash.LeashPercent(Board(Ours(melee), [visible], diveOverlay, seen), melee.Living, vanished.Key), Is.EqualTo(50));
            });
        }

        // ---- the log row ------------------------------------------------------------------------------------------------------

        [Test]
        public void The_gamebot_row_reports_the_percent_applied()
        {
            string row = RvrChaseLeash.DescribeGamebot("G1", "Bot", "Foe", RvrChaseStop.Leash, RvrChaseAnchorKind.Healers, 2_100, 2_400, 1_000, 50,
                9_500, 7_500, 3_000, 0.5, RvrSkillTier.Average);
            Assert.That(row, Is.EqualTo("RVR_CHASE who=gamebot group=G1 bot=\"Bot\" target=\"Foe\" why=leash anchor=healers " +
                                        "fromGroup=2100 targetFromGroup=2400 leash=1000 leashPct=50 chaseS=9.5 limitS=7.5 keep=3000 boldness=0.50 skill=Average"));
        }

        // ---- the wiring (source pins: the leash paths are per-member ticks and the companions must not change) ---------------

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        private static string Between(string text, string start, string end)
        {
            int from = text.IndexOf(start, StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
            int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            Assert.That(to, Is.GreaterThan(from), end);
            return text.Substring(from, to - from);
        }

        [Test]
        public void The_gamebot_leash_reads_the_plan_and_the_companions_do_not()
        {
            const string Bots = "source/server/GameServer/bots/";
            string brain = Between(Source(Bots + "BotBrain.RvrTactics.cs"), "private void MaintainRvrChaseLeash(", "private RvrChaseClock _rvrChaseClock;");
            string companion = Source(Bots + "CompanionRvrEngage.World.cs");
            string recovery = Source(Bots + "TemporaryCompanionRecovery.cs");
            string leashCode = Between(Source(Bots + "autonomous/RvrChaseLeash.cs"), "public static int LeashPercent(", "public static string DescribeGamebot(");
            Assert.Multiple(() =>
            {
                Assert.That(brain, Does.Contain("RvrChaseLeash.LeashPercent(board, bot, RvrPartyKey.TargetKey(target))"));
                Assert.That(brain, Does.Contain("RvrEngagement.ChaseLeash(tier, boldness, leashPercent)"));
                Assert.That(brain, Does.Contain("RvrChaseLeash.TimeLimitMilliseconds(tier, boldness, leashPercent)"));
                Assert.That(brain, Does.Contain("leash, leashPercent,"), "the row says the percent applied");
                foreach ((string name, string text) in new[] { ("CompanionRvrEngage.World.cs", companion), ("TemporaryCompanionRecovery.cs", recovery) })
                {
                    Assert.That(text, Does.Not.Contain("LeashPercent"), name);
                    Assert.That(text, Does.Not.Contain("RvrCounter"), name);
                    Assert.That(text, Does.Not.Contain("RvrEngagement.ChaseLeash("), name);
                }
                Assert.That(CompanionRvrEngage.CompanionChaseLimitMilliseconds, Is.EqualTo(RvrChaseLeash.TimeLimitMilliseconds(RvrSkillTier.Average, 0)));
                Assert.That(leashCode, Does.Not.Contain("lock ("), "no lock on a per-member tick");
                Assert.That(leashCode, Does.Not.Contain("Linq"), "no LINQ");
                Assert.That(leashCode, Does.Not.Contain(" new "), "no allocation");
                Assert.That(leashCode, Does.Not.Contain("foreach"), "indexed loops over the board's arrays");
                Assert.That(leashCode, Does.Contain("RvrCounterBonus.Of(board)"), "read as the orders read it, one board behind");
            });
        }
    }
}
