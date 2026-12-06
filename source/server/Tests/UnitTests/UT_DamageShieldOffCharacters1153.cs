using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.PlayerClass;
using DOL.Logging;
using NUnit.Framework;
using B = DOL.GS.NoLiferBuffBots;
using P = DOL.GS.BotBuffTargetPolicy;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1153 (from #879; waits on the owner's call on #919 / 98A): a damage shield's damage breaks root and snare on the
    /// attacker, so bots put none on a character (a player or a bot, the caster included). Pets still take them, and the
    /// pet focus shield a Cabalist, Enchanter or Spiritmaster farms with is unchanged. Tests only; nothing here is seen in
    /// game.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class UT_DamageShieldOffCharacters1153
    {
        private static readonly IObjectDatabase EmptyDatabase = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();

        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
        }

        private GameServer _previous;

        [OneTimeSetUp]
        public void InitializeLogging() => LoggerManager.InitializeWithExplicitLibrary(null, LogLibrary.None);

        [SetUp]
        public void Setup()
        {
            _previous = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
        }

        [TearDown]
        public void Cleanup() => GameServer.LoadTestDouble(_previous);

        private class ClassBot : GameBot
        {
            private ClassBot() : base((OfflineWorldBotRecord)null) { }
            public ICharacterClass TestClass;
            public override ICharacterClass CharacterClass => TestClass;
        }

        private static GameBot Bot(ICharacterClass characterClass)
        {
            var bot = (ClassBot)RuntimeHelpers.GetUninitializedObject(typeof(ClassBot));
            bot.TestClass = characterClass;
            FieldInfo brains = typeof(GameNPC).GetField("m_brains", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(brains, Is.Not.Null);
            brains.SetValue(bot, new ArrayList());
            return bot;
        }

        private static GamePlayer Player() => (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer));

        private static Spell Shield(string target, bool focus = false, int duration = 600) =>
            new(new DbSpell
            {
                Type = nameof(eSpellType.DamageShield), Target = target, Damage = 5, Value = 5, Duration = duration,
                Name = $"{target} shield", IsFocus = focus,
            }, 20);

        [Test]
        public void ABotPicksNoCharacterForADamageShield_APlayerOrABot()
        {
            GameBot enchanter = Bot(new ClassEnchanter());
            Spell realm = Shield("Realm");
            Assert.Multiple(() =>
            {
                Assert.That(P.KeptOffCharacters(eSpellType.DamageShield), Is.True);
                Assert.That(P.Benefits(enchanter, Player(), realm), Is.False, "a player");
                Assert.That(P.Benefits(enchanter, Bot(new ClassArmsman()), realm), Is.False, "a bot tank");
                Assert.That(P.Benefits(enchanter, enchanter, realm), Is.False, "the caster itself");
            });
        }

        [Test]
        public void PetsStillTakeThem() => Assert.Multiple(() =>
        {
            Assert.That(P.Benefits(eSpellType.DamageShield, P.TargetKind.Pet), Is.True, "a pet can still be shielded");
            Assert.That(P.HeldBack(Shield("Pet")), Is.False, "a pet-target shield is never held back");
            Assert.That(P.HeldBack(Shield("Realm")), Is.False, "a realm shield is filtered per target, so a pet can still take it");
        });

        [Test]
        public void SelfAndGroupShieldsAreHeldBack_TheyAlwaysLandOnCharacters() => Assert.Multiple(() =>
        {
            Assert.That(P.HeldBack(Shield("Self")), Is.True);
            Assert.That(P.HeldBack(Shield("Group")), Is.True);
            Assert.That(P.HeldBack(null), Is.False);
        });

        [Test]
        public void OtherBuffsAreUnchanged()
        {
            GameBot enchanter = Bot(new ClassEnchanter());
            foreach (eSpellType type in new[] { eSpellType.DamageAdd, eSpellType.Bladeturn, eSpellType.SpecArmorFactorBuff, eSpellType.StrengthConstitutionBuff })
            {
                Assert.That(P.KeptOffCharacters(type), Is.False, $"{type}");
                Spell spell = new(new DbSpell { Type = type.ToString(), Target = "Self", Value = 5, Duration = 600, Name = type.ToString() }, 20);
                Assert.That(P.HeldBack(spell), Is.False, $"{type} self");
            }
            Assert.That(P.Benefits(Player(), Shield("Realm")), Is.True,
                "the target-only rule (no caster) is unchanged: real players and Bonedancer pets still use it");
            Assert.That(P.Benefits(enchanter, Player(), new Spell(new DbSpell
            {
                Type = nameof(eSpellType.DamageAdd), Target = "Realm", Value = 5, Duration = 600, Name = "da",
            }, 20)), Is.True, "a damage add still goes to a player");
        }

        [Test]
        public void TheFocusShieldPlaytypeIsUnchanged_APetClassStillFarmsWithIt()
        {
            GameBot cabalist = Bot(new ClassCabalist());
            Spell focus = Shield("Pet", focus: true);
            Assert.Multiple(() =>
            {
                Assert.That(BotPetFocusShieldPolicy.IsPetFocusShield(focus), Is.True);
                Assert.That(AutonomousPetSupport.RequiresManagedPetFocusShield(cabalist, focus), Is.True,
                    "the focus shield keeps its own managed decision (BotBrain.TryStartPetFocusShield)");
                Assert.That(P.HeldBack(focus), Is.False);
                Assert.That(P.Benefits(eSpellType.DamageShield, P.TargetKind.Pet), Is.True);
                Assert.That(BotBrain.IsShortCombatShield(Shield("Pet", duration: 60)), Is.False,
                    "a pet-target timed shield isn't a short combat shield; it goes through the pet upkeep");
            });
        }

        [Test]
        public void NoLiferBuffBotsKeepNoDamageShieldOnTheirMain()
        {
            Assert.That(B.Priority, Does.Not.Contain(eSpellType.DamageShield));
            var known = new List<B.BuffCandidate>
            {
                new(1, "saf", eSpellType.SpecArmorFactorBuff, eSpellTarget.REALM, 10, 40, false),
                new(2, "ds", eSpellType.DamageShield, eSpellTarget.REALM, 0, 40, true),
            };
            Assert.That(B.PlanBuffs(known, true, true, 100).Select(spell => spell.Type),
                Is.EquivalentTo(new[] { eSpellType.SpecArmorFactorBuff }));
        }

        [Test]
        public void SourcePin_TheUpkeepAndTheShortCombatShieldHoldThemBack()
        {
            string source = Source("GameServer/bots/BotBrain.cs");
            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Contain("if (BotBuffTargetPolicy.HeldBack(spell)) break;"), "the buff upkeep");
                Assert.That(source, Does.Contain("!BotBuffTargetPolicy.HeldBack(spell) && CanCastDefensiveSpell(spell)"), "the short combat shield pick");
                Assert.That(source, Does.Contain("!BotBuffTargetPolicy.KeptOffCharacters(shield.SpellType) ? Body : null"), "no self shield when hit");
            });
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
