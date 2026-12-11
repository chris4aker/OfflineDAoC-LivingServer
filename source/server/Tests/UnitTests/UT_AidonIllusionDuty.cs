using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Aidon = DOL.AI.Brain.AidonTheArchwizardBrain;
using T = DOL.GS.EpicEncounterTactics;

namespace DOL.UnitTests
{
    /// <summary>
    /// #852: one raid party on duty for each of Aidon the Archwizard's illusions, and the script's own rule for calling them
    /// (a new one only when none lives). Pure rules only; no world tick, combat or spell runs. Tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_AidonIllusionDuty
    {
        private static T.DutyIllusion Ill(int id, float x = 0, float y = 0) => new(id, new Vector3(x, y, 0));
        private static T.DutyParty Party(int id, int alive = 8, bool control = false, float x = 0, float y = 0) =>
            new(id, new Vector3(x, y, 0), alive, control);

        [Test]
        public void EveryLiveIllusionGetsExactlyOnePartyAndNoPartyTwoWhileAnotherIsFree()
        {
            var illusions = new[] { Ill(1, 0, 0), Ill(2, 1000, 0), Ill(3, 0, 1000), Ill(4, 1000, 1000) };
            var parties = Enumerable.Range(10, 6).Select(i => Party(i, x: (i - 10) * 300)).ToArray();
            Dictionary<int, int> map = T.AssignIllusionDuty(illusions, parties);
            Assert.That(map.Keys, Is.EquivalentTo(new[] { 1, 2, 3, 4 }), "each live illusion has a party");
            Assert.That(map.Values.Distinct().Count(), Is.EqualTo(4), "no party holds two while others are free");
        }

        [Test]
        public void FewerPartiesThanIllusionsShareThemEvenly()
        {
            var illusions = new[] { Ill(1), Ill(2), Ill(3), Ill(4) };
            Dictionary<int, int> map = T.AssignIllusionDuty(illusions, [Party(10), Party(11)]);
            Assert.That(map.Count, Is.EqualTo(4));
            Assert.That(map.Values.GroupBy(v => v).Select(g => g.Count()), Is.All.EqualTo(2));
        }

        [Test]
        public void TheAssignmentStaysWhileItHoldsAndIsPickedAgainWhenAPartyWipesOrAnIllusionDies()
        {
            var illusions = new[] { Ill(1, 0, 0), Ill(2, 1000, 0), Ill(3, 0, 1000) };
            var parties = new[] { Party(10, x: 0), Party(11, x: 1000), Party(12, y: 1000), Party(13, x: 500) };
            Dictionary<int, int> first = T.AssignIllusionDuty(illusions, parties);
            // Nobody moves: the same answer, even when a closer party would now be free of its own illusion.
            Assert.That(T.AssignIllusionDuty(illusions, parties.Reverse().ToArray(), first), Is.EqualTo(first));
            // The party on illusion 2 is wiped: illusion 2 gets another party, the others keep theirs.
            int wiped = first[2];
            var after = parties.Select(p => p.Id == wiped ? p with { Alive = 0 } : p).ToArray();
            Dictionary<int, int> second = T.AssignIllusionDuty(illusions, after, first);
            Assert.That(second[2], Is.Not.EqualTo(wiped));
            Assert.That(second[1], Is.EqualTo(first[1]));
            Assert.That(second[3], Is.EqualTo(first[3]));
            Assert.That(second.Values.Distinct().Count(), Is.EqualTo(3));
            // Illusion 1 dies: its party is free again and nobody else changes.
            Dictionary<int, int> third = T.AssignIllusionDuty(illusions.Where(i => i.Id != 1).ToArray(), after, second);
            Assert.That(third.Keys, Is.EquivalentTo(new[] { 2, 3 }));
            Assert.That(third[2], Is.EqualTo(second[2]));
            Assert.That(third[3], Is.EqualTo(second[3]));
        }

        [Test]
        public void ANewIllusionTakesAFreePartyThatCanHoldItBeforeANearerOneThatCannot()
        {
            var illusions = new[] { Ill(1, 0, 0) };
            var parties = new[] { Party(10, control: false, x: 10), Party(11, control: true, x: 5_000) };
            Assert.That(T.AssignIllusionDuty(illusions, parties)[1], Is.EqualTo(11), "the party with a stun or mesmerize");
            Assert.That(T.AssignIllusionDuty(illusions, [Party(10, x: 10), Party(11, x: 5_000)])[1], Is.EqualTo(10), "else the nearest");
        }

        [Test]
        public void NoPartyAliveOrNoDutyAllowedMeansNoAssignment()
        {
            var illusions = new[] { Ill(1) };
            Assert.That(T.AssignIllusionDuty(illusions, [Party(10, alive: 0)]), Is.Empty);
            Assert.That(T.AssignIllusionDuty(illusions, [Party(10)], null, 0), Is.Empty);
        }

        [Test]
        public void AThirdOfTheRaidAlwaysBurnsAidon()
        {
            Assert.That(T.MaxDutyParties(0), Is.Zero);
            Assert.That(T.MaxDutyParties(1), Is.Zero, "a lone party fights him");
            Assert.That(T.MaxDutyParties(2), Is.EqualTo(1));
            Assert.That(T.MaxDutyParties(3), Is.EqualTo(2));
            Assert.That(T.MaxDutyParties(11), Is.EqualTo(7));
            var illusions = new[] { Ill(1), Ill(2), Ill(3), Ill(4) };
            var parties = Enumerable.Range(10, 3).Select(i => Party(i)).ToArray();
            Assert.That(T.AssignIllusionDuty(illusions, parties, null, T.MaxDutyParties(3)).Values.Distinct().Count(), Is.EqualTo(2));
        }

        [Test]
        public void TheLastIllusionIsKeptOnlyWhileItsPartyCanMesmerizeItAndItIsNotRefused()
        {
            Assert.That(T.KeepLastIllusion(1, true), Is.True);
            Assert.That(T.KeepLastIllusion(1, false), Is.False, "a stun alone wears into immunity: it dies like the others");
            Assert.That(T.KeepLastIllusion(1, true, mezRefused: true), Is.False, "immune to the mesmerize: killed");
            Assert.That(T.KeepLastIllusion(2, true), Is.False, "three are killed first");
            Assert.That(T.KeepLastIllusion(4, true), Is.False);
        }

        [Test]
        public void AStunIsUsedWhileTheIllusionIsHitAndOnlyAMesmerizeWhileItIsKept()
        {
            Assert.That(T.IllusionHoldRank(1, hit: true), Is.EqualTo(0));
            Assert.That(T.IllusionHoldRank(0, hit: true), Is.EqualTo(-1), "a mesmerize breaks on the first blow");
            Assert.That(T.IllusionHoldRank(0, hit: false), Is.EqualTo(0));
            Assert.That(T.IllusionHoldRank(1, hit: false), Is.EqualTo(-1), "a stun wears off into immunity");
            Assert.That(T.IllusionHoldRank(2, hit: true), Is.EqualTo(-1), "a root does not stop its area hit");
            Assert.That(T.IllusionHoldRank(2, hit: false), Is.EqualTo(-1));
        }

        [Test]
        public void ARefusedHoldIsNeverCastAndTheOtherKindDoesNotCount()
        {
            Assert.That(T.IllusionHoldUsable(hit: true, stunRefused: true, mezRefused: false), Is.False, "stun immune: fight on");
            Assert.That(T.IllusionHoldUsable(hit: true, stunRefused: false, mezRefused: true), Is.True);
            Assert.That(T.IllusionHoldUsable(hit: false, stunRefused: false, mezRefused: true), Is.False);
            Assert.That(T.IllusionHoldUsable(hit: false, stunRefused: true, mezRefused: false), Is.True);
        }

        [Test]
        public void TanksAndOtherPartiesBurnAidonAndADutyPartyTakesItsIllusionUnlessItIsKept()
        {
            Assert.That(T.IllusionDutyChoice(isTank: false, hasIllusion: true, kept: false, aidonOutsideHome: false), Is.EqualTo("Illusion"));
            Assert.That(T.IllusionDutyChoice(isTank: true, hasIllusion: true, kept: false, aidonOutsideHome: false), Is.EqualTo("Boss"), "tanks taunt him");
            Assert.That(T.IllusionDutyChoice(isTank: false, hasIllusion: false, kept: false, aidonOutsideHome: false), Is.EqualTo("Boss"));
            Assert.That(T.IllusionDutyChoice(isTank: false, hasIllusion: true, kept: true, aidonOutsideHome: false), Is.EqualTo("Boss"), "the kept one is left alone");
            Assert.That(T.IllusionDutyChoice(isTank: false, hasIllusion: false, kept: false, aidonOutsideHome: true), Is.EqualTo("Home"), "fight at home first");
            Assert.That(T.IllusionDutyChoice(isTank: false, hasIllusion: true, kept: false, aidonOutsideHome: true), Is.EqualTo("Illusion"), "an illusion stands still");
        }

        [Test]
        public void OneMemberHoldsAndTheBestHoldWinsThenTheLowestId()
        {
            Assert.That(T.ChooseIllusionHolder([(7, 1), (3, 0), (5, 0), (2, -1)]), Is.EqualTo(3));
            Assert.That(T.ChooseIllusionHolder([(7, -1), (2, -1)]), Is.EqualTo(-1));
            Assert.That(T.ChooseIllusionHolder([]), Is.EqualTo(-1));
        }

        [Test]
        public void AnIllusionIsCalledOnlyWhileNoneOfItsKindLivesAndTheNextOnlyWhenAllAreDead()
        {
            Assert.That(Aidon.MayCallIllusion(0), Is.True);
            Assert.That(Aidon.MayCallIllusion(1), Is.False);
            Assert.That(Aidon.MayCallIllusion(-1), Is.True, "a counter below zero never blocked a living one: the count is read from the world");
            Assert.That(Aidon.MayCallNextIllusion(true, 0), Is.True);
            Assert.That(Aidon.MayCallNextIllusion(true, 1), Is.False, "never while one lives");
            Assert.That(Aidon.MayCallNextIllusion(true, 4), Is.False);
            Assert.That(Aidon.MayCallNextIllusion(false, 0), Is.False, "he is not fighting");
        }

        [Test]
        public void AggroBlipsNeverPileUpIllusionsUnderTheWorldCountRule()
        {
            // The script's bookkeeping, replayed. Old rule: static counters, zeroed by every blip of his aggro list, decide.
            // New rule: the living illusions decide. 12 blips, each followed by a pending call timer firing.
            int aliveOld = 4, countersOld = 4, aliveNew = 4;
            for (int blip = 0; blip < 12; blip++)
            {
                countersOld = 0;                                         // the reset check zeroes them, the illusions stay
                if (countersOld == 0) { aliveOld++; countersOld = 1; }   // SpawnMoreCopies: "all four dead"
                if (Aidon.MayCallNextIllusion(true, aliveNew)) aliveNew++;
            }
            Assert.That(aliveOld, Is.GreaterThan(4), "the old rule piled them up");
            Assert.That(aliveNew, Is.EqualTo(4), "the new rule keeps the four");
        }

        private static string Script()
        {
            string dir = NUnit.Framework.TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = System.IO.Path.GetDirectoryName(dir);
            if (dir == null) Assert.Ignore("Repository not found beside the tests.");
            return System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "source", "server", "GameServer", "scripts", "namedmobs",
                "HallOfTheCorrupt", "AidonTheArchwizard.cs"));
        }

        [Test]
        public void TheScriptCallsIllusionsFromTheLivingCountNotTheStaticCounters()
        {
            string src = Script();
            string spawnMore = src.Substring(src.IndexOf("private int SpawnMoreCopies", System.StringComparison.Ordinal));
            spawnMore = spawnMore.Substring(0, spawnMore.IndexOf("public void SpawnCopies", System.StringComparison.Ordinal));
            string spawnFirst = src.Substring(src.IndexOf("public void SpawnCopies", System.StringComparison.Ordinal));
            spawnFirst = spawnFirst.Substring(0, spawnFirst.IndexOf("public Spell m_AidonBoss_DD", System.StringComparison.Ordinal));
            Assert.That(spawnMore, Does.Contain("MayCallNextIllusion(").And.Contain("LivingIllusions("));
            Assert.That(spawnFirst, Does.Contain("MayCallIllusion(living[0])").And.Contain("MayCallIllusion(living[1])")
                .And.Contain("MayCallIllusion(living[2])").And.Contain("MayCallIllusion(living[3])"));
            Assert.That(spawnMore + spawnFirst, Does.Not.Contain("CopyCount"), "no spawn decision reads the static counters");
            Assert.That(src, Does.Contain("m_callTimer?.Stop()"), "a reset stops the pending call timer");
        }
    }
}
