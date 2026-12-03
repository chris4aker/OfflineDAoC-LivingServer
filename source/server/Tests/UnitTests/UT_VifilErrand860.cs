using System;
using System.IO;
using System.Numerics;
using NUnit.Framework;
using T = DOL.GS.EpicEncounterTactics;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #860, rc.5 (build e3e9016, Tuscaran Glacier, 01:55-02:02 ET): Jailer Vifil was killed but 0 of 23 rescue errands
    /// cleared: 4 "no progress on the way" at 27001,61212 (111 from Vifil, his melee ring), 3 "the way there took too long" at
    /// about 27.1k,35.0k (26,000 away, on the raid's way in), 12 "the fight is over". The navmesh has the whole way
    /// (zone160.nav, navmesh-v1: 109 polygons, 11,985 walked from the stall point). The errand never ended the bot's melee
    /// follow, sent members from anywhere in the region, and kept driving a bot that died and walked back in after release.
    /// </summary>
    [TestFixture]
    public sealed class UT_VifilErrand860
    {
        private static bool Joins(float distance, bool alive = true, bool autonomous = true, bool playerLed = false,
            bool sameRegion = true, bool returning = false, bool onErrand = false) =>
            T.JoinsErrand(alive, autonomous, playerLed, sameRegion, distance, returning, onErrand);

        [Test]
        public void OnlyMembersAtTheFightGoOnTheErrand()
        {
            Assert.That(T.ErrandJoinRadius, Is.EqualTo(2_500), "the reach the raid's parties at the fight are counted in");
            Assert.That(Joins(111), Is.True, "on Vifil's melee ring");
            Assert.That(Joins(2_500), Is.True, "at the edge");
            Assert.That(Joins(2_501), Is.False, "beyond it");
            Assert.That(Joins(26_000), Is.False, "rc.5: on the raid's way in, 26,000 off");
            Assert.That(Joins(100, sameRegion: false), Is.False);
            Assert.That(Joins(100, alive: false), Is.False);
            Assert.That(Joins(100, autonomous: false), Is.False, "companions are not sent");
            Assert.That(Joins(100, playerLed: true), Is.False, "a player's group is not sent");
            Assert.That(Joins(100, returning: true), Is.False, "released and walking back in");
            Assert.That(Joins(100, onErrand: true), Is.False, "keeps the errand it has");
        }

        [Test]
        public void TheWalkTurnOrdersItsPathAgainAfterEndingAFollow()
        {
            Assert.That(T.ErrandOrdersPath(false, true, true, 0), Is.True,
                "a follow just ended: its tick had replaced the path, so the path is ordered again although the bot is moving on one");
            Assert.That(T.ErrandOrdersPath(true, false, true, 0), Is.True, "a replot");
            Assert.That(T.ErrandOrdersPath(false, false, false, 0), Is.True, "not on a path");
            Assert.That(T.ErrandOrdersPath(false, false, true, 201), Is.True, "the goal moved");
            Assert.That(T.ErrandOrdersPath(false, false, true, 200), Is.False, "already walking there: no new order");
            Assert.That(T.ErrandDistance(true, 111), Is.EqualTo(111f));
            Assert.That(T.ErrandDistance(false, 111), Is.EqualTo(float.MaxValue), "another region is never in reach");
            Assert.That(T.JoinsErrand(true, true, false, true, T.ErrandDistance(true, 26_000), false, false), Is.False);
        }

        [Test]
        public void ABotWalkingBackAfterAReleaseEndsItsErrandAsDied()
        {
            Assert.That(T.ErrandAlive(true, false), Is.True);
            Assert.That(T.ErrandAlive(false, false), Is.False);
            Assert.That(T.ErrandAlive(true, true), Is.False, "alive again at its bind, walking back: the errand is over");
            Vector3 vifil = new(27086, 61284, 10349);
            var plan = T.StartErrandPlan(T.VifilRescue, null, vifil, 0);
            T.ErrandOrder order = T.StepErrand(plan, new T.ErrandObservation(1_000, T.ErrandAlive(true, true), new Vector3(27100, 35000, 14400),
                vifil, 2, false, true));
            Assert.That((order, plan.Reason), Is.EqualTo((T.ErrandOrder.Done, "died")));
        }

        private static string Source()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            const string rel = "source/server/GameServer/bots/autonomous/EpicEncounterTactics.Errands.cs";
            while (dir != null && !File.Exists(Path.Combine(dir, rel))) dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "repository root");
            return File.ReadAllText(Path.Combine(dir, rel)).Replace("\r\n", "\n");
        }

        private static string Between(string text, string from, string to)
        {
            int a = text.IndexOf(from, StringComparison.Ordinal);
            Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
            int b = text.IndexOf(to, a, StringComparison.Ordinal);
            Assert.That(b, Is.GreaterThan(a), to);
            return text.Substring(a, b - a);
        }

        [Test]
        public void TheErrandEndsTheMeleeFollowBeforeItWalks()
        {
            string src = Source();
            string start = Between(src, "public static int StartErrand(", "public static bool ThinkErrand(");
            Assert.Multiple(() =>
            {
                Assert.That(start, Does.Contain("JoinsErrand(bot.IsAlive, bot.IsAutonomousWorldBot, bot.IsPlayerLedGroup,"), "who goes");
                Assert.That(start, Does.Contain("bot.IsReturningAfterRelease, Errands.ContainsKey(bot)))"), "who goes");
                Assert.That(start, Does.Contain(
                    "bot.CurrentRegionID == boss.CurrentRegionID, ErrandDistance(bot.CurrentRegionID == boss.CurrentRegionID, bot.GetDistanceTo(boss)),"),
                    "the member's real distance to the boss decides");
                Assert.That(start, Does.Contain("if (bot.FollowTarget != null) bot.StopFollowing();"), "the start ends the follow");
            });
            string think = Between(src, "public static bool ThinkErrand(", "private static bool ErrandUnderAttack(");
            string walk = Between(think, "case ErrandOrder.Walk:", "case ErrandOrder.Fight:");
            Assert.Multiple(() =>
            {
                Assert.That(think, Does.Contain("ErrandAlive(bot.IsAlive, bot.IsReturningAfterRelease)"), "a released bot ends its errand");
                int stop = walk.IndexOf("if (followed) bot.StopFollowing();", StringComparison.Ordinal);
                int path = walk.IndexOf("bot.PathTo(", StringComparison.Ordinal);
                Assert.That(walk, Does.Contain("bool followed = bot.FollowTarget != null;"));
                Assert.That(stop, Is.GreaterThanOrEqualTo(0).And.LessThan(path), "every walk turn ends the follow before its path order");
                Assert.That(walk, Does.Contain("if (ErrandOrdersPath(replot, followed, bot.IsMovingOnPath, Vector3.Distance(p.LastWalk, to)))"),
                    "and orders the path again after it");
                Assert.That(System.Text.RegularExpressions.Regex.Matches(walk, @"\bfollowed\s*=[^=]").Count, Is.EqualTo(1),
                    "followed is set once, from the follow it ends");
            });
        }
    }
}
