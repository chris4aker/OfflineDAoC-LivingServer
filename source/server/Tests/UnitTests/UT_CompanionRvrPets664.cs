using NUnit.Framework;
using K = DOL.GS.CompanionPetKind;
using P = DOL.GS.CompanionRvrPets;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #664 step 3b, the pure rules for enemy pets in the player's group (owner decision 126C, 2026-12-01: "The group kills a
    /// Necromancer's pet (the pet is the necro's body). For every other pet class ... only the bot being hit and the tank's
    /// peel fight the pet. The group's focus goes to the pet's owner when he's in sight within the bound; otherwise it stays
    /// on its pick."). Tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_CompanionRvrPets664
    {
        private const int Bound = CompanionRvrEngage.AggressiveBound;

        [Test]
        public void ANecromancersPetIsItsOwnKindEveryOtherPetIsOther() => Assert.Multiple(() =>
        {
            Assert.That(P.Kind(isPet: false, necromancerServant: false, necromancerOwner: false), Is.EqualTo(K.NotPet));
            Assert.That(P.Kind(true, true, false), Is.EqualTo(K.Necromancer), "the servant");
            Assert.That(P.Kind(true, false, true), Is.EqualTo(K.Necromancer), "a pet of a Necromancer");
            Assert.That(P.Kind(true, false, false), Is.EqualTo(K.Other), "Theurgist, Cabalist, Spiritmaster, Hunter...");
            Assert.That(P.Kind(false, true, true), Is.EqualTo(K.NotPet), "the necro himself is a person");
        });

        [Test]
        public void TheGroupKillsANecromancersPet() => Assert.Multiple(() =>
        {
            Assert.That(P.GroupTakes(K.Necromancer), Is.True, "the group may pick and focus it");
            Assert.That(P.MayFight(K.Necromancer, hitsMe: false, peeling: false, playersTarget: false), Is.True,
                "every bot of the group may fight it");
            Assert.That(P.ForThreat(K.Necromancer, ownerSeen: true, ownerFromPlayer: 500, bound: Bound),
                Is.EqualTo(CompanionPetThreatFocus.Threat), "a hit from it makes the pet the focus, not the shade");
            Assert.That(CompanionRvrEngage.Rank(P.PickRole(K.Necromancer, RvrRoles.For(eCharacterClass.Necromancer))),
                Is.EqualTo(CompanionRvrEngage.Rank(RvrRole.Caster)), "it ranks as the necro, a caster, not last as a pet");
        });

        [Test]
        public void OnlyTheBotBeingHitAndThePeelingTankFightAnotherClasssPet() => Assert.Multiple(() =>
        {
            Assert.That(P.GroupTakes(K.Other), Is.False, "never the group's pick or focus");
            Assert.That(P.MayFight(K.Other, hitsMe: true, peeling: false, playersTarget: false), Is.True, "the bot it hits");
            Assert.That(P.MayFight(K.Other, false, peeling: true, false), Is.True, "the tank peeling it");
            Assert.That(P.MayFight(K.Other, false, false, false), Is.False, "nobody else in the group");
            Assert.That(P.MayFight(K.Other, false, false, playersTarget: true), Is.True,
                "the player's own target or attack order still leads (#571 / #667)");
            Assert.That(CompanionRvrEngage.Rank(P.PickRole(K.Other, RvrRole.Caster)), Is.EqualTo(CompanionRvrEngage.Rank(RvrRole.Pet)));
        });

        [Test]
        public void ForAnotherClasssPetTheGroupGoesToTheOwnerInSightWithinTheBoundElseStaysOnItsPick() => Assert.Multiple(() =>
        {
            Assert.That(P.ForThreat(K.Other, ownerSeen: true, ownerFromPlayer: 1_500, bound: Bound),
                Is.EqualTo(CompanionPetThreatFocus.Owner));
            Assert.That(P.ForThreat(K.Other, true, Bound, Bound), Is.EqualTo(CompanionPetThreatFocus.Owner), "at the bound");
            Assert.That(P.ForThreat(K.Other, true, Bound + 1, Bound), Is.EqualTo(CompanionPetThreatFocus.None), "past the bound");
            Assert.That(P.ForThreat(K.Other, ownerSeen: false, 500, Bound), Is.EqualTo(CompanionPetThreatFocus.None),
                "out of sight: the group stays on its pick");
            Assert.That(P.ForThreat(K.Other, true, 900, CompanionRvrEngage.DefensiveBound),
                Is.EqualTo(CompanionPetThreatFocus.Owner), "/defensive: within its tighter bound");
            Assert.That(P.ForThreat(K.Other, true, 1_500, CompanionRvrEngage.DefensiveBound),
                Is.EqualTo(CompanionPetThreatFocus.None), "/defensive: not past it");
            Assert.That(P.ForThreat(K.NotPet, false, 9_999, Bound), Is.EqualTo(CompanionPetThreatFocus.Threat),
                "a person who hits the group is fought as before");
        });

        [Test]
        public void NeverAnOwnerInASafeAreaOrUnderHostileGuardsAndAHeldOwnerIsKeptOutOfSight() => Assert.Multiple(() =>
        {
            Assert.That(P.ForThreat(K.Other, true, 500, Bound, mayGoFor: false), Is.EqualTo(CompanionPetThreatFocus.None),
                "as the group's own pick (MayOpenOn): the guards would join");
            Assert.That(P.ForThreat(K.Other, ownerSeen: false, 500, Bound, held: true), Is.EqualTo(CompanionPetThreatFocus.Owner),
                "the owner the group is on stays its focus through a short spell out of sight");
            Assert.That(P.ForThreat(K.Other, false, Bound + 1, Bound, held: true), Is.EqualTo(CompanionPetThreatFocus.None),
                "but not past the bound");
        });
    }
}
