using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1050: a badly written class id in an item's AllowedClasses is skipped, not thrown. Tests only.</summary>
    [TestFixture]
    public class UT_ItemClassIds1050
    {
        [Test]
        public void AListedClassMayUseIt()
        {
            Assert.That(GamePlayerInventory.AllowsClass("1;2;5", 2, out string invalid), Is.True);
            Assert.That(invalid, Is.Null);
        }

        [Test]
        public void ARangeCounts() => Assert.That(GamePlayerInventory.AllowsClass("5-8", 7, out _), Is.True);

        [Test]
        public void AnUnlistedClassMayNot() => Assert.That(GamePlayerInventory.AllowsClass("1;2", 3, out _), Is.False);

        [Test]
        public void ABadIdIsSkippedAndReported()
        {
            bool allowed = GamePlayerInventory.AllowsClass("1;x2;4", 4, out string invalid);
            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.True, "before #1050 the bad id threw before 4 was read");
                Assert.That(invalid, Is.EqualTo("x2"));
            });
        }

        [Test]
        public void ABadIdAloneAllowsNobody()
        {
            Assert.That(GamePlayerInventory.AllowsClass("abc", 1, out string invalid), Is.False);
            Assert.That(invalid, Is.EqualTo("abc"));
        }
    }
}
