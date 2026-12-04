using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1046: followers and player-led bots keep their speed over the ground on a hill. Tests only.</summary>
    [TestFixture]
    public class UT_SlopeSpeedFollowers1046
    {
        private static bool Applies(bool onItsOwn = false, bool companionOrPlayerLed = false, bool attacking = false, bool follows = false) =>
            AutonomousGroundTravelMotion.AppliesTo(onItsOwn, companionOrPlayerLed, attacking, follows);

        [Test]
        public void AGamebotTravellingOnItsOwnAsBefore() => Assert.That(Applies(onItsOwn: true), Is.True);

        [Test]
        public void ACompanionOrPlayerLedBot()
        {
            Assert.That(Applies(companionOrPlayerLed: true), Is.True, "walking to a spot");
            Assert.That(Applies(companionOrPlayerLed: true, follows: true), Is.True, "behind its player");
        }

        [Test]
        public void AGamebotFollowingItsLeader() => Assert.That(Applies(follows: true), Is.True);

        [Test]
        public void NeverWhileAttacking()
        {
            Assert.That(Applies(onItsOwn: true, attacking: true), Is.False);
            Assert.That(Applies(companionOrPlayerLed: true, attacking: true, follows: true), Is.False);
            Assert.That(Applies(attacking: true, follows: true), Is.False);
        }

        [Test]
        public void ABotThatIsNoneOfThese() => Assert.That(Applies(), Is.False);

        [Test]
        public void AHillKeepsTheGroundSpeed()
        {
            // One in one at 191: 191 over the ground, not 135.
            Assert.That(AutonomousGroundTravelMotion.TryCalculate(new System.Numerics.Vector3(300, 0, 300), 191, out var hill), Is.True);
            Assert.That(hill.HorizontalSpeed, Is.EqualTo(191).Within(0.5));
        }
    }
}
