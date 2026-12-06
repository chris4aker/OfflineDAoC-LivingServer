using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1003 part 1: the porter-wait clock (RVR_FRONTIER_WAIT_LONG) ran while a bot with its ticket was still walking to a
    /// distant porter. rc.5 (e3e9016): 31 boarding rows with porterDist 4,535 to 253,097 (median 50,628). Tests only.
    /// </summary>
    [TestFixture]
    public class UT_FrontierPorterWait1003
    {
        [TestCase(0, true)]
        [TestCase(499, true, TestName = "Inside the boarding circle")]
        [TestCase(1000, true, TestName = "At the approach radius")]
        [TestCase(1001, false, TestName = "Just past it: still walking")]
        [TestCase(50628, false, TestName = "The rc.5 median")]
        [TestCase(-1, false, TestName = "No distance")]
        public void OnlyABotAtItsPorterIsWaiting(int distance, bool counts) =>
            Assert.That(AutonomousFrontierTransport.CountsAsPorterWait(distance), Is.EqualTo(counts));

        [Test]
        public void TheRadiusIsTheSpotGiveUpsApproachRadius() =>
            Assert.That(AutonomousFrontierTransport.CountsAsPorterWait(AutonomousFrontierTransport.WaitingApproachRadius), Is.True);

        [Test]
        public void TheBoardingWaitIsNotedOnlyAtThePorter()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            const string relative = "source/server/GameServer/bots/autonomous/AutonomousWorldBotController.FrontierTransport.cs";
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            string controller = Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
            int walk = controller.IndexOf("IssuePath(bot,_frontierSpots.Spot.Value);", StringComparison.Ordinal);
            int gate = controller.IndexOf(
                "if (!AutonomousFrontierTransport.CountsAsPorterWait((int)bot.GetDistanceTo(_frontierPorter))) {", StringComparison.Ordinal);
            int leave = controller.IndexOf("return true; }", gate, StringComparison.Ordinal);
            int note = controller.IndexOf("NoteFrontierWait(bot, \"boarding\", destination, passage);", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(gate, Is.GreaterThan(walk), "the walk to the spot still runs far away");
                Assert.That(leave, Is.GreaterThan(gate).And.LessThan(note), "far away it returns before the wait is noted");
                Assert.That(controller.IndexOf("NoteFrontierWait(bot, \"boarding\"", note + 1, StringComparison.Ordinal), Is.EqualTo(-1),
                    "one boarding note");
            });
        }
    }
}
