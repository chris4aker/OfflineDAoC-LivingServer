using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.Logging;
using NUnit.Framework;
using R = DOL.GS.PlayerBuffRefusals;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1245 (owner, 2026-12-17): a hired or /bot buffer always casts the highest rank it can afford of each buff, as level 50
    /// helpers do. A hired level 44 Augmentation Shaman cast the lower strength/constitution and dexterity/quickness
    /// as often as the higher: the pick among its ranks was random. Heals, attack spells, list casters, level 50 helpers,
    /// the Epic Special Forces and autonomous gamebots are unchanged; replacing a lower rank that is already running waits
    /// on the owner (issue #1245). Tests only until seen in a PC log.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class UT_CompanionBuffRanks1245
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

        /// <summary>A bot with a class and a concentration budget, no constructor run.</summary>
        private class ShamanBot : GameBot
        {
            private ShamanBot() : base((OfflineWorldBotRecord)null) { }
            public int Budget;
            public override int Concentration => Budget;
        }

        private static ShamanBot Shaman(int concentration)
        {
            var bot = (ShamanBot)RuntimeHelpers.GetUninitializedObject(typeof(ShamanBot));
            bot.Budget = concentration;
            return bot;
        }

        private static GamePlayer Player() => (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer));

        // The Shaman's Augmentation buffs: a rank is a level, a value and a concentration cost; every rank of a buff
        // shares one spell group, as the catalog's ranks do.
        private static Spell Buff(int id, eSpellType type, int level, int value, int concentration, int group) =>
            new(new DbSpell
            {
                SpellID = id, Name = $"{type} {level}", Type = type.ToString(), Target = "Group", Value = value, Concentration = concentration,
                SpellGroup = group, Duration = 600, CastTime = 3, Range = 1500,
            }, level);

        private const int StrConGroup = 701, DexQuiGroup = 702;
        private static readonly Spell StrConLow = Buff(9101, eSpellType.StrengthConstitutionBuff, 28, 40, 10, StrConGroup);
        private static readonly Spell StrConHigh = Buff(9102, eSpellType.StrengthConstitutionBuff, 38, 52, 20, StrConGroup);
        private static readonly Spell DexQuiLow = Buff(9111, eSpellType.DexterityQuicknessBuff, 27, 40, 10, DexQuiGroup);
        private static readonly Spell DexQuiHigh = Buff(9112, eSpellType.DexterityQuicknessBuff, 37, 52, 20, DexQuiGroup);

        private static readonly Spell[] Book = { StrConLow, StrConHigh, DexQuiLow, DexQuiHigh };

        private static Func<int, Spell> NoPayload => static _ => null;

        /// <summary>What BotBrain.CheckDefensiveSpells builds before it picks: the buffs that pass CanCastDefensiveSpell, here
        /// by the real concentration check, then the rule.</summary>
        private static List<Spell> Candidates(GameBot bot, IEnumerable<Spell> book, bool rule = true)
        {
            List<Spell> candidates = book.Where(bot.CanAffordConcentration).ToList();
            if (rule)
                BotBuffRankPolicy.KeepHighestRanks(candidates, static spell => spell, NoPayload);
            return candidates;
        }

        [Test]
        public void TheHigherRankOfEachBuffWhenItIsAffordable()
        {
            Assert.Multiple(() =>
            {
                List<Spell> candidates = Candidates(Shaman(100), Book);
                Assert.That(candidates, Is.EquivalentTo(new[] { StrConHigh, DexQuiHigh }),
                    "strength/constitution and dexterity/quickness: the higher rank of each, no lower one");
                Assert.That(Candidates(Shaman(100), Book.Reverse()), Is.EquivalentTo(new[] { StrConHigh, DexQuiHigh }), "the order of the book is no matter");
            });
        }

        [Test]
        public void TheLowerRankOnlyWhenTheHigherDoesNotFit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Candidates(Shaman(19), Book), Is.EquivalentTo(new[] { StrConLow, DexQuiLow }),
                    "20 each for the higher rank, 19 left: the lower ranks (10 each) fit");
                Assert.That(Candidates(Shaman(20), Book), Is.EquivalentTo(new[] { StrConHigh, DexQuiHigh }),
                    "exactly 20 left: the higher rank fits");
                Assert.That(Candidates(Shaman(9), Book), Is.Empty, "nothing fits");
            });
        }

        // Regression pin, not a test of the change: it repeats the case above over many picks. The real pick is exercised
        // in UT_BotSpellPower (#1245 region).
        [Test]
        public void NeverTheLowerRankFirstWhenTheHigherIsAffordable_RunTheOldRandomPickManyTimes()
        {
            // main picked spellsToCast[Util.Random(count - 1)] from every rank: about half the picks were the lower rank.
            var random = new Random(1245);
            List<Spell> before = Candidates(Shaman(100), Book, rule: false);
            Assert.That(before.Count(spell => spell.Level < 30), Is.EqualTo(2), "without the rule the lower ranks are candidates");
            List<Spell> candidates = Candidates(Shaman(100), Book);
            int lower = 0, higher = 0;
            for (int i = 0; i < 1000; i++)
            {
                Spell pick = candidates[random.Next(candidates.Count)];
                if (pick == StrConLow || pick == DexQuiLow) lower++; else higher++;
            }
            Assert.That(lower, Is.EqualTo(0));
            Assert.That(higher, Is.EqualTo(1000));
        }

        [Test]
        public void ThePickBetweenDifferentBuffsIsStillOpen()
        {
            // The rule collapses ranks of one buff only: both buff types stay candidates, as on main.
            Assert.That(Candidates(Shaman(100), Book).Select(spell => spell.SpellType).Distinct().Count(), Is.EqualTo(2));
        }

        [Test]
        public void BaseLineAndSpecLineBuffsAreDifferentBuffs_TheChoiceOf491IsNotTouched()
        {
            // Base strength (a level 40 Hunter-type line), constitution and dexterity against the spec combined buffs:
            // a lower-level combined buff never loses to a higher base buff, and the other way round.
            Spell strBase = Buff(9201, eSpellType.StrengthBuff, 40, 70, 20, 711);
            Spell conBase = Buff(9202, eSpellType.ConstitutionBuff, 40, 70, 20, 712);
            Spell dexBase = Buff(9203, eSpellType.DexterityBuff, 40, 70, 20, 713);
            Spell[] all = { strBase, conBase, dexBase, StrConLow, DexQuiLow };
            Assert.That(Candidates(Shaman(500), all), Is.EquivalentTo(all), "five different buffs, five candidates");
            Assert.That(TemporaryCompanionBalance.SameRank(strBase, StrConHigh, NoPayload), Is.False);
            Assert.That(TemporaryCompanionBalance.SameRank(dexBase, DexQuiHigh, NoPayload), Is.False);
            Assert.That(TemporaryCompanionBalance.SameRank(StrConLow, StrConHigh, NoPayload), Is.True);
            Assert.That(TemporaryCompanionBalance.SameRank(StrConLow, DexQuiHigh, NoPayload), Is.False);
        }

        // Regression pin: tests BotBuffTargetPolicy.Benefits, which this change does not touch; it proves a refused type is
        // never a candidate at any rank, so the rank rule has nothing to keep.
        [Test]
        public void ARefusedBuffTypeIsCastAtNoRank()
        {
            GamePlayer player = Player();
            Assert.That(R.Refuse(player, [eSpellType.StrengthConstitutionBuff], "test"), Is.EqualTo(new[] { eSpellType.StrengthConstitutionBuff }));
            Assert.Multiple(() =>
            {
                Assert.That(BotBuffTargetPolicy.Benefits(player, StrConLow), Is.False, "the lower rank");
                Assert.That(BotBuffTargetPolicy.Benefits(player, StrConHigh), Is.False, "the higher rank");
                // A candidate needs a target (FindTargetForDefensiveSpell goes through Benefits): no target, no candidate.
                List<Spell> candidates = Candidates(Shaman(100), Book.Where(spell => BotBuffTargetPolicy.Benefits(player, spell)));
                Assert.That(candidates, Is.EquivalentTo(new[] { DexQuiHigh }), "dexterity/quickness still goes, str/con at no rank");
            });
        }

        [Test]
        public void TheSpellTypeAloneKeepsTwoBuffsApart()
        {
            // Same target, same spell group, same flags: only the spell type differs (a base buff and a spec buff that
            // reuse one group number). The higher level of the two must not remove the other.
            Spell baseStrength = Buff(9301, eSpellType.StrengthBuff, 40, 70, 20, 750);
            Spell specStrCon = Buff(9302, eSpellType.StrengthConstitutionBuff, 30, 40, 10, 750);
            Assert.That(TemporaryCompanionBalance.SameRank(baseStrength, specStrCon, NoPayload), Is.False);
            Assert.That(Candidates(Shaman(100), new[] { baseStrength, specStrCon }), Is.EquivalentTo(new[] { baseStrength, specStrCon }));
        }

        [Test]
        public void ThreeRanksLeaveOnlyTheHighest()
        {
            Spell mid = Buff(9103, eSpellType.StrengthConstitutionBuff, 33, 46, 15, StrConGroup);
            foreach (Spell[] order in new[] { new[] { StrConLow, mid, StrConHigh }, new[] { StrConHigh, mid, StrConLow }, new[] { mid, StrConHigh, StrConLow } })
                Assert.That(Candidates(Shaman(100), order), Is.EqualTo(new[] { StrConHigh }));
            Assert.That(Candidates(Shaman(16), new[] { StrConLow, mid, StrConHigh }), Is.EqualTo(new[] { mid }), "the top does not fit: the next one does");
        }

        [Test]
        public void TwoRanksOfEqualLevelKeepTheHigherId()
        {
            Spell a = Buff(9401, eSpellType.StrengthConstitutionBuff, 38, 52, 20, StrConGroup);
            Spell b = Buff(9402, eSpellType.StrengthConstitutionBuff, 38, 52, 20, StrConGroup);
            Assert.That(Candidates(Shaman(100), new[] { a, b }), Is.EqualTo(new[] { b }));
            Assert.That(Candidates(Shaman(100), new[] { b, a }), Is.EqualTo(new[] { b }));
        }

        [Test]
        public void AnEmptyOrOneItemListIsLeftAlone()
        {
            Assert.That(Candidates(Shaman(100), Array.Empty<Spell>()), Is.Empty);
            Assert.That(Candidates(Shaman(100), new[] { StrConLow }), Is.EqualTo(new[] { StrConLow }));
        }

        [Test]
        public void OnlyHiredAndBotCommandCompanionsFollowTheRule() => Assert.Multiple(() =>
        {
            Assert.That(BotBuffRankPolicy.Applies(autonomousWorldBot: true, temporaryGroupHelper: false, hiredCompanion: true), Is.True, "a hired companion");
            Assert.That(BotBuffRankPolicy.Applies(autonomousWorldBot: false, temporaryGroupHelper: false, hiredCompanion: false), Is.True, "a /bot companion");
            Assert.That(BotBuffRankPolicy.Applies(autonomousWorldBot: true, temporaryGroupHelper: false, hiredCompanion: false), Is.False,
                "an autonomous gamebot, in a group or not (the Epic Special Forces and the No Lifer buffbots too)");
            Assert.That(BotBuffRankPolicy.Applies(autonomousWorldBot: false, temporaryGroupHelper: true, hiredCompanion: false), Is.False,
                "a /spawn helper: level 50 already picks the highest; below 50 is asked on the issue");
        });

        // Regression pin: tests code this change does not touch (IsEndgame, HighestRanks); the real pick for a level 50 helper is
        // in UT_BotSpellPower.
        [Test]
        public void EndgameHelpersAndSpecialForcesStillPickTheHighestByLevel() => Assert.Multiple(() =>
        {
            Assert.That(TemporaryCompanionBalance.IsEndgame(temporary: true, level: 50), Is.True);
            Assert.That(TemporaryCompanionBalance.IsEndgame(temporary: true, level: 44), Is.False);
            // HighestRanks keeps the higher of two ranks, with the same key the new rule uses.
            Assert.That(TemporaryCompanionBalance.HighestRanks(Book, 50, NoPayload), Is.EquivalentTo(new[] { StrConHigh, DexQuiHigh }));
        });

        #region Where the rule sits in the source

        private static string Source(string file)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "BotBrain.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            return File.ReadAllText(Path.Combine(dir, "GameServer", "bots", file)).Replace("\r\n", "\n");
        }

        private static string PickMethod()
        {
            string source = Source("BotBrain.cs");
            int start = source.IndexOf("bool CheckDefensiveSpells(List<Spell> spells)", StringComparison.Ordinal);
            int end = source.IndexOf("protected virtual GameLiving FindTargetForDefensiveSpell", start, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            Assert.That(end, Is.GreaterThan(start));
            return source[start..end];
        }

        [Test]
        public void ThePickAppliesTheRuleOnlyToCompanionsAndBeforeItPicks()
        {
            string pick = PickMethod();
            int rule = pick.IndexOf("if (BotBody.CastsHighestBuffRank)\n                BotBuffRankPolicy.KeepHighestRanks(spellsToCast,", StringComparison.Ordinal);
            int priority = pick.IndexOf("int topPriority", StringComparison.Ordinal);
            int choice = pick.IndexOf("BotBody.IsEndgameCompanion", StringComparison.Ordinal);
            Assert.That(rule, Is.GreaterThan(0), "the rule runs for companions only");
            Assert.That(rule, Is.LessThan(choice), "before the pick");
            Assert.That(rule, Is.GreaterThan(pick.IndexOf("if (spellsToCast.Count == 0)", StringComparison.Ordinal)), "after the candidates are built");
            Assert.That(priority, Is.GreaterThan(rule));
            Assert.That(pick, Does.Contain("? spellsToCast.OrderByDescending(entry => entry.Item1.Level).ThenByDescending(entry => entry.Item1.ID).First()\n" +
                "                : spellsToCast[Util.Random(spellsToCast.Count - 1)];"), "the endgame branch and the random pick of every other bot, as on main");
            Assert.That(pick.Split("KeepHighestRanks").Length, Is.EqualTo(2), "one use");
        }

        // Regression pin on a line of main (the candidate filter); the behaviour is in UT_BotSpellPower.
        [Test]
        public void ACandidateStillHasToFitItsConcentrationAndHavePower()
        {
            string pick = PickMethod();
            Assert.That(pick, Does.Contain("spell.Level > Body.Level || Body.Mana < BotBody.PowerCost(spell) ||\n" +
                "                    !BotBody.CanAffordConcentration(spell) ||"), "an unaffordable higher rank is no candidate");
        }

        [Test]
        public void TheFlagIsTheOneRuleAndNothingElseChanges()
        {
            string game = Source("GameBot.cs");
            Assert.That(game, Does.Contain("public bool CastsHighestBuffRank => BotBuffRankPolicy.Applies(IsAutonomousWorldBot, IsTemporaryGroupHelper, IsHiredCompanion);"));
            int hybrid = game.IndexOf("private void SetHybridSpells()", StringComparison.Ordinal);
            string hybridBody = game[hybrid..game.IndexOf("public List<Spell> GetHighestLevelSpells", hybrid, StringComparison.Ordinal)];
            Assert.That(hybridBody, Does.Not.Contain("HighestRanks").And.Not.Contain("CastsHighestBuffRank"), "the spell list keeps every rank: heals and attacks keep theirs");
            string brain = Source("BotBrain.cs");
            Assert.That(brain.Split("CastsHighestBuffRank").Length, Is.EqualTo(2), "one use, in the buff pick");
        }

        #endregion
    }
}
