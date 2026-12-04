using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    [TestFixture]
    public class UT_BotWordsWithActs
    {
        [Test]
        public void Saying_brb_triggers_idle()
        {
            long now = 100_000;
            long idleUntil = now + BotWordsWithActs.MinIdleMs;
            Assert.That(BotWordsWithActs.IsIdle(idleUntil, now), Is.True, "idle right after brb");
            Assert.That(BotWordsWithActs.IsIdle(idleUntil, now + BotWordsWithActs.MinIdleMs - 1), Is.True, "still idle just before expiry");
            Assert.That(BotWordsWithActs.IsIdle(idleUntil, now + BotWordsWithActs.MinIdleMs), Is.False, "expired");
        }

        [Test]
        public void Saying_back_clears_idle()
        {
            long idleUntil = 200_000;
            long now = 100_000;
            Assert.That(BotWordsWithActs.IsIdle(idleUntil, now), Is.True, "idle");
            Assert.That(BotWordsWithActs.IsIdle(0, now), Is.False, "back clears idle");
        }

        [Test]
        public void Idle_has_a_maximum_duration()
        {
            Assert.That(BotWordsWithActs.MaxIdleMs, Is.GreaterThan(BotWordsWithActs.MinIdleMs));
            Assert.That(BotWordsWithActs.MaxIdleMs, Is.EqualTo(5 * 60_000));
        }

        [Test]
        public void Not_idle_when_no_property_set()
        {
            Assert.That(BotWordsWithActs.IsIdle(0, 100_000), Is.False);
            Assert.That(BotWordsWithActs.IsIdle(-1, 100_000), Is.False);
        }

        [Test]
        public void Mutation_removing_idle_makes_brb_not_idle()
        {
            long now = 100_000;
            Assert.That(BotWordsWithActs.IsIdle(now + 10_000, now), Is.True);
            Assert.That(BotWordsWithActs.IsIdle(0, now), Is.False);
        }
    }
}
