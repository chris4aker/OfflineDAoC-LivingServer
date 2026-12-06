using DOL.GS.Spells;
using NUnit.Framework;
using Point = DOL.GS.Spells.SummonAnimistPet.SummonPoint;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1049: a player's ground target is kept as sent (in the air too); only an Animist pet's summon point is moved onto
    /// the ground. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_AnimistSummonPoint1049
    {
        private static Point Rule(bool player = true, float snap = 32, bool zone = true, bool pathfinding = true, bool underwater = false) =>
            SummonAnimistPet.SummonPointRule(player, snap, zone, pathfinding, underwater);

        [Test]
        public void APlayersPetIsSnappedOntoTheGround() => Assert.That(Rule(), Is.EqualTo(Point.Snap));

        [Test]
        public void ABotAnimistSummonsWhereItAimedAsBefore() => Assert.That(Rule(player: false), Is.EqualTo(Point.AsSet));

        [Test]
        public void SnapOffSummonsAsSet() => Assert.That(Rule(snap: 0), Is.EqualTo(Point.AsSet));

        [Test]
        public void NoZoneNoSummon() => Assert.That(Rule(zone: false), Is.EqualTo(Point.Nowhere));

        [Test]
        public void NoNavmeshOrUnderWaterSummonsAsSet()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rule(pathfinding: false), Is.EqualTo(Point.AsSet));
                Assert.That(Rule(underwater: true), Is.EqualTo(Point.AsSet));
            });
        }
    }
}
