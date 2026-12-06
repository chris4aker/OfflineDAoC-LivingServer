using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1048: a monster's extra swing with an empty left hand uses its main weapon. Tests only.</summary>
    [TestFixture]
    public class UT_NpcExtraSwing1048
    {
        private static readonly DbInventoryItem Main = new() { Name = "main" };
        private static readonly DbInventoryItem Left = new() { Name = "left" };

        [Test]
        public void AnEmptyLeftHandSwingsTheMainWeapon() =>
            Assert.That(WeaponAction.ExtraSwingWeapon(0, Main, null), Is.SameAs(Main), "before #1048: no weapon at all");

        [Test]
        public void ADualWielderSwingsItsLeftWeaponFirst() =>
            Assert.That(WeaponAction.ExtraSwingWeapon(0, Main, Left), Is.SameAs(Left));

        [Test]
        public void SwingsAlternateLeftThenMain()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WeaponAction.ExtraSwingWeapon(1, Main, Left), Is.SameAs(Main));
                Assert.That(WeaponAction.ExtraSwingWeapon(2, Main, Left), Is.SameAs(Left));
                Assert.That(WeaponAction.ExtraSwingWeapon(3, Main, null), Is.SameAs(Main));
            });
        }

        [Test]
        public void ANaturalAttackStaysNatural() => Assert.That(WeaponAction.ExtraSwingWeapon(0, null, null), Is.Null);
    }
}
