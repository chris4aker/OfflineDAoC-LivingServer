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
        public void Holds_below_a_party_gathered()
        {
            for (int gathered = 0; gathered < RaidReturnWaves.Party; gathered++)
            {
                var v = RaidReturnWaves.DecideWave(true, gathered, 12, 60, 10 * Second);
                Assert.That(v.Hold, Is.True, $"{gathered} gathered of 12 pending");
                Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyGathering));
            }
        }

        [Test]
        public void Releases_when_a_party_has_gathered()
        {
            var v = RaidReturnWaves.DecideWave(true, 8, 9, 60, 0);
            Assert.That(v.Hold, Is.False);
            Assert.That(v.Why, Is.EqualTo(RaidReturnWaves.WhyWaveComplete));
            Assert.That(RaidReturnWaves.GoesInAsWave(v.Why), Is.True);
        }

        [Test]
        public void Releases_when_the_fight_ends_and_when_nobody_waits()
        {
            Assert.That(RaidReturnWaves.DecideWave(false, 3, 3, 60, 0).Why, Is.EqualTo(RaidReturnWaves.WhyFightEnded));
            Assert.That(RaidReturnWaves.DecideWave(true, 0, 0, 60, 0), Is.EqualTo(new RaidReturnWaves.WaveVerdict(false, RaidReturnWaves.WhyNoneWaiting)));
        }

        [Test]
        public void Releases_when_everyone_alive_is_a_returner_or_the_wave_waited_too_long()
        {
            var all = RaidReturnWaves.DecideWave(true, 1, 3, 3, 0);
            Assert.That(all.Hold, Is.False);
            Assert.That(all.Why, Is.EqualTo(RaidReturnWaves.WhyAllReturners));
            Assert.That(RaidReturnWaves.DecideWave(true, 2, 5, 60, RaidReturnWaves.MaximumWaitMilliseconds - 1).Hold, Is.True);
            Assert.That(RaidReturnWaves.DecideWave(true, 2, 5, 60, RaidReturnWaves.MaximumWaitMilliseconds).Why,
                Is.EqualTo(RaidReturnWaves.WhyWaitedTooLong));
        }

        [Test]
        public void The_burn_wants_fewer_than_half_of_the_non_healers_near_the_boss_on_her_and_comes_twice_as_often()
        {
            Assert.That(RaidReturnWaves.BurnWanted(3, 8), Is.True);
            Assert.That(RaidReturnWaves.BurnWanted(4, 8), Is.False);
            Assert.That(RaidReturnWaves.BurnWanted(0, 0), Is.False);
            Assert.That(RaidReturnWaves.BurnCallMilliseconds * 2, Is.EqualTo(RaidReturnWaves.CallMilliseconds));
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

        [Test]
        public void Trickle_waits_for_five_minutes_without_a_new_low()
        {
            long now = 10 * 60 * Second, since = now - 2 * 60 * Second, five = RaidReturnWaves.TrickleNoNewLowMilliseconds;
            Assert.That(five, Is.EqualTo(5 * 60 * Second));
            Assert.That(RaidReturnWaves.NextTrickle(since, now, 2, 60, 9 * 60 * Second, 50, 0, five - 1).Due, Is.False,
                "a new low within five minutes: the thin fight is still winning");
            Assert.That(RaidReturnWaves.NextTrickle(since, now, 2, 60, 9 * 60 * Second, 50, 0, five).Due, Is.True);
        }
    }
}
