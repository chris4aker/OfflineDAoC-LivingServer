using DOL.GS;
using NUnit.Framework;
using static DOL.GS.BotBuffTargetPolicy;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1051: a Theurgist companion keeps its group's pulsing bladeturn up (Earth line; Camelot Herald class library), with
    /// a power floor of a third, ends it at a fifth, and leaves it to a groupmate who already pulses one. Gamebots and
    /// Runemasters are unchanged. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_TheurgistBladeturn1051
    {
        private const int Automatic = CompanionRunemasterBladeturn.Automatic;

        [Test]
        public void TheurgistCompanionsAreManagedGamebotsAreNot() => Assert.Multiple(() =>
        {
            Assert.That(CompanionRunemasterBladeturn.Manages(true, false, eCharacterClass.Theurgist), Is.True, "a companion");
            Assert.That(CompanionRunemasterBladeturn.Manages(true, true, eCharacterClass.Theurgist), Is.True);
            Assert.That(CompanionRunemasterBladeturn.Manages(false, true, eCharacterClass.Theurgist), Is.False,
                "a gamebot Theurgist in a player's group keeps the ordinary upkeep");
            Assert.That(CompanionRunemasterBladeturn.Manages(false, false, eCharacterClass.Theurgist), Is.False);
            Assert.That(CompanionRunemasterBladeturn.Manages(false, true, eCharacterClass.Runemaster), Is.True, "Runemasters as before");
            Assert.That(CompanionRunemasterBladeturn.Manages(true, false, eCharacterClass.Wizard), Is.False);
        });

        [Test]
        public void ATheurgistKeepsAThirdOfItsPower()
        {
            // 1000 power, a 30 power cast and a 10 power pulse: a Runemaster on Automatic needs 30 + 200, a Theurgist 30 + 330.
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRunemasterBladeturn.Reserve(Automatic, 10, 1000, theurgist: true), Is.EqualTo(330));
                Assert.That(CompanionRunemasterBladeturn.Reserve(Automatic, 10, 1000, theurgist: false), Is.EqualTo(200));
                Assert.That(Start(mana: 360), Is.True);
                Assert.That(Start(mana: 359), Is.False, "under a third left after the cast");
                Assert.That(Start(mana: 359, theurgist: false), Is.True, "a Runemaster keeps its fifth");
            });
        }

        [Test]
        public void ATheurgistLeavesTheChantToAGroupmateWhoPulsesOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Start(mana: 1000, groupmatePulses: true), Is.False);
                Assert.That(Start(mana: 1000, theurgist: false, groupmatePulses: true), Is.True, "Runemasters as before");
            });
        }

        [Test]
        public void ATheurgistEndsTheChantWhenItsPowerRunsLow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRunemasterBladeturn.EndsForPower(true, 200, 10, 1000), Is.True, "a fifth left");
                Assert.That(CompanionRunemasterBladeturn.EndsForPower(true, 201, 10, 1000), Is.False);
                Assert.That(CompanionRunemasterBladeturn.EndsForPower(true, 40, 40, 100), Is.True, "one pulse left");
                Assert.That(CompanionRunemasterBladeturn.EndsForPower(false, 0, 10, 1000), Is.False, "a Runemaster keeps its chant");
            });
        }

        [Test]
        public void HasteAndDamageAddGoOnlyToWeaponUsers() => Assert.Multiple(() =>
        {
            // The Theurgist's Air combat speed buff and Earth damage adds, under the player-group buff rules.
            Assert.That(PlayerGroupBenefits(eSpellType.CombatSpeedBuff, TargetKind.Character, eCharacterClass.Armsman, eClassType.PureTank), Is.True);
            Assert.That(PlayerGroupBenefits(eSpellType.DamageAdd, TargetKind.Character, eCharacterClass.Mercenary, eClassType.PureTank), Is.True);
            Assert.That(PlayerGroupBenefits(eSpellType.CombatSpeedBuff, TargetKind.Character, eCharacterClass.Wizard, eClassType.ListCaster), Is.False);
            Assert.That(PlayerGroupBenefits(eSpellType.DamageAdd, TargetKind.Character, eCharacterClass.Cleric, eClassType.Hybrid), Is.False);
        });

        private static bool Start(int mana, bool theurgist = true, bool groupmatePulses = false) =>
            CompanionRunemasterBladeturn.ShouldStart(Automatic, running: false, groupmateInReach: true, bossFeeds: false, busy: false,
                fighting: true, traveling: false, mana, powerCost: 30, pulseCost: 10, maxMana: 1000, theurgist, groupmatePulses);
    }
}
