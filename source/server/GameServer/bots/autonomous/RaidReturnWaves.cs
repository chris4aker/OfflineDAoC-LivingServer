using System;

namespace DOL.GS
{
    /// <summary>
    /// #410 (owner's decision 1A, 2026-12-11): return waves and the trickle break-off, the pure rules. The overnight PC log
    /// (summoners-hibernia.4, 81 minutes) showed Summoner Roesia ground down by a trickle: after the opening pull took her to 26%
    /// in 18 minutes, raiders died and came back one by one into the running fight (median 63 alive, median 9 engaged, median
    /// distance 3,000-14,000), 1,642 deaths, and she sat at 22-30% for an hour. A raid of 2003 would wipe, rebuff and go again.
    /// <list type="bullet">
    /// <item><b>Waves.</b> Raiders coming back to a running fight wait at the muster until a whole party of them has gathered
    /// (<see cref="Party"/>), or the fight has ended, or every living raider is a returner, then go in together
    /// (<see cref="DecideWave"/>).</item>
    /// <item><b>Trickle.</b> Fewer than a whole party on the boss for <see cref="TrickleMilliseconds"/> while the attempt
    /// runs: the raid breaks off, the boss resets, everyone regroups at the muster and pulls again (<see cref="NextTrickle"/>).</item>
    /// </list>
    /// Logic only; RealmRaidDungeonRoute applies it. Tests only until seen in a PC log.
    /// </summary>
    public static class RaidReturnWaves
    {
        /// <summary>A whole party: the smallest wave, and the fewest on the boss before the fight is a trickle.</summary>
        public const int Party = 8;

        /// <summary>A returner waits at most this long for the wave to fill (a stuck wave never holds the raid for good).</summary>
        public const long MaximumWaitMilliseconds = 8 * 60_000;

        /// <summary>After a wave is released it stays released this long (the wave walks in whole, the stragglers join it).</summary>
        public const long ReleaseLatchMilliseconds = 5 * 60_000;

        /// <summary>Fewer than a party engaged this long makes the fight a trickle.</summary>
        public const long TrickleMilliseconds = 60_000;

        /// <summary>The first minutes of an attempt (the raid is still walking in) never count towards a trickle.</summary>
        public const long TrickleGraceMilliseconds = 2 * 60_000;

        /// <summary>A boss this low is about to die: a thin fight there is left to finish it.</summary>
        public const int TrickleSparedBelowPercent = 10;

        /// <summary>The most trickle break-offs for one encounter; after that the fight goes on as before.</summary>
        public const int MaximumTrickleBreakOffs = 3;

        public const string WhyGathering = "gathering", WhyNoneWaiting = "none-waiting", WhyWaveComplete = "wave-complete",
            WhyFightEnded = "fight-ended", WhyAllReturners = "all-returners", WhyWaitedTooLong = "waited-too-long",
            WhyReleased = "released";

        /// <summary>What the wave rule says this turn: hold the returners at the muster, or let them walk in; and why.</summary>
        public readonly record struct WaveVerdict(bool Hold, string Why);

        /// <summary>
        /// Whether returners to a running boss fight hold at the muster (pure).
        /// <paramref name="bossInCombat"/>: the fight is running. <paramref name="waiting"/>: living returners gathered (outside the
        /// dungeon or at the muster). <paramref name="alive"/>: every living raider of the attempt, returners included.
        /// <paramref name="waitedMilliseconds"/>: how long the oldest waiting returner has waited. <paramref name="sinceReleaseMilliseconds"/>:
        /// since a wave was last released (negative: none), which keeps the wave and its stragglers going in for
        /// <see cref="ReleaseLatchMilliseconds"/>.
        /// </summary>
        public static WaveVerdict DecideWave(bool bossInCombat, int waiting, int alive, long waitedMilliseconds,
            long sinceReleaseMilliseconds)
        {
            if (!bossInCombat) return new(false, WhyFightEnded);
            if (waiting <= 0) return new(false, WhyNoneWaiting);
            if (sinceReleaseMilliseconds >= 0 && sinceReleaseMilliseconds < ReleaseLatchMilliseconds) return new(false, WhyReleased);
            if (waiting > Party) return new(false, WhyWaveComplete);
            if (waiting >= alive) return new(false, WhyAllReturners);
            if (waitedMilliseconds >= MaximumWaitMilliseconds) return new(false, WhyWaitedTooLong);
            return new(true, WhyGathering);
        }

        /// <summary>The wave is released by its own fullness (not by the fight ending, or by there being no one waiting): the
        /// rows say "wave" and its size for these (pure).</summary>
        public static bool GoesInAsWave(string why) =>
            why is WhyWaveComplete or WhyAllReturners or WhyWaitedTooLong;

        /// <summary>
        /// The trickle clock's turn (pure): returns the new "below a party since" tick (0: not below) and whether the raid breaks
        /// off now. <paramref name="engaged"/>: raiders alive, in combat and within reach of the boss (RAID_FIGHT_SAMPLE's engaged).
        /// <paramref name="alive"/>: every living raider (below a party alive there is nothing to regroup).
        /// <paramref name="attemptMilliseconds"/>: how long the attempt has run. <paramref name="breakOffsSoFar"/>: this
        /// encounter's trickle break-offs.
        /// </summary>
        public static (long Since, bool Due) NextTrickle(long since, long now, int engaged, int alive, long attemptMilliseconds,
            int bossHealthPercent, int breakOffsSoFar)
        {
            bool applies = attemptMilliseconds >= TrickleGraceMilliseconds && alive >= Party &&
                           bossHealthPercent > TrickleSparedBelowPercent && breakOffsSoFar < MaximumTrickleBreakOffs;
            if (!applies || engaged >= Party) return (0, false);
            if (since <= 0) return (Math.Max(1, now), false);
            return (since, now - since > TrickleMilliseconds * 2);
        }
    }
}
