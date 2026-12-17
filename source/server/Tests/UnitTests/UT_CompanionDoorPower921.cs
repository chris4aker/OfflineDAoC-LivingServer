using System.IO;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.GS.Keeps;
using NUnit.Framework;
using static DOL.GS.CompanionSpellOptions165;

namespace DOL.UnitTests
{
    /// <summary>
    /// #921 step 3, owner decision 109A (2026-12-01): a caster or healer companion casts no damage spells on an enemy keep
    /// door while it is below half power, under its "Save power" row. Gamebots, hybrids and other targets are unchanged.
    /// </summary>
    [TestFixture]
    public class UT_CompanionDoorPower921 : FakeGameServerFixture
    {
        private static Spell Make(string type, int damage = 0, string target = "Enemy", int range = 1500, int radius = 0,
            double value = 0) =>
            new(new DbSpell { Type = type, Target = target, Damage = damage, Range = range, Radius = radius, Value = value,
                Duration = 30 }, 1);

        private static readonly Spell Nuke = Make("DirectDamage", 50);
        private static readonly Spell Bolt = Make("Bolt", 60);
        private static readonly Spell AreaNuke = Make("DirectDamage", 40, radius: 350);
        private static readonly Spell Mez = Make("Mesmerize");
        private static readonly Spell Root = Make("SpeedDecrease", value: 99);
        private static readonly Spell Heal = Make("Heal", target: "Realm", value: 100);
        private static readonly Spell StrBuff = Make("StrengthBuff", target: "Realm", value: 20);

        private const int Low = BotCasterPriority.SavePowerBelowPercent - 1;
        private const int Half = BotCasterPriority.SavePowerBelowPercent;

        private static bool Saves(eCharacterClass cls, int choice, int power, Spell spell, bool companion = true,
            bool door = true) => DoorSavesPower(companion, cls, choice, power, door, spell);

        [Test]
        public void ACasterBelowHalfPowerCastsNoDamageOnADoorUnderAutomaticAndStrict() => Assert.Multiple(() =>
        {
            foreach (int choice in new[] { 0, SavePowerStrict })
            {
                Assert.That(Saves(eCharacterClass.Wizard, choice, Low, Nuke), Is.True, $"choice {choice}: nuke waits");
                Assert.That(Saves(eCharacterClass.Wizard, choice, Low, Bolt), Is.True, $"choice {choice}: bolt waits");
                Assert.That(Saves(eCharacterClass.Wizard, choice, Low, AreaNuke), Is.True, $"choice {choice}: area waits");
                Assert.That(Saves(eCharacterClass.Wizard, choice, 5, Nuke), Is.True, $"choice {choice}: nearly dry");
                Assert.That(Saves(eCharacterClass.Wizard, choice, Half, Nuke), Is.False, $"choice {choice}: half power casts");
                Assert.That(Saves(eCharacterClass.Wizard, choice, 100, Nuke), Is.False, $"choice {choice}: full power casts");
            }
        });

        [Test]
        public void TheOldStoredOffKeepsCasting() =>
            Assert.That(Saves(eCharacterClass.Wizard, SavePowerOff, Low, Nuke), Is.False);

        [Test]
        public void CrowdControlHealsAndBuffsAreNoDamageSpells() => Assert.Multiple(() =>
        {
            foreach (Spell kept in new[] { Mez, Root, Heal, StrBuff })
                Assert.That(Saves(eCharacterClass.Cleric, 0, Low, kept), Is.False, kept.SpellType.ToString());
            Assert.That(Saves(eCharacterClass.Wizard, 0, Low, null), Is.False);
        });

        [Test]
        public void CastersAndHealersOnlyNotHybrids() => Assert.Multiple(() =>
        {
            foreach (eCharacterClass cls in new[] { eCharacterClass.Wizard, eCharacterClass.Runemaster,
                         eCharacterClass.Eldritch, eCharacterClass.Mentalist, eCharacterClass.Cleric, eCharacterClass.Druid,
                         eCharacterClass.Healer, eCharacterClass.Shaman, eCharacterClass.Friar })
                Assert.That(Saves(cls, 0, Low, Nuke), Is.True, cls.ToString());
            foreach (eCharacterClass cls in new[] { eCharacterClass.Thane, eCharacterClass.Paladin,
                         eCharacterClass.Champion, eCharacterClass.Armsman })
                Assert.That(Saves(cls, 0, Low, Nuke), Is.False, cls + ": hybrids and fighters unchanged");
        });

        [Test]
        public void GamebotsAndOtherTargetsAreUnchanged() => Assert.Multiple(() =>
        {
            Assert.That(Saves(eCharacterClass.Wizard, 0, Low, Nuke, companion: false), Is.False, "a gamebot casts");
            Assert.That(Saves(eCharacterClass.Wizard, 0, Low, Nuke, door: false), Is.False,
                "a monster under Automatic: as before");
        });

        [Test]
        public void OnlyAnEnemyKeepDoorCounts() => Assert.Multiple(() =>
        {
            // an uninitialised keep door has no keep: realm None
            var door = (GameKeepDoor)RuntimeHelpers.GetUninitializedObject(typeof(GameKeepDoor));
            Assert.That(IsEnemyKeepDoor(door, eRealm.Albion), Is.True, "another realm's door");
            Assert.That(IsEnemyKeepDoor(door, eRealm.None), Is.False, "own realm's door");
            var wall = (GameKeepComponent)RuntimeHelpers.GetUninitializedObject(typeof(GameKeepComponent));
            Assert.That(IsEnemyKeepDoor(wall, eRealm.Albion), Is.False, "a wall is not a door");
            Assert.That(IsEnemyKeepDoor(null, eRealm.Albion), Is.False);
        });

        [Test]
        public void ABotWithNoClassOrNoSpellIsNeverBlocked() => Assert.Multiple(() =>
        {
            var bot = (GameBot)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));
            Assert.That(DoorSavesPower(bot, Nuke), Is.False);
            Assert.That(DoorSavesPower((GameBot)null, Nuke), Is.False);
            Assert.That(Blocks(bot, Nuke), Is.False);
        });

        /// <summary>The pin at the cast check: <see cref="CompanionSpellOptions165.Blocks"/> (read by GameBot.CastSpell and
        /// both BotBrain offensive checks) asks the door rule before its hired-only gate, so /spawn companions are covered.</summary>
        [Test]
        public void TheCastCheckReadsTheDoorRuleBeforeTheHiredGate()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "mode165", "CompanionSpellOptions165.cs")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "source found");
            string src = File.ReadAllText(Path.Combine(dir!, "GameServer", "mode165", "CompanionSpellOptions165.cs"));
            int blocks = src.IndexOf("public static bool Blocks(GameBot bot, Spell spell)", System.StringComparison.Ordinal);
            Assert.That(blocks, Is.GreaterThan(0));
            int door = src.IndexOf("if (DoorSavesPower(bot, spell))", blocks, System.StringComparison.Ordinal);
            int hired = src.IndexOf("if (!bot.IsHiredCompanion)", blocks, System.StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(door, Is.GreaterThan(blocks), "Blocks reads the door rule");
                Assert.That(hired, Is.GreaterThan(door), "before the hired-only gate");
                Assert.That(src, Does.Contain("bot.IsPlayerCompanion &&"), "companions only");
            });
        }
    }
}
