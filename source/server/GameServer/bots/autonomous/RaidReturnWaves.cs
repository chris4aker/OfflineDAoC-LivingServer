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

        /// <summary>A released wave's members are let through for this long at most (then they are returners like any other).</summary>
        public const long ReleaseLatchMilliseconds = 5 * 60_000;

        /// <summary>Owner's answer on #410 (Q2 = A): the wave rule and the trickle break-off apply to every dungeon-route boss. (The
        /// other answer would be <c>EpicEncounterTactics.BurnsBoss(boss)</c>.)</summary>
        public static bool AppliesTo(GameNPC boss) => Applies(boss);

        /// <summary>The Q1 switch's body (settable for tests that keep to the other returner holds).</summary>
        public static Func<GameNPC, bool> Applies = boss => boss != null;

        /// <summary>Owner's answer on #410 (Q1 = A): the trickle also needs the boss to have gone this long without a new low, the
        /// same five minutes as the no-new-low hold (RealmRaidDungeonRoute.TargetNoProgressMilliseconds), so a thin fight that is
        /// still wearing the boss down is left alone.</summary>
        public const long TrickleNoNewLowMilliseconds = RealmRaidDungeonRoute.TargetNoProgressMilliseconds;

        /// <summary>The raid's target call (CallTarget) comes this often; a burned boss's twice as often.</summary>
        public const long CallMilliseconds = 30_000, BurnCallMilliseconds = 15_000;

        /// <summary>The burn call is due (pure): fewer than half the non-healers within reach are on the boss.</summary>
        public static bool BurnWanted(int nonHealersOn, int nonHealersNear) => nonHealersNear > 0 && nonHealersOn * 2 < nonHealersNear;

        /// <summary>Fewer than a party engaged this long makes the fight a trickle.</summary>
        public const long TrickleMilliseconds = 60_000;

        /// <summary>The first minutes of an attempt (the raid is still walking in) never count towards a trickle.</summary>
        public const long TrickleGraceMilliseconds = 2 * 60_000;

        /// <summary>A boss this low is about to die: a thin fight there is left to finish it.</summary>
        public const int TrickleSparedBelowPercent = 10;

        /// <summary>The most trickle break-offs for one encounter; after that the fight goes on as before.</summary>
        public const int MaximumTrickleBreakOffs = 3;

        public const string WhyGathering = "gathering", WhyNoneWaiting = "none-waiting", WhyWaveComplete = "wave-complete",
            WhyFightEnded = "fight-ended", WhyAllReturners = "all-returners", WhyWaitedTooLong = "waited-too-long";

        /// <summary>What the wave rule says this turn: hold the returners at the muster, or let them walk in; and why.</summary>
        public readonly record struct WaveVerdict(bool Hold, string Why);

        /// <summary>
        /// Whether returners to a running boss fight hold at the muster (pure).
        /// <paramref name="bossInCombat"/>: the fight is running. <paramref name="gathered"/>: living returners standing at the
        /// muster. <paramref name="pending"/>: every living returner not yet let in (gathered, walking, or still in town).
        /// <paramref name="alive"/>: every living raider of the attempt. <paramref name="waitedMilliseconds"/>: how long this
        /// wave has waited (the clock starts with its first returner and starts again at each release).
        /// </summary>
        public static WaveVerdict DecideWave(bool bossInCombat, int gathered, int pending, int alive, long waitedMilliseconds)
        {
            if (!bossInCombat) return new(false, WhyFightEnded);
            if (pending <= 0) return new(false, WhyNoneWaiting);
            if (gathered >= Party) return new(false, WhyWaveComplete);
            if (pending >= alive) return new(false, WhyAllReturners);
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
            int bossHealthPercent, int breakOffsSoFar, long sinceNewLowMilliseconds = long.MaxValue)
        {
            bool applies = attemptMilliseconds >= TrickleGraceMilliseconds && alive >= Party &&
                           bossHealthPercent > TrickleSparedBelowPercent && breakOffsSoFar < MaximumTrickleBreakOffs &&
                           sinceNewLowMilliseconds >= TrickleNoNewLowMilliseconds;
            if (!applies || engaged >= Party) return (0, false);
            if (since <= 0) return (Math.Max(1, now), false);
            return (since, now - since >= TrickleMilliseconds);
        }
    }
}
