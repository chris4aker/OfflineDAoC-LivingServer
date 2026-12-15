using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1203 (part of #1073): the counter table's kill, hold and interrupt bonuses (RvrCounterBonus) and the three orders
    /// that add them (RvrTargetPriority.Score and HoldScore, RvrInterruptPlan.Order, through RvrAssist.Plan,
    /// RvrCrowdControlPlan.Plan and RvrInterruptPlan.Plan). Built from the real classes: real combatants, real plans from
    /// RvrBuildCounter.For, real reads from RvrEnemyBuild.Read. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrCounterBonus : DutyLeaseFixture
    {
        private static readonly RvrTacticsSwitches On = RvrTacticsSwitches.AllOn;
        private static long _nextKey = 8_800_000_000;

        // This fixture keeps its own keys: RvrFieldTestKit's counter seeds other fixtures' group rolls (RvrAssist.GroupSeed),
        // so taking keys from it would move their rolls (UT_RvrPlayerGroupProfile600 has a 5% wrong-call roll that depends on it).
        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0, int y = 0, bool targetsGroup = false,
            int health = 100) => new()
        {
            Living = DutyLeaseTestKit.Gamebot(realm: realm, objective: "RvR"),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50, HealthPercent = health,
            X = x, Y = y, TargetsGroup = targetsGroup,
        };

        private static RvrCombatant Foe(eRealm realm, eCharacterClass characterClass, int x = 400, int y = 0, int health = 100) =>
            Head(realm, characterClass, x, y, targetsGroup: true, health: health);

        private static List<RvrCombatant> AlbionEight() =>
        [
            Head(eRealm.Albion, eCharacterClass.Armsman), Head(eRealm.Albion, eCharacterClass.Mercenary, 50),
            Head(eRealm.Albion, eCharacterClass.Mercenary, 100), Head(eRealm.Albion, eCharacterClass.Paladin, 150),
            Head(eRealm.Albion, eCharacterClass.Cleric, -300), Head(eRealm.Albion, eCharacterClass.Cleric, -350, 100),
            Head(eRealm.Albion, eCharacterClass.Sorcerer, -400), Head(eRealm.Albion, eCharacterClass.Minstrel, -200),
        ];

        private static RvrCounterPlan Plan(RvrGroupBuild ours, RvrGroupBuild theirs, bool overlay = false) =>
            RvrBuildCounter.For(ours, theirs, overlay);

        private static RvrBuildSeen SeenBombing(params RvrCombatant[] heads) =>
            new() { PbaoeCasters = heads.Select(h => h.Key).ToImmutableHashSet() };

        /// <summary>Assassins that struck (#1234: the set the striking bonuses read; the real memory keeps every striker in StealthStrikes too, assassins also in AssassinStrikes).</summary>
        private static RvrBuildSeen SeenStriking(params RvrCombatant[] heads) =>
            new() { StealthStrikes = heads.Select(h => h.Key).ToImmutableHashSet(), AssassinStrikes = heads.Select(h => h.Key).ToImmutableHashSet() };

        /// <summary>Stealth-class heads that struck but are not assassins (an archer's shot): in StealthStrikes only, as the real memory keeps them.</summary>
        private static RvrBuildSeen SeenShooting(params RvrCombatant[] heads) =>
            new() { StealthStrikes = heads.Select(h => h.Key).ToImmutableHashSet() };

        private static RvrCounterRead Read(RvrCounterPlan plan, RvrBuildSeen seen, long at = 1_000) => new(plan, seen, at);

        private static RvrFightBoard WithCounter(RvrFightBoard board, RvrCounterRead counter, RvrTacticsProfile profile = RvrTacticsProfile.Field) =>
            board with { State = new RvrGroupState { Counter = counter }, Profile = profile };

        // ---- the bonus functions: kill -------------------------------------------------------------------------------------

        [Test]
        public void Kill_against_a_tank_train_a_singer_gets_20_and_only_a_main_healer_gets_10_or_35_in_the_mirror()
        {
            RvrCounterPlan plain = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain);
            RvrCounterPlan mirror = Plan(RvrGroupBuild.TankTrain, RvrGroupBuild.TankTrain);
            RvrBuildSeen none = RvrBuildSeen.None;
            Assert.Multiple(() =>
            {
                foreach (eCharacterClass singer in new[] { eCharacterClass.Bard, eCharacterClass.Skald, eCharacterClass.Minstrel })
                {
                    Assert.That(RvrCounterBonus.Kill(plain, Foe(eRealm.Midgard, singer), none), Is.EqualTo(20), singer.ToString());
                    Assert.That(RvrCounterBonus.Kill(mirror, Foe(eRealm.Midgard, singer), none), Is.EqualTo(20), "mirror " + singer);
                }
                foreach (eCharacterClass healer in new[] { eCharacterClass.Cleric, eCharacterClass.Healer, eCharacterClass.Druid })
                {
                    Assert.That(RvrCounterBonus.Kill(plain, Foe(eRealm.Albion, healer), none), Is.EqualTo(10), healer.ToString());
                    Assert.That(RvrCounterBonus.Kill(mirror, Foe(eRealm.Albion, healer), none), Is.EqualTo(35), "mirror " + healer);
                }
                foreach (eCharacterClass support in new[] { eCharacterClass.Friar, eCharacterClass.Shaman, eCharacterClass.Warden })
                    Assert.That(RvrCounterBonus.Kill(mirror, Foe(eRealm.Albion, support), none), Is.Zero, "not a main healer: " + support);
                Assert.That(RvrCounterBonus.Kill(plain, Foe(eRealm.Albion, eCharacterClass.Mercenary), none), Is.Zero);
                Assert.That(RvrCounterBonus.Kill(plain, Foe(eRealm.Albion, eCharacterClass.Armsman), none), Is.Zero);
            });
        }

        [Test]
        public void Kill_against_a_bomb_group_a_tagged_bomber_gets_30_a_seen_non_bomber_gets_30_and_both_is_30_never_60()
        {
            RvrCounterPlan plan = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup);
            RvrCombatant spiritmaster = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster);
            RvrCombatant eldritch = Foe(eRealm.Hibernia, eCharacterClass.Eldritch);
            RvrCombatant wizard = Foe(eRealm.Albion, eCharacterClass.Wizard);
            RvrCombatant cleric = Foe(eRealm.Albion, eCharacterClass.Cleric);
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Kill(plan, spiritmaster, RvrBuildSeen.None), Is.EqualTo(30), "tagged, not seen");
                Assert.That(RvrCounterBonus.Kill(plan, eldritch, RvrBuildSeen.None), Is.EqualTo(30), "tagged, not seen (Bomber and Nuker: only the Bomber has a row)");
                Assert.That(RvrCounterBonus.Kill(plan, wizard, RvrBuildSeen.None), Is.Zero, "a Wizard is not tagged");
                Assert.That(RvrCounterBonus.Kill(plan, wizard, SeenBombing(wizard)), Is.EqualTo(30), "seen, not a bomber class");
                Assert.That(RvrCounterBonus.Kill(plan, spiritmaster, SeenBombing(spiritmaster)), Is.EqualTo(30), "tagged and seen: once");
                Assert.That(RvrCounterBonus.Kill(plan, eldritch, SeenBombing(eldritch, wizard)), Is.EqualTo(30), "tagged and seen: once");
                Assert.That(RvrCounterBonus.Kill(plan, cleric, SeenBombing(wizard)), Is.Zero, "another head's sighting");
                Assert.That(RvrCounterBonus.Kill(plan, cleric, SeenBombing(cleric)), Is.EqualTo(30), "a seen bomber of any class");
            });
        }

        [Test]
        public void Kill_tags_sum_and_the_bomber_is_counted_once_beside_other_tags()
        {
            RvrCounterPlan plan = RvrBuildCounter.None with
            {
                Source = "test",
                KillOrderBonus = ImmutableDictionary<RvrKitTag, int>.Empty
                    .Add(RvrKitTag.Singer, 20).Add(RvrKitTag.Melee, 7).Add(RvrKitTag.Bomber, 30).Add(RvrKitTag.Nuker, 5),
                SeenBomberKillBonus = 30,
            };
            RvrCombatant skald = Foe(eRealm.Midgard, eCharacterClass.Skald);          // Singer + Melee
            RvrCombatant eldritch = Foe(eRealm.Hibernia, eCharacterClass.Eldritch);   // Bomber + Nuker
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Kill(plan, skald, RvrBuildSeen.None), Is.EqualTo(27), "Singer 20 + Melee 7");
                Assert.That(RvrCounterBonus.Kill(plan, eldritch, RvrBuildSeen.None), Is.EqualTo(35), "Bomber 30 + Nuker 5");
                Assert.That(RvrCounterBonus.Kill(plan, eldritch, SeenBombing(eldritch)), Is.EqualTo(35), "seen as well: the bomber's 30 once");
            });
        }

        [Test]
        public void Kill_a_striking_stealther_gets_60_only_under_a_plan_that_has_it_and_only_when_seen_striking()
        {
            RvrCombatant infiltrator = Foe(eRealm.Albion, eCharacterClass.Infiltrator);
            RvrCombatant other = Foe(eRealm.Albion, eCharacterClass.Infiltrator);
            RvrCounterPlan stealthRow = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup);
            RvrCounterPlan overlaid = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, overlay: true);
            RvrCounterPlan noStrikes = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain);
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Kill(stealthRow, infiltrator, SeenStriking(infiltrator)), Is.EqualTo(60));
                Assert.That(RvrCounterBonus.Kill(overlaid, infiltrator, SeenStriking(infiltrator)), Is.EqualTo(60), "the overlay carries it");
                Assert.That(RvrCounterBonus.Kill(stealthRow, other, SeenStriking(infiltrator)), Is.Zero, "another head struck");
                Assert.That(RvrCounterBonus.Kill(stealthRow, infiltrator, RvrBuildSeen.None), Is.Zero, "not seen striking");
                Assert.That(RvrCounterBonus.Kill(noStrikes, infiltrator, SeenStriking(infiltrator)), Is.Zero, "a plan without the bonus");
            });
        }

        // ---- the bonus functions: hold and interrupt -------------------------------------------------------------------------

        [Test]
        public void Hold_a_seen_bomber_gets_30_and_a_striking_stealther_35_each_only_under_a_plan_that_has_it()
        {
            RvrCombatant wizard = Foe(eRealm.Albion, eCharacterClass.Wizard);
            RvrCombatant infiltrator = Foe(eRealm.Albion, eCharacterClass.Infiltrator);
            RvrCounterPlan bomb = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup);
            RvrCounterPlan stealth = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup);
            RvrCounterPlan both = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, overlay: true);
            RvrBuildSeen seenBoth = new()
            {
                PbaoeCasters = ImmutableHashSet.Create(wizard.Key), AssassinStrikes = ImmutableHashSet.Create(infiltrator.Key),
            };
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Hold(bomb, wizard, seenBoth), Is.EqualTo(30));
                Assert.That(RvrCounterBonus.Hold(bomb, wizard, RvrBuildSeen.None), Is.Zero, "a tagged bomber is not held first until it is seen");
                Assert.That(RvrCounterBonus.Hold(bomb, infiltrator, seenBoth), Is.Zero, "the bomb plan has no stealther hold bonus");
                Assert.That(RvrCounterBonus.Hold(stealth, infiltrator, seenBoth), Is.EqualTo(35));
                Assert.That(RvrCounterBonus.Hold(stealth, wizard, seenBoth), Is.Zero, "the stealth plan has no bomber hold bonus");
                Assert.That(RvrCounterBonus.Hold(both, wizard, seenBoth), Is.EqualTo(30));
                Assert.That(RvrCounterBonus.Hold(both, infiltrator, seenBoth), Is.EqualTo(35));
            });
        }

        [Test]
        public void Interrupt_a_seen_bomber_gets_1500_under_a_bomb_plan_and_nothing_else_does()
        {
            RvrCombatant wizard = Foe(eRealm.Albion, eCharacterClass.Wizard);
            RvrCombatant druid = Foe(eRealm.Hibernia, eCharacterClass.Druid);
            RvrCounterPlan bomb = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup);
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Interrupt(bomb, wizard, SeenBombing(wizard)), Is.EqualTo(1_500));
                Assert.That(RvrCounterBonus.Interrupt(bomb, wizard, RvrBuildSeen.None), Is.Zero, "not seen casting");
                Assert.That(RvrCounterBonus.Interrupt(bomb, druid, SeenBombing(wizard)), Is.Zero);
                Assert.That(RvrCounterBonus.Interrupt(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain), wizard, SeenBombing(wizard)), Is.Zero);
            });
        }

        [Test]
        public void None_and_a_pet_give_zero_from_all_three_for_every_enemy()
        {
            var all = new List<RvrCombatant>();
            foreach (eCharacterClass c in new[] { eCharacterClass.Spiritmaster, eCharacterClass.Cleric, eCharacterClass.Skald,
                         eCharacterClass.Infiltrator, eCharacterClass.Wizard, eCharacterClass.Armsman })
                all.Add(Foe(eRealm.Midgard, c));
            RvrBuildSeen everything = new()
            {
                PbaoeCasters = all.Select(h => h.Key).ToImmutableHashSet(), AssassinStrikes = all.Select(h => h.Key).ToImmutableHashSet(),
            };
            RvrCounterPlan loaded = Plan(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, overlay: true);
            RvrCombatant pet = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster) with { IsPet = true };
            RvrBuildSeen petSeen = new()
            {
                PbaoeCasters = ImmutableHashSet.Create(pet.Key), AssassinStrikes = ImmutableHashSet.Create(pet.Key),
            };
            Assert.Multiple(() =>
            {
                foreach (RvrCombatant enemy in all)
                {
                    Assert.That(RvrCounterBonus.Kill(RvrBuildCounter.None, enemy, everything), Is.Zero, "None kill " + enemy.Class);
                    Assert.That(RvrCounterBonus.Hold(RvrBuildCounter.None, enemy, everything), Is.Zero, "None hold " + enemy.Class);
                    Assert.That(RvrCounterBonus.Interrupt(RvrBuildCounter.None, enemy, everything), Is.Zero, "None interrupt " + enemy.Class);
                }
                Assert.That(RvrCounterBonus.Kill(loaded, pet, petSeen), Is.Zero, "pet kill");
                Assert.That(RvrCounterBonus.Hold(loaded, pet, petSeen), Is.Zero, "pet hold");
                Assert.That(RvrCounterBonus.Interrupt(loaded, pet, petSeen), Is.Zero, "pet interrupt");
                Assert.That(RvrCounterBonus.Kill(loaded, null, petSeen), Is.Zero);
                Assert.That(RvrCounterBonus.Kill(null, all[0], everything), Is.Zero);
            });
        }

        // ---- the orders: kill ----------------------------------------------------------------------------------------------

        [Test]
        public void The_kill_order_against_a_tank_train_puts_a_Skald_above_a_same_health_melee_head_by_the_bonus_and_a_main_healer_up_10_or_35()
        {
            RvrCounterRead plain = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain), RvrBuildSeen.None);
            RvrCounterRead mirror = Read(Plan(RvrGroupBuild.TankTrain, RvrGroupBuild.TankTrain), RvrBuildSeen.None);
            RvrCombatant skald = Foe(eRealm.Midgard, eCharacterClass.Skald), savage = Foe(eRealm.Midgard, eCharacterClass.Savage);
            RvrCombatant cleric = Foe(eRealm.Albion, eCharacterClass.Cleric), bard = Foe(eRealm.Hibernia, eCharacterClass.Bard);
            RvrEnemyFacts none = default;
            double Gap(RvrCounterRead c) => RvrTargetPriority.Score(skald, none, c) - RvrTargetPriority.Score(savage, none, c);
            Assert.Multiple(() =>
            {
                Assert.That(RvrTargetPriority.Score(skald, none, plain), Is.EqualTo(RvrTargetPriority.Score(skald, none) + 20));
                Assert.That(Gap(plain), Is.EqualTo(Gap(RvrCounterRead.None) + 20), "the Skald outranks the melee head by the bonus");
                Assert.That(RvrTargetPriority.Score(savage, none, plain), Is.EqualTo(RvrTargetPriority.Score(savage, none)));
                Assert.That(RvrTargetPriority.Score(cleric, none, plain), Is.EqualTo(RvrTargetPriority.Score(cleric, none) + 10));
                Assert.That(RvrTargetPriority.Score(cleric, none, mirror), Is.EqualTo(RvrTargetPriority.Score(cleric, none) + 35));
                Assert.That(RvrTargetPriority.Score(bard, none, plain), Is.EqualTo(RvrTargetPriority.Score(bard, none) + 20),
                    "the realm variant stays: Hibernian Bard 130 + Singer 20 = 150, before the engaged term");
                Assert.That(RvrTargetPriority.Score(bard, none, plain), Is.EqualTo(150 + RvrTargetPriority.EngagedBonus));
            });
        }

        [Test]
        public void The_kill_order_against_a_bomb_group_adds_30_to_a_bomber_tagged_seen_or_both_once()
        {
            RvrCombatant spiritmaster = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster), wizard = Foe(eRealm.Albion, eCharacterClass.Wizard);
            RvrCounterPlan plan = Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup);
            RvrEnemyFacts none = default;
            Assert.Multiple(() =>
            {
                Assert.That(RvrTargetPriority.Score(spiritmaster, none, Read(plan, RvrBuildSeen.None)), Is.EqualTo(RvrTargetPriority.Score(spiritmaster, none) + 30));
                Assert.That(RvrTargetPriority.Score(spiritmaster, none, Read(plan, SeenBombing(spiritmaster))), Is.EqualTo(RvrTargetPriority.Score(spiritmaster, none) + 30));
                Assert.That(RvrTargetPriority.Score(wizard, none, Read(plan, SeenBombing(wizard))), Is.EqualTo(RvrTargetPriority.Score(wizard, none) + 30));
                Assert.That(RvrTargetPriority.Score(wizard, none, Read(plan, RvrBuildSeen.None)), Is.EqualTo(RvrTargetPriority.Score(wizard, none)));
            });
        }

        [Test]
        public void The_call_goes_to_the_bonus_target_far_more_often_through_the_real_assist_plan()
        {
            // Against a tank train a Skald scores 70 + 20 and a Warden 80 (neither is a main healer): without the plan the
            // Warden is called almost every time, with it the two are level before the caller's wobble.
            RvrCombatant skald = Foe(eRealm.Midgard, eCharacterClass.Skald), warden = Foe(eRealm.Hibernia, eCharacterClass.Warden);
            RvrCounterRead counter = null;
            int plain = 0, planned = 0;
            for (int i = 0; i < 300; i++)
            {
                long at = 5_000 + i * 9_973L;
                RvrFightBoard board = Board(at, AlbionEight(), [skald, warden]);
                counter = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain), RvrBuildSeen.None, at);
                RvrFightBoard withPlan = WithCounter(board, counter);
                if (ReferenceEquals(RvrAssist.Plan(Start(at, RvrSkillTier.Veteran), board, On, at, RvrFieldFacts.Empty).CalledTarget, skald.Living))
                    plain++;
                if (ReferenceEquals(RvrAssist.Plan(Start(at, RvrSkillTier.Veteran), withPlan, On, at, RvrFieldFacts.Empty).CalledTarget, skald.Living))
                    planned++;
            }
            Assert.That(planned - plain, Is.GreaterThanOrEqualTo(100), $"the Skald was called {plain} times without the plan and {planned} with it, of 300");
        }

        // ---- the orders: hold ----------------------------------------------------------------------------------------------

        [Test]
        public void The_hold_order_adds_30_for_a_seen_bomber_and_35_for_a_striking_stealther_and_the_root_order_takes_no_plan()
        {
            RvrCombatant enchanter = Foe(eRealm.Hibernia, eCharacterClass.Enchanter), druid = Foe(eRealm.Hibernia, eCharacterClass.Druid);
            RvrCombatant infiltrator = Foe(eRealm.Albion, eCharacterClass.Infiltrator);
            RvrBuildSeen seen = new()
            {
                PbaoeCasters = ImmutableHashSet.Create(enchanter.Key), AssassinStrikes = ImmutableHashSet.Create(infiltrator.Key),
            };
            RvrCounterRead bomb = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), seen);
            RvrCounterRead stealth = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup), seen);
            Assert.Multiple(() =>
            {
                Assert.That(RvrTargetPriority.HoldScore(enchanter, bomb), Is.EqualTo(RvrTargetPriority.HoldScore(enchanter) + 30));
                Assert.That(RvrTargetPriority.HoldScore(druid, bomb), Is.EqualTo(RvrTargetPriority.HoldScore(druid)), "not seen bombing");
                Assert.That(RvrTargetPriority.HoldScore(enchanter, bomb), Is.GreaterThan(RvrTargetPriority.HoldScore(druid, bomb)),
                    "a seen bomber is held before a healer");
                Assert.That(RvrTargetPriority.HoldScore(infiltrator, stealth), Is.EqualTo(RvrTargetPriority.HoldScore(infiltrator) + 35));
                Assert.That(RvrTargetPriority.HoldScore(infiltrator, bomb), Is.EqualTo(RvrTargetPriority.HoldScore(infiltrator)));
                Assert.That(typeof(RvrTargetPriority).GetMethods().Where(m => m.Name == nameof(RvrTargetPriority.RootScore))
                    .Select(m => m.GetParameters().Length), Is.EqualTo(new[] { 1 }), "RootScore has one argument: no plan reaches it");
            });
        }

        [Test]
        public void A_mezzer_holds_the_seen_bomber_before_a_healer_only_under_the_plan()
        {
            List<RvrCombatant> members = AlbionEight();
            RvrCombatant minstrel = members.Single(m => m.Class == eCharacterClass.Minstrel);
            RvrCombatant enchanter = Foe(eRealm.Hibernia, eCharacterClass.Enchanter, 500), druid = Foe(eRealm.Hibernia, eCharacterClass.Druid, 450);
            RvrCombatant hero = Foe(eRealm.Hibernia, eCharacterClass.Hero, 420);
            RvrFieldFacts facts = Facts().Member(minstrel, new RvrMemberFacts { CanMez = true }).Build();
            long now = 4_000;
            RvrFightPlan start = Start(now, RvrSkillTier.Veteran) with { CalledTarget = hero.Living, CalledAt = now };
            RvrFightBoard plain = Board(now, members, [hero, druid, enchanter]);
            RvrFightBoard planned = WithCounter(plain, Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), SeenBombing(enchanter), now));
            Assert.Multiple(() =>
            {
                Assert.That(RvrCrowdControlPlan.Plan(start, plain, On, now, facts).CrowdControl.Select(j => j.Subject), Is.EqualTo(new[] { druid.Living }), "today: the healer");
                Assert.That(RvrCrowdControlPlan.Plan(start, planned, On, now, facts).CrowdControl.Select(j => j.Subject), Is.EqualTo(new[] { enchanter.Living }), "the seen bomber");
            });
        }

        [Test]
        public void A_rooter_still_roots_the_melee_head_when_a_striking_stealther_has_a_hold_bonus()
        {
            List<RvrCombatant> members = AlbionEight();
            RvrCombatant sorcerer = members.Single(m => m.Class == eCharacterClass.Sorcerer);
            RvrCombatant merc = Foe(eRealm.Albion, eCharacterClass.Mercenary, 450), infiltrator = Foe(eRealm.Albion, eCharacterClass.Infiltrator, 500);
            RvrCombatant hero = Foe(eRealm.Albion, eCharacterClass.Armsman, 420);
            RvrFieldFacts facts = Facts().Member(sorcerer, new RvrMemberFacts { CanRoot = true }).Build();
            long now = 4_000;
            RvrFightPlan start = Start(now, RvrSkillTier.Veteran) with { CalledTarget = hero.Living, CalledAt = now };
            RvrFightBoard plain = Board(now, members, [hero, merc, infiltrator]);
            RvrFightBoard planned = WithCounter(plain, Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup), SeenStriking(infiltrator), now));
            Assert.Multiple(() =>
            {
                Assert.That(RvrCrowdControlPlan.Plan(start, plain, On, now, facts).CrowdControl.Select(j => j.Subject), Is.EqualTo(new[] { merc.Living }));
                Assert.That(RvrCrowdControlPlan.Plan(start, planned, On, now, facts).CrowdControl.Select(j => j.Subject), Is.EqualTo(new[] { merc.Living }),
                    "a root takes the melee head with or without the plan (owner, 2026-12-10: mez and stun only)");
            });
        }

        [Test]
        public void The_rising_enemies_are_called_by_the_plan_too()
        {
            // Two rising enemies (Mastery of Concentration) against a tank train: a Skald 70 + 20 and a Warden 80. A rising
            // enemy the caller noticed takes the call, the best score first: with the plan the Skald, without it the Warden.
            RvrCombatant skald = Foe(eRealm.Midgard, eCharacterClass.Skald), warden = Foe(eRealm.Hibernia, eCharacterClass.Warden);
            RvrFieldFacts facts = Facts().Enemy(skald, new RvrEnemyFacts { BigSpell = true })
                .Enemy(warden, new RvrEnemyFacts { BigSpell = true }).Build();
            int plain = 0, planned = 0;
            for (int i = 0; i < 300; i++)
            {
                long at = 5_000 + i * 9_973L;
                RvrFightBoard board = Board(at, AlbionEight(), [skald, warden]);
                RvrFightBoard withPlan = WithCounter(board, Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain), RvrBuildSeen.None, at));
                if (ReferenceEquals(RvrAssist.Plan(Start(at, RvrSkillTier.Veteran), board, On, at, facts).CalledTarget, skald.Living))
                    plain++;
                if (ReferenceEquals(RvrAssist.Plan(Start(at, RvrSkillTier.Veteran), withPlan, On, at, facts).CalledTarget, skald.Living))
                    planned++;
            }
            Assert.That(planned - plain, Is.GreaterThanOrEqualTo(100), $"the rising Skald was called {plain} times without the plan and {planned} with it, of 300");
        }

        // ---- the chain after a mez: stunners by the bonus order, rooters by today's -------------------------------------------

        private static (RvrCombatant Druid, RvrCombatant Enchanter, RvrFightBoard Board, RvrFightPlan Start) ChainBoard(RvrCounterRead counter,
            long now, params RvrCombatant[] extra)
        {
            RvrCombatant druid = Foe(eRealm.Hibernia, eCharacterClass.Druid, 450), enchanter = Foe(eRealm.Hibernia, eCharacterClass.Enchanter, 500);
            RvrCombatant hero = Foe(eRealm.Hibernia, eCharacterClass.Hero, 420);
            RvrFightBoard board = Board(now, AlbionEight(), [hero, druid, enchanter]);
            if (counter != null)
                board = WithCounter(board, counter with { Seen = SeenBombing(enchanter) });
            return (druid, enchanter, board, Start(now, RvrSkillTier.Veteran) with { CalledTarget = hero.Living, CalledAt = now });
        }

        private static RvrFieldFacts ChainFacts(RvrFightBoard board, RvrCombatant druid, RvrCombatant enchanter, RvrMemberFacts controller)
        {
            RvrCombatant sorcerer = board.Members.Single(m => m.Class == eCharacterClass.Sorcerer);
            RvrEnemyFacts immune = new() { MezImmune = true };
            return Facts().Member(sorcerer, controller).Enemy(druid, immune).Enemy(enchanter, immune).Build();
        }

        [Test]
        public void A_stunner_after_a_mez_takes_the_seen_bomber_before_the_healer_only_under_the_plan()
        {
            long now = 4_000;
            RvrCounterRead counter = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), RvrBuildSeen.None, now);
            var (druid, enchanter, plain, start) = ChainBoard(null, now);
            var (druid2, enchanter2, planned, start2) = ChainBoard(counter, now);
            RvrMemberFacts stunner = new() { CanStun = true };
            Assert.Multiple(() =>
            {
                Assert.That(RvrCrowdControlPlan.Plan(start, plain, On, now, ChainFacts(plain, druid, enchanter, stunner)).CrowdControl
                    .Select(j => j.Subject), Is.EqualTo(new[] { druid.Living }), "today: the healer");
                Assert.That(RvrCrowdControlPlan.Plan(start2, planned, On, now, ChainFacts(planned, druid2, enchanter2, stunner)).CrowdControl
                    .Select(j => (j.Subject, j.Kind)), Is.EqualTo(new[] { (enchanter2.Living, RvrControlKind.Stun) }), "the seen bomber");
            });
        }

        [Test]
        public void A_rooter_after_a_mez_still_takes_the_healer_in_todays_order_under_the_plan()
        {
            long now = 4_000;
            RvrCounterRead counter = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), RvrBuildSeen.None, now);
            var (druid, enchanter, plain, start) = ChainBoard(null, now);
            var (druid2, enchanter2, planned, start2) = ChainBoard(counter, now);
            RvrMemberFacts rooter = new() { CanRoot = true };
            Assert.Multiple(() =>
            {
                Assert.That(RvrCrowdControlPlan.Plan(start, plain, On, now, ChainFacts(plain, druid, enchanter, rooter)).CrowdControl
                    .Select(j => (j.Subject, j.Kind)), Is.EqualTo(new[] { (druid.Living, RvrControlKind.Root) }), "today");
                Assert.That(RvrCrowdControlPlan.Plan(start2, planned, On, now, ChainFacts(planned, druid2, enchanter2, rooter)).CrowdControl
                    .Select(j => (j.Subject, j.Kind)), Is.EqualTo(new[] { (druid2.Living, RvrControlKind.Root) }),
                    "a root never goes by the bonus order (owner, 2026-12-10: mez and stun only)");
            });
        }

        // ---- the orders: interrupt -----------------------------------------------------------------------------------------

        [Test]
        public void The_interrupt_order_puts_a_seen_bomber_above_a_healer_only_under_the_plan()
        {
            RvrCombatant druid = Foe(eRealm.Hibernia, eCharacterClass.Druid), enchanter = Foe(eRealm.Hibernia, eCharacterClass.Enchanter);
            RvrCounterRead bomb = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), SeenBombing(enchanter));
            RvrFieldFacts facts = RvrFieldFacts.Empty;
            Assert.Multiple(() =>
            {
                Assert.That(RvrInterruptPlan.Order(druid, facts), Is.GreaterThan(RvrInterruptPlan.Order(enchanter, facts)), "today: healers first");
                Assert.That(RvrInterruptPlan.Order(druid, facts, bomb), Is.EqualTo(RvrInterruptPlan.Order(druid, facts)));
                Assert.That(RvrInterruptPlan.Order(enchanter, facts, bomb), Is.EqualTo(RvrInterruptPlan.Order(enchanter, facts) + 1_500));
                Assert.That(RvrInterruptPlan.Order(enchanter, facts, bomb), Is.GreaterThan(RvrInterruptPlan.Order(druid, facts, bomb)));
            });
            // through the real plan step: one archer, one job
            List<RvrCombatant> members = [Head(eRealm.Albion, eCharacterClass.Armsman), Head(eRealm.Albion, eCharacterClass.Scout, -300)];
            RvrFieldFacts archer = Facts().Member(members[1], new RvrMemberFacts { Ranged = true }).Build();
            RvrFightBoard plain = Board(1_000, members, [druid with { X = 400 }, enchanter with { X = 450 }]);
            RvrFightBoard planned = WithCounter(plain, Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), SeenBombing(enchanter), 1_000));
            RvrFightPlan start = Start(1_000, RvrSkillTier.Average);
            Assert.Multiple(() =>
            {
                Assert.That(RvrInterruptPlan.Plan(start, plain, On, 1_000, archer).Interrupts.Select(j => j.Subject), Is.EqualTo(new[] { druid.Living }));
                Assert.That(RvrInterruptPlan.Plan(start, planned, On, 1_000, archer).Interrupts.Select(j => j.Subject), Is.EqualTo(new[] { enchanter.Living }));
            });
        }

        // ---- None changes nothing ----------------------------------------------------------------------------------------

        [Test]
        public void With_no_plan_every_order_is_what_it_is_today_over_a_mixed_board()
        {
            var board = new List<RvrCombatant>();
            foreach (eCharacterClass c in new[] { eCharacterClass.Cleric, eCharacterClass.Skald, eCharacterClass.Spiritmaster,
                         eCharacterClass.Infiltrator, eCharacterClass.Wizard, eCharacterClass.Armsman, eCharacterClass.Bard,
                         eCharacterClass.Eldritch, eCharacterClass.Shaman, eCharacterClass.Scout })
                board.Add(Foe((eRealm)(1 + (int)c % 3), c, health: 20 + (int)c % 80));
            board.Add(Foe(eRealm.Midgard, eCharacterClass.Spiritmaster) with { IsPet = true });
            RvrBuildSeen everything = new()
            {
                PbaoeCasters = board.Select(h => h.Key).ToImmutableHashSet(), AssassinStrikes = board.Select(h => h.Key).ToImmutableHashSet(),
            };
            RvrEnemyFacts none = default;
            Assert.Multiple(() =>
            {
                foreach (RvrCombatant enemy in board)
                {
                    foreach (RvrCounterRead zero in new[] { null, RvrCounterRead.None, new RvrCounterRead(RvrBuildCounter.None, everything, 1_000) })
                    {
                        Assert.That(RvrTargetPriority.Score(enemy, none, zero), Is.EqualTo(RvrTargetPriority.Score(enemy, none)), "Score " + enemy.Class);
                        Assert.That(RvrTargetPriority.HoldScore(enemy, zero), Is.EqualTo(RvrTargetPriority.HoldScore(enemy)), "HoldScore " + enemy.Class);
                        Assert.That(RvrInterruptPlan.Order(enemy, RvrFieldFacts.Empty, zero), Is.EqualTo(RvrInterruptPlan.Order(enemy, RvrFieldFacts.Empty)), "Order " + enemy.Class);
                        Assert.That(RvrAssist.CallScore(enemy, none, RvrSkillTier.Average, 7, 1_000, zero), Is.EqualTo(RvrAssist.CallScore(enemy, none, RvrSkillTier.Average, 7, 1_000)));
                    }
                }
            });
        }

        // ---- who gets a plan ---------------------------------------------------------------------------------------------

        [Test]
        public void Companions_and_the_players_group_get_None_and_a_stale_plan_lapses()
        {
            RvrCounterRead stored = Read(Plan(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup), RvrBuildSeen.None, 10_000);
            RvrFightBoard board = Board(10_000, AlbionEight(), []);
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Of(WithCounter(board, stored)), Is.SameAs(stored), "the open field");
                Assert.That(RvrCounterBonus.Of(WithCounter(board, stored, RvrTacticsProfile.Battleground)), Is.SameAs(stored));
                Assert.That(RvrCounterBonus.Of(WithCounter(board, stored, RvrTacticsProfile.Off)).IsNone, Is.True, "a companion, a helper, a raid");
                Assert.That(RvrCounterBonus.Of(WithCounter(board, stored, RvrTacticsProfile.PlayerGroup)).IsNone, Is.True, "the player's group");
                Assert.That(RvrCounterBonus.Of(null).IsNone, Is.True);
                Assert.That(RvrCounterBonus.Of(board).IsNone, Is.True, "no counter stored");
                Assert.That(RvrCounterBonus.Of(WithCounter(Board(40_000, AlbionEight(), []), stored)), Is.SameAs(stored), "30 s old: still the window");
                Assert.That(RvrCounterBonus.Of(WithCounter(Board(40_001, AlbionEight(), []), stored)).IsNone, Is.True, "older than the sightings window");
            });
        }

        // ---- the plan is worked out once per read change --------------------------------------------------------------------

        private static RvrBuildRead BombRead() =>
            RvrEnemyBuild.Read([Foe(eRealm.Hibernia, eCharacterClass.Enchanter), Foe(eRealm.Hibernia, eCharacterClass.Enchanter),
                Foe(eRealm.Hibernia, eCharacterClass.Enchanter), Foe(eRealm.Hibernia, eCharacterClass.Druid)]);

        private static RvrBuildRead TankRead() =>
            RvrEnemyBuild.Read([Foe(eRealm.Hibernia, eCharacterClass.Druid), Foe(eRealm.Hibernia, eCharacterClass.Hero),
                Foe(eRealm.Hibernia, eCharacterClass.Hero), Foe(eRealm.Hibernia, eCharacterClass.Blademaster),
                Foe(eRealm.Hibernia, eCharacterClass.Champion)]);

        private const long Gap = RvrEnemyBuild.LogGapMilliseconds;

        [Test]
        public void The_plan_is_made_again_only_when_the_read_changes_and_compared_by_source()
        {
            RvrBuildRead bomb = BombRead(), tank = TankRead();
            Assert.That(bomb.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
            Assert.That(tank.Build, Is.EqualTo(RvrGroupBuild.TankTrain));
            long t = 10_000;
            RvrCounterStep first = RvrCounterBonus.Track(RvrCounterLedger.Empty, bomb, RvrGroupBuild.Balanced, t);
            RvrCounterStep same = RvrCounterBonus.Track(first.Next, bomb, RvrGroupBuild.Balanced, t + 10 * Gap);
            RvrCounterStep ours = RvrCounterBonus.Track(first.Next, bomb, RvrGroupBuild.TankTrain, t + 10 * Gap);
            RvrCounterStep theirs = RvrCounterBonus.Track(first.Next, tank, RvrGroupBuild.Balanced, t + 10 * Gap);
            RvrCounterStep sameSourceOtherKey = RvrCounterBonus.Track(theirs.Next, tank, RvrGroupBuild.BombGroup, t + 20 * Gap);
            RvrBuildRead gone = RvrEnemyBuild.Read(new List<RvrCombatant>());
            RvrCounterStep none = RvrCounterBonus.Track(theirs.Next, gone, RvrGroupBuild.Balanced, t + 20 * Gap);
            Assert.Multiple(() =>
            {
                Assert.That(first.Log, Is.True);
                Assert.That(first.Was, Is.EqualTo("None"));
                Assert.That(first.Next.Plan.Source, Is.EqualTo("BombGroup/default"));
                Assert.That(same.Log, Is.False, "the same read");
                Assert.That(same.Next.Plan, Is.SameAs(first.Next.Plan), "not worked out again");
                Assert.That(ours.Log, Is.True, "our build changed the cell");
                Assert.That(ours.Next.Plan.Source, Is.EqualTo("BombGroup/ours TankTrain"));
                Assert.That(ours.Was, Is.EqualTo("BombGroup/default"));
                Assert.That(theirs.Log, Is.True);
                Assert.That(theirs.Next.Plan.Source, Is.EqualTo("TankTrain/default"));
                Assert.That(sameSourceOtherKey.Next.Key.Ours, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(sameSourceOtherKey.Log, Is.False, "a different pair of builds with the same source is no change");
                Assert.That(none.Log, Is.True, "back to None is a change");
                Assert.That(none.Next.Plan, Is.SameAs(RvrBuildCounter.None));
                Assert.That(none.Was, Is.EqualTo("TankTrain/default"));
                Assert.That(RvrCounterBonus.Track(none.Next, gone, RvrGroupBuild.Balanced, t + 30 * Gap).Log, Is.False);
            });
        }

        [Test]
        public void The_row_is_written_at_most_once_in_two_seconds_and_counts_what_it_skipped_as_the_enemy_build_row_does()
        {
            RvrBuildRead bomb = BombRead(), tank = TankRead();
            RvrBuildRead gone = RvrEnemyBuild.Read(new List<RvrCombatant>());
            RvrCounterStep first = RvrCounterBonus.Track(RvrCounterLedger.Empty, bomb, RvrGroupBuild.Balanced, 10_000);
            RvrCounterStep tooSoon = RvrCounterBonus.Track(first.Next, tank, RvrGroupBuild.Balanced, 10_000 + Gap - 1);
            RvrCounterStep flickered = RvrCounterBonus.Track(tooSoon.Next, bomb, RvrGroupBuild.Balanced, 10_000 + Gap - 1);
            RvrCounterStep later = RvrCounterBonus.Track(tooSoon.Next, tank, RvrGroupBuild.Balanced, 10_000 + Gap);
            RvrCounterStep ended = RvrCounterBonus.Track(later.Next, gone, RvrGroupBuild.Balanced, 10_000 + 2 * Gap - 1);
            Assert.Multiple(() =>
            {
                Assert.That(first.Log, Is.True, "the first plan, whatever the clock says");
                Assert.That(tooSoon.Log, Is.False, "inside the gap");
                Assert.That(tooSoon.Next.Plan.Source, Is.EqualTo("TankTrain/default"), "the plan itself follows the read at once");
                Assert.That(tooSoon.Next.LoggedSource, Is.EqualTo("BombGroup/default"), "the ledger holds what was written");
                Assert.That(tooSoon.Next.Unlogged, Is.EqualTo(1));
                Assert.That(flickered.Log, Is.False, "back to what was written: nothing to say");
                Assert.That(later.Log, Is.True, "the gap is over and the plan still differs");
                Assert.That(later.Unlogged, Is.EqualTo(1));
                Assert.That(later.Was, Is.EqualTo("BombGroup/default"));
                Assert.That(ended.Log, Is.False, "a return to None inside the gap waits for the gap");
                Assert.That(RvrCounterBonus.Track(ended.Next, gone, RvrGroupBuild.Balanced, 10_000 + 2 * Gap).Log, Is.True, "and is written once it is over");
            });
        }

        [Test]
        public void Clearing_a_written_plan_always_writes_its_end_and_clearing_nothing_writes_nothing()
        {
            RvrCounterStep written = RvrCounterBonus.Track(RvrCounterLedger.Empty, BombRead(), RvrGroupBuild.Balanced, 10_000);
            RvrCounterStep cleared = RvrCounterBonus.Clear(written.Next, 10_001);
            RvrCounterStep again = RvrCounterBonus.Clear(cleared.Next, 10_002);
            // the player leaves within the same read: the plan comes back and its row is written once the gap is over
            RvrCounterStep back = RvrCounterBonus.Track(cleared.Next, BombRead(), RvrGroupBuild.Balanced, 10_001 + Gap);
            Assert.Multiple(() =>
            {
                Assert.That(cleared.Log, Is.True, "inside the gap, but the end of a plan is never left out");
                Assert.That(cleared.Was, Is.EqualTo("BombGroup/default"));
                Assert.That(cleared.Next.Plan, Is.SameAs(RvrBuildCounter.None));
                Assert.That(again.Log, Is.False);
                Assert.That(RvrCounterBonus.Clear(RvrCounterLedger.Empty, 5).Log, Is.False);
                Assert.That(back.Log, Is.True, "the republish has its row");
                Assert.That(back.Was, Is.EqualTo("None"));
            });
        }

        [Test]
        public void The_stealth_overlay_gives_its_own_plan_on_the_same_read()
        {
            RvrBuildRead bomb = BombRead();
            RvrBuildRead withRemembered = bomb with
            {
                Counts = bomb.Counts with { Remembered = 1 },
            };
            RvrCounterStep plain = RvrCounterBonus.Track(RvrCounterLedger.Empty, bomb, RvrGroupBuild.Balanced, 10_000);
            RvrCounterStep overlaid = RvrCounterBonus.Track(plain.Next, withRemembered, RvrGroupBuild.Balanced, 10_000 + Gap);
            Assert.Multiple(() =>
            {
                Assert.That(overlaid.Log, Is.True);
                Assert.That(overlaid.Next.Plan.Source, Is.EqualTo("BombGroup/default +stealth overlay"));
                Assert.That(overlaid.Next.Key.Overlay, Is.True);
            });
        }

        [Test]
        public void The_log_row_names_the_group_both_builds_the_source_the_callout_and_the_skipped_count_and_no_one_by_name()
        {
            RvrCounterStep step = RvrCounterBonus.Track(RvrCounterLedger.Empty, BombRead(), RvrGroupBuild.TankTrain, 10_000);
            RvrCounterStep none = RvrCounterBonus.Clear(step.Next, 20_000);
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Describe("4711", step.Next.Key, step.Next.Plan, 0), Is.EqualTo(
                    "RVR_COUNTER_PLAN group=4711 ours=TankTrain theirs=BombGroup source=\"BombGroup/ours TankTrain\" callout=bomb-spread-tanks-dive unlogged=0 overlay=none"));
                Assert.That(RvrCounterBonus.Describe("4711", none.Next.Key, none.Next.Plan, 3), Is.EqualTo(
                    "RVR_COUNTER_PLAN group=4711 ours=TankTrain theirs=Unknown source=\"None\" callout=- unlogged=3 overlay=none"));
            });
        }

        [Test]
        public void Applies_to_an_autonomous_gamebot_groups_profiles_only()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrCounterBonus.Applies(RvrTacticsProfile.Off), Is.False);
                Assert.That(RvrCounterBonus.Applies(RvrTacticsProfile.PlayerGroup), Is.False);
                foreach (RvrTacticsProfile profile in new[] { RvrTacticsProfile.Field, RvrTacticsProfile.Battleground,
                             RvrTacticsProfile.KeepAttack, RvrTacticsProfile.KeepDefense })
                    Assert.That(RvrCounterBonus.Applies(profile), Is.True, profile.ToString());
            });
        }
    }
}
