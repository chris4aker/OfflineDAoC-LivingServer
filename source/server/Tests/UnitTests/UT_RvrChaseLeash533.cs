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
                Assert.That(body, Does.Contain("RvrChaseLeash.TimeLimitMilliseconds(tier, boldness, leashPercent)"), "#1232: the time is scaled by the same percent as the distance");
                Assert.That(body, Does.Contain("RvrChaseLeash.Tick("));
                Assert.That(body, Does.Contain("NearestEnemyKeeps(bot, bot.X, bot.Y, target.X, target.Y)"), "one keep lookup for both");
                Assert.That(body, Does.Contain("RvrChaseLeash.Decide("));
                Assert.That(body, Does.Contain("RvrChaseLeash.DescribeGamebot("), "RVR_CHASE is written by the row builder");
                Assert.That(Source(Bots + "autonomous/RvrChaseLeash.cs"), Does.Contain("why={Word(stop)}"), "RVR_CHASE says why");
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
                Assert.That(chase, Does.Contain("BotBrain.NearestEnemyKeeps(bot, bot.X, bot.Y, target.X, target.Y)"), "the gamebots' guard lookup");
                Assert.That(chase, Does.Contain("Log.Info($\"RVR_CHASE who=companion"), "each give-up is logged");
                Assert.That(chase, Does.Contain("CompanionAnchor(leader, bot)"), "anchored on the healers or the player, not the chasers");
                Assert.That(mayFight, Does.Contain("ChaseStop(bot, actor, leader, target, GameLoop.GameLoopTime) != RvrChaseStop.None"),
                    "the per-bot gate drops a chase the rule ends");
                Assert.That(recall, Does.Contain("CompanionRvrEngage.ChaseStop("), "the frontier recall asks the same rule");
                Assert.That(CompanionRvrEngage.CompanionChaseLimitMilliseconds,
                    Is.EqualTo(RvrChaseLeash.TimeLimitMilliseconds(RvrSkillTier.Average, 0)), "an Average chase's time");
            });
        }

        /// <summary>
        /// Review of #931: a companion never gives up, as a chase, an enemy hitting it, the player's own target, a target
        /// the player ordered, or an enemy hitting the group. Each condition alone keeps the target, and the world gate
        /// passes each of the four (a condition dropped from either fails here).
        /// </summary>
        [Test]
        public void A_companion_never_drops_what_hits_it_or_what_the_player_chose()
        {
            string exempt = Between(Source(Bots + "CompanionRvrEngage.World.cs"), "private static bool Exempt(", "public static (System.Numerics.Vector3 Point");
            Assert.Multiple(() =>
            {
                Assert.That(RvrChaseLeash.CompanionNeverDrops(false, false, false, false), Is.False, "a plain runner may be given up");
                Assert.That(RvrChaseLeash.CompanionNeverDrops(true, false, false, false), Is.True, "hitting the bot or its pet");
                Assert.That(RvrChaseLeash.CompanionNeverDrops(false, true, false, false), Is.True, "the player's own target");
                Assert.That(RvrChaseLeash.CompanionNeverDrops(false, false, true, false), Is.True, "a target the player ordered");
                Assert.That(RvrChaseLeash.CompanionNeverDrops(false, false, false, true), Is.True, "hitting the group");
                Assert.That(exempt, Does.Contain("RvrChaseLeash.CompanionNeverDrops("));
                Assert.That(exempt, Does.Contain("hitsUs: HitsUs(bot, actor, target)"));
                Assert.That(exempt, Does.Contain("playersTarget: PlayerLedPullCoordinator.FindLeaderTarget(leader) == target"));
                Assert.That(exempt, Does.Contain("ordered: PlayerGroupOrders.Ordered(leader, target)"));
                Assert.That(exempt, Does.Contain("hittingGroup: HittingGroup(leader, target)"));
            });
        }

        /// <summary>Review of #931: the keep lookup gives up only without a server (no catch-all that hides game errors).</summary>
        [Test]
        public void The_keep_lookup_checks_for_a_server_instead_of_catching()
        {
            string lookup = Between(Source(Bots + "BotBrain.RvrTactics.cs"), "internal static (double Bot, double Target) NearestEnemyKeeps(", "#endregion");
            Assert.That(lookup, Does.Contain("if (GameServer.Instance == null)"));
            Assert.That(lookup, Does.Not.Contain("catch"));
        }
    }
}
