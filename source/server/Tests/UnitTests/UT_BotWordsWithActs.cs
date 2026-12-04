using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #486 (realism 3b): a gamebot's own "brb" holds it still for the time it named, its "back" ends that, and a fight
    /// in its group or a hit ends it at once. Pure rules plus the note the bot chat paths call. Tests only: nothing here
    /// has been seen in game.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_BotWordsWithActs
    {
        [SetUp, TearDown]
        public void Forget() => BotWordsWithActs.Clear();

        [TestCase("afk 5", 5)]
        [TestCase("brb 2 min", 2)]
        [TestCase("brb in 10", 10)]
        [TestCase("afk 10m", 10)]
        [TestCase("brb 1 minute, phone", 1)]
        [TestCase("afk 30", 15)] // capped at the time a "back" still fits after a "brb"
        public void A_named_time_is_the_time_away(string line, int minutes)
        {
            Assert.That(BotWordsWithActs.IdleMilliseconds(line, 7, 1_000), Is.EqualTo(minutes * 60_000L));
        }

        [Test]
        public void An_unnamed_brb_is_half_a_minute_to_three_minutes_and_differs_by_bot()
        {
            var seen = new System.Collections.Generic.HashSet<long>();
            for (long bot = 1; bot <= 50; bot++)
            {
                long idle = BotWordsWithActs.IdleMilliseconds("brb, doorbell", bot, 123_456);
                Assert.That(idle, Is.InRange(BotWordsWithActs.MinIdleMs, BotWordsWithActs.MaxUnnamedIdleMs));
                seen.Add(idle);
            }
            Assert.That(seen.Count, Is.GreaterThan(10), "not one fixed length for every bot");
            Assert.That(BotWordsWithActs.IdleMilliseconds("brb, doorbell", 9, 5), Is.EqualTo(BotWordsWithActs.IdleMilliseconds("brb, doorbell", 9, 5)),
                "the same bot and time give the same length");
        }

        [TestCase("back")]
        [TestCase("did you see that attack")]
        [TestCase("lol")]
        [TestCase("")]
        [TestCase(null)]
        public void A_line_without_brb_holds_nobody(string line)
        {
            Assert.That(BotWordsWithActs.IdleMilliseconds(line, 7, 1_000), Is.EqualTo(0));
        }

        [Test]
        public void The_bots_own_brb_is_noted_and_its_back_ends_it()
        {
            BotWordsWithActs.NoteOwnLine(42, "brb, kettle", 1_000);
            Assert.That(BotWordsWithActs.IsNoted(42), Is.True, "brb: away");
            BotWordsWithActs.NoteOwnLine(42, "lol nice", 2_000);
            Assert.That(BotWordsWithActs.IsNoted(42), Is.True, "other talk changes nothing");
            BotWordsWithActs.NoteOwnLine(42, "back", 3_000);
            Assert.That(BotWordsWithActs.IsNoted(42), Is.False, "back: here again");
        }

        [Test]
        public void Only_the_group_line_to_the_players_group_is_wired()
        {
            // The /group chatter (a group with a real player) notes the hold; /say and /faction field talk only note the away
            // time for "back" (AutonomousChatEngagement.NoteGroupLine), never a hold.
            AutonomousChatEngagement.NoteGroupLine(77, "afk 3", 10_000);
            Assert.That(BotWordsWithActs.IsNoted(77), Is.False, "field talk is talk");
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "GameServer", "bots", "autonomous")))
                dir = System.IO.Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string chatter = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "GameServer", "bots", "autonomous", "AutonomousBotGroupChatter.cs"));
            Assert.That(chatter, Does.Contain("BotWordsWithActs.NoteOwnLine(bot, text, GameLoop.GameLoopTime);"));
        }

        [Test]
        public void It_holds_until_its_time_unless_the_group_fights_or_it_is_hit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BotWordsWithActs.Holds(60_000, 30_000, groupFighting: false, hit: false), Is.True, "away");
                Assert.That(BotWordsWithActs.Holds(60_000, 59_999, false, false), Is.True, "just before its time");
                Assert.That(BotWordsWithActs.Holds(60_000, 60_000, false, false), Is.False, "its time is up");
                Assert.That(BotWordsWithActs.Holds(60_000, 30_000, groupFighting: true, hit: false), Is.False, "the group fights: back at once");
                Assert.That(BotWordsWithActs.Holds(60_000, 30_000, groupFighting: false, hit: true), Is.False, "hit: back at once");
                Assert.That(BotWordsWithActs.Holds(0, 30_000, false, false), Is.False, "never said brb");
            });
        }

        [Test]
        public void In_a_players_group_it_follows_and_elsewhere_it_stands_still()
        {
            // Owner decision A (2026-12-04, #486): a player on /follow when afk.
            Assert.That(BotWordsWithActs.KindFor(inPlayersGroup: true), Is.EqualTo(BotWordsWithActs.AwayKind.FollowOnly));
            Assert.That(BotWordsWithActs.KindFor(inPlayersGroup: false), Is.EqualTo(BotWordsWithActs.AwayKind.StandStill));
        }

        [Test]
        public void The_brain_follows_without_fighting_while_away_in_a_players_group()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "GameServer", "bots")))
                dir = System.IO.Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string brain = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "GameServer", "bots", "BotBrain.cs"));
            int away = brain.IndexOf("switch (BotWordsWithActs.Away(BotBody))", System.StringComparison.Ordinal);
            Assert.That(away, Is.GreaterThan(0), "Think asks before any follow, pull, fight or cast of the turn");
            string block = brain.Substring(away, 400);
            Assert.That(block, Does.Contain("case BotWordsWithActs.AwayKind.FollowOnly:").And.Contain("AwayFollow();"));
            int follow = brain.IndexOf("private void AwayFollow()", System.StringComparison.Ordinal);
            Assert.That(brain.Substring(follow, 300), Does.Contain("FollowFormation();").And.Not.Contain("Attack").And.Not.Contain("Cast"));
        }

        [Test]
        public void Only_a_free_gamebot_is_held()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BotWordsWithActs.Applies(autonomousGamebot: true, companion: false, mustNotWait: false), Is.True);
                Assert.That(BotWordsWithActs.Applies(true, companion: true, mustNotWait: false), Is.False, "a companion never");
                Assert.That(BotWordsWithActs.Applies(false, false, false), Is.False, "not a gamebot");
                Assert.That(BotWordsWithActs.Applies(true, false, mustNotWait: true), Is.False, "a stablemaster route, siege job or relic");
            });
        }
    }
}
