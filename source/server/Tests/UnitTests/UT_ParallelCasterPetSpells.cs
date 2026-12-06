using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Text.RegularExpressions;
using DOL.Database;
using DOL.GS;
using DOL.GS.PlayerClass;
using NUnit.Framework;

namespace DOL.UnitTests
{
    [TestFixture, NonParallelizable]
    public class UT_ParallelCasterPetSpells
    {
        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
        }
        private sealed class Bot : GameBot
        {
            private Bot() : base((OfflineWorldBotRecord)null) { }
            public ICharacterClass TestClass;
            public override ICharacterClass CharacterClass => TestClass;
            public override byte Level => 50;
        }
        private static readonly IObjectDatabase EmptyDatabase = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
        private GameServer _previousServer;
        private PetTestLanguageScope _language;
        [SetUp]
        public void Setup()
        {
            _language = new PetTestLanguageScope();
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
        }
        [TearDown]
        public void Teardown()
        {
            GameServer.LoadTestDouble(_previousServer);
            _language.Dispose();
        }

        [TestCase(eCharacterClass.Cabalist, false)]
        [TestCase(eCharacterClass.Cabalist, true)]
        [TestCase(eCharacterClass.Enchanter, false)]
        [TestCase(eCharacterClass.Enchanter, true)]
        [TestCase(eCharacterClass.Spiritmaster, false)]
        [TestCase(eCharacterClass.Spiritmaster, true)]
        [TestCase(eCharacterClass.Bonedancer, false)]
        public void EveryFocusShieldRankStaysUnderItsManagedDecision(eCharacterClass characterClass, bool companion)
        {
            Bot bot = Create(characterClass);
            typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper)).SetValue(bot, companion);
            Spell damage = new(new DbSpell { Type = "DirectDamage", Target = "Enemy", CastTime = 2.5, Damage = 20, Range = 1500 }, 1);
            var known = new List<Spell> { damage };
            // Reject by spell type, not names or today's database IDs.
            for (int rank = 1; rank <= 50; rank++)
            {
                Spell shield = Shield(rank, true);
                known.Add(shield);
                Assert.That(AutonomousPetSupport.RequiresManagedPetFocusShield(bot, shield), Is.True);
                Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(shield, true, bot), Is.False);
                Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(shield, false, bot), Is.False);
                Assert.That(bot.CastSpell(shield, null), Is.False, "Without the managed decision no channel starts");
            }
            bot.Spells = known;
            bot.SortSpells();
            Assert.That(bot.MiscSpells, Is.Null.Or.Empty);
            Assert.That(bot.HarmfulSpells, Does.Contain(damage));
        }

        /// <summary>
        /// #879: the Enchanter's (and Cabalist's and Spiritmaster's) timed damage shields on a groupmate, the group or
        /// themselves are ordinary buffs again: sorted into the bot's buff list, maintainable, and not held back for
        /// the pet focus decision. Before, every damage shield of these classes was blocked.
        /// </summary>
        [TestCase(eCharacterClass.Enchanter, "Realm")]
        [TestCase(eCharacterClass.Enchanter, "Group")]
        [TestCase(eCharacterClass.Enchanter, "Self")]
        [TestCase(eCharacterClass.Cabalist, "Realm")]
        [TestCase(eCharacterClass.Spiritmaster, "Realm")]
        public void TimedPartyAndTargetShieldsAreOrdinaryBuffs(eCharacterClass characterClass, string target)
        {
            Bot bot = Create(characterClass);
            Spell timed = new(new DbSpell
            {
                SpellID = 910000, Type = "DamageShield", Target = target, Duration = 1200, CastTime = 3, Damage = 5, Range = 1000
            }, 40);
            Spell focus = Shield(42, true);
            bot.Spells = [timed, focus];
            bot.SortSpells();
            Assert.That(AutonomousPetSupport.RequiresManagedPetFocusShield(bot, timed), Is.False);
            Assert.That(bot.MiscSpells, Does.Contain(timed), "the timed shield reaches the buff upkeep");
            Assert.That(bot.MiscSpells, Does.Not.Contain(focus), "the focus shield stays with its own decision");
            Assert.That(typeof(DOL.AI.Brain.BotBrain).GetMethod("IsMaintainableClassBuff", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, [timed]), Is.True, "a damage shield is a class buff the upkeep keeps");
        }

        [TestCase(eCharacterClass.Enchanter)]
        [TestCase(eCharacterClass.Cabalist)]
        public void TimedPetShieldIsAFightBuffNotAFocusChannel(eCharacterClass characterClass)
        {
            Bot bot = Create(characterClass);
            Spell timedPet = Shield(10, false);
            Assert.That(AutonomousPetSupport.RequiresManagedPetFocusShield(bot, timedPet), Is.False);
            Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(timedPet, true, bot), Is.True);
            Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(timedPet, false, bot), Is.False,
                "an 8 s shield is refreshed only with a fight on");
        }

        /// <summary>All five bot-side reads use the narrow pet-focus rule; the old class-wide block is gone.</summary>
        [Test]
        public void CallSitesUseTheNarrowRule()
        {
            string brain = Source("source/server/GameServer/bots/BotBrain.cs");
            string bot = Source("source/server/GameServer/bots/GameBot.cs");
            string support = Source("source/server/GameServer/bots/autonomous/AutonomousPetSupport.cs");
            Assert.That(Count(brain, "AutonomousPetSupport.RequiresManagedPetFocusShield(BotBody, spell)"), Is.EqualTo(3));
            Assert.That(Count(bot, "AutonomousPetSupport.RequiresManagedPetFocusShield(this, spell)"), Is.EqualTo(2));
            foreach (string text in new[] { brain, bot, support })
                Assert.That(text, Does.Not.Contain("IsDisabledBotDamageShield"));
            Assert.That(support, Does.Contain(
                "public static bool RequiresManagedPetFocusShield(GameLiving owner, Spell spell) => owner is GameBot && BotPetFocusShieldPolicy.IsPetFocusShield(spell);"));
        }

        [TestCase(eCharacterClass.Cabalist)]
        [TestCase(eCharacterClass.Enchanter)]
        public void OrdinaryPetBuffsStillWork(eCharacterClass characterClass)
        {
            Spell stats = new(new DbSpell { Type = "StrengthBuff", Target = "Pet", Duration = 1200, Value = 10 }, 1);
            Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(stats, false, Create(characterClass)), Is.True);
        }

        [Test]
        public void ActualPlayerHotbarPolicyIsUnchanged()
        {
            GamePlayer player = (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer));
            Assert.That(AutonomousPetSupport.ShouldMaintainRoutinePetBuff(Shield(1, true), true, player), Is.True);
        }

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

        private static Spell Shield(int rank, bool focus) => new(new DbSpell
        {
            SpellID = 900000 + rank, Type = "DamageShield", Target = "Pet", Duration = 8,
            IsFocus = focus, Pulse = focus ? 1 : 0, Damage = 5, CastTime = 2.5
        }, rank);
        private static Bot Create(eCharacterClass characterClass)
        {
            Bot bot = (Bot)RuntimeHelpers.GetUninitializedObject(typeof(Bot));
            bot.TestClass = characterClass switch
            {
                eCharacterClass.Cabalist => new ClassCabalist(),
                eCharacterClass.Enchanter => new ClassEnchanter(),
                eCharacterClass.Spiritmaster => new ClassSpiritmaster(),
                _ => new ClassBonedancer()
            };
            return bot;
        }
    }
}
