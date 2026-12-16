using System;
using System.IO;
using System.Linq;
using DOL.AI.Brain;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1239 (part of #1073), owner decision 2 of 2026-12-16: the archers of one autonomous gamebot group stagger True Sight. One
    /// fires; the next fires when that one's effect has ended. Through the real
    /// <see cref="AutonomousBotRealmAbilities.UseActives"/> on real gamebots of one group in the rehearsal world
    /// (<see cref="RvrFightWorld"/>, via <see cref="TrueSightStagger1239"/>), the plan published in the group's state as the runtime
    /// publishes it, plus the pure rule and the scope (<see cref="RvrCounterBonus.Applies"/>). Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrTrueSightStagger1239
    {
        private const int Seed = 1239;
        private static readonly RvrCounterPlan Stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);

        // ---- the pure rule ---------------------------------------------------------------------------------------------------------

        [Test]
        public void The_rule_holds_an_archer_back_for_a_running_mate_or_an_earlier_ready_archer_only_where_it_applies()
        {
            Assert.Multiple(() =>
            {
                foreach (bool applies in new[] { false, true })
                    foreach (bool running in new[] { false, true })
                        foreach (bool earlier in new[] { false, true })
                            Assert.That(RvrRealmActives.TrueSightStaggerHolds(applies, running, earlier), Is.EqualTo(applies && (running || earlier)),
                                $"applies={applies} mateRunning={running} earlierReady={earlier}");
            });
        }

        // ---- two archers, the plan trigger -------------------------------------------------------------------------------------------

        [Test]
        public void Two_ready_archers_under_the_plan_in_the_same_second_fire_exactly_one_the_first_in_member_order()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            Assert.That(world.Group.GetMembersInTheGroup().Where(m => m is GameBot b && b.CharacterClass.ID == (int)eCharacterClass.Hunter).First(),
                Is.SameAs(world.Archers[0]), "control: the group's member order lists the first Hunter first");
            // the second archer is asked first: it must still wait for the first in the order
            world.LookTogether(1, 0);
            Assert.Multiple(() =>
            {
                Assert.That(world.Running(0), Is.True, "the first archer in the group's order fired");
                Assert.That(world.Running(1), Is.False, "the second did not, though it was asked first");
                Assert.That(world.RunningCount(), Is.EqualTo(1));
                Assert.That(world.TimerMs(0), Is.GreaterThan(29 * 60_000L), "its timer is the ability's, as today");
                Assert.That(world.TimerMs(1), Is.Zero, "the second's True Sight is still ready");
                Assert.That(world.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void A_look_while_one_is_running_fires_nobody_and_the_second_fires_after_the_first_effect_ends()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            world.LookTogether(0, 1);
            world.NextSecond();
            world.LookTogether(1, 0);
            bool nobodyElse = world.RunningCount() == 1 && world.Running(0) && !world.Running(1);
            world.EndEffect(0);
            world.NextSecond();
            world.LookTogether(0, 1);
            Assert.Multiple(() =>
            {
                Assert.That(nobodyElse, Is.True, "a third look while the first one runs fires nobody");
                Assert.That(world.Running(0), Is.False, "the first one's effect is off and its 30-minute timer keeps it from firing again");
                Assert.That(world.Running(1), Is.True, "the second fired at its first look after the running effect ended");
                Assert.That(world.TimerMs(1), Is.GreaterThan(29 * 60_000L));
                Assert.That(world.Errors, Is.Zero);
            });
        }

        [Test]
        public void Three_archers_cover_three_turns_one_at_a_time()
        {
            using var world = new TrueSightStagger1239(Seed, 3, Stealth, assassin: false);
            var fired = new System.Collections.Generic.List<int>();
            for (int turn = 0; turn < 3; turn++)
            {
                world.LookTogether(2, 1, 0);
                fired.Add(Enumerable.Range(0, 3).Single(i => world.Running(i)));
                world.NextSecond();
                world.EndEffect(fired[turn]);
                world.NextSecond();
            }
            Assert.That(fired, Is.EqualTo(new[] { 0, 1, 2 }), "the order of firing is the member order, one per turn");
        }

        // ---- a lone archer, and the archers that do not block ----------------------------------------------------------------------

        [Test]
        public void A_lone_archer_fires_as_today_under_the_plan_and_on_an_assassin()
        {
            using var plan = new TrueSightStagger1239(Seed, 1, Stealth, assassin: false);
            plan.LookTogether(0);
            using var assassin = new TrueSightStagger1239(Seed, 1, null, assassin: true);
            assassin.LookTogether(0);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Running(0), Is.True, "plan trigger");
                Assert.That(assassin.Running(0), Is.True, "assassin trigger");
                Assert.That(plan.Errors + assassin.Errors, Is.Zero);
            });
        }

        [Test]
        public void An_earlier_archer_with_no_True_Sight_ready_does_not_block_the_next()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            var first = (DOL.GS.RealmAbilities.TimedRealmAbility)world.Archers[0].GetAbility(RvrRealmActives.TrueSight);
            first.DisableSkill(world.Archers[0]);   // its timer is running (it fired a while ago)
            world.LookTogether(1);
            Assert.Multiple(() =>
            {
                Assert.That(world.Running(1), Is.True, "not blocked by an archer whose True Sight is on its timer");
                Assert.That(world.Running(0), Is.False);
            });
        }

        [Test]
        public void An_earlier_archer_that_is_dead_does_not_block_the_next_and_a_dead_mates_effect_is_not_counted()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            world.Archers[0].TakeDamage(world.Foe, eDamageType.Slash, world.Archers[0].Health + 10, 0);
            world.World.Run(0.3);
            Assert.That(world.Archers[0].IsAlive, Is.False, "control: the first archer is dead");
            world.LookTogether(1);
            Assert.That(world.Running(1), Is.True, "not blocked by a dead archer");
        }

        [Test]
        public void An_earlier_archer_in_another_region_does_not_block_the_next()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            Region elsewhere = world.World.AddRegion(RvrFightRehearsal.BattlegroundRegion, RvrFightRehearsal.BattlegroundZone, "elsewhere (rehearsal)");
            world.World.Place(world.Archers[0], elsewhere, 60_000, 60_000, 0, 1024);
            Assert.That(world.Archers[0].CurrentRegionID, Is.Not.EqualTo(world.Archers[1].CurrentRegionID), "control: apart");
            world.LookTogether(1);
            Assert.That(world.Running(1), Is.True, "not blocked by an archer who is out of the region");
        }

        // ---- the assassin trigger, and no trigger ------------------------------------------------------------------------------------

        [Test]
        public void The_assassin_seen_trigger_staggers_the_same_way()
        {
            using var world = new TrueSightStagger1239(Seed, 2, null, assassin: true);
            world.LookTogether(1, 0);
            bool oneOfTwo = world.RunningCount() == 1 && world.Running(0);
            world.NextSecond();
            world.LookTogether(1, 0);
            bool stillOne = world.RunningCount() == 1;
            world.EndEffect(0);
            world.NextSecond();
            world.LookTogether(1);
            Assert.Multiple(() =>
            {
                Assert.That(oneOfTwo, Is.True, "an assassin struck: exactly one, the first in order");
                Assert.That(stillOne, Is.True, "a look while it runs fires nobody");
                Assert.That(world.Running(1), Is.True, "and the second fires after it ended");
                Assert.That(world.Errors, Is.Zero);
            });
        }

        [Test]
        public void With_no_plan_and_no_assassin_nobody_fires()
        {
            using var world = new TrueSightStagger1239(Seed, 2, null, assassin: false);
            world.LookTogether(0, 1);
            world.NextSecond();
            world.LookTogether(1, 0);
            Assert.Multiple(() =>
            {
                Assert.That(world.RunningCount(), Is.Zero);
                Assert.That(world.Errors, Is.Zero);
            });
        }

        // ---- scope: only autonomous gamebot groups ------------------------------------------------------------------------------------

        [Test]
        public void The_stagger_is_for_a_board_the_counter_plan_applies_to_and_not_a_companions_or_the_players_group()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            RvrFightBoard field = world.Prime(world.Archers[1]);
            Assert.Multiple(() =>
            {
                Assert.That(field, Is.Not.Null, "control: the group has a board");
                Assert.That(RvrCounterBonus.Applies(field.Profile), Is.True, "control: an autonomous gamebot group's board");
                Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[1], field), Is.True, "the second archer waits for the first on its board");
                foreach (RvrTacticsProfile profile in new[] { RvrTacticsProfile.Off, RvrTacticsProfile.PlayerGroup })
                    Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[1], field with { Profile = profile }), Is.False,
                        profile + ": a companion's or the player's group's board is as today");
                Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[1], null), Is.False, "no board: as today");
                Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[0], field), Is.False, "the first archer in the order waits for nobody");
            });
        }

        [Test]
        public void The_players_groups_board_keeps_todays_rule_both_archers_want_True_Sight_on_an_assassin()
        {
            using var world = new TrueSightStagger1239(Seed, 2, null, assassin: true);
            RvrFightBoard board = world.Prime(world.Archers[1]);
            // the player's group keeps today's rule: both archers want True Sight on an assassin (no stagger)
            Assert.Multiple(() =>
            {
                Assert.That(RvrRealmActives.TrueSightWantedOn(board with { Profile = RvrTacticsProfile.PlayerGroup }, 1, false), Is.True, "assassin trigger, as today");
                Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[1], board with { Profile = RvrTacticsProfile.PlayerGroup }), Is.False);
                Assert.That(RvrRealmActives.TrueSightStaggered(world.Archers[0], board with { Profile = RvrTacticsProfile.PlayerGroup }), Is.False);
            });
        }

        // ---- who counts as an earlier archer that would fire (review of #1240) ------------------------------------------------------

        [Test]
        public void An_earlier_mate_holds_the_next_back_only_when_every_gate_of_its_own_look_passes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(true, true, true, true, true), Is.True, "all gates: it fires");
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(false, true, true, true, true), Is.False, "tactics Off (relic carrier, siege operator)");
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(true, false, true, true, true), Is.False, "mezzed, stunned or sitting");
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(true, true, false, true, true), Is.False, "its think ends before the actives");
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(true, true, true, false, true), Is.False, "True Sight on its timer");
                Assert.That(RvrRealmActives.TrueSightMateWouldFire(true, true, true, true, false), Is.False, "its own trigger does not hold");
            });
        }

        [Test]
        public void An_earlier_archer_whose_tactics_are_off_does_not_block_the_next_but_one_that_would_fire_still_does()
        {
            using var control = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            control.LookTogether(1);
            bool blockedByReady = !control.Running(1);
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            // a gamebot the open-field tactics leave alone (a relic carrier or a siege operator is Off by the same gate)
            typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper))!.SetValue(world.Archers[0], true);
            Assert.That(BotBrain.RvrTacticsApplyTo(world.Archers[0]), Is.False, "control: its tactics are Off");
            world.LookTogether(1);
            Assert.Multiple(() =>
            {
                Assert.That(blockedByReady, Is.True, "an earlier archer that would fire holds the later one (the stagger itself)");
                Assert.That(world.Running(1), Is.True, "an earlier archer that never reaches its own True Sight does not");
                Assert.That(world.Errors + control.Errors, Is.Zero);
            });
        }

        [Test]
        public void Under_the_assassin_trigger_an_earlier_archer_out_of_reach_does_not_block_the_archer_whose_trigger_holds()
        {
            using var apart = new TrueSightStagger1239(Seed, 2, null, assassin: true);
            apart.World.Place(apart.Archers[0], apart.Region, 56_000, 60_000, 0, 1024);   // 4,300 from the struck Warrior
            apart.LookTogether(1, 0);
            using var near = new TrueSightStagger1239(Seed, 2, null, assassin: true);
            near.LookTogether(1, 0);
            Assert.Multiple(() =>
            {
                Assert.That(apart.Running(1), Is.True, "the first archer's own trigger does not hold, so the second fires");
                Assert.That(apart.Running(0), Is.False, "and the first does not (no assassin near it)");
                Assert.That(near.Running(0) && !near.Running(1), Is.True, "control: both in reach, the first fires and holds the second");
                Assert.That(apart.Errors + near.Errors, Is.Zero);
            });
        }

        // ---- Execute: the effect and the timer, in that order -----------------------------------------------------------------------

        [Test]
        public void Execute_puts_the_effect_on_and_starts_the_reuse_timer_after_the_effect_is_on()
        {
            using var world = new TrueSightStagger1239(Seed, 1, null, assassin: false);
            var ts = (DOL.GS.RealmAbilities.TimedRealmAbility)world.Archers[0].GetAbility(RvrRealmActives.TrueSight);
            bool before = world.Running(0);
            bool done = RvrRealmActives.Execute(world.Archers[0], ts);
            Assert.Multiple(() =>
            {
                Assert.That(ts, Is.SameAs(world.Probes[0]), "control: the archer's True Sight is the probe");
                Assert.That(before, Is.False);
                Assert.That(done, Is.True);
                Assert.That(world.Running(0), Is.True, "the effect is on");
                Assert.That(world.TimerMs(0), Is.GreaterThan(29 * 60_000L), "and the 30-minute timer runs");
                Assert.That(world.Probes[0].EffectOnWhenTimerStarted, Is.True, "the effect was already on when the timer started: a mate's look in between sees it running");
            });
        }

        [Test]
        public void The_real_realm_active_look_starts_the_effect_before_the_timer()
        {
            using var world = new TrueSightStagger1239(Seed, 1, Stealth, assassin: false);
            world.LookTogether(0);
            Assert.Multiple(() =>
            {
                Assert.That(world.Running(0), Is.True);
                Assert.That(world.Probes[0].EffectOnWhenTimerStarted, Is.True, "through UseActives: the effect first, then the timer");
            });
        }

        [Test]
        public void Source_pin_in_Executes_True_Sight_case_the_effect_starts_before_the_timer_and_the_stagger_reads_readiness_before_running()
        {
            string actives = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "autonomous", "RvrRealmActives.cs"));
            int execute = actives.IndexOf("public static bool Execute(GameBot bot, TimedRealmAbility ability)", StringComparison.Ordinal);
            int caseStart = execute < 0 ? -1 : actives.IndexOf("case TrueSight:", execute, StringComparison.Ordinal);
            int caseEnd = caseStart < 0 ? -1 : actives.IndexOf("case Vanish:", caseStart, StringComparison.Ordinal);
            string block = caseStart < 0 || caseEnd < 0 ? "" : actives.Substring(caseStart, caseEnd - caseStart);
            int effect = block.IndexOf("ECSGameEffectFactory.Create(new(bot, TrueSightMilliseconds, 1)", StringComparison.Ordinal);
            int timer = block.IndexOf("ability.DisableSkill(bot);", StringComparison.Ordinal);
            int staggered = actives.IndexOf("public static bool TrueSightStaggered(", StringComparison.Ordinal);
            int ready = actives.IndexOf("GetSkillDisabledDuration(ts) <= 0", staggered, StringComparison.Ordinal);
            int running = actives.IndexOf("ContainsEffectForEffectType(eEffect.TrueSight)", ready, StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(block, Is.Not.Empty, "the True Sight case of Execute was found (up to Vanish's)");
                Assert.That(effect, Is.GreaterThanOrEqualTo(0));
                Assert.That(timer, Is.GreaterThan(effect), "within the True Sight case: the effect first, then the timer");
                Assert.That(actives, Does.Contain("TrueSightMilliseconds = 60_000"), "its length is as today");
                Assert.That(ready, Is.GreaterThan(staggered), "the stagger reads readiness ...");
                Assert.That(running, Is.GreaterThan(ready), "... before it reads who is running");
            });
        }

        private static string GameServerRoot()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root above the test directory");
            return Path.Combine(dir, "source", "server", "GameServer");
        }
    }
}
