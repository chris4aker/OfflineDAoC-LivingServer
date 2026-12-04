using System.Collections.Generic;
using System.Collections.Immutable;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #603: mez/stun chain coordination. When a mezzer is in a group with a stunner, they coordinate:
    /// the mezzer mezzes first, then the stunner stuns the mezzed target.
    /// </summary>
    [TestFixture]
    public class UT_RvrMezStunChain
    {
        private static RvrCombatant MakeCombatant(long key, int x = 0, int y = 0) =>
            new() { Key = key, X = x, Y = y };

        [Test]
        public void Mezzer_and_stunner_are_paired()
        {
            var mezzer = MakeCombatant(1);
            var stunner = MakeCombatant(2);
            var target = MakeCombatant(10);
            mezzer = mezzer with { Living = new FakeLiving(1) };
            stunner = stunner with { Living = new FakeLiving(2) };
            target = target with { Living = new FakeLiving(10) };

            var ccJobs = ImmutableArray.Create(
                new RvrAssignment(mezzer.Living, target.Living, 0) { Kind = RvrControlKind.Mez });

            var members = new List<RvrCombatant> { mezzer, stunner };
            var facts = new RvrFieldFacts
            {
                Members = ImmutableDictionary<long, RvrMemberFacts>.Empty
                    .Add(1, new RvrMemberFacts { CanMez = true })
                    .Add(2, new RvrMemberFacts { CanStun = true }),
            };

            var chains = RvrMezStunChain.PlanChains(ccJobs, facts, members, 100_000);
            Assert.That(chains.Length, Is.EqualTo(1), "one chain");
            Assert.That(chains[0].Mezzer, Is.SameAs(mezzer.Living));
            Assert.That(chains[0].Stunner, Is.SameAs(stunner.Living));
            Assert.That(chains[0].Target, Is.SameAs(target.Living));
        }

        [Test]
        public void No_chain_without_a_free_stunner()
        {
            var mezzer = MakeCombatant(1);
            var target = MakeCombatant(10);
            mezzer = mezzer with { Living = new FakeLiving(1) };
            target = target with { Living = new FakeLiving(10) };

            var ccJobs = ImmutableArray.Create(
                new RvrAssignment(mezzer.Living, target.Living, 0) { Kind = RvrControlKind.Mez });

            var members = new List<RvrCombatant> { mezzer };
            var facts = new RvrFieldFacts
            {
                Members = ImmutableDictionary<long, RvrMemberFacts>.Empty
                    .Add(1, new RvrMemberFacts { CanMez = true }),
            };

            var chains = RvrMezStunChain.PlanChains(ccJobs, facts, members, 100_000);
            Assert.That(chains.Length, Is.EqualTo(0), "no stunner, no chain");
        }

        [Test]
        public void Stunner_already_assigned_is_not_free()
        {
            var mezzer = MakeCombatant(1);
            var stunner = MakeCombatant(2);
            var target1 = MakeCombatant(10);
            var target2 = MakeCombatant(11);
            mezzer = mezzer with { Living = new FakeLiving(1) };
            stunner = stunner with { Living = new FakeLiving(2) };
            target1 = target1 with { Living = new FakeLiving(10) };
            target2 = target2 with { Living = new FakeLiving(11) };

            // The stunner already has its own CC job (stun on target2).
            var ccJobs = ImmutableArray.Create(
                new RvrAssignment(mezzer.Living, target1.Living, 0) { Kind = RvrControlKind.Mez },
                new RvrAssignment(stunner.Living, target2.Living, 0) { Kind = RvrControlKind.Stun });

            var members = new List<RvrCombatant> { mezzer, stunner };
            var facts = new RvrFieldFacts
            {
                Members = ImmutableDictionary<long, RvrMemberFacts>.Empty
                    .Add(1, new RvrMemberFacts { CanMez = true })
                    .Add(2, new RvrMemberFacts { CanStun = true }),
            };

            var chains = RvrMezStunChain.PlanChains(ccJobs, facts, members, 100_000);
            Assert.That(chains.Length, Is.EqualTo(0), "stunner busy with its own job");
        }

        [Test]
        public void ShouldStunNow_fires_near_mez_end()
        {
            long now = 100_000;
            long mezEnd = now + 2_000; // mez ends in 2s
            Assert.That(RvrMezStunChain.ShouldStunNow(mezEnd, now), Is.True, "within lead time");
        }

        [Test]
        public void ShouldStunNow_does_not_fire_too_early()
        {
            long now = 100_000;
            long mezEnd = now + 10_000; // mez ends in 10s
            Assert.That(RvrMezStunChain.ShouldStunNow(mezEnd, now), Is.False, "too early");
        }

        [Test]
        public void ShouldStunNow_does_not_fire_too_late()
        {
            long now = 100_000;
            long mezEnd = now - 5_000; // mez ended 5s ago
            Assert.That(RvrMezStunChain.ShouldStunNow(mezEnd, now), Is.False, "too late");
        }

        /// <summary>
        /// Mutation check: removing the coordination (not checking for free stunners)
        /// would produce no chains since there would be no pairing logic.
        /// </summary>
        [Test]
        public void Mutation_removing_coordination_breaks_chain()
        {
            // The chain exists only because the coordination logic pairs the mezzer with a stunner.
            // Without it, PlanChains would return empty.
            var mezzer = MakeCombatant(1) with { Living = new FakeLiving(1) };
            var stunner = MakeCombatant(2) with { Living = new FakeLiving(2) };
            var target = MakeCombatant(10) with { Living = new FakeLiving(10) };

            var ccJobs = ImmutableArray.Create(
                new RvrAssignment(mezzer.Living, target.Living, 0) { Kind = RvrControlKind.Mez });

            var members = new List<RvrCombatant> { mezzer, stunner };
            var facts = new RvrFieldFacts
            {
                Members = ImmutableDictionary<long, RvrMemberFacts>.Empty
                    .Add(1, new RvrMemberFacts { CanMez = true })
                    .Add(2, new RvrMemberFacts { CanStun = true }),
            };

            var chains = RvrMezStunChain.PlanChains(ccJobs, facts, members, 100_000);
            Assert.That(chains.Length, Is.EqualTo(1), "coordination must produce a chain");
            // If the coordination is removed (e.g., PlanChains returns Empty), this fails.
        }

        /// <summary>A lightweight stand-in for GameLiving in pure tests.</summary>
        private sealed class FakeLiving : GameLiving
        {
            public FakeLiving(long id) { ObjectID = (ushort)id; }
            public override bool IsAlive => true;
            public override eGameObjectType GameObjectType => eGameObjectType.NPC;
        }
    }
}
