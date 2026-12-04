using System.Collections.Generic;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #600 step 5 (owner 107A): the player's-group fight profile. Gamebots in a group with a real player run the group
    /// plan with the player as main assist: his target is the call while he attacks, crowd control never lands on it, a
    /// player who stops attacking ends the call, and the plan never picks, opens or retreats on its own. Pure rules on boards
    /// of plain records, plus the gate. Tests only: nothing here has been seen in game.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrPlayerGroupProfile600 : DutyLeaseFixture
    {
        private static readonly RvrTacticsSwitches On = RvrTacticsSwitches.AllOn;

        private static RvrCombatant ThePlayer(GameLiving target = null, bool attacking = true, bool casting = false) =>
            Head(eRealm.Albion, eCharacterClass.Armsman) with
            {
                Living = RealPlayer(), IsPlayer = true, Target = target, Attacking = attacking, Casting = casting,
                Fighting = attacking,
            };

        private static (RvrCombatant Player, List<RvrCombatant> Bots, RvrCombatant Healer, RvrCombatant Sorc, RvrCombatant Minstrel)
            Group(GameLiving target, bool attacking = true, bool casting = false)
        {
            RvrCombatant player = ThePlayer(target, attacking, casting);
            RvrCombatant merc = Head(eRealm.Albion, eCharacterClass.Mercenary, 50);
            RvrCombatant paladin = Head(eRealm.Albion, eCharacterClass.Paladin, 100);
            RvrCombatant cleric = Head(eRealm.Albion, eCharacterClass.Cleric, -300);
            RvrCombatant sorc = Head(eRealm.Albion, eCharacterClass.Sorcerer, -400);
            RvrCombatant minstrel = Head(eRealm.Albion, eCharacterClass.Minstrel, -200);
            return (player, [player, merc, paladin, cleric, sorc, minstrel], cleric, sorc, minstrel);
        }

        private static RvrFieldFacts Controllers(params RvrCombatant[] members)
        {
            FactsBuilder facts = Facts();
            foreach (RvrCombatant member in members)
                facts.Member(member, new RvrMemberFacts { CanMez = true });
            return facts.Build();
        }

        [Test]
        public void The_player_is_main_assist_and_his_target_is_the_call_even_over_a_better_pick()
        {
            // The kill order would call the Healer first; the player swings at the Warrior, so the Warrior is the call.
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 500);
            (RvrCombatant player, List<RvrCombatant> members, _, _, _) = Group(warrior.Living);
            RvrFightBoard board = Board(1_000, members, [warrior, healer]);
            RvrFightPlan plan = RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), board, On, 1_000, RvrFieldFacts.Empty);
            Assert.Multiple(() =>
            {
                Assert.That(plan.MainAssist, Is.SameAs(player.Living), "the player is main assist");
                Assert.That(plan.CalledTarget, Is.SameAs(warrior.Living), "his target, not the kill order's healer");
                Assert.That(plan.CallFromBattlegroup, Is.False);
                Assert.That(RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), Board(1_000, members[1..], [warrior, healer]), On, 1_000,
                    RvrFieldFacts.Empty).CalledTarget, Is.SameAs(healer.Living), "control: a bot-only group calls by the kill order");
            });
        }

        [Test]
        public void The_call_follows_his_switch_at_once_and_keeps_its_time_while_he_stays()
        {
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 500);
            (_, List<RvrCombatant> members, _, _, _) = Group(warrior.Living);
            RvrFightPlan first = RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), Board(1_000, members, [warrior, healer]), On, 1_000, null);
            RvrFightPlan held = RvrAssist.Plan(first, Board(30_000, members, [warrior, healer]), On, 30_000, null);
            Assert.That(held.CalledTarget, Is.SameAs(warrior.Living), "no 4-8 s hold ends the player's call");
            Assert.That(held.CalledAt, Is.EqualTo(1_000), "the same call keeps its time");

            (_, List<RvrCombatant> switched, _, _, _) = Group(healer.Living);
            RvrFightPlan next = RvrAssist.Plan(held, Board(31_000, switched, [warrior, healer]), On, 31_000, null);
            Assert.That(next.CalledTarget, Is.SameAs(healer.Living), "he switched: the call switches with him");
            Assert.That(next.CalledAt, Is.EqualTo(31_000));
        }

        [Test]
        public void A_player_who_stops_attacking_ends_the_call_and_the_crowd_control()
        {
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 500);
            (_, List<RvrCombatant> members, _, RvrCombatant sorc, RvrCombatant minstrel) = Group(warrior.Living);
            RvrFieldFacts facts = Controllers(sorc, minstrel);
            RvrFightBoard fighting = Board(1_000, members, [warrior, healer]);
            RvrFightPlan plan = RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), fighting, On, 1_000, facts);
            plan = RvrCrowdControlPlan.Plan(plan, fighting, On, 1_000, facts);
            Assert.That(plan.CrowdControl, Is.Not.Empty, "while he fights, the others are held");

            // The same bots; only the player stopped swinging (his target is still the Warrior).
            RvrCombatant idle = members[0] with { Attacking = false, Casting = false, Fighting = false };
            var stopped = new List<RvrCombatant>(members) { [0] = idle };
            RvrFightBoard quiet = Board(2_000, stopped, [warrior, healer]);
            RvrFightPlan after = RvrAssist.Plan(plan, quiet, On, 2_000, facts);
            Assert.Multiple(() =>
            {
                Assert.That(after.CalledTarget, Is.Null, "he stopped attacking: no call");
                Assert.That(after.MainAssist, Is.SameAs(idle.Living), "he is still the main assist");
                Assert.That(RvrCrowdControlPlan.Plan(after, quiet, On, 2_000, facts).CrowdControl, Is.Empty, "and no crowd control");
                Assert.That(RvrInterruptPlan.Plan(after, quiet, On, 2_000, facts).Interrupts, Is.Empty, "and no interrupts");
            });

            var casting = new List<RvrCombatant>(members) { [0] = idle with { Casting = true } };
            Assert.That(RvrAssist.Plan(after, Board(3_000, casting, [warrior, healer]), On, 3_000, facts).CalledTarget,
                Is.SameAs(warrior.Living), "a caster player casting at his target calls it too");
        }

        [Test]
        public void Crowd_control_never_lands_on_the_players_target()
        {
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 500);
            RvrCombatant shaman = Foe(eRealm.Midgard, eCharacterClass.Shaman, 450);
            foreach (RvrCombatant target in new[] { warrior, healer, shaman })
            {
                (RvrCombatant player, List<RvrCombatant> members, _, RvrCombatant sorc, RvrCombatant minstrel) = Group(target.Living);
                RvrFieldFacts facts = Controllers(sorc, minstrel);
                RvrFightBoard board = Board(1_000, members, [warrior, healer, shaman]);
                RvrFightPlan plan = RvrCrowdControlPlan.Plan(RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), board, On, 1_000, facts),
                    board, On, 1_000, facts);
                foreach (RvrAssignment job in plan.CrowdControl)
                {
                    Assert.That(job.Subject, Is.Not.SameAs(target.Living), "never his target");
                    Assert.That(job.Member, Is.Not.SameAs(player.Living), "the player gets no job");
                }
            }
        }

        [Test]
        public void His_target_off_the_board_or_none_is_no_call_and_no_own_pick()
        {
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            (_, List<RvrCombatant> noTarget, _, _, _) = Group(null);
            Assert.That(RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), Board(1_000, noTarget, [warrior]), On, 1_000, null).CalledTarget,
                Is.Null, "the plan picks nothing of its own");
            (_, List<RvrCombatant> offBoard, _, _, _) = Group(Head(eRealm.Albion, eCharacterClass.Cleric).Living);
            Assert.That(RvrAssist.Plan(Start(1_000, RvrSkillTier.Veteran), Board(1_000, offBoard, [warrior]), On, 1_000, null).CalledTarget,
                Is.Null, "a friend or a mob he targets is no call");
        }

        [Test]
        public void No_stance_and_no_opener_of_its_own()
        {
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 400);
            var foes = new List<RvrCombatant> { warrior };
            for (int i = 0; i < 15; i++)
                foes.Add(Foe(eRealm.Midgard, eCharacterClass.Berserker, 400 + i * 10));
            (_, List<RvrCombatant> members, _, RvrCombatant sorc, _) = Group(warrior.Living);
            var state = new RvrGroupState { SkillTier = RvrSkillTier.Veteran, Engagement = RvrEngagementFacts.Empty with { GroupSize = 6 } };
            const long now = 120_000;
            RvrFightPlan settled = Start(now, RvrSkillTier.Veteran) with { StanceSince = 0 };
            RvrFightBoard outnumbered = Board(now, members, foes);
            RvrFightBoard botsOnly = Board(now, members[1..], foes);
            Assert.That(RvrEngagement.PlanStance(settled, botsOnly, state, On, now, true).Stance, Is.Not.EqualTo(RvrStance.Engage),
                "control: a bot-only group this outnumbered takes a stance of its own");
            Assert.That(RvrEngagement.PlanStance(settled, outnumbered, state, On, now, true).Stance, Is.EqualTo(RvrStance.Engage),
                "the player decides when to fight and to retreat");

            RvrFieldFacts areaMez = Facts().Member(sorc, new RvrMemberFacts { CanMez = true, AoeMez = true }).Build();
            Assert.That(RvrOpener.Plan(Start(now, RvrSkillTier.Veteran), botsOnly, On, now, areaMez).OpenerMember, Is.SameAs(sorc.Living),
                "control: a bot-only group's area mezzer opens");
            Assert.That(RvrOpener.Plan(Start(now, RvrSkillTier.Veteran), outnumbered, On, now, areaMez).OpenerMember, Is.Null,
                "no opener: the player starts the fight");
        }

        [Test]
        public void The_plan_moves_no_bot_in_the_players_group_and_keeps_his_formation()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrPlayerGroupProfile.PlanMoves(RvrTacticsProfile.PlayerGroup), Is.False);
                foreach (RvrTacticsProfile other in new[] { RvrTacticsProfile.Field, RvrTacticsProfile.Battleground,
                             RvrTacticsProfile.KeepAttack, RvrTacticsProfile.KeepDefense })
                {
                    Assert.That(RvrPlayerGroupProfile.PlanMoves(other), Is.True, other.ToString());
                    Assert.That(RvrPlayerGroupProfile.KeepsPlayersFormation(other), Is.False, other.ToString());
                }
                Assert.That(RvrPlayerGroupProfile.KeepsPlayersFormation(RvrTacticsProfile.PlayerGroup), Is.True);
                Assert.That(RvrPlayerGroupProfile.PlanBombs(RvrTacticsProfile.PlayerGroup), Is.False, "his pbaoe order owns the bomb");
                Assert.That(RvrPlayerGroupProfile.PlanBombs(RvrTacticsProfile.Field), Is.True);
                Assert.That(RvrPlayerGroupProfile.KeepsPlayersFormation(RvrTacticsProfile.Off), Is.True);
                Assert.That(RvrPlayerGroupProfile.DefersTo(GroupOrder.None), Is.False);
                foreach (GroupOrder order in System.Enum.GetValues<GroupOrder>())
                    if (order != GroupOrder.None)
                        Assert.That(RvrPlayerGroupProfile.DefersTo(order), Is.True, order.ToString());
            });
        }

        [Test]
        public void The_leader_player_is_the_one_followed()
        {
            RvrCombatant a = ThePlayer();
            RvrCombatant b = ThePlayer();
            RvrCombatant merc = Head(eRealm.Albion, eCharacterClass.Mercenary);
            RvrFightBoard board = Board(1, [a, merc, b], []);
            Assert.That(RvrPlayerGroupProfile.Player(board, null), Is.SameAs(a), "no leader known: the first player");
            Assert.That(RvrPlayerGroupProfile.Player(board, Facts().Member(b, new RvrMemberFacts { IsLeader = true }).Build()), Is.SameAs(b));
            Assert.That(RvrPlayerGroupProfile.Player(Board(1, [merc], []), null), Is.Null, "a bot-only group");
            Assert.That(RvrPlayerGroupProfile.PlanRunsControl(Start(1, RvrSkillTier.Average), Board(1, [merc], [])), Is.True,
                "a bot-only group's control runs as before");
        }
    }
}
