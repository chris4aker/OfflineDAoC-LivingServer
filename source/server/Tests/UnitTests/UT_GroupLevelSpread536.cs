using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #536, owner decision 1A (2026-12-03): parties still form within five levels, but only while the party keeps a level it
    /// can hunt (its camp band: at most orange to the lowest member, never grey to the highest). Narrows grouping at levels
    /// 1-16 only. Tests only: not seen on the owner's PC yet.
    /// </summary>
    [TestFixture]
    public class UT_GroupLevelSpread536
    {
        private static int WidestSpread(int leader) =>
            Enumerable.Range(0, 6).Where(k => AutonomousGroupLevelSpread.FitsLeader(leader, leader + k) &&
                                               AutonomousGroupLevelSpread.FitsLeader(leader, Math.Max(1, leader - k))).Max();

        [Test]
        public void TheSpreadPerLeaderLevelIsTheOneAskedOn536() => Assert.Multiple(() =>
        {
            // The table on #536 (owner question 1): +-3 at 1, +-2 at 2, +-1 at 3-7, +-2 at 8, +-3 at 9-15, +-4 at 16, +-5 from 17.
            int[] expected = { 3, 2, 1, 1, 1, 1, 1, 2, 3, 3, 3, 3, 3, 3, 3, 4 };
            for (int level = 1; level <= 16; level++)
                Assert.That(WidestSpread(level), Is.EqualTo(expected[level - 1]), $"leader {level}");
            for (int level = 17; level <= 49; level++)
                Assert.That(WidestSpread(level), Is.EqualTo(5), $"leader {level}: unchanged");
        });

        [Test]
        public void TheGrimsoulCaseHasNoLevelToHunt() => Assert.Multiple(() =>
        {
            // A level 1 and a level 6: orange to the 1 is level 2, grey to the 6.
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(1, 6), Is.False);
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(1, 4), Is.True);
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(6, 1), Is.False, "order doesn't matter");
            Assert.That(AutonomousGroupLevelSpread.FitsLeader(6, 1), Is.False);
            Assert.That(AutonomousGroupLevelSpread.FitsLeader(6, 7), Is.True);
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(50, 50), Is.True, "level 50 keeps its own bracket rule");
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(45, 50), Is.True);
            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(20, 50), Is.True,
                "any level 50 leaves it to the level-50 bracket rule (LevelsCompatible), not the band");
        });

        [Test]
        public void TwoMembersThatFitTheLeaderFitEachOther()
        {
            for (int leader = 1; leader <= 49; leader++)
                for (int a = Math.Max(1, leader - 5); a <= leader + 5; a++)
                    for (int b = a; b <= leader + 5; b++)
                        if (AutonomousGroupLevelSpread.FitsLeader(leader, a) && AutonomousGroupLevelSpread.FitsLeader(leader, b))
                            Assert.That(AutonomousGroupLevelSpread.HasHuntableLevel(Math.Min(Math.Min(a, b), leader),
                                Math.Max(Math.Max(a, b), leader)), Is.True, $"leader {leader}, {a} and {b}");
        }

        [Test]
        public void AnOpenSeatRecruitMustKeepTheBand() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousGroupLevelSpread.FitsParty(new[] { 5, 6, 7 }, 2), Is.False, "2 with a 7: orange to 2 is 3, grey to 7");
            Assert.That(AutonomousGroupLevelSpread.FitsParty(new[] { 5, 6, 7 }, 5), Is.True);
            Assert.That(AutonomousGroupLevelSpread.FitsParty(new[] { 5, 6 }, 9), Is.False, "the new highest: orange to 5 is 6, grey to 9");
            Assert.That(AutonomousGroupLevelSpread.FitsParty(new[] { 30, 34 }, 29), Is.True);
            Assert.That(AutonomousGroupLevelSpread.FitsParty(null, 12), Is.True, "alone");
        });

        [Test]
        public void AHostedPlayersLevelCountsForAnOpenSeat() => Assert.Multiple(() =>
        {
            // The review's case: player 3 with bots 6 and 7 (leader 7). A recruit 7 fits the bots alone, but orange to the
            // player's 3 is 4, grey to 7: the party with it would have no level to hunt.
            int[] withPlayer = AutonomousGroupLevelSpread.PartyLevels(new[] { 6, 7 }, 7, new[] { 3 });
            int[] botsOnly = AutonomousGroupLevelSpread.PartyLevels(new[] { 6, 7 }, 7, null);
            Assert.That(withPlayer, Is.EquivalentTo(new[] { 6, 7, 7, 3 }), "every real player is in the level set");
            Assert.That(AutonomousGroupLevelSpread.FitsParty(botsOnly, 7), Is.True, "without the player the recruit fits");
            Assert.That(AutonomousGroupLevelSpread.FitsParty(withPlayer, 7), Is.False, "the player's level decides it");
            Assert.That(AutonomousGroupLevelSpread.FitsParty(AutonomousGroupLevelSpread.PartyLevels(new[] { 6, 7 }, 7, new[] { 6 }), 7),
                Is.True, "a player inside the band changes nothing");
        });

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        [Test]
        public void FormationAndOpenSeatsUseTheRule()
        {
            string coordinator = Source("source/server/GameServer/bots/autonomous/AutonomousBotGroupCoordinator.cs");
            string replacement = Source("source/server/GameServer/bots/autonomous/AutonomousBotGroupCoordinator.Replacement.cs");
            Assert.Multiple(() =>
            {
                Assert.That(coordinator, Does.Contain("LevelsCompatible(leader.Level, candidate.Level) && " +
                    "// #536 (owner 1A): within five levels, only while the party keeps a level it can hunt " +
                    "(!pve || AutonomousGroupLevelSpread.FitsLeader(leader.Level, candidate.Level)) &&"), "the formation pool");
                Assert.That(replacement, Does.Contain("int[] memberLevels = AutonomousGroupLevelSpread.PartyLevels(members.Select(member => " +
                    "(int)member.Level), leader.Level, session.Group?.GetPlayersInTheGroup().Select(player => (int)player.Level));"),
                    "the open-seat level set includes every real player in the group");
                Assert.That(replacement, Does.Contain("AutonomousPartyReplacement.LevelFits(partyLevel, bot.Level) && " +
                    "AutonomousGroupLevelSpread.FitsParty(memberLevels, bot.Level))"), "the open-seat pool");
            });
        }
    }
}
