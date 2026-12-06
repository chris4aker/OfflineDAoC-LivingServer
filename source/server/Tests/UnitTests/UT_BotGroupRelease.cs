using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    // /allrelease and the way back after a release (BotGroupRelease): a battleground's portal keep for a gamebot under
    // the battleground's level cap (in a player's group only on its way back to it; #866 4A), a gamebot joins only the
    // living player who leads it, after the wait, and what the player is told.
    [TestFixture]
    public class UT_BotGroupRelease
    {
        [TestCase(true, 22, 24, true)]
        [TestCase(true, 24, 24, true)]
        [TestCase(true, 25, 24, false)]
        [TestCase(false, 22, 24, false)]
        public void PortalKeep_OnlyInABattlegroundUnderItsCap(bool battleground, int level, int maxLevel, bool expected) =>
            Assert.That(BotGroupRelease.PortalKeepApplies(true, true, battleground, level, maxLevel), Is.EqualTo(expected));

        [TestCase(true, false, TestName = "In a player's group, not going back to it")]
        public void PortalKeep_InAPlayersGroupOnlyOnTheWayBack(bool playerLed, bool returnToParty) =>
            Assert.That(BotGroupRelease.PortalKeepApplies(playerLed, returnToParty, true, 22, 24), Is.False);

        // #866 (owner, 2026-12-04, 4A): a solo gamebot or a bot-only group releases to its battleground spawn keep, not
        // its capital, whether its group goes on or disbands; never above the cap or outside a battleground.
        [TestCase(false, true, true, 22, 24, true, TestName = "Solo or bot-only group, group goes on")]
        [TestCase(false, false, true, 22, 24, true, TestName = "Solo or bot-only group, group disbands")]
        [TestCase(false, true, true, 25, 24, false, TestName = "Solo above the cap")]
        [TestCase(false, true, false, 22, 24, false, TestName = "Solo outside a battleground")]
        public void PortalKeep_SoloAndBotOnlyGroupsReleaseToTheirSpawnKeep(bool playerLed, bool returnToParty,
            bool battleground, int level, int maxLevel, bool expected) =>
            Assert.That(BotGroupRelease.PortalKeepApplies(playerLed, returnToParty, battleground, level, maxLevel),
                Is.EqualTo(expected));

        [TestCase(true, false, true, true, true, true, true)]
        [TestCase(false, false, true, true, true, true, false)]
        [TestCase(true, true, true, true, true, true, false)]
        [TestCase(true, false, false, true, true, true, false)]
        [TestCase(true, false, true, false, true, true, false)]
        [TestCase(true, false, true, true, false, true, false)]
        [TestCase(true, false, true, true, true, false, false)]
        public void JoinsLeader_OnlyAGamebotOfTheLivingLeadersGroup(bool autonomous, bool temporary, bool sameGroup,
            bool sameRealm, bool leaderAlive, bool leaderActive, bool expected) =>
            Assert.That(BotGroupRelease.CanJoinLeader(autonomous, temporary, sameGroup, sameRealm, leaderAlive, leaderActive),
                Is.EqualTo(expected));

        [Test]
        public void ReturnWait_EndsAfterTheDelay()
        {
            Assert.That(BotGroupRelease.ReturnDelayOver(1_000, 1_000 + BotGroupRelease.ReturnToLeaderDelayMilliseconds - 1), Is.False);
            Assert.That(BotGroupRelease.ReturnDelayOver(1_000, 1_000 + BotGroupRelease.ReturnToLeaderDelayMilliseconds), Is.True);
        }

        [TestCase(1_000, 301_000, false, 1_001, true, TestName = "Last moment of the watch")]
        [TestCase(1_000, 301_001, false, 1_001, false, TestName = "The watch is over")]
        [TestCase(0, 100_000, false, 1_001, false, TestName = "Never released")]
        [TestCase(1_000, 2_000, true, 1_001, false, TestName = "In combat")]
        [TestCase(1_000, 2_000, false, 1_000, false, TestName = "Near its leader")]
        public void ReleaseWatch_OnlySoonAfterARelease_OutOfCombat_FarFromTheLeader(long release, long now, bool inCombat,
            int distance, bool expected) =>
            Assert.That(BotGroupRelease.ReleaseWatchApplies(release, now, inCombat, distance), Is.EqualTo(expected));

        [Test]
        public void ReturnStall_EndsAfterItsTime()
        {
            Assert.That(BotGroupRelease.ReturnStalled(1_000, 1_000 + BotGroupRelease.ReturnStallMilliseconds - 1), Is.False);
            Assert.That(BotGroupRelease.ReturnStalled(1_000, 1_000 + BotGroupRelease.ReturnStallMilliseconds), Is.True);
        }

        // Living Server: routes first, the move to the leader last, and never off a stablemaster ride.
        [TestCase(false, 0, BotGroupRelease.StallAction.Reroute, TestName = "First stall plans the way back again")]
        [TestCase(false, 1, BotGroupRelease.StallAction.Join, TestName = "A second stall joins the leader")]
        [TestCase(true, 0, BotGroupRelease.StallAction.Wait, TestName = "Riding: wait for the stable")]
        [TestCase(true, 1, BotGroupRelease.StallAction.Wait, TestName = "Riding after a reroute: still wait")]
        public void Stall_ReroutesBeforeItJoins_AndNeverLeavesARide(bool onStableRoute, int reroutes,
            BotGroupRelease.StallAction expected) =>
            Assert.That(BotGroupRelease.ChooseStallAction(onStableRoute, reroutes), Is.EqualTo(expected));

        [Test]
        public void Stall_NeverJoinsBeforeARouteWasTriedAgain() =>
            Assert.That(BotGroupRelease.ChooseStallAction(false, 0), Is.Not.EqualTo(BotGroupRelease.StallAction.Join));

        [TestCase(true, false, "destination", TestName = "Group return, clear way: one planned route")]
        [TestCase(true, true, "step", TestName = "Group return, hostile ahead: the detour step")]
        [TestCase(false, false, "step", TestName = "Solo gamebot: the bounded step as before")]
        [TestCase(false, true, "step", TestName = "Solo gamebot detouring: the detour step")]
        public void ReturnStep_KeepsTheDetoursAroundHostiles(bool groupReturn, bool detouring, string expected)
        {
            var step = new System.Numerics.Vector3(900, 0, 0);
            var destination = new System.Numerics.Vector3(20_000, 0, 0);
            Assert.That(BotGroupRelease.ReturnStepTarget(groupReturn, detouring, step, destination),
                Is.EqualTo(expected == "step" ? step : destination));
        }

        [Test]
        public void Report_NoDeadBots()
        {
            string[] lines = BotGroupRelease.Report([], []).ToArray();
            Assert.That(lines, Is.EqualTo(new[] { "There are no dead bots in your group." }));
        }

        [Test]
        public void Report_NamesReleasedAndWaiting()
        {
            string[] lines = BotGroupRelease.Report(["Knutiunvald", "Dagny"], ["Helper"]).ToArray();
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0], Is.EqualTo("Released: Knutiunvald, Dagny."));
            Assert.That(lines[1], Does.StartWith("Could not release yet: Helper."));
        }

        [Test]
        public void Report_OnlyReleased_SaysNothingAboutWaiting() =>
            Assert.That(BotGroupRelease.Report(["Knutiunvald"], []).Single(), Is.EqualTo("Released: Knutiunvald."));
    }
}
