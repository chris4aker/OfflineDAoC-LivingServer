using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1237 (part of #1073), review round: the three levers through the real path on real gamebots in the rehearsal world
    /// (<see cref="RvrFightWorld"/>, the world <c>UT_RvrFightRehearsal</c> uses; it is in this test assembly, so the
    /// targeted-tests filter reaches it by this class's name). True Sight through the real
    /// <see cref="AutonomousBotRealmAbilities.UseActives"/>, the peel through the brain's two peel hooks, the spread through
    /// the brain's placement hook. The plan is published in the group's state as the runtime publishes it. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrCounterRealPath1237
    {
        private const int Seed = 1237;

        private static readonly RvrCounterPlan Stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);
        private static readonly RvrCounterPlan Bomb = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, false);

        // ---- True Sight -----------------------------------------------------------------------------------------------------

        [Test]
        public void True_Sight_fires_once_under_the_stealth_plan_with_no_assassin_and_not_again_inside_its_timer()
        {
            RvrCounterRealPath1237.TrueSightResult result = RvrCounterRealPath1237.TrueSight(Seed, Stealth, archer: true);
            Assert.Multiple(() =>
            {
                Assert.That(result.HasAbility, Is.True, "the Hunter has True Sight");
                Assert.That(result.OnFirst, Is.True, "under the plan, with no assassin on anyone, the archer's turn puts True Sight on");
                Assert.That(result.TimerMs, Is.GreaterThan(29 * 60_000L), "and it went on its 30-minute timer");
                Assert.That(result.OnSecond, Is.False, "taken off, a second look inside the timer does not cast it again");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void True_Sight_does_not_fire_with_no_plan_or_in_a_group_with_no_archer()
        {
            RvrCounterRealPath1237.TrueSightResult none = RvrCounterRealPath1237.TrueSight(Seed, null, archer: true);
            RvrCounterRealPath1237.TrueSightResult noArcher = RvrCounterRealPath1237.TrueSight(Seed, Stealth, archer: false);
            Assert.Multiple(() =>
            {
                Assert.That(none.HasAbility, Is.True, "control: the Hunter has it");
                Assert.That(none.OnFirst, Is.False, "None: no assassin, no True Sight (today's rule)");
                Assert.That(noArcher.HasAbility, Is.False, "a Healer does not buy True Sight");
                Assert.That(noArcher.OnFirst, Is.False, "a group with no archer never gets True Sight under the plan");
                Assert.That(noArcher.OnSecond, Is.False);
            });
        }

        [Test]
        public void Only_the_archer_build_buys_True_Sight()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            Assert.Multiple(() =>
            {
                foreach ((string name, bool buys) in new[] { ("ArcherBuild", true), ("MeleeBuild", false), ("CasterBuild", false), ("HealerBuild", false) })
                {
                    FieldInfo field = typeof(AutonomousBotRealmAbilities).GetField(name, flags);
                    Assert.That(field, Is.Not.Null, name + " exists");
                    bool has = ((System.Collections.IEnumerable)field.GetValue(null)).Cast<object>()
                        .Any(step => (string)step.GetType().GetProperty("Key")!.GetValue(step) == RvrRealmActives.TrueSight);
                    Assert.That(has, Is.EqualTo(buys), name);
                }
            });
        }

        // ---- the peel -------------------------------------------------------------------------------------------------------------

        [Test]
        public void A_melee_fighter_400_from_the_charge_is_pulled_off_by_the_tank_under_the_stealth_plan_and_not_under_None()
        {
            RvrCounterRealPath1237.PeelResult plan = RvrCounterRealPath1237.Peel(Seed, Stealth, 400);
            RvrCounterRealPath1237.PeelResult none = RvrCounterRealPath1237.Peel(Seed, null, 400);
            RvrCounterRealPath1237.PeelResult past = RvrCounterRealPath1237.Peel(Seed, Stealth, 460);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Found && none.Found && past.Found, Is.True, "each run had a turn where the tank did not over-extend");
                Assert.That(plan.ProtectionAnswered && none.ProtectionAnswered && plan.PeelAnswered && none.PeelAnswered, Is.True,
                    "the hooks answered for the open-field fight");
                Assert.That(plan.ProtectionTarget, Is.SameAs(plan.Foe), "the protection target at 400 under the plan");
                Assert.That(plan.PeelAttacker, Is.SameAs(plan.Foe), "the guard's peel turn picked him at 400 under the plan");
                Assert.That(none.ProtectionTarget, Is.Null, "None: 400 is outside 300");
                Assert.That(none.PeelAttacker, Is.Null, "None: the peel turn picked nobody");
                Assert.That(past.ProtectionTarget, Is.Null, "460 is outside 450 under the plan");
                Assert.That(past.PeelAttacker, Is.Null);
                Assert.That(plan.Errors + none.Errors + past.Errors, Is.Zero, "no service threw");
            });
        }

        // ---- the spread -------------------------------------------------------------------------------------------------------------

        [Test]
        public void In_contact_a_caster_340_from_another_walks_apart_under_the_bomb_plan_and_stays_under_None()
        {
            RvrCounterRealPath1237.SpreadResult plan = RvrCounterRealPath1237.Spread(Seed, Bomb);
            RvrCounterRealPath1237.SpreadResult none = RvrCounterRealPath1237.Spread(Seed, null);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Placed && none.Placed, Is.True, "the group's board had enemies and a centroid");
                Assert.That(plan.Distance, Is.InRange(335f, 345f), "the casters stand 340 apart");
                Assert.That(none.Distance, Is.InRange(335f, 345f));
                Assert.That(plan.Walking, Is.True, "under the bomb plan the caster walks for the held spread, in contact: " + plan.Diag);
                Assert.That(plan.SecondTurn, Is.True, "and the turn was used: " + plan.Diag);
                Assert.That(none.Walking, Is.False, "None: 340 is outside today's 297 in contact; nobody walks");
                Assert.That(none.FirstTurn || none.SecondTurn, Is.False, "None: the placement hook has no move to make");
                Assert.That(plan.Errors + none.Errors, Is.Zero, "no service threw");
            });
        }
    }
}
