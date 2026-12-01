using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #533 step 1: the companions of a player's group and the autonomous gamebots end a chase by one rule
    /// (<see cref="RvrChaseLeash"/>). The rule itself is tested in UT_RvrEngagement; these pin the wiring: the gamebot
    /// leash no longer measures from the moving group centre, and the companion gate and its frontier recall
    /// (TemporaryCompanionRecovery.FrontierChaseLeash) go through the same Decide. Tests only: nothing here is seen in game.
    /// </summary>
    [TestFixture]
    public class UT_RvrChaseLeash533
    {
        private const string Bots = "source/server/GameServer/bots/";

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        private static string Between(string text, string start, string end)
        {
            int from = text.IndexOf(start, StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
            int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            Assert.That(to, Is.GreaterThan(from), end);
            return text.Substring(from, to - from);
        }

        [Test]
        public void The_gamebot_leash_uses_the_fixed_anchor_the_time_limit_and_the_guards()
        {
            string body = Between(Source(Bots + "BotBrain.RvrTactics.cs"), "private void MaintainRvrChaseLeash(", "private RvrChaseClock _rvrChaseClock;");
            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain("RvrChaseLeash.Anchor(board, bot)"));
                Assert.That(body, Does.Not.Contain("board.FriendlyCentroid"), "the moving centre is no longer the leash's anchor");
                Assert.That(body, Does.Contain("RvrChaseLeash.TimeLimitMilliseconds(tier, boldness)"));
                Assert.That(body, Does.Contain("RvrChaseLeash.Tick("));
                Assert.That(body, Does.Contain("NearestEnemyKeep(bot, target.X, target.Y)"));
                Assert.That(body, Does.Contain("RvrChaseLeash.Decide("));
                Assert.That(body, Does.Contain("why={RvrChaseLeash.Word(stop)}"), "RVR_CHASE says why");
            });
        }

        [Test]
        public void The_companion_leash_uses_the_same_rule()
        {
            string world = Source(Bots + "CompanionRvrEngage.World.cs");
            string chase = Between(world, "public static RvrChaseStop ChaseStop(", "public static long CompanionChaseLimitMilliseconds");
            string mayFight = Between(world, "public static bool MayFight(GameLiving actor, GameLiving target)", "int leash = Leash(");
            string recall = Between(Source(Bots + "TemporaryCompanionRecovery.cs"), "public static bool FrontierChaseLeash(", "private static bool HasCombatNearOwner(");
            Assert.Multiple(() =>
            {
                Assert.That(chase, Does.Contain("RvrChaseLeash.Decide("), "the gamebots' Decide");
                Assert.That(chase, Does.Contain("RvrChaseLeash.Tick("), "the gamebots' clock");
                Assert.That(chase, Does.Contain("BotBrain.NearestEnemyKeep(bot, target.X, target.Y)"), "the gamebots' guard lookup");
                Assert.That(chase, Does.Contain("CompanionAnchor(leader, bot)"), "anchored on the healers or the player, not the chasers");
                Assert.That(mayFight, Does.Contain("ChaseStop(bot, actor, leader, target, GameLoop.GameLoopTime) != RvrChaseStop.None"),
                    "the per-bot gate drops a chase the rule ends");
                Assert.That(recall, Does.Contain("CompanionRvrEngage.ChaseStop("), "the frontier recall asks the same rule");
                Assert.That(CompanionRvrEngage.CompanionChaseLimitMilliseconds,
                    Is.EqualTo(RvrChaseLeash.TimeLimitMilliseconds(RvrSkillTier.Average, 0)), "an Average chase's time");
            });
        }
    }
}
