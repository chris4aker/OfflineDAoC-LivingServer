using NUnit.Framework;
using Rally = DOL.GS.AutonomousBattlegroundKeepRally;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1001: in the gate clear a stormer out of reach of the guard the storm called walks to it instead of standing still.
    /// rc.5 e3e9016370dd (Thidranki 2026-12-02 17:34-23:10): all 23 samples of the clear's strike step read moving=False
    /// attacking=False; melee bots stood 438-1,180 from the called guard (the strike step stops the bot every turn, and the
    /// rule had no melee reach), casters and archers 824-1,150 (inside the old 1,350). 22 of 32 clears stalled with no gate
    /// guard killed. The cases are the samples' own distances. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BattlegroundGateClearReach1001
    {
        // phase=clear samples, melee: bot, distance to the called guard.
        [TestCase(848f)]   // Blekkora 19:08:46, on the gate point
        [TestCase(529f)]   // Runeaxe 19:43:37
        [TestCase(438f)]   // Xxdoomxx 19:56:57
        [TestCase(609f)]   // Notmyfault 19:55:55
        [TestCase(1_180f)] // Echunae 21:30:55
        [TestCase(1_086f)] // Muuirin 21:46:00
        [TestCase(984f)]   // Kuxira 22:50:50
        [TestCase(201f)]   // just past the reach
        public void AMeleeStormerOutOfReachWalksToTheCalledGuard(float toGuard) =>
            Assert.That(Rally.ClearAction(false, false, toGuard), Is.EqualTo(Rally.ClearStep.Approach));

        // phase=fight samples with the called guard and attacking=True, melee.
        [TestCase(24f)]
        [TestCase(63f)]
        [TestCase(80f)]
        [TestCase(200f)]   // the reach itself
        public void AMeleeStormerBesideTheCalledGuardStrikes(float toGuard) =>
            Assert.That(Rally.ClearAction(false, false, toGuard), Is.EqualTo(Rally.ClearStep.Strike));

        // phase=clear samples, ranged: all attacking=False casting=False.
        [TestCase(848f)]   // Firewalker99 19:11:53
        [TestCase(1_150f)] // Oiselan 19:20:19
        [TestCase(983f)]   // Oiselan 19:40:11
        [TestCase(1_019f)] // Klas 20:06:21
        [TestCase(824f)]   // Goldfire 20:16:59
        [TestCase(1_090f)] // Unainla 20:29:51
        [TestCase(1_032f)] // Dralgoara 20:30:02
        [TestCase(751f)]   // just past the reach
        public void ARangedStormerOutOfReachWalksNearer(float toGuard) =>
            Assert.That(Rally.ClearAction(false, true, toGuard), Is.EqualTo(Rally.ClearStep.Approach));

        // Ranged samples on the called guard with attacking=True: Theth 511, Holyfang 554, Frag 582, Svibis 690.
        [TestCase(511f)]
        [TestCase(554f)]
        [TestCase(690f)]
        [TestCase(750f)]   // the reach itself
        public void ARangedStormerWithinReachStrikes(float toGuard) =>
            Assert.That(Rally.ClearAction(false, true, toGuard), Is.EqualTo(Rally.ClearStep.Strike));

        [Test]
        public void TheReachesAreTheLogsBands()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rally.ClearMeleeReach, Is.EqualTo(200f));
                Assert.That(Rally.ClearRangedReach, Is.EqualTo(750f));
                Assert.That(Rally.ClearRangedReach, Is.LessThan(Rally.ClearHealerReach), "healers still stand back behind the casters");
            });
        }

        [Test]
        public void HealersAreUnchanged()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rally.ClearAction(true, false, 1_000), Is.EqualTo(Rally.ClearStep.StandBack));
                Assert.That(Rally.ClearAction(true, true, 1_200), Is.EqualTo(Rally.ClearStep.StandBack));
                Assert.That(Rally.ClearAction(true, false, 1_201), Is.EqualTo(Rally.ClearStep.Approach));
            });
        }

        /// <summary>The controller acts on the step: Approach paths to the called guard, Strike stops and targets it.</summary>
        [Test]
        public void TheControllerWalksOnApproachAndStrikesOnStrike()
        {
            const string file = "AutonomousWorldBotController.Battleground.cs";
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "GameServer", "bots", "autonomous", file)))
                dir = System.IO.Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, file + " found");
            string controller = System.IO.File.ReadAllText(System.IO.Path.Combine(dir!, "GameServer", "bots", "autonomous", file));
            int approach = controller.IndexOf("case AutonomousBattlegroundKeepRally.ClearStep.Approach:", System.StringComparison.Ordinal);
            int standBack = controller.IndexOf("case AutonomousBattlegroundKeepRally.ClearStep.StandBack:", System.StringComparison.Ordinal);
            Assert.That(approach, Is.GreaterThan(0));
            Assert.That(standBack, Is.GreaterThan(approach));
            string approachBranch = controller[approach..standBack];
            Assert.Multiple(() =>
            {
                Assert.That(approachBranch, Does.Contain("IssuePath(bot, new Vector3(called.X, called.Y, called.Z), retargetWhileMoving: true)"),
                    "the approach walks to the called guard");
                Assert.That(approachBranch, Does.Not.Contain("StopMoving"), "the approach never stops the bot");
                Assert.That(controller, Does.Contain("ClearAction(healer, ranged, bot.GetDistanceTo(called), called.Z - bot.Z)"),
                    "the clear passes the bot's distance to the called guard");
            });
        }
    }
}
