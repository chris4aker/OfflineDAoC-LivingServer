using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #536 (rc.5 log): #987's pull ceiling held at the camp (5 purple deaths to a party's own camp monster), but on the way
    /// the leader's route look-ahead still pulled monsters by their con <b>to the leader</b>, up to red with no way around.
    /// In a spread party that is purple to the lower members (an eight of levels 20-24 died to level 29-32 tidal grips in
    /// Munin Sound). A party below 50 now never opens a route pull above its pull ceiling. Tests only: not seen on the
    /// owner's PC yet.
    /// </summary>
    [TestFixture]
    public class UT_GroupRoutePullCeiling536
    {
        private static RouteThreatAction Party(ConColor con, int pack, bool detour, bool mayRetarget, bool aboveCeiling) =>
            AutonomousRouteThreatPolicy.Decide(con, grouped: true, pack, bossLike: false, detour, 0, mayRetarget,
                aboveCeiling: aboveCeiling);

        [Test]
        public void TheMuninSoundPullIsAboveTheCeilingOfItsLowestMember()
        {
            int ceiling = AutonomousGroupCampBand.PartyCeiling(new[] { 20, 21, 22, 22, 23, 24, 24, 24 }, true, 0);
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousPveBossDanger.ConTo(24, 29), Is.EqualTo(ConColor.RED), "red to the leader");
                Assert.That(AutonomousPveBossDanger.ConTo(20, 29), Is.EqualTo(ConColor.PURPLE), "purple to the lowest");
                Assert.That(AutonomousGroupCampBand.MayPull(ceiling, 29), Is.False);
                Assert.That(Party(ConColor.RED, 1, false, false, false), Is.EqualTo(RouteThreatAction.Pull), "the old decision");
                Assert.That(Party(ConColor.RED, 1, false, false, true), Is.Not.EqualTo(RouteThreatAction.Pull), "the new one");
            });
        }

        [TestCase(ConColor.BLUE, 1)]
        [TestCase(ConColor.YELLOW, 2)]
        [TestCase(ConColor.ORANGE, 1)]
        [TestCase(ConColor.RED, 3)]
        public void AboveTheCeilingThePartyGoesAroundElseGivesUpElsePasses(ConColor con, int pack) => Assert.Multiple(() =>
        {
            Assert.That(Party(con, pack, detour: true, mayRetarget: true, aboveCeiling: true), Is.EqualTo(RouteThreatAction.Detour));
            Assert.That(Party(con, pack, detour: false, mayRetarget: true, aboveCeiling: true), Is.EqualTo(RouteThreatAction.Retarget));
            Assert.That(Party(con, pack, detour: false, mayRetarget: false, aboveCeiling: true), Is.EqualTo(RouteThreatAction.Ignore));
            Assert.That(Party(con, pack, detour: false, mayRetarget: false, aboveCeiling: false), Is.EqualTo(RouteThreatAction.Pull),
                "under the ceiling the party pulls it as before");
        });

        [Test]
        public void ADetourAlreadyUsedTwiceIsNoWayAround() =>
            Assert.That(AutonomousRouteThreatPolicy.Decide(ConColor.ORANGE, true, 1, false, true,
                AutonomousRouteThreatPolicy.MaxDetoursPerThreat, false, aboveCeiling: true), Is.EqualTo(RouteThreatAction.Ignore));

        [Test]
        public void SoloBotsAndGreysAreUnchanged() => Assert.Multiple(() =>
        {
            // The ceiling is a party rule: a solo bot's decision ignores the flag.
            foreach (ConColor con in new[] { ConColor.GREEN, ConColor.BLUE, ConColor.YELLOW, ConColor.ORANGE })
                foreach (bool detour in new[] { false, true })
                    Assert.That(AutonomousRouteThreatPolicy.Decide(con, false, 1, false, detour, 0, true, aboveCeiling: true),
                        Is.EqualTo(AutonomousRouteThreatPolicy.Decide(con, false, 1, false, detour, 0, true)), $"solo {con} {detour}");
            Assert.That(Party(ConColor.GREY, 1, true, true, true), Is.EqualTo(RouteThreatAction.Ignore), "a grey is no threat");
        });

        private const string RouteThreats = "source/server/GameServer/bots/autonomous/AutonomousWorldBotController.RouteThreats.cs";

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
        public void TheLeadersLookAheadPassesThePartyCeiling()
        {
            string source = Source(RouteThreats);
            int from = source.IndexOf("private bool GuardOpenWorldTravel(GameBot bot, Vector3 destination)", StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0));
            string guard = source.Substring(from);
            int ceiling = guard.IndexOf("int partyPullCeiling = grouped ? PartyPullCeiling(bot) : -1;", StringComparison.Ordinal);
            int flag = guard.IndexOf("bool aboveCeiling = !AutonomousGroupCampBand.MayPull(partyPullCeiling, blocker.EffectiveLevel);",
                StringComparison.Ordinal);
            int decide = guard.IndexOf("RouteThreatAction action = AutonomousRouteThreatPolicy.Decide(con, grouped, pack, bossLike, " +
                "detour.HasValue, detours, mayRetarget, cautious: !grouped && now < _routeCautionUntilTick, aboveCeiling: aboveCeiling);",
                StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(ceiling, Is.GreaterThan(0), "the party's live ceiling (every member, the lowest counts)");
                Assert.That(flag, Is.GreaterThan(ceiling), "the blocker's level against it");
                Assert.That(decide, Is.GreaterThan(flag), "passed to the decision");
                Assert.That(guard, Does.Contain("aboveCeiling={(aboveCeiling ? partyPullCeiling.ToString() : \"no\")}"), "logged");
            });
        }
    }
}
