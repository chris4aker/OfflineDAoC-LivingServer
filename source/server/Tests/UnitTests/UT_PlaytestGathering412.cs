using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using P = DOL.GS.RealmRaidRecruitmentPolicy;

namespace DOL.UnitTests
{
    /// <summary>
    /// #412, owner decision A (2026-12-03 09:09 ET): /epictest play tests gather at the hub and the staging by the forced-raid
    /// rule (ForcedGoesNow: everyone, or the late-start share after 15 minutes, or half after 30, counted from when the raid
    /// left the hub), not the automatic raid's 75-minute late start. Their battle keeps the automatic stall clock. rc.5 PC log
    /// (build e3e9016370dd): Caer Sidi held at 79 of 80 for an hour, Marfoirwort at 15 of 32 for 55 minutes. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_PlaytestGathering412
    {
        [Test]
        public void PlaytestsGatherByTheForcedRuleAndKeepTheAutomaticBattleClock()
        {
            Assert.That(P.StagingClocked(forced: true, playtest: true), Is.False, "a play test gathers by the forced rule");
            Assert.That(P.StagingClocked(forced: true, playtest: false), Is.False, "a forced raid: as before");
            Assert.That(P.StagingClocked(forced: false, playtest: false), Is.True, "an automatic raid: as before");
            Assert.That(P.BattleClocked(forced: true, playtest: true), Is.True, "the stall clock is unchanged for play tests");
            Assert.That(P.BattleClocked(forced: true, playtest: false), Is.False);
            Assert.That(P.BattleClocked(forced: false, playtest: false), Is.True);
        }

        [Test]
        public void CaerSidiAt79Of80GoesAfterFifteenMinutes()
        {
            bool forcedPath = !P.StagingClocked(true, true);
            Assert.That(P.Ready(forcedPath, P.ForcedPatienceMilliseconds - 1, 79, true, 80), Is.False, "14:59: still waits");
            Assert.That(P.Ready(forcedPath, P.ForcedPatienceMilliseconds, 79, true, 80), Is.True, "15:00: goes, the rest follow");
            // The automatic path it took on rc.5: not by 60 minutes.
            Assert.That(P.Ready(false, 60 * 60_000L, 79, true, 80), Is.False);
        }

        [Test]
        public void AThirtyTwoPlaytestGoesByTheForcedShares()
        {
            // Marfoirwort's play test needed 32. The forced rule: 70% (23) after 15 minutes, half but at least 24 after 30. Its
            // rc.5 hold at 15 of 32 is below both, so that one would still wait: the rule is the forced raid's, unchanged.
            bool forcedPath = !P.StagingClocked(true, true);
            Assert.That(P.Ready(forcedPath, P.ForcedPatienceMilliseconds, 22, true, 32), Is.False);
            Assert.That(P.Ready(forcedPath, P.ForcedPatienceMilliseconds, 23, true, 32), Is.True, "70% of 32 after 15 minutes");
            Assert.That(P.Ready(forcedPath, P.ForcedLastCallMilliseconds, 15, true, 32), Is.False, "15 of 32 is under the last call's 24");
            Assert.That(P.DepartHub(false, 23, P.ForcedPatienceMilliseconds, 32, forced: forcedPath), Is.True, "the hub too");
            Assert.That(P.DepartHub(false, 23, P.ForcedPatienceMilliseconds, 32, forced: false), Is.False, "the automatic hub waits 30 minutes");
        }

        [Test]
        public void NoStagingDeadlineOrShortStartOnTheForcedPath()
        {
            Assert.That(P.StagingExpired(!P.StagingClocked(true, true), long.MaxValue / 2, 0, 0, 1, true, 32, 0), Is.False);
            Assert.That(P.GoesInShortAtDeadline(!P.StagingClocked(true, true), 31, 32), Is.False);
        }

        [Test]
        public void TheStatusLineStatesTheForcedRule()
        {
            Assert.That(P.ForcedGatherRule, Does.Contain("15 minutes").And.Contain("half (at least 24) after 30"));
            string raid = Source("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs");
            Assert.That(raid, Does.Contain("public bool StagingClocked => RealmRaidRecruitmentPolicy.StagingClocked(Forced, Playtest);"));
            Assert.That(raid, Does.Contain("public bool Clocked => RealmRaidRecruitmentPolicy.BattleClocked(Forced, Playtest);"));
            Assert.That(raid, Does.Contain("bool ready = RealmRaidRecruitmentPolicy.Ready(!raid.StagingClocked, waited, present, DragonLanded(raid), raid.Required);"));
            Assert.That(raid, Does.Contain("GameLoop.GameLoopTime - raid.Created, raid.Required, !raid.StagingClocked);"));
            // Review of #1017: the staging wait counts from hub departure on the forced path (play tests too).
            Assert.That(raid, Does.Contain("long waited = !raid.StagingClocked ? raid.HubDeparted ? now - raid.HubDepartedTick : 0 : now - raid.Created;"));
            Assert.That(raid, Does.Contain("GoesInShortAtDeadline(!raid.StagingClocked, present, raid.Required)"));
            Assert.That(raid, Does.Contain("are staged ({RealmRaidRecruitmentPolicy.ForcedGatherRule})"));
            // The stall limit keeps the battle clock.
            Assert.That(raid, Does.Contain("raid.Clocked ? RealmRaidRecruitmentPolicy.StalledMilliseconds : RealmRaidRecruitmentPolicy.ForcedStalledMilliseconds"));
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
