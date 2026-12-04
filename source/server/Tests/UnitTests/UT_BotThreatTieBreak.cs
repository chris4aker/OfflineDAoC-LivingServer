using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.AI.Brain;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #605 Q1 (batch 8): a bot's threat pick breaks a tie by the lower object id, so the aggro list's hash-code order (it is
    /// a ConcurrentDictionary keyed by GameLiving) no longer decides between two equal threats. The rule is unchanged otherwise.
    /// Pure, plus the wiring pin. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BotThreatTieBreak
    {
        /// <summary>The pick as CleanUpAggroListAndGetHighestModifiedThreat makes it, over the entries in the order given.</summary>
        private static int Pick(IEnumerable<(int Id, long Threat)> entries)
        {
            long best = -1;
            int bestId = int.MaxValue;
            foreach (var (id, threat) in entries)
                if (BotBrain.BeatsThreat(threat, id, best, bestId))
                    (best, bestId) = (threat, id);
            return bestId;
        }

        [Test]
        public void Two_equal_threats_go_to_the_lower_id_whatever_order_they_were_added_in()
        {
            var healers = new[] { (Id: 405, Threat: 100L), (Id: 406, Threat: 100L) };
            Assert.Multiple(() =>
            {
                Assert.That(Pick(healers), Is.EqualTo(405));
                Assert.That(Pick(healers.AsEnumerable().Reverse()), Is.EqualTo(405), "the other insertion order");
                Assert.That(Pick(new[] { (Id: 9, Threat: 50L), (Id: 406, Threat: 100L), (Id: 405, Threat: 100L), (Id: 7, Threat: 99L) }),
                    Is.EqualTo(405));
            });
        }

        [Test]
        public void A_higher_threat_still_wins_over_a_lower_id()
        {
            Assert.That(Pick(new[] { (Id: 1, Threat: 99L), (Id: 500, Threat: 100L) }), Is.EqualTo(500));
            Assert.That(Pick(new[] { (Id: 500, Threat: 100L), (Id: 1, Threat: 99L) }), Is.EqualTo(500));
            Assert.That(BotBrain.BeatsThreat(0, 3, -1, int.MaxValue), Is.True, "the first entry always beats none");
        }

        [Test]
        public void The_threat_pick_uses_the_tie_break_without_sorting()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "BotBrain.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string brain = File.ReadAllText(Path.Combine(dir!, "GameServer", "bots", "BotBrain.cs")).Replace("\r\n", "\n");
            Assert.Multiple(() =>
            {
                Assert.That(brain, Does.Contain("BeatsThreat(aggroAmount.Effective, living.ObjectID, highestEffectiveAggroInAttackRange, IdOf(inRangeThreat))"));
                Assert.That(brain, Does.Contain("BeatsThreat(aggroAmount.Effective, living.ObjectID, highestEffectiveAggro, IdOf(highestThreat))"));
                Assert.That(brain, Does.Contain("return LowestIdAggro()?.ControlledBrain?.Body;"), "the fallback is the lowest id too");
                Assert.That(brain, Does.Not.Contain("AggroList.OrderBy("), "no per-think sort");
            });
        }
    }
}
