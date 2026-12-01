using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;
using static DOL.GS.BotBuffTargetPolicy;

namespace DOL.UnitTests
{
    /// <summary>
    /// #879 (companion buffing, items 1 and 3): a Runemaster companion keeps its group's pulsing bladeturn up in a fight
    /// (<see cref="CompanionRunemasterBladeturn"/>), never near a boss that eats bladeturns; so does a gamebot in a real
    /// player's group (owner decision 137B); autonomous gamebots outside one keep the
    /// ordinary upkeep. The report's buff rules (endurance first for melee, base dex and con before base str and AF, no
    /// acuity on a tank, a second buffer covering what the first can't hold, pets after characters) are pinned here as
    /// the companion sees them (#571 step 4, #491, #905). Tests only.
    /// </summary>
    [TestFixture]
    public class UT_CompanionRunemasterBladeturn879
    {
        private static Spell Chant(string target = "Group", int pulse = 1, string type = "Bladeturn") =>
            new(new DbSpell { SpellID = 920000, Type = type, Target = target, Pulse = pulse, Frequency = 6, PulsePower = 2, Range = 0, Radius = 1000 }, 34);

        [Test]
        public void TheGroupChantIsTheOnlyManagedSpell() => Assert.Multiple(() =>
        {
            Assert.That(CompanionRunemasterBladeturn.IsGroupBladeturnPulse(Chant()), Is.True);
            Assert.That(CompanionRunemasterBladeturn.IsGroupBladeturnPulse(Chant(pulse: 0)), Is.False, "a one-shot group bubble");
            Assert.That(CompanionRunemasterBladeturn.IsGroupBladeturnPulse(Chant(target: "Self")), Is.False, "the self bladeturn");
            Assert.That(CompanionRunemasterBladeturn.IsGroupBladeturnPulse(Chant(type: "SpeedEnhancement")), Is.False);
            Assert.That(CompanionRunemasterBladeturn.IsGroupBladeturnPulse(null), Is.False);
        });

        /// <summary>The live gate's inputs, as <see cref="CompanionRunemasterBladeturn.Manages(GameBot)"/> combines them:
        /// <see cref="BotWeaponSetPolicy.IsCompanion"/> and <see cref="UsesPlayerGroupRules(bool, bool, int)"/>.</summary>
        private static bool Managed(bool companion, bool playerCompanion, bool playerLedGroup, int groupMembers,
            eCharacterClass characterClass = eCharacterClass.Runemaster) =>
            CompanionRunemasterBladeturn.Manages(companion, UsesPlayerGroupRules(playerCompanion, playerLedGroup, groupMembers),
                characterClass);

        [Test]
        public void CompanionsAreStillManaged() => Assert.Multiple(() =>
        {
            Assert.That(Managed(true, true, false, 2), Is.True, "a /spawn helper or hired companion in its player's group");
            Assert.That(Managed(true, true, true, 8), Is.True, "a companion in a player-led full group");
            Assert.That(Managed(true, false, false, 2), Is.True, "a /bot or /raid companion the player-group rules don't name");
            Assert.That(Managed(true, true, false, 1), Is.True, "a companion alone: managed as before 137B");
            Assert.That(Managed(true, false, false, 0), Is.True, "a companion with no group: managed as before 137B");
            Assert.That(Managed(true, true, true, 2, eCharacterClass.Warden), Is.False, "the Warden's chant has its own selector");
            Assert.That(CompanionRunemasterBladeturn.Manages(null), Is.False);
        });

        /// <summary>#571 owner decision 137B: a gamebot Runemaster in a real player's group keeps the chant up in a fight.</summary>
        [Test]
        public void AGamebotInAPlayersGroupIsManaged() => Assert.Multiple(() =>
        {
            Assert.That(Managed(false, false, true, 2), Is.True, "a gamebot grouped with one real player");
            Assert.That(Managed(false, false, true, 8), Is.True, "a gamebot in a player-led full group");
            Assert.That(Managed(false, false, true, 8, eCharacterClass.Healer), Is.False, "other classes are not");
        });

        [Test]
        public void AGamebotOutsideAPlayersGroupIsUnchanged() => Assert.Multiple(() =>
        {
            Assert.That(Managed(false, false, false, 8), Is.False, "an autonomous party keeps the ordinary upkeep");
            Assert.That(Managed(false, false, false, 0), Is.False, "a lone gamebot keeps the ordinary upkeep");
            Assert.That(Managed(false, false, true, 1), Is.False, "player-group rules need someone else in the group");
        });

        private static bool Start(int choice = CompanionRunemasterBladeturn.Automatic, bool running = false, bool inReach = true,
            bool bossFeeds = false, bool busy = false, bool fighting = true, bool traveling = false, int mana = 400,
            int powerCost = 20, int pulseCost = 2, int maxMana = 1000) =>
            CompanionRunemasterBladeturn.ShouldStart(choice, running, inReach, bossFeeds, busy, fighting, traveling, mana, powerCost,
                pulseCost, maxMana);

        [Test]
        public void TheChantGoesBackUpInAFight() => Assert.Multiple(() =>
        {
            Assert.That(Start(), Is.True, "down in a fight with power: put it back up");
            Assert.That(Start(fighting: false), Is.True, "standing between fights too");
            Assert.That(Start(running: true), Is.False, "never recast a running chant (a recast ends it)");
            Assert.That(Start(inReach: false), Is.False, "nobody to cover");
            Assert.That(Start(busy: true), Is.False);
            Assert.That(Start(fighting: false, traveling: true), Is.False, "a moving group isn't held for it");
            Assert.That(Start(traveling: true), Is.True, "in a fight it goes up while moving");
        });

        [Test]
        public void TheBossGuardHoldsAndEndsIt() => Assert.Multiple(() =>
        {
            Assert.That(Start(bossFeeds: true), Is.False, "Legion eats bladeturns: never started by him");
            Assert.That(CompanionRunemasterBladeturn.ShouldEnd(CompanionRunemasterBladeturn.Automatic, true), Is.True,
                "a running chant ends by him");
            Assert.That(CompanionRunemasterBladeturn.ShouldEnd(CompanionRunemasterBladeturn.Automatic, false), Is.False);
        });

        [Test]
        public void TheRowsChoicesAndPowerReserve() => Assert.Multiple(() =>
        {
            Assert.That(CompanionRunemasterBladeturn.Reserve(CompanionRunemasterBladeturn.Automatic, 2, 1000), Is.EqualTo(200),
                "Automatic keeps a fifth of the pool");
            Assert.That(CompanionRunemasterBladeturn.Reserve(CompanionRunemasterBladeturn.KeepUpWhenGrouped, 2, 1000), Is.EqualTo(6),
                "Keep up spends down to three pulses");
            Assert.That(Start(mana: 219), Is.False);
            Assert.That(Start(mana: 220), Is.True);
            Assert.That(Start(CompanionRunemasterBladeturn.KeepUpWhenGrouped, mana: 26), Is.True);
            Assert.That(Start(CompanionRunemasterBladeturn.Off), Is.False);
            Assert.That(CompanionRunemasterBladeturn.ShouldEnd(CompanionRunemasterBladeturn.Off, false), Is.True, "Off ends it");
            Assert.That(CompanionRunemasterBladeturn.NextCheck(1_000, 0), Is.EqualTo(2_750));
            Assert.That(CompanionRunemasterBladeturn.NextCheck(1_000, 3_000), Is.EqualTo(4_500));
        });

        [Test]
        public void TheGroupBladeturnRowIsAGenericRow()
        {
            var row = CompanionOptions165.Option(CompanionOptions165.KindRunemasterBladeturn);
            Assert.That(row, Is.Not.Null);
            Assert.That(row.Value.Key, Is.EqualTo(CompanionRunemasterBladeturn.OptionKey));
            Assert.That(row.Value.Choices, Is.EqualTo(new[] { "Automatic", "Keep up when grouped", "Off" }));
            Assert.That(CompanionOptions165.KindRunemasterBladeturn, Is.Not.EqualTo(CompanionOptions165.KindSpeech));
            Assert.That(CompanionOptions165.KindRunemasterBladeturn, Is.Not.EqualTo(CompanionOptions165.KindBuffPriority));
        }

        /// <summary>The wiring: the fight path and the upkeep call the rule, and the ordinary upkeep and the instant
        /// defensive path leave a managed chant alone (no double cast that would toggle it off).</summary>
        [Test]
        public void TheBrainWiresTheRule()
        {
            string brain = Source("source/server/GameServer/bots/BotBrain.cs");
            Assert.That(Count(brain, "if (TryMaintainRunemasterBladeturn()) return true;"), Is.EqualTo(2), "in the fight and between fights");
            Assert.That(brain, Does.Contain("if (TryMaintainRunemasterBladeturn()) return true; if (TryNoAttackSpellsBladeturn()) return true;"));
            Assert.That(brain, Does.Contain("if (TryMaintainRunemasterBladeturn()) return true; bool autonomousPetUpkeep"), "between fights");
            Assert.That(Count(brain, "ManagesRunemasterBladeturn && CompanionRunemasterBladeturn.IsGroupBladeturnPulse(spell)"), Is.EqualTo(2));
            string partial = Source("source/server/GameServer/bots/BotBrain.RunemasterBladeturn.cs");
            Assert.That(partial, Does.Contain("EpicEncounterTactics.NoBladeturnHere(bot)"));
            Assert.That(partial, Does.Contain("CompanionRunemasterBladeturn.Manages(BotBody)"));
            string rule = Source("source/server/GameServer/bots/CompanionRunemasterBladeturn.cs");
            Assert.That(rule, Does.Contain("BotWeaponSetPolicy.IsCompanion(bot)"), "every companion stays managed");
            Assert.That(rule, Does.Contain("BotBuffTargetPolicy.UsesPlayerGroupRules(bot)"),
                "137B: a gamebot in a real player's group is managed too");
        }

        // ---- the report's buff rules, as a companion in the player's group sees them

        [Test]
        public void EnduranceFirstThenBaseDexAndConBeforeStrAndAf() => Assert.Multiple(() =>
        {
            Assert.That(PlayerGroupPriority(eSpellType.EnduranceRegenBuff), Is.GreaterThan(PlayerGroupPriority(eSpellType.StrengthConstitutionBuff)));
            Assert.That(PlayerGroupPriority(eSpellType.DexterityBuff), Is.GreaterThan(PlayerGroupPriority(eSpellType.StrengthBuff)));
            Assert.That(PlayerGroupPriority(eSpellType.ConstitutionBuff), Is.GreaterThan(PlayerGroupPriority(eSpellType.StrengthBuff)));
            Assert.That(PlayerGroupPriority(eSpellType.StrengthBuff), Is.GreaterThan(PlayerGroupPriority(eSpellType.BaseArmorFactorBuff)));
            Assert.That(PlayerGroupBenefits(eSpellType.EnduranceRegenBuff, TargetKind.Character, eCharacterClass.Armsman, eClassType.PureTank), Is.True);
            Assert.That(PlayerGroupBenefits(eSpellType.EnduranceRegenBuff, TargetKind.Character, eCharacterClass.Wizard, eClassType.ListCaster), Is.False,
                "endurance goes to those who swing");
        });

        [Test]
        public void NoAcuityOnATank() => Assert.Multiple(() =>
        {
            Assert.That(Benefits(eSpellType.AcuityBuff, TargetKind.Character, eCharacterClass.Armsman, eStat.UNDEFINED, eClassType.PureTank), Is.False);
            Assert.That(Benefits(eSpellType.AcuityBuff, TargetKind.Character, eCharacterClass.Wizard, eStat.INT, eClassType.ListCaster), Is.True);
        });

        [Test]
        public void ASecondBufferCoversWhatTheFirstCantHold() => Assert.Multiple(() =>
        {
            Assert.That(KeeperCovers(canAfford: false, inRange: true, keeperInCombat: false, playerGroupRules: true), Is.False,
                "the healer is out of concentration: this buffer casts the base buff");
            Assert.That(KeeperCovers(true, true, false, true), Is.True);
            Assert.That(LeavesBaseBuff(eSpellType.DexterityBuff, true, [new BotBuffTargetPolicy.Buffer(false, false)]), Is.False);
            Assert.That(LeavesBaseBuff(eSpellType.DexterityBuff, true, [new BotBuffTargetPolicy.Buffer(false, true)]), Is.True);
        });

        [Test]
        public void PetsAfterCharacters() => Assert.Multiple(() =>
        {
            Assert.That(PetMayTake(TargetKind.Pet, eSpellTarget.REALM, playerGroupRules: true, characterStillMissing: true), Is.False);
            Assert.That(PetMayTake(TargetKind.Pet, eSpellTarget.REALM, true, false), Is.True);
        });

        private static int Count(string text, string needle)
        {
            int n = 0;
            for (int i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
                n++;
            return n;
        }

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }
    }
}
