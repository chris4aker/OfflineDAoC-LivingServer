using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #603 step 2: crowd-control chains with the server's immunity. When a held subject's mez (or stun) ends and the
    /// server refuses that kind again, the next free controller takes it in the same board: mez, then stun, then root; a
    /// broken area mez goes to an area stunner first; a chained root goes back to a mezzer once the mez immunity has run
    /// out; never two controllers on one subject, never the kill target, never a subject still held. Pure. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrCrowdControlChain603 : DutyLeaseFixture
    {
        private static readonly RvrTacticsSwitches On = RvrTacticsSwitches.AllOn;
        private static readonly RvrMemberFacts Mezzer = new() { CanMez = true };
        private static readonly RvrMemberFacts Stunner = new() { CanStun = true };
        private static readonly RvrMemberFacts AreaStunner = new() { CanStun = true, AoeStun = true, AoeStunRadius = 350 };
        private static readonly RvrMemberFacts Rooter = new() { CanRoot = true };
        private static readonly RvrEnemyFacts AfterMez = new() { MezImmune = true };
        private static readonly RvrEnemyFacts AfterStun = new() { MezImmune = true, StunImmune = true };

        private sealed class Eight
        {
            public readonly List<RvrCombatant> Members = AlbionEight();
            public RvrCombatant Sorcerer => Members.Single(m => m.Class == eCharacterClass.Sorcerer);
            public RvrCombatant Minstrel => Members.Single(m => m.Class == eCharacterClass.Minstrel);
            public RvrCombatant Cleric => Members.First(m => m.Class == eCharacterClass.Cleric);
            public RvrCombatant Paladin => Members.Single(m => m.Class == eCharacterClass.Paladin);
        }

        private static RvrFightPlan Called(long now, RvrCombatant kill) =>
            Start(now, RvrSkillTier.Veteran) with { CalledTarget = kill.Living, CalledAt = now };

        private static RvrFightPlan Plan(RvrFightPlan previous, long now, Eight eight, IEnumerable<RvrCombatant> enemies,
            RvrFieldFacts facts) => RvrCrowdControlPlan.Plan(previous with { BuiltAt = now }, Board(now, eight.Members, enemies), On, now, facts);

        private static RvrAssignment? Job(RvrFightPlan plan, RvrCombatant member) => RvrFightPlan.JobFor(plan.CrowdControl, member.Living);

        private static void NoDoubleUp(RvrFightPlan plan, RvrCombatant kill)
        {
            Assert.That(plan.CrowdControl.Select(j => j.Subject).Distinct(ReferenceEqualityComparer.Instance).Count(),
                Is.EqualTo(plan.CrowdControl.Length), "one controller per subject");
            Assert.That(plan.CrowdControl.Select(j => j.Member).Distinct(ReferenceEqualityComparer.Instance).Count(),
                Is.EqualTo(plan.CrowdControl.Length), "one subject per controller");
            Assert.That(plan.CrowdControl.Select(j => j.Subject), Has.None.SameAs(kill.Living), "never the kill target");
        }

        [Test]
        public void The_chain_runs_mez_then_stun_then_root_each_in_the_board_the_hold_ends()
        {
            var eight = new Eight();
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            RvrFieldFacts Facts_(RvrEnemyFacts healerFacts) => Facts().Member(eight.Sorcerer, Mezzer).Member(eight.Cleric, Stunner)
                .Member(eight.Paladin, Rooter).Enemy(healer, healerFacts).Build();

            RvrFightPlan first = Plan(Called(1_000, kill), 1_000, eight, [healer, kill], Facts_(default));
            Assert.That(Job(first, eight.Sorcerer)?.Subject, Is.SameAs(healer.Living), "the mezzer opens on it");
            Assert.That(Job(first, eight.Sorcerer)?.Kind, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(Job(first, eight.Sorcerer)?.ChainFrom, Is.EqualTo(RvrControlKind.None));
            Assert.That(Job(first, eight.Cleric), Is.Null, "the stunner waits: the one subject is the mezzer's");

            RvrFightPlan held = Plan(first, 3_000, eight, [healer with { Control = RvrControlState.Mezzed }, kill], Facts_(AfterMez));
            Assert.That(held.CrowdControl.Single(), Is.EqualTo(first.CrowdControl.Single()), "held: nobody chains a subject still held");

            // the mez ends (broken or run out); the server now refuses a mez on it: the stunner takes it in this board
            RvrFightPlan stun = Plan(held, 30_000, eight, [healer, kill], Facts_(AfterMez));
            RvrAssignment? stunJob = Job(stun, eight.Cleric);
            Assert.That(stunJob?.Subject, Is.SameAs(healer.Living));
            Assert.That(stunJob?.Kind, Is.EqualTo(RvrControlKind.Stun));
            Assert.That(stunJob?.ChainFrom, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(stunJob?.Since, Is.EqualTo(30_000));
            Assert.That(Job(stun, eight.Sorcerer), Is.Null, "the mezzer lets it go");
            Assert.That(Job(stun, eight.Paladin), Is.Null, "the stun before the root");
            NoDoubleUp(stun, kill);

            RvrFightPlan stunned = Plan(stun, 31_000, eight, [healer with { Control = RvrControlState.Stunned }, kill], Facts_(AfterMez));
            Assert.That(stunned.CrowdControl.Single(), Is.EqualTo(stun.CrowdControl.Single()));

            // the stun ends: stun immune too, so the root is next
            RvrFightPlan root = Plan(stunned, 40_000, eight, [healer, kill], Facts_(AfterStun));
            RvrAssignment? rootJob = Job(root, eight.Paladin);
            Assert.That(rootJob?.Subject, Is.SameAs(healer.Living));
            Assert.That(rootJob?.Kind, Is.EqualTo(RvrControlKind.Root));
            Assert.That(rootJob?.ChainFrom, Is.EqualTo(RvrControlKind.Stun));
            Assert.That(Job(root, eight.Cleric), Is.Null);
            NoDoubleUp(root, kill);
        }

        [Test]
        public void Without_a_stunner_the_rooter_follows_the_mez_and_with_neither_nobody_does()
        {
            var eight = new Eight();
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            RvrFightPlan mezzed = Called(1_000, kill) with
            {
                CrowdControl = [new RvrAssignment(eight.Sorcerer.Living, healer.Living, 1_000) { Kind = RvrControlKind.Mez }],
            };
            RvrFightPlan root = Plan(mezzed, 30_000, eight, [healer, kill],
                Facts().Member(eight.Sorcerer, Mezzer).Member(eight.Paladin, Rooter).Enemy(healer, AfterMez).Build());
            Assert.That(Job(root, eight.Paladin)?.Subject, Is.SameAs(healer.Living));
            Assert.That(Job(root, eight.Paladin)?.Kind, Is.EqualTo(RvrControlKind.Root));
            Assert.That(Job(root, eight.Paladin)?.ChainFrom, Is.EqualTo(RvrControlKind.Mez));

            RvrFightPlan none = Plan(mezzed, 30_000, eight, [healer, kill],
                Facts().Member(eight.Sorcerer, Mezzer).Enemy(healer, AfterMez).Build());
            Assert.That(none.CrowdControl, Is.Empty, "the mezzer cannot mez it again and nobody else can hold it");
        }

        [Test]
        public void A_controller_with_the_next_kind_keeps_its_subject_as_a_new_chained_job()
        {
            var eight = new Eight();
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            RvrFightPlan mezzed = Called(1_000, kill) with
            {
                CrowdControl = [new RvrAssignment(eight.Sorcerer.Living, healer.Living, 1_000) { Kind = RvrControlKind.Mez }],
            };
            RvrFightPlan self = Plan(mezzed, 30_000, eight, [healer, kill],
                Facts().Member(eight.Sorcerer, Mezzer with { CanStun = true }).Member(eight.Cleric, Stunner).Enemy(healer, AfterMez).Build());
            RvrAssignment job = self.CrowdControl.Single();
            Assert.That(job.Member, Is.SameAs(eight.Sorcerer.Living), "its own stun, no hand-off");
            Assert.That(job.Kind, Is.EqualTo(RvrControlKind.Stun));
            Assert.That(job.ChainFrom, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(job.Since, Is.EqualTo(30_000), "a new job, so the brain logs the chain");
            Assert.That(RvrCrowdControlPlan.AssignAction(job.ChainFrom), Is.EqualTo("chain"));
        }

        [Test]
        public void A_resisted_mez_is_a_recast_not_a_chain()
        {
            var eight = new Eight();
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            RvrFightPlan mezzing = Called(1_000, kill) with
            {
                CrowdControl = [new RvrAssignment(eight.Sorcerer.Living, healer.Living, 1_000) { Kind = RvrControlKind.Mez }],
            };
            RvrFightPlan again = Plan(mezzing, 3_000, eight, [healer, kill],
                Facts().Member(eight.Sorcerer, Mezzer).Member(eight.Cleric, Stunner).Build());
            Assert.That(again.CrowdControl.Single(), Is.EqualTo(mezzing.CrowdControl.Single()), "free and not immune: cast again");
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Mez, held: false, default), Is.False);
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Mez, held: true, AfterMez), Is.False);
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Mez, held: false, AfterMez), Is.True);
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Stun, held: false, AfterMez), Is.False);
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Stun, held: false, AfterStun), Is.True);
            Assert.That(RvrCrowdControlPlan.HoldEnded(RvrControlKind.Root, held: false, new RvrEnemyFacts { RootImmune = true }), Is.False,
                "a root is not a hold; its end hands nothing on");
        }

        [Test]
        public void A_chained_root_goes_back_to_a_free_mezzer_once_the_mez_immunity_has_run_out()
        {
            var eight = new Eight();
            RvrCombatant healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrCombatant runemaster = Foe(eRealm.Midgard, eCharacterClass.Runemaster, 600);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            var chainedRoot = new RvrAssignment(eight.Paladin.Living, healer.Living, 40_000) { Kind = RvrControlKind.Root, ChainFrom = RvrControlKind.Stun };
            RvrFightPlan rooted = Called(1_000, kill) with { CrowdControl = [chainedRoot] };
            RvrFieldFacts Free(RvrEnemyFacts healerFacts) => Facts().Member(eight.Sorcerer, Mezzer).Member(eight.Paladin, Rooter)
                .Enemy(healer, healerFacts).Build();
            List<RvrCombatant> rootedHealer = [healer with { Control = RvrControlState.Rooted }, kill];

            RvrFightPlan still = Plan(rooted, 70_000, eight, rootedHealer, Free(AfterStun with { StunImmune = false }));
            Assert.That(still.CrowdControl.Single(), Is.EqualTo(chainedRoot), "mez immunity still running: the rooter keeps it");

            RvrFightPlan requeued = Plan(rooted, 95_000, eight, rootedHealer, Free(default));
            RvrAssignment? mez = Job(requeued, eight.Sorcerer);
            Assert.That(mez?.Subject, Is.SameAs(healer.Living), "the mezzer takes it back");
            Assert.That(mez?.Kind, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(mez?.ChainFrom, Is.EqualTo(RvrControlKind.Root));
            Assert.That(RvrCrowdControlPlan.AssignAction(mez.Value.ChainFrom), Is.EqualTo("requeue"));
            Assert.That(Job(requeued, eight.Paladin), Is.Null, "the rooter is freed");
            NoDoubleUp(requeued, kill);

            // the mezzer is busy holding another: the rooter keeps it
            var busy = new RvrAssignment(eight.Sorcerer.Living, runemaster.Living, 60_000) { Kind = RvrControlKind.Mez };
            RvrFightPlan busyPlan = Plan(rooted with { CrowdControl = [chainedRoot, busy] }, 95_000, eight,
                [healer with { Control = RvrControlState.Rooted }, runemaster with { Control = RvrControlState.Mezzed }, kill], Free(default));
            Assert.That(Job(busyPlan, eight.Paladin), Is.EqualTo(chainedRoot));
            Assert.That(Job(busyPlan, eight.Sorcerer), Is.EqualTo(busy));

            // a root that was never part of a chain is not re-queued (a first job stands, as before)
            var firstRoot = chainedRoot with { ChainFrom = RvrControlKind.None };
            RvrFightPlan plain = Plan(rooted with { CrowdControl = [firstRoot] }, 95_000, eight, rootedHealer, Free(default));
            Assert.That(Job(plain, eight.Paladin), Is.EqualTo(firstRoot));
            Assert.That(RvrCrowdControlPlan.RequeuesForMez(firstRoot, held: false, default), Is.False);
            Assert.That(RvrCrowdControlPlan.RequeuesForMez(chainedRoot, held: false, AfterMez), Is.False);
            Assert.That(RvrCrowdControlPlan.RequeuesForMez(chainedRoot, held: false, default), Is.True);
        }

        [Test]
        public void A_broken_area_mez_goes_to_the_area_stunner_on_the_thickest_part_of_the_pile()
        {
            // the Midgard bomb: "the whole group AE mezzed, Healer AE stun" (AnandTech, 2002-08-16); here an Albion
            // stand-in eight with an area stunner, against a pile whose area mez has just broken
            var eight = new Eight();
            RvrCombatant a = Foe(eRealm.Midgard, eCharacterClass.Healer, 400, 0);
            RvrCombatant b = Foe(eRealm.Midgard, eCharacterClass.Runemaster, 600, 0);
            RvrCombatant c = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster, 800, 0);
            RvrCombatant far = Foe(eRealm.Midgard, eCharacterClass.Healer, 2_400, 0);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 5_000);
            RvrFieldFacts facts = Facts().Member(eight.Cleric, AreaStunner).Member(eight.Minstrel, Stunner)
                .Enemy(a, AfterMez).Enemy(b, AfterMez).Enemy(c, AfterMez).Enemy(far, AfterMez).Build();
            RvrFightPlan plan = Plan(Called(1_000, kill), 30_000, eight, [a, b, c, far, kill], facts);
            RvrAssignment? pile = Job(plan, eight.Cleric);
            Assert.That(pile?.Subject, Is.SameAs(b.Living), "the centre: all three in its 350 radius");
            Assert.That(pile?.Pile, Is.True);
            Assert.That(pile?.Kind, Is.EqualTo(RvrControlKind.Stun));
            Assert.That(pile?.ChainFrom, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(Job(plan, eight.Minstrel)?.Subject, Is.SameAs(far.Living),
                "the pile is covered by the area stun, so the single stunner takes the one outside it");
            NoDoubleUp(plan, kill);

            Assert.That(RvrCrowdControlPlan.StunOrder(pile: true, radius: 350), Is.GreaterThan(RvrCrowdControlPlan.StunOrder(pile: true, radius: 0)));
            Assert.That(RvrCrowdControlPlan.StunOrder(pile: false, radius: 350), Is.EqualTo(RvrCrowdControlPlan.StunOrder(pile: false, radius: 0)),
                "off a pile the stun order is as before");

            // one loose subject is no pile: the area stunner stuns it as a single
            RvrFightPlan single = Plan(Called(1_000, kill), 30_000, eight, [a, kill],
                Facts().Member(eight.Cleric, AreaStunner).Enemy(a, AfterMez).Build());
            Assert.That(Job(single, eight.Cleric)?.Pile, Is.False);
            Assert.That(Job(single, eight.Cleric)?.Subject, Is.SameAs(a.Living));
        }

        [Test]
        public void The_pile_stun_never_reaches_an_enemy_still_held_or_the_kill_target()
        {
            // #992 review: a stun breaks a mez (GameLiving.HandleCrowdControlOnAttacked), so the rest of a pile still
            // mezzed, and the kill target, must stand outside the area stun
            var eight = new Eight();
            RvrCombatant a = Foe(eRealm.Midgard, eCharacterClass.Healer, 400, 0);
            RvrCombatant b = Foe(eRealm.Midgard, eCharacterClass.Runemaster, 600, 0);
            RvrCombatant c = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster, 800, 0);
            RvrCombatant mezzed = Foe(eRealm.Midgard, eCharacterClass.Savage, 650, 100, control: RvrControlState.Mezzed);
            RvrCombatant stunned = Foe(eRealm.Midgard, eCharacterClass.Savage, 650, 100, control: RvrControlState.Stunned);
            RvrCombatant killFar = Foe(eRealm.Midgard, eCharacterClass.Shaman, 5_000);
            RvrCombatant killIn = Foe(eRealm.Midgard, eCharacterClass.Shaman, 650, 100);
            RvrFieldFacts Facts_(params RvrCombatant[] extra)
            {
                var f = Facts().Member(eight.Cleric, AreaStunner).Enemy(a, AfterMez).Enemy(b, AfterMez).Enemy(c, AfterMez);
                foreach (RvrCombatant e in extra)
                    f.Enemy(e, AfterMez);
                return f.Build();
            }

            RvrFightPlan control = Plan(Called(1_000, killFar), 30_000, eight, [a, b, c, killFar], Facts_());
            Assert.That(Job(control, eight.Cleric)?.Pile, Is.True, "control: with nothing held near, the pile stun is chosen");

            foreach ((RvrCombatant near, RvrCombatant kill, string why) in new[]
                     {
                         (mezzed, killFar, "a still-mezzed neighbour"), (stunned, killFar, "a still-stunned neighbour"),
                         ((RvrCombatant)null, killIn, "the kill target"),
                     })
            {
                var enemies = new List<RvrCombatant> { a, b, c, kill };
                if (near != null)
                    enemies.Add(near);
                RvrFightPlan plan = Plan(Called(1_000, kill), 30_000, eight, enemies, Facts_(near == null ? System.Array.Empty<RvrCombatant>() : new[] { near }));
                RvrAssignment? job = Job(plan, eight.Cleric);
                Assert.That(job?.Pile, Is.False, $"{why} within every centre's radius: no pile stun");
                Assert.That(job?.Subject, Is.Not.Null, $"{why}: the stunner still stuns one chain subject on its own");
                Assert.That(plan.CrowdControl.Select(j => j.Subject), Has.None.SameAs(near?.Living), $"{why}: the held one is left alone");
                NoDoubleUp(plan, kill);
            }

            // held near one end only: the centre moves to the end that spares it
            RvrCombatant e2 = Foe(eRealm.Midgard, eCharacterClass.Warrior, 1_000, 0);
            RvrCombatant heldLeft = Foe(eRealm.Midgard, eCharacterClass.Savage, 300, 0, control: RvrControlState.Mezzed);
            RvrFightPlan moved = Plan(Called(1_000, killFar), 30_000, eight, [a, b, c, e2, heldLeft, killFar], Facts_(e2, heldLeft));
            Assert.That(Job(moved, eight.Cleric)?.Subject, Is.SameAs(c.Living), "c's radius holds b, c and e2, not the mezzed one");
            Assert.That(Job(moved, eight.Cleric)?.Pile, Is.True);

            Assert.That(RvrCrowdControlPlan.PileCentreSpares(b, [mezzed], 350), Is.False);
            Assert.That(RvrCrowdControlPlan.PileCentreSpares(b, [Foe(eRealm.Midgard, eCharacterClass.Savage, 1_000, 0)], 350), Is.False,
                "the 50-unit margin of AreaSpareKillTarget");
            Assert.That(RvrCrowdControlPlan.PileCentreSpares(b, [Foe(eRealm.Midgard, eCharacterClass.Savage, 1_001, 0)], 350), Is.True);
        }

        [Test]
        public void The_pile_counts_and_covers_only_subjects_its_stun_will_hold()
        {
            // #992 review: a stun-immune chain subject is not held by the area stun, so it neither counts toward the pile
            // nor is covered: it keeps its rooter
            var eight = new Eight();
            RvrCombatant a = Foe(eRealm.Midgard, eCharacterClass.Healer, 400, 0);
            RvrCombatant b = Foe(eRealm.Midgard, eCharacterClass.Runemaster, 600, 0);
            RvrCombatant c = Foe(eRealm.Midgard, eCharacterClass.Spiritmaster, 800, 0);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 5_000);

            RvrFightPlan oneStunnable = Plan(Called(1_000, kill), 30_000, eight, [a, b, c, kill],
                Facts().Member(eight.Cleric, AreaStunner).Member(eight.Paladin, Rooter)
                    .Enemy(a, AfterStun).Enemy(b, AfterMez).Enemy(c, AfterStun).Build());
            Assert.That(Job(oneStunnable, eight.Cleric)?.Pile, Is.False, "one stunnable subject is no pile");
            Assert.That(Job(oneStunnable, eight.Cleric)?.Subject, Is.SameAs(b.Living));
            Assert.That(Job(oneStunnable, eight.Paladin)?.Subject, Is.AnyOf(a.Living, c.Living), "a stun-immune one gets the root");
            NoDoubleUp(oneStunnable, kill);

            RvrFightPlan twoStunnable = Plan(Called(1_000, kill), 30_000, eight, [a, b, c, kill],
                Facts().Member(eight.Cleric, AreaStunner).Member(eight.Paladin, Rooter)
                    .Enemy(a, AfterMez).Enemy(b, AfterMez).Enemy(c, AfterStun).Build());
            Assert.That(Job(twoStunnable, eight.Cleric)?.Pile, Is.True);
            Assert.That(Job(twoStunnable, eight.Paladin)?.Subject, Is.SameAs(c.Living), "the stun-immune one is not covered: it is rooted");
            NoDoubleUp(twoStunnable, kill);
        }

        [Test]
        public void A_subject_still_held_is_never_chained_even_when_the_server_counts_it_immune()
        {
            // #992 review: the opener's mez still holds it (no job), and the monster rule already counts it mez immune: no
            // stunner may take it (the stun would break the mez)
            var eight = new Eight();
            RvrCombatant held = Foe(eRealm.Midgard, eCharacterClass.Healer, 400, control: RvrControlState.Mezzed);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            foreach (RvrEnemyFacts immune in new[] { AfterMez, AfterStun })
            {
                RvrFightPlan plan = Plan(Called(1_000, kill), 30_000, eight, [held, kill],
                    Facts().Member(eight.Cleric, Stunner).Member(eight.Paladin, Rooter).Member(eight.Minstrel, AreaStunner)
                        .Enemy(held, immune).Build());
                Assert.That(plan.CrowdControl, Is.Empty);
            }
        }

        [Test]
        public void Loose_subjects_and_the_stunners_choice()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrCrowdControlPlan.LooseAfter(default), Is.EqualTo(RvrControlKind.None));
                Assert.That(RvrCrowdControlPlan.LooseAfter(AfterMez), Is.EqualTo(RvrControlKind.Mez));
                Assert.That(RvrCrowdControlPlan.LooseAfter(AfterStun), Is.EqualTo(RvrControlKind.Stun));
                Assert.That(RvrCrowdControlPlan.LooseAfter(new RvrEnemyFacts { StunImmune = true }), Is.EqualTo(RvrControlKind.None),
                    "stun immune but mezzable: a mezzer takes it as usual");
                Assert.That(RvrCrowdControlPlan.AssignAction(RvrControlKind.None), Is.EqualTo("assign"));
                Assert.That(RvrCrowdControlPlan.AssignAction(RvrControlKind.Stun), Is.EqualTo("chain"));
            });
            // a stunner takes the one that came out of a mez before a fresh one (the mezzer has the fresh one)
            var eight = new Eight();
            RvrCombatant fresh = Foe(eRealm.Midgard, eCharacterClass.Healer, 400);
            RvrCombatant loose = Foe(eRealm.Midgard, eCharacterClass.Warrior, 500);
            RvrCombatant kill = Foe(eRealm.Midgard, eCharacterClass.Shaman, 2_000);
            RvrFightPlan plan = Plan(Called(1_000, kill), 30_000, eight, [fresh, loose, kill],
                Facts().Member(eight.Sorcerer, Mezzer).Member(eight.Cleric, Stunner).Enemy(loose, AfterMez).Build());
            Assert.That(Job(plan, eight.Cleric)?.Subject, Is.SameAs(loose.Living));
            Assert.That(Job(plan, eight.Cleric)?.ChainFrom, Is.EqualTo(RvrControlKind.Mez));
            Assert.That(Job(plan, eight.Sorcerer)?.Subject, Is.SameAs(fresh.Living));
            NoDoubleUp(plan, kill);
        }

        private static Spell Row(eSpellType type, int level, int radius = 0, int duration = 0) =>
            new(new DbSpell
            {
                SpellID = 603_000 + level * 10 + radius / 50, Name = type.ToString(), Type = type.ToString(),
                Target = "Enemy", Range = 1500, Radius = radius, Duration = duration, CastTime = 0,
            }, level);

        [Test]
        public void The_area_stun_is_read_from_the_harmful_lists()
        {
            // the Midgard Healer: a single stun and an area stun (instant), from GameBot.SortSpells' harmful lists
            RvrFieldReader.ControlToolset healer = RvrFieldReader.ControlTools([Row(eSpellType.Mesmerize, 30, duration: 60)],
                [Row(eSpellType.Stun, 20, duration: 9), Row(eSpellType.Stun, 40, radius: 350, duration: 11)], [], 50, s => s.Range);
            Assert.That(healer.AoeStun, Is.True);
            Assert.That(healer.AoeStunRadius, Is.EqualTo(350));
            RvrFieldReader.ControlToolset low = RvrFieldReader.ControlTools([], [Row(eSpellType.Stun, 20, duration: 9),
                Row(eSpellType.Stun, 40, radius: 350, duration: 11)], [], 30, s => s.Range);
            Assert.That(low.AoeStun, Is.False, "an area stun above the bot's level does not count");
            Assert.That(low.CanStun, Is.True);
        }

        [Test]
        public void The_chain_never_lands_on_the_kill_target_or_doubles_up_over_many_boards()
        {
            var eight = new Eight();
            for (int seed = 0; seed < 300; seed++)
            {
                var enemies = new List<RvrCombatant>
                {
                    Foe(eRealm.Midgard, eCharacterClass.Healer, 400), Foe(eRealm.Midgard, eCharacterClass.Healer, 500),
                    Foe(eRealm.Midgard, eCharacterClass.Shaman, 600), Foe(eRealm.Midgard, eCharacterClass.Berserker, 700),
                };
                RvrCombatant kill = enemies[seed % enemies.Count];
                var facts = Facts().Member(eight.Sorcerer, Mezzer with { AoeMez = true }).Member(eight.Minstrel, Mezzer)
                    .Member(eight.Cleric, AreaStunner).Member(eight.Paladin, Rooter);
                for (int i = 0; i < enemies.Count; i++)
                    facts.Enemy(enemies[i], ((seed >> i) & 3) switch { 0 => default, 1 => AfterMez, 2 => AfterStun, _ => AfterStun with { RootImmune = true } });
                var previous = ImmutableArray.CreateBuilder<RvrAssignment>();
                if (seed % 2 == 0)
                    previous.Add(new RvrAssignment(eight.Sorcerer.Living, enemies[(seed + 1) % 4].Living, 1_000) { Kind = RvrControlKind.Mez });
                if (seed % 3 == 0)
                    previous.Add(new RvrAssignment(eight.Paladin.Living, enemies[(seed + 2) % 4].Living, 1_000)
                        { Kind = RvrControlKind.Root, ChainFrom = RvrControlKind.Stun });
                RvrFightPlan plan = Plan(Called(1_000, kill) with { CrowdControl = previous.ToImmutable() }, 30_000, eight, enemies, facts.Build());
                NoDoubleUp(plan, kill);
            }
        }
    }
}
