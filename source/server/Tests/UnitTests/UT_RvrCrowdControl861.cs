using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #861: in the rc.3 log 88% of RVR_CC_ASSIGN rows read kind=None and real crowd control showed in 16% of fights. The
    /// assign row logged a hard-coded None, the first cast after each assignment was hidden by the assign row's log clock,
    /// firstCcS was stamped by assignments, and a controller kept a subject beyond its spell range (and so cast nothing).
    /// These pin the fixes: the job carries the planner's kind, a member's tools come from its real spell lists, a subject
    /// in reach comes first, the server's immunity is respected, and the row and firstCcS rules. Pure. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrCrowdControl861 : DutyLeaseFixture
    {
        private static readonly RvrTacticsSwitches On = RvrTacticsSwitches.AllOn;

        private static Spell Row(eSpellType type, int level, int range = 1500, int radius = 0, int duration = 0,
            double value = 0, double castTime = 2.5, string target = "Enemy") =>
            new(new DbSpell
            {
                SpellID = 861_000 + level * 10 + (int)type % 10, Name = type.ToString(), Type = type.ToString(),
                Target = target, Range = range, Radius = radius, Duration = duration, Value = value, CastTime = castTime,
            }, level);

        /// <summary>The member's facts as RvrFieldReader builds them, from GameBot.SortSpells' three lists.</summary>
        private static RvrMemberFacts FactsOf(int level, List<Spell> control, List<Spell> instant = null, List<Spell> harmful = null)
        {
            RvrFieldReader.ControlToolset tools = RvrFieldReader.ControlTools(control, instant, harmful, level, s => s.Range);
            return new RvrMemberFacts
            {
                CanMez = tools.CanMez, AoeMez = tools.AoeMez, CanRoot = tools.CanRoot, CanStun = tools.CanStun,
                ControlRange = tools.ControlRange,
            };
        }

        // Representative 1.65 rows: single-target mez (Sorcerer Domination, Healer Pacification, Bard), an area mez,
        // a stun spell, a root (SpeedDecrease at 99% or more, as SortSpells files it).
        private static List<Spell> SorcererControl() => [Row(eSpellType.Mesmerize, 40, duration: 60)];
        private static List<Spell> HealerControl() =>
            [Row(eSpellType.Mesmerize, 30, duration: 60), Row(eSpellType.Mesmerize, 45, radius: 350, duration: 40)];
        private static List<Spell> BardControl() => [Row(eSpellType.Mesmerize, 35, duration: 50)];

        private static RvrFightPlan PlanFor(RvrCombatant member, RvrMemberFacts memberFacts, IList<RvrCombatant> members,
            IList<RvrCombatant> enemies, RvrCombatant kill, RvrFieldTestKit.FactsBuilder facts = null, RvrFightPlan previous = null,
            long now = 1_000)
        {
            facts ??= Facts();
            RvrFightPlan plan = previous ?? Start(now, RvrSkillTier.Average) with { CalledTarget = kill.Living, CalledAt = now };
            return RvrCrowdControlPlan.Plan(plan, Board(now, members, enemies, member.Realm), On, now,
                facts.Member(member, memberFacts).Build());
        }

        [TestCase(eCharacterClass.Sorcerer)]
        [TestCase(eCharacterClass.Healer)]
        [TestCase(eCharacterClass.Bard)]
        public void A_mezzer_built_from_its_spells_gets_a_mez_job(eCharacterClass characterClass)
        {
            eRealm realm = characterClass switch
            {
                eCharacterClass.Healer => eRealm.Midgard,
                eCharacterClass.Bard => eRealm.Hibernia,
                _ => eRealm.Albion,
            };
            eRealm enemyRealm = realm == eRealm.Albion ? eRealm.Midgard : eRealm.Albion;
            List<Spell> control = characterClass switch
            {
                eCharacterClass.Healer => HealerControl(),
                eCharacterClass.Bard => BardControl(),
                _ => SorcererControl(),
            };
            RvrCombatant tank = Head(realm, eCharacterClass.Warrior), mezzer = Head(realm, characterClass, -300);
            RvrCombatant healer = Foe(enemyRealm, eCharacterClass.Cleric, 600), kill = Foe(enemyRealm, eCharacterClass.Armsman, 500);
            RvrMemberFacts facts = FactsOf(50, control);
            Assert.That(facts.CanMez && facts.CanControl, Is.True);
            Assert.That(facts.ControlRange, Is.EqualTo(1500));
            Assert.That(facts.AoeMez, Is.EqualTo(characterClass == eCharacterClass.Healer));

            RvrFightPlan plan = PlanFor(mezzer, facts, [tank, mezzer], [healer, kill], kill);
            RvrAssignment? job = RvrFightPlan.JobFor(plan.CrowdControl, mezzer.Living);
            Assert.That(job, Is.Not.Null);
            Assert.That(job.Value.Subject, Is.SameAs(healer.Living), "the enemy healer, never the kill target");
            Assert.That(job.Value.Kind, Is.EqualTo(RvrControlKind.Mez), "the assign row logs Mez, not None");
        }

        [Test]
        public void A_class_with_no_crowd_control_gets_no_job()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman), merc = Head(eRealm.Albion, eCharacterClass.Mercenary, 50);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 600), kill = Foe(eRealm.Midgard, eCharacterClass.Warrior, 500);
            // a nuke and a snare (below 99%) are not crowd control
            RvrMemberFacts none = FactsOf(50, [], harmful: [Row(eSpellType.DirectDamage, 40), Row(eSpellType.SpeedDecrease, 30, value: 35)]);
            Assert.That(none.CanControl, Is.False);
            RvrFightPlan plan = RvrCrowdControlPlan.Plan(Start(1_000, RvrSkillTier.Average) with { CalledTarget = kill.Living },
                Board(1_000, [tank, merc], [healer, kill]), On, 1_000, Facts().Member(tank, none).Member(merc, none).Build());
            Assert.That(plan.CrowdControl, Is.Empty);
        }

        [Test]
        public void Spells_above_the_bots_level_do_not_count()
        {
            RvrMemberFacts low = FactsOf(20, SorcererControl());
            Assert.That(low.CanControl, Is.False);
            Assert.That(low.ControlRange, Is.Zero);
        }

        [Test]
        public void Stun_and_root_come_from_the_lists_the_cast_reads()
        {
            RvrMemberFacts facts = FactsOf(50, [Row(eSpellType.SpeedDecrease, 20, range: 1350, value: 99, duration: 40)],
                instant: [Row(eSpellType.Stun, 30, range: 1000, duration: 9, castTime: 0)]);
            Assert.Multiple(() =>
            {
                Assert.That(facts.CanMez, Is.False);
                Assert.That(facts.CanRoot, Is.True);
                Assert.That(facts.CanStun, Is.True);
                Assert.That(facts.ControlRange, Is.EqualTo(1350), "the longest of its control spells");
            });
            // a self-centred area spell reaches its radius
            RvrMemberFacts pbae = FactsOf(50, [Row(eSpellType.Mesmerize, 30, range: 0, radius: 350, target: "Self")]);
            Assert.That(pbae.ControlRange, Is.EqualTo(350));
        }

        [Test]
        public void Immunity_is_respected_and_the_job_carries_the_kind_that_lands()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman), mezzer = Head(eRealm.Albion, eCharacterClass.Sorcerer, -300);
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer, 600), kill = Foe(eRealm.Midgard, eCharacterClass.Warrior, 500);
            RvrMemberFacts mezAndStun = FactsOf(50, SorcererControl(), instant: [Row(eSpellType.Stun, 30, duration: 9, castTime: 0)]);
            RvrMemberFacts mezOnly = FactsOf(50, SorcererControl());
            Assert.Multiple(() =>
            {
                RvrFightPlan mezImmune = PlanFor(mezzer, mezOnly, [tank, mezzer], [healer, kill], kill,
                    Facts().Enemy(healer, new RvrEnemyFacts { MezImmune = true }));
                Assert.That(mezImmune.CrowdControl, Is.Empty, "a mez-immune enemy is not given to a mezzer");

                RvrFightPlan stun = PlanFor(mezzer, mezAndStun, [tank, mezzer], [healer, kill], kill,
                    Facts().Enemy(healer, new RvrEnemyFacts { MezImmune = true }));
                Assert.That(RvrFightPlan.JobFor(stun.CrowdControl, mezzer.Living)?.Kind, Is.EqualTo(RvrControlKind.Stun));

                RvrFightPlan both = PlanFor(mezzer, mezAndStun, [tank, mezzer], [healer, kill], kill,
                    Facts().Enemy(healer, new RvrEnemyFacts { MezImmune = true, StunImmune = true, RootImmune = true }));
                Assert.That(both.CrowdControl, Is.Empty);
            });
            // a held subject keeps its job and kind even when its immunity already runs (the monster rule starts it with the mez)
            RvrFightPlan first = PlanFor(mezzer, mezOnly, [tank, mezzer], [healer, kill], kill);
            RvrFightPlan held = PlanFor(mezzer, mezOnly, [tank, mezzer], [healer with { Control = RvrControlState.Mezzed }, kill], kill,
                Facts().Enemy(healer, new RvrEnemyFacts { MezImmune = true }), first, 3_000);
            Assert.That(held.CrowdControl.Single(), Is.EqualTo(first.CrowdControl.Single()));
            Assert.That(held.CrowdControl.Single().Kind, Is.EqualTo(RvrControlKind.Mez));
        }

        [Test]
        public void A_subject_in_reach_comes_before_a_better_one_out_of_it()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman), mezzer = Head(eRealm.Albion, eCharacterClass.Sorcerer, -300);
            RvrCombatant farHealer = Foe(eRealm.Midgard, eCharacterClass.Healer, 2_400);       // 2,700 away
            RvrCombatant nearWarrior = Foe(eRealm.Midgard, eCharacterClass.Warrior, 600);      // 900 away
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 500);
            RvrMemberFacts facts = FactsOf(50, SorcererControl());
            RvrMemberFacts unknownReach = facts with { ControlRange = 0 };
            List<RvrCombatant> enemies = [farHealer, nearWarrior, kill];

            RvrFightPlan blind = PlanFor(mezzer, unknownReach, [tank, mezzer], enemies, kill);
            Assert.That(RvrFightPlan.SubjectFor(blind.CrowdControl, mezzer.Living), Is.SameAs(farHealer.Living),
                "with no reach known the plan picks by score as before (the healer)");

            RvrFightPlan reach = PlanFor(mezzer, facts, [tank, mezzer], enemies, kill);
            Assert.That(RvrFightPlan.SubjectFor(reach.CrowdControl, mezzer.Living), Is.SameAs(nearWarrior.Living));

            // a free job beyond reach moves to the free subject in reach ...
            RvrFightPlan moved = PlanFor(mezzer, facts, [tank, mezzer], enemies, kill, previous: blind, now: 2_000);
            Assert.That(RvrFightPlan.SubjectFor(moved.CrowdControl, mezzer.Living), Is.SameAs(nearWarrior.Living));
            Assert.That(RvrFightPlan.JobFor(moved.CrowdControl, mezzer.Living)?.Kind, Is.EqualTo(RvrControlKind.Mez));

            // ... and stands when nobody else is in reach (the controller may still close in)
            RvrFightPlan stands = PlanFor(mezzer, facts, [tank, mezzer], [farHealer, kill], kill, previous: blind, now: 2_000);
            Assert.That(stands.CrowdControl.Single().Subject, Is.SameAs(farHealer.Living));
            Assert.That(stands.CrowdControl.Single().Since, Is.EqualTo(1_000), "the same job");

            Assert.That(RvrCrowdControlPlan.InReach(mezzer, facts, nearWarrior), Is.True);
            Assert.That(RvrCrowdControlPlan.InReach(mezzer, facts, farHealer), Is.False);
            Assert.That(RvrCrowdControlPlan.InReach(mezzer, facts, Foe(eRealm.Midgard, eCharacterClass.Healer, 1_250)), Is.True,
                "1,550 away: inside the range plus the slack for a board up to a second old");
        }

        [Test]
        public void The_row_rules_show_every_first_cast_and_firstCcS_counts_casts_only()
        {
            Assert.Multiple(() =>
            {
                // the assign row of the same tick no longer hides the cast row that follows it
                Assert.That(RvrCrowdControlPlan.LogsCrowdControlRow("assign", 10_000, 9_000), Is.True);
                Assert.That(RvrCrowdControlPlan.LogsCrowdControlRow("open", 10_000, 9_999), Is.True);
                Assert.That(RvrCrowdControlPlan.LogsCrowdControlRow("opener", 10_000, 9_999), Is.True);
                Assert.That(RvrCrowdControlPlan.LogsCrowdControlRow("recast", 10_000, 8_000), Is.False);
                Assert.That(RvrCrowdControlPlan.LogsCrowdControlRow("recast", 11_000, 8_000), Is.True);

                Assert.That(RvrCrowdControlPlan.StampsFirstCrowdControl("assign"), Is.False, "an assignment is not crowd control");
                Assert.That(RvrCrowdControlPlan.StampsFirstCrowdControl("open"), Is.True);
                Assert.That(RvrCrowdControlPlan.StampsFirstCrowdControl("recast"), Is.True);
                Assert.That(RvrCrowdControlPlan.StampsFirstCrowdControl("opener"), Is.True);
            });
        }
    }
}
