using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #868 (owner FarmVibes, 2026-11-30): a Necromancer bot whose pet died runs from the enemy to shelter until it has the
    /// power for a new summon, then resummons; it never stands still at 1 HP like a corpse.
    /// </summary>
    [TestFixture]
    public class UT_NecromancerPetlessFlee868
    {
        [Test]
        public void ItIsHuntedByACloseAttackerOrRightWhereItsPetFell() => Assert.Multiple(() =>
        {
            Assert.That(NecromancerPetlessFlee.Hunted(800, -1, int.MaxValue), Is.True, "an attacker close by");
            Assert.That(NecromancerPetlessFlee.Hunted(int.MaxValue, 2_000, 600), Is.True, "its pet just fell beside it");
            Assert.That(NecromancerPetlessFlee.Hunted(int.MaxValue, 12_000, 600), Is.False, "the loss is old and nobody follows");
            Assert.That(NecromancerPetlessFlee.Hunted(int.MaxValue, 2_000, 5_000), Is.False, "the pet fell far away");
            Assert.That(NecromancerPetlessFlee.Hunted(3_000, -1, int.MaxValue), Is.False, "the attacker is far off");
        });

        [Test]
        public void ItRunsWhileShortOfPowerAndBreaksContactOnceEvenWithPower() => Assert.Multiple(() =>
        {
            Assert.That(NecromancerPetlessFlee.Starts(true, true, false, 1_000, false), Is.True, "short of power: run");
            Assert.That(NecromancerPetlessFlee.Starts(true, true, false, 60_000, true), Is.True, "still short of power, still hunted");
            Assert.That(NecromancerPetlessFlee.Starts(true, true, true, 500, false), Is.True, "power in hand: break contact first");
            Assert.That(NecromancerPetlessFlee.Starts(true, true, true, 500, true), Is.False, "already ran from this loss");
            Assert.That(NecromancerPetlessFlee.Starts(true, true, true, 6_000, false), Is.False, "power in hand later: resummon");
            Assert.That(NecromancerPetlessFlee.Starts(true, false, false, 1_000, false), Is.False, "nobody hunting it: rest and resummon");
            Assert.That(NecromancerPetlessFlee.Starts(false, true, false, 1_000, false), Is.False, "the pet is up");
        });

        [Test]
        public void TheRunEndsWhenItCanSummonOrThePetIsBack() => Assert.Multiple(() =>
        {
            // now, earliestEnd, until, petBack, canSummon, hunted
            Assert.That(NecromancerPetlessFlee.Over(1_000, 4_000, 10_000, false, true, true), Is.False, "breaking contact");
            Assert.That(NecromancerPetlessFlee.Over(5_000, 4_000, 10_000, false, false, true), Is.False, "short of power and hunted");
            Assert.That(NecromancerPetlessFlee.Over(5_000, 4_000, 10_000, false, true, true), Is.True, "the power for a summon");
            Assert.That(NecromancerPetlessFlee.Over(5_000, 4_000, 10_000, false, false, false), Is.True, "shelter reached: nobody follows");
            Assert.That(NecromancerPetlessFlee.Over(1_000, 4_000, 10_000, true, false, true), Is.True, "a pet is back");
            Assert.That(NecromancerPetlessFlee.Over(10_000, 4_000, 10_000, false, false, true), Is.True, "plan over: plan again");
        });

        [Test]
        public void ItRunsToAGroupMateAwayFromTheEnemyNotThroughIt()
        {
            Vector3 here = new(10_000, 10_000, 0);
            Vector3 enemy = new(10_500, 10_000, 0);
            Vector3 mateBehindEnemy = new(11_500, 10_000, 0);
            Vector3 mateAway = new(8_500, 10_200, 0);
            Vector3 mateTooFar = new(5_000, 10_000, 0);
            var (point, kind) = NecromancerPetlessFlee.ShelterPoint(here, enemy, [mateBehindEnemy, mateTooFar, mateAway],
                null, null, null);
            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(NecromancerPetlessFlee.Shelter.Group));
                Assert.That(point, Is.EqualTo(mateAway));
            });
        }

        [Test]
        public void WithNoGroupItTakesABindstoneThenASpotOutOfSightThenStraightAway()
        {
            Vector3 here = new(10_000, 10_000, 0);
            Vector3 enemy = new(10_500, 10_000, 0);
            Vector3 bind = new(8_000, 10_000, 0);
            Assert.Multiple(() =>
            {
                var bound = NecromancerPetlessFlee.ShelterPoint(here, enemy, [], bind, null, null);
                Assert.That(bound, Is.EqualTo((bind, NecromancerPetlessFlee.Shelter.SafeSpot)));

                Assert.That(NecromancerPetlessFlee.ShelterPoint(here, enemy, [], new Vector3(12_000, 10_000, 0), null, null).Kind,
                    Is.Not.EqualTo(NecromancerPetlessFlee.Shelter.SafeSpot), "a bindstone behind the enemy is no shelter");

                // the straight-away spot is in plain sight; the 30-degree one is behind a wall
                var hidden = NecromancerPetlessFlee.ShelterPoint(here, enemy, [], null, null,
                    (from, to) => to.Y < 10_100);
                Assert.That(hidden.Kind, Is.EqualTo(NecromancerPetlessFlee.Shelter.OutOfSight));
                Assert.That(hidden.Point.X, Is.LessThan(here.X), "still away from the enemy");
                Assert.That(Vector2.Distance(new(hidden.Point.X, hidden.Point.Y), new(here.X, here.Y)),
                    Is.EqualTo(NecromancerPetlessFlee.ShelterDistance).Within(1));

                var open = NecromancerPetlessFlee.ShelterPoint(here, enemy, [], null, null, (_, _) => true);
                Assert.That(open.Kind, Is.EqualTo(NecromancerPetlessFlee.Shelter.Away));
                Assert.That(open.Point.X, Is.EqualTo(here.X - NecromancerPetlessFlee.ShelterDistance).Within(1));
                Assert.That(open.Point.Y, Is.EqualTo(here.Y).Within(1));
            });
        }
    }
}
