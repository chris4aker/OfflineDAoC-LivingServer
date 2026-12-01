using NUnit.Framework;
using W = DOL.GS.BotWeaponSetPolicy;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #879 item 2: a tank specced for weapon and shield took the two-hander, because the trained-set rule compared only
    /// the two weapon lines. A shield in the left hand trained to half the bot's level now counts. Every melee bot type
    /// (gamebots, /spawn, /bot and hired companions; a hired companion's readied set still comes first). Tests only until
    /// seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_WeaponSetShields879
    {
        private static bool? Set(int twoHand, int oneHand, int shields, int level = 50, bool shield = true, bool dualWield = false) =>
            W.TrainedSet(twoHand, oneHand, dualWield, shield, shields, level);

        [Test]
        public void ASwordAndShieldSpecTakesTheShield() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 50, 42), Is.False, "Midgard Warrior: Sword 50 for both sets, Shields 42");
            Assert.That(Set(50, 50, 50), Is.False, "Midgard Warrior: Sword 50, Shields 50 (the build's Is2H no longer decides)");
            Assert.That(Set(44, 39, 50), Is.False, "Armsman respecced: Polearm 44, Slash 39, Shields 50");
            Assert.That(Set(39, 50, 42), Is.False, "Armsman one-hand hybrid: Slash 50, Polearm 39, Shields 42");
            Assert.That(Set(0, 50, 50), Is.False, "Armsman sword and board");
        });

        [Test]
        public void ATwoHandSpecKeepsTheTwoHander() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 39, 42), Is.True, "Armsman two-hand hybrid: Polearm 50, Slash 39, Shields 42");
            Assert.That(Set(44, 39, 42), Is.True, "Hero: Large Weapons 44, Blades 39, Shields 42");
            Assert.That(Set(50, 50, 1), Is.Null, "Midgard two-hand Warrior (Parry, no Shields): the build decides, as before");
            Assert.That(Set(50, 34, 20), Is.True, "Shields 20 at level 50 is not a shield spec: the weapon lines decide");
        });

        [Test]
        public void WithoutAShieldTheWeaponLinesDecideAsBefore() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 39, 50, shield: false), Is.True);
            Assert.That(Set(39, 50, 50, shield: false), Is.False);
            Assert.That(Set(50, 50, 50, shield: false), Is.Null);
            Assert.That(Set(50, 30, 50, shield: false, dualWield: true), Is.Null, "a dual-wield set: no opinion");
        });

        [Test]
        public void TheShieldCountsFromHalfTheLevel() => Assert.Multiple(() =>
        {
            Assert.That(Set(20, 20, 10, level: 20), Is.False, "Shields 10 at level 20");
            Assert.That(Set(20, 20, 9, level: 20), Is.Null, "Shields 9 at level 20: not yet");
        });

        [Test]
        public void ThePlayersReadiedSetStillComesFirst() =>
            Assert.That(W.Choose(eActiveWeaponSlot.TwoHanded, false, Set(44, 39, 50), false), Is.True);
    }
}
