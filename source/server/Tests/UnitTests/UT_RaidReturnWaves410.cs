using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #410 (owner's decision 1A, 2026-12-11): return waves and the trickle break-off (RaidReturnWaves, pure). Tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_RaidReturnWaves410
    {
        private const long Second = 1000;

        [Test]
        public void Holds_below_a_party()
        {
            for (int waiting = 1; waiting < RaidReturnWaves.Party; waiting++)
            {
                var v = RaidReturnWaves.DecideWave(true, waiting, 60, 10 * Second, -1);
                Assert.That(v.Hold, Is.True, $"{waiting} waiting");
                Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyGathering));
            }
        }

        [Test]
        public void Releases_at_a_party()
        {
            var v = RaidReturnWaves.DecideWave(true, 8, 60, 0, -1);
            Assert.That(v.Hold, Is.False);
            Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyWaveComplete));
            Assert.That(RaidReturnWaves.GoesInAsWave(v.Why), Is.True);
        }

        [Test]
        public void Releases_when_the_fight_ends()
        {
            var v = RaidReturnWaves.DecideWave(false, 3, 60, 0, -1);
            Assert.That(v.Hold, Is.False);
            Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyFightEnded));
        }

        [Test]
        public void Releases_when_everyone_alive_is_a_returner()
        {
            var v = RaidReturnWaves.DecideWave(true, 3, 3, 0, -1);
            Assert.That(v.Hold, Is.False);
            Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyAllReturners));
        }

        [Test]
        public void Nothing_waiting_holds_nothing_and_a_long_wait_releases()
        {
            Assert.That(RaidReturnWaves.DecideWave(true, 0, 60, 0, -1).Hold, Is.False);
            Assert.That(RaidReturnWaves.DecideWave(true, 2, 60, RaidReturnWaves.MaximumWaitMilliseconds, -1).Why,
                Is.EqualTo(RaidReturnWaves.WhyWaitedTooLong));
        }

        [Test]
        public void A_released_wave_stays_released_for_its_stragglers_until_the_latch_ends()
        {
            Assert.That(RaidReturnWaves.DecideWave(true, 2, 60, 0, 30 * Second).Hold, Is.False);
            Assert.That(RaidReturnWaves.DecideWave(true, 2, 60, 0, RaidReturnWaves.ReleaseLatchMilliseconds).Hold, Is.True);
        }

        [Test]
        public void Trickle_fires_after_a_minute_below_a_party()
        {
            long now = 10 * 60 * Second, since = 0;
            bool due;
            (since, due) = RaidReturnWaves.NextTrickle(since, now, 5, 60, 5 * 60 * Second, 50, 0);
            Assert.That(due, Is.False);
            Assert.That(since, Is.EqualTo(now));
            (since, due) = RaidReturnWaves.NextTrickle(since, now + 59 * Second, 5, 60, 6 * 60 * Second, 50, 0);
            Assert.That(due, Is.False);
            (_, due) = RaidReturnWaves.NextTrickle(since, now + 60 * Second, 5, 60, 6 * 60 * Second, 50, 0);
            Assert.That(due, Is.True);
        }

        [Test]
        public void Trickle_clock_resets_when_engaged_recovers()
        {
            long now = 10 * 60 * Second;
            var (since, _) = RaidReturnWaves.NextTrickle(0, now, 5, 60, 5 * 60 * Second, 50, 0);
            (since, bool due) = RaidReturnWaves.NextTrickle(since, now + 40 * Second, 8, 60, 5 * 60 * Second, 50, 0);
            Assert.That(since, Is.EqualTo(0));
            Assert.That(due, Is.False);
            (_, due) = RaidReturnWaves.NextTrickle(since, now + 80 * Second, 5, 60, 5 * 60 * Second, 50, 0);
            Assert.That(due, Is.False, "a new dip starts a new minute");
        }

        [Test]
        public void Trickle_is_spared_in_the_walk_in_near_death_with_no_raid_left_and_after_the_cap()
        {
            long now = 10 * 60 * Second, old = now - 2 * 60 * Second;
            Assert.That(RaidReturnWaves.NextTrickle(old, now, 2, 60, RaidReturnWaves.TrickleGraceMilliseconds - 1, 50, 0).Due, Is.False);
            Assert.That(RaidReturnWaves.NextTrickle(old, now, 2, 60, 5 * 60 * Second, RaidReturnWaves.TrickleSparedBelowPercent, 0).Due, Is.False);
            Assert.That(RaidReturnWaves.NextTrickle(old, now, 2, 7, 5 * 60 * Second, 50, 0).Due, Is.False);
            Assert.That(RaidReturnWaves.NextTrickle(old, now, 2, 60, 5 * 60 * Second, 50, RaidReturnWaves.MaximumTrickleBreakOffs).Due, Is.False);
            Assert.That(RaidReturnWaves.NextTrickle(old, now, 2, 60, 5 * 60 * Second, 50, 0).Due, Is.True);
        }
    }
}
