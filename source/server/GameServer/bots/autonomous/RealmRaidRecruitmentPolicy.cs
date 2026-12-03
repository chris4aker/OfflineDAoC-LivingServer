using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.ServerProperties;

namespace DOL.GS;

public static class RealmRaidRecruitmentPolicy
{
    public const int MaximumBots = 300;
    public const int MaximumParties = (MaximumBots + 7) / 8;
    public const int AutonomousMinimumPresent = 200;
    public const int MinimumParties = AutonomousMinimumPresent / 8;
    public const long AutonomousMinimumStagingMilliseconds = 15 * 60_000L;
    public const long AutonomousStagingLimitMilliseconds = 90 * 60_000L;
    public const long BattleMilliseconds = 4 * 60 * 60_000L;
    public const double NewEventChance = .20;
    public const double JoinExistingChance = .95;

    // Automatic raids sized to the roster (2026-10-19 audit): with 150 level-50 bots per realm, about 110 online and
    // 30 of them on group PvE, the fixed 200 meant no dragon, epic or neutral raid ever started on the owner's server.
    [ServerProperty("autonomous", "realm_raid_minimum_bots",
        "Automatic realm raids (dragons, epic dungeons, Summoner's Hall, Darkness Falls): level-50 bots that must be staged before the raid goes in. 0 (default) = half the realm's online level-50 bots, at least 40 and at most the encounter's period size (40-120, docs/RAID-SIZES.md), then sized by its wins and losses. Forced raids are unchanged.", 0)]
    public static int MinimumBotsSetting = 0;

    [ServerProperty("autonomous", "realm_raid_schedule_minutes",
        "Each realm opens an automatic realm raid on this schedule, rotating dragon, epic dungeon and neutral raid (0 = no schedule: raids only start when an eight-bot party happens to choose one). 240 since 1.2 (it was 150): every raid now has its tale and its call, and four hours leaves the realm quiet time between them.", 240)]
    public static int ScheduleMinutes = 240;

    // The tale, then the call (the owner's idea, 2026-11-12; AutonomousRealmRaid.Call.cs).
    [ServerProperty("autonomous", "realm_raid_tale_first",
        "Before a realm's raid forms, the realm's storyteller tells that boss's tale in /faction; when the tale ends the realm is called (the large line across the screen and a horn) and only then are bots recruited. The realm's own raids and raids forced from the launcher, while a player of that realm is in the game. False: raids form at once.", true)]
    public static bool TaleFirst = true;

    [ServerProperty("autonomous", "realm_raid_call_horn_sound",
        "Client sound id played to the realm's players when a raid is called (0 = none). 219 is the horn of a keep's defence.", 219)]
    public static int CallHornSound = 219;

    /// <summary>A raid's tale that has not started this long after the raid came due is given up: the call goes out without it.</summary>
    public const long TaleStartPatienceMs = 6 * 60_000L;
    /// <summary>A raid's tale still running this long after it started does not hold the raid any longer.</summary>
    public const long TaleMaxMs = 12 * 60_000L;

    public enum RaidCallStep { Wait, CallWithoutTale, CallTaleRanLong }

    /// <summary>What a raid waiting for its tale does now: wait for the tale to start and end, or call the realm anyway.</summary>
    public static RaidCallStep CallStep(long now, long asked, bool taleStarted, long taleStartedAt) =>
        !taleStarted ? now - asked >= TaleStartPatienceMs ? RaidCallStep.CallWithoutTale : RaidCallStep.Wait
        : now - taleStartedAt >= TaleMaxMs ? RaidCallStep.CallTaleRanLong : RaidCallStep.Wait;

    /// <summary>The call across the screen of the realm's players when its raid forms.</summary>
    public static string CallLine(string realmName, string raidName, string hubName) =>
        $"The horn sounds: {realmName} marches on {raidName}! Gather at {hubName}.";

    public const int MinimumScaledBots = 40;
    /// <summary>
    /// The fewest an automatic raid is sized to or goes in short with: three full parties. With the period sizes
    /// (2026-11-04: 40-120 instead of 120-200) the old minimum of 40 left a 70-bot dragon raid at 57% for a short start
    /// and one trimmed to 49 at 82%, so "half the raid" no longer meant half.
    /// </summary>
    public const int MinimumRaidBots = 24;
    /// <summary>Planned parties an automatic raid holds at once while it recruits.</summary>
    public const int AutomaticPlannedParties = 3;
    /// <summary>The smallest whole PvE party that may join an automatic raid.</summary>
    public const int MinimumJoiningParty = 5;
    public const double ScaledShare = 0.5;

    /// <summary>Level-50 bots an automatic raid must stage before it goes in.</summary>
    public static int RequiredBots(int onlineLevelFifty, int suggested, int setting)
    {
        int ceiling = Math.Clamp(suggested, MinimumScaledBots, MaximumBots);
        if (setting > 0) return Math.Clamp(setting, 8, MaximumBots);
        return Math.Clamp((int)Math.Round(onlineLevelFifty * ScaledShare), MinimumScaledBots, ceiling);
    }

    /// <summary>A scaled raid recruits a quarter above what it needs, in whole parties, so late losses don't stall it (a full 200 raid keeps the 300 cap).</summary>
    public static int RecruitCap(int required) => required >= AutonomousMinimumPresent ? MaximumBots
        : Math.Min(MaximumBots, (required * 5 / 4 + 7) / 8 * 8);

    // ---- Win-rate sizing (owner 2026-10-19: "mostly successful... high stakes but not a guarantee", about 2 in 3) ----
    // 2026-11-04: the full size is the period's comfortable raid (docs/RAID-SIZES.md). "If it keeps winning easily, it
    // needs fewer bots next time, so the stakes stay up." The bosses are never touched: the lever is the raid's own size.
    // The other lever is the Epic Special Forces (AutonomousEpicSpecialForces): the help a raid gets after a wipe, from
    // the same record. Size sets the stakes; the Special Forces answer a loss.
    // 2026-11-05 (owner, after a night of 1 win in 7 on the test copy: bots play well below 2003 players): every raid
    // starts at 125% of its period size.
    // 1.2.3 (#858, owner 2026-11-29 and decisions 2A/3A of 2026-12-01): the auto-size steers each raid row toward about two
    // wins in three. One percent per raid row, carried on in the world's raid ledger from the size the last raid ran at:
    // a win without the Special Forces trims 5 points, a loss (a defeat, or a time-out after a wipe) adds 10, a win that
    // needed the Special Forces adds 5 (a win, but only just). With -5 and +10 it stops moving where p * 5 = (1 - p) * 10,
    // p = 2/3. Never under 100% of the period size (2A; it was 70%), never over twice it (200%) or the realm's 300. A
    // time-out without a wipe, a raid under strength, a failed rally or a restart is no result and leaves it where it is.
    // This is the auto-size around SuggestedBots, not the period size: RaidPeriodSizes and its raise rule are unchanged.

    [ServerProperty("autonomous", "realm_raid_target_win_percent",
        "Switches the automatic realm raids' auto-size on or off: any value but 0 means on, 0 means off (every automatic raid recruits its starting size). The value sets no win rate: the steps (realm_raid_win_trim_percent, realm_raid_loss_add_percent, realm_raid_special_forces_win_add_percent) do, about two wins in three with the defaults. Bosses are never weakened.", 67)]
    public static int TargetWinPercentSetting = 67;

    [ServerProperty("autonomous", "realm_raid_smallest_size_percent",
        "The smallest an automatic realm raid that keeps winning gets, as a percentage of its full size (its period size, or what realm_raid_minimum_bots and the roster give it). Never under 100: a raid never goes below the size the period raids used (owner, 2026-12-01).", 100)]
    public static int SmallestSizePercentSetting = 100;

    [ServerProperty("autonomous", "realm_raid_largest_size_percent",
        "The largest an automatic realm raid that keeps losing gets, as a percentage of its full size (its period size), at most 200 and never above 300 bots. Bosses are never weakened: a raid that keeps losing gets bigger instead.", 200)]
    public static int LargestSizePercentSetting = 200;

    [ServerProperty("autonomous", "realm_raid_start_size_percent",
        "The size an automatic realm raid starts at before it has any wins or losses, as a percentage of its full size (its period size, docs/RAID-SIZES.md); kept between the smallest and largest size.", 125)]
    public static int StartSizePercentSetting = 125;

    [ServerProperty("autonomous", "realm_raid_win_trim_percent",
        "Points of its full size an automatic realm raid loses for each win at its encounter that did not need the Epic Special Forces (with a loss adding 10, the size settles at about two wins in three).", 5)]
    public static int WinTrimPercentSetting = 5;

    [ServerProperty("autonomous", "realm_raid_loss_add_percent",
        "Points of its full size an automatic realm raid gains for each loss at its encounter (a defeat, or a time-out after a wipe). A time-out without a wipe or a raid under strength changes nothing.", 10)]
    public static int LossAddPercentSetting = 10;

    [ServerProperty("autonomous", "realm_raid_special_forces_win_add_percent",
        "Points of its full size an automatic realm raid gains for a win that needed the Epic Special Forces (a win, but only just).", 5)]
    public static int SpecialForcesWinAddPercentSetting = 5;

    /// <summary>The sizing rules, made safe: target 50-90% (0 = off), smallest 100-200% (never under the period size,
    /// owner 2026-12-01), largest 100-200% and never under the smallest (twice the period size, docs/RAID-SIZES.md), win
    /// trim 1-25 points, loss 1-50, a win with the Special Forces 0-25, start between the smallest and the largest.</summary>
    public readonly record struct SizingRules(int TargetWinPercent, int SmallestPercent, int LargestPercent, int WinTrimPercent,
        int StartPercent = 100, int LossAddPercent = 10, int SpecialForcesWinAddPercent = 5)
    {
        public const int Floor = 100;
        public const int Ceiling = 200;
        public static readonly SizingRules Default = new(67, 100, 200, 5, 125, 10, 5);
        public bool On => TargetWinPercent > 0;
        public SizingRules Normalized()
        {
            int smallest = Math.Clamp(SmallestPercent, Floor, Ceiling);
            int largest = Math.Clamp(LargestPercent, smallest, Ceiling);
            return new(TargetWinPercent <= 0 ? 0 : Math.Clamp(TargetWinPercent, 50, 90), smallest, largest,
                Math.Clamp(WinTrimPercent, 1, 25), Math.Clamp(StartPercent, smallest, largest), Math.Clamp(LossAddPercent, 1, 50),
                Math.Clamp(SpecialForcesWinAddPercent, 0, 25));
        }

        /// <summary>Normalized, with the largest size also kept to the realm's 300 bots for a raid of
        /// <paramref name="periodSize"/> (0 = no period size known: only the percentage limits).</summary>
        public SizingRules ForPeriodSize(int periodSize)
        {
            SizingRules rules = Normalized();
            if (periodSize <= 0) return rules;
            int largest = Math.Max(rules.SmallestPercent, Math.Min(rules.LargestPercent, MaximumBots * 100 / periodSize));
            return rules with { LargestPercent = largest, StartPercent = Math.Clamp(rules.StartPercent, rules.SmallestPercent, largest) };
        }

        /// <summary>The win share the steps settle at with no Special Forces wins: loss / (win + loss), 2/3 for -5 and +10.</summary>
        public double SettlesAt => (double)LossAddPercent / (LossAddPercent + WinTrimPercent);
    }

    public static SizingRules RulesFromSettings() =>
        new SizingRules(TargetWinPercentSetting, SmallestSizePercentSetting, LargestSizePercentSetting, WinTrimPercentSetting,
            StartSizePercentSetting, LossAddPercentSetting, SpecialForcesWinAddPercentSetting).Normalized();

    /// <summary>What a raid's result does to its auto-size (#858).</summary>
    public enum AutoSizeReason { NoResult, Win, WinWithSpecialForces, Loss }

    /// <summary>A result's reason: a win without the Special Forces, a win that needed them, a loss (a defeat or a
    /// time-out after a wipe), or no result (a time-out without a wipe, a loss under strength, a failed rally, a restart,
    /// a stopped raid: a fault or logistics, not a fight result).</summary>
    public static AutoSizeReason ReasonOf(RaidResult result) =>
        AutonomousEpicSpecialForces.IsWin(result.Outcome) ? result.WithSpecialForces ? AutoSizeReason.WinWithSpecialForces : AutoSizeReason.Win
        : AutonomousEpicSpecialForces.IsLoss(result.Outcome) ? AutoSizeReason.Loss : AutoSizeReason.NoResult;

    /// <summary>Points a result moves the auto-size by (before the limits): -5 a win, +5 a win with the Special Forces,
    /// +10 a loss, 0 no result.</summary>
    public static int StepOf(AutoSizeReason reason, SizingRules rules) => reason switch
    {
        AutoSizeReason.Win => -rules.WinTrimPercent,
        AutoSizeReason.WinWithSpecialForces => rules.SpecialForcesWinAddPercent,
        AutoSizeReason.Loss => rules.LossAddPercent,
        _ => 0,
    };

    /// <summary>
    /// The raid's size as a percentage of its full size, from its encounter's results (oldest first): it starts at the
    /// starting size (125% of the period size by default) and each result steps it (<see cref="StepOf"/>), never past
    /// the limits.
    /// </summary>
    public static double SizePercent(IEnumerable<string> outcomesOldestFirst, SizingRules rules) =>
        SizePercentOf((outcomesOldestFirst ?? []).Select(o => (RaidResult)o), rules);

    /// <summary>
    /// As <see cref="SizePercent"/>, but a result that says what size the raid ran at (<see cref="RaidResult.SizePercent"/>,
    /// from its ledger row) carries on from that size. So the size never depends on which results are still in the
    /// record, and the auto-size survives a restart: it is the last raid's stored size and that raid's step. A world that
    /// ran an older build carries on from its last stored size the same way (kept within today's limits), and a raid row
    /// with no stored size starts at the starting size.
    /// </summary>
    public static double SizePercentOf(IEnumerable<RaidResult> resultsOldestFirst, SizingRules rules)
    {
        rules = rules.Normalized();
        return SizePercentOfNormalized(resultsOldestFirst, rules);
    }

    private static double SizePercentOfNormalized(IEnumerable<RaidResult> resultsOldestFirst, SizingRules rules)
    {
        double percent = rules.StartPercent;
        if (!rules.On) return percent;
        foreach (RaidResult result in resultsOldestFirst ?? [])
        {
            AutoSizeReason reason = ReasonOf(result);
            if (reason == AutoSizeReason.NoResult) continue;
            percent = Math.Clamp((result.SizePercent ?? percent) + StepOf(reason, rules), rules.SmallestPercent, rules.LargestPercent);
        }
        return percent;
    }

    /// <summary>The attempts the rolling win rate of the auto-size row is over.</summary>
    public const int RollingAttempts = 6;

    /// <summary>One move of a raid row's auto-size (REALM_RAID_AUTOSIZE, #858): the size before and after a raid's result,
    /// why, and the wins in its last <see cref="RollingAttempts"/> counted results.</summary>
    public sealed record AutoSizeMove(string RaidId, string Outcome, AutoSizeReason Reason, double Old, double New,
        int RecentWins, int RecentAttempts, SizingRules Rules)
    {
        public bool Moved => Math.Abs(New - Old) > 1e-9;
        /// <summary>The limit the step ran into: "floor", "cap", or "none".</summary>
        public string Bound => Reason == AutoSizeReason.NoResult ? "none"
            : Math.Abs(Old + StepOf(Reason, Rules) - New) < 1e-9 ? "none"
            : New <= Rules.SmallestPercent + 1e-9 ? "floor" : New >= Rules.LargestPercent - 1e-9 ? "cap" : "none";
        public double RecentWinRate => RecentAttempts == 0 ? 0 : (double)RecentWins / RecentAttempts;
    }

    /// <summary>
    /// What a raid's result does to its row's auto-size (pure): <paramref name="before"/> is the row's record before it
    /// (oldest first), <paramref name="result"/> the raid that just ended. The old size is the size it ran at (or the
    /// record's size when it was not recorded), the new one the next raid's.
    /// </summary>
    public static AutoSizeMove Move(string raidId, IEnumerable<RaidResult> before, RaidResult result, SizingRules rules, int periodSize = 0)
    {
        rules = rules.ForPeriodSize(periodSize);
        RaidResult[] counted = RealmRaidRecord.CountedResults(before).ToArray();
        double recordSize = SizePercentOfNormalized(counted, rules);
        AutoSizeReason reason = ReasonOf(result);
        double old = reason == AutoSizeReason.NoResult ? recordSize
            : Math.Clamp(result.SizePercent ?? recordSize, rules.SmallestPercent, rules.LargestPercent);
        double next = reason == AutoSizeReason.NoResult ? recordSize
            : Math.Clamp((result.SizePercent ?? recordSize) + StepOf(reason, rules), rules.SmallestPercent, rules.LargestPercent);
        RaidResult[] recent = (reason == AutoSizeReason.NoResult ? counted : [.. counted, result]).TakeLast(RollingAttempts).ToArray();
        return new(raidId, result.Outcome, reason, old, next, recent.Count(r => AutonomousEpicSpecialForces.IsWin(r.Outcome)),
            recent.Length, rules);
    }

    /// <summary>The log row of a raid row's auto-size after an automatic raid ends (REALM_RAID_AUTOSIZE, #858): the raid,
    /// old and new size, the reason and the rolling win rate over its last six attempts.</summary>
    public static string AutoSizeLine(AutoSizeMove move) =>
        $"REALM_RAID_AUTOSIZE event={move.RaidId} old={move.Old:0.#} new={move.New:0.#} moved={(move.Moved ? 1 : 0)} " +
        $"reason={AutoSizeReasonName(move.Reason)} bound={move.Bound} outcome=\"{move.Outcome}\" " +
        $"winRate6={move.RecentWinRate:0.00} won6={move.RecentWins} attempts6={move.RecentAttempts} " +
        $"range={move.Rules.SmallestPercent}-{move.Rules.LargestPercent}";

    public static string AutoSizeReasonName(AutoSizeReason reason) => reason switch
    {
        AutoSizeReason.Win => "win",
        AutoSizeReason.WinWithSpecialForces => "win-special-forces",
        AutoSizeReason.Loss => "loss",
        _ => "no-result",
    };

    /// <summary>Bots a sized raid must stage: its share of the full size, never under three parties or over 300.</summary>
    public static int SizedRequired(int fullRequired, double percent) =>
        Math.Clamp((int)Math.Round(fullRequired * percent / 100), Math.Min(MinimumRaidBots, fullRequired), MaximumBots);

    /// <summary>The bots a sized raid recruits: the same share of the full raid's cap, in whole parties, never under
    /// what it must stage (a quarter above, as RecruitCap; a 200 raid set by realm_raid_minimum_bots at 95% recruits 288,
    /// not RecruitCap(190) = 240).</summary>
    public static int SizedRecruitCap(int fullRequired, double percent, int required) =>
        Math.Clamp((int)Math.Ceiling(RecruitCap(fullRequired) * percent / 100 / 8) * 8, Math.Min(required, MaximumBots), MaximumBots);

    /// <summary>An automatic raid's size and help, and why (REALM_RAID_SIZED).</summary>
    public sealed record RaidSizing(int FullRequired, double Percent, int Required, int RecruitCap, int Wins, int Losses,
        int Streak, int SpecialForcesOnWipe, bool SpecialForcesFromStart, string Why, bool ByResults = false,
        SizingRules? Rules = null)
    {
        /// <summary>The size to write on the raid's ledger row, or null when it was not sized by results (a size set by
        /// realm_raid_minimum_bots, or sizing off): the next raid carries on from it.</summary>
        public double? RecordedPercent => ByResults ? Percent : null;
    }

    /// <summary>
    /// One policy for both levers: the raid's size (this record's running total) and the Epic Special Forces call-up
    /// (its last six results). <paramref name="fixedSize"/> = the owner set realm_raid_minimum_bots, which is honoured
    /// as it stands; <paramref name="recordLoaded"/> false = the ledger is still loading, so today's size.
    /// </summary>
    /// <remarks><paramref name="periodSize"/>: the encounter's period size (SuggestedBots), which keeps the largest size to
    /// the realm's 300 bots (0 = the full size).</remarks>
    public static RaidSizing Size(int fullRequired, IReadOnlyCollection<RaidResult> resultsOldestFirst, SizingRules rules,
        bool recordLoaded = true, bool fixedSize = false, int periodSize = 0)
    {
        rules = rules.ForPeriodSize(periodSize > 0 ? periodSize : fullRequired);
        RaidResult[] results = RealmRaidRecord.CountedResults(resultsOldestFirst).ToArray();
        string[] counted = results.Select(r => r.Outcome).ToArray();
        int wins = counted.Count(AutonomousEpicSpecialForces.IsWin), losses = counted.Length - wins;
        int streak = 0;
        for (int i = counted.Length - 1; i >= 0; i--)
        {
            bool win = AutonomousEpicSpecialForces.IsWin(counted[i]);
            if (streak != 0 && win != streak > 0) break;
            streak += win ? 1 : -1;
        }
        bool fromStart = AutonomousEpicSpecialForces.ComesFromStart(counted);
        string why;
        double percent;
        if (fixedSize) { percent = 100; why = "realm_raid_minimum_bots is set: that size, not sized by results"; }
        else if (!rules.On) { percent = rules.StartPercent; why = "sizing is off (realm_raid_target_win_percent 0): the starting size"; }
        else if (!recordLoaded) { percent = rules.StartPercent; why = "the record is still loading: the starting size"; }
        else
        {
            percent = SizePercentOf(results, rules);
            string run = streak > 1 ? $", the last {streak} won" : streak < -1 ? $", the last {-streak} lost" : "";
            why = counted.Length == 0 ? $"no wins or losses here yet: the starting size, {rules.StartPercent}%"
                : $"{wins} won and {losses} lost here{run}: a win trims {rules.WinTrimPercent} points, a win with the Special " +
                  $"Forces adds {rules.SpecialForcesWinAddPercent}, a loss adds {rules.LossAddPercent}, aiming at about two wins in three" +
                  (percent <= rules.SmallestPercent ? " (at the smallest size)" : percent >= rules.LargestPercent ? " (at the largest size)" : "");
        }
        int required = percent == 100 ? fullRequired : SizedRequired(fullRequired, percent);
        int cap = percent == 100 ? RecruitCap(fullRequired) : SizedRecruitCap(fullRequired, percent, required);
        int callUp = AutonomousEpicSpecialForces.CallUpParties(results);
        return new(fullRequired, percent, required, cap, wins, losses, streak, callUp, fromStart, why, !fixedSize && rules.On, rules);
    }

    /// <summary>The log line of an automatic raid's size (REALM_RAID_SIZED), written when its rally opens.</summary>
    public static string SizedLine(string eventId, string realm, RaidSizing sizing) =>
        $"REALM_RAID_SIZED event={eventId} realm={realm} full={sizing.FullRequired} size={sizing.Percent:0.#}% " +
        $"required={sizing.Required} recruitCap={sizing.RecruitCap} won={sizing.Wins} lost={sizing.Losses} " +
        $"specialForcesOnWipe={sizing.SpecialForcesOnWipe * AutonomousEpicSpecialForces.PartySize} " +
        $"specialForcesFromStart={sizing.SpecialForcesFromStart} why=\"{sizing.Why}\"" +
        // The rules in force (2026-11-05: a stored setting from an earlier test build kept the old 5-point step, and only
        // the steps in the why showed it).
        (sizing.Rules is { } rules ? $" rules=\"start={rules.StartPercent}% range={rules.SmallestPercent}-{rules.LargestPercent}% " +
            $"win={-rules.WinTrimPercent} winSpecialForces=+{rules.SpecialForcesWinAddPercent} loss=+{rules.LossAddPercent} " +
            $"sizing={(rules.On ? "on" : "off")}\"" : "");

    /// <summary>A realm's next scheduled raid opens when the slot is due, none of its raids is running and it has enough level 50s online.</summary>
    public static bool ScheduledRaidDue(long now, long due, bool realmHasRaid, int onlineLevelFifty, int scheduleMinutes) =>
        scheduleMinutes > 0 && now >= due && !realmHasRaid && onlineLevelFifty >= MinimumScaledBots * 2;

    /// <summary>
    /// The next slot: the schedule plus or minus up to 20 minutes, never sooner than 30, so the realms don't keep the
    /// order of the first round. With a fixed order Albion's raids always ended first and its released level 50s
    /// opened every siege of 2026-10-19.
    /// </summary>
    public const int ScheduleJitterMinutes = 20;
    public static long NextScheduleMilliseconds(int scheduleMinutes, double roll) =>
        Math.Max(30, scheduleMinutes + (int)Math.Round((Math.Clamp(roll, 0, 1) * 2 - 1) * ScheduleJitterMinutes)) * 60_000L;

    /// <summary>First scheduled raid after a server start: Albion after 20 minutes, Midgard 30, Hibernia 40.</summary>
    public static long FirstScheduledDelayMilliseconds(int realmIndex) => (20 + 10 * Math.Clamp(realmIndex, 0, 2)) * 60_000L;

    // An automatic rally that has waited most of its window with a nearly full
    // roster goes in rather than failing outright. Caer Sidi failed twice in one
    // run with 196 and 186 of the 200 required bots at its entrance.
    public const long AutonomousLateStartMilliseconds = 75 * 60_000L;
    public const int AutonomousLateStartMinimumPresent = 180;

    public static bool Eligible(int level, bool autonomous, bool temporary, bool playerLed) =>
        level == 50 && autonomous && !temporary && !playerLed;

    public static bool CanOpenEvent(bool forced, bool sameRealmEvent, bool sameEncounterEvent) =>
        !sameEncounterEvent && (forced || !sameRealmEvent);

    // Forced raids (started by the player) go in as soon as 200 are staged and, for a dragon,
    // it has landed. They have no staging or battle time limit: they run until the encounter
    // is defeated, the player presses Stop event, or the server stops.
    // 2026-11-09: a forced raid no longer waits for every member forever (ForcedGoesNow); for a forced raid
    // <paramref name="elapsed"/> is how long it has waited at this step (since it left the hub, for its staging).
    public static bool Ready(bool forced, long elapsed, int present, bool landed, int required = AutonomousMinimumPresent) =>
        (forced
            ? ForcedGoesNow(present, required, elapsed)
            : elapsed >= AutonomousMinimumStagingMilliseconds &&
              (present >= required || elapsed >= AutonomousLateStartMilliseconds && present >= LateStartMinimum(required))) &&
        landed;

    /// <summary>
    /// How long a forced raid waits at its hub, or at its staging after it left the hub, for the whole raid before it
    /// goes with the late-start share (<see cref="LateStartMinimum"/>: 180 of 200).
    /// PC test 2026-11-09 (build b72716e, forced Krondon from Caer Diogel): the hub held 125 at 01:30 and 199 of the 200 it
    /// needed from 01:45 on; the last member was stuck in Avalon City, and the raid left only at 01:57, after the owner killed
    /// him by hand (38 minutes at the hub). The 25 parties had all formed by 01:22, so 15 minutes is time for every member
    /// who can walk there; a member who has not come by then follows the raid as a late member, as in an automatic raid.
    /// </summary>
    public const long ForcedPatienceMilliseconds = 15 * 60_000L;
    /// <summary>After this long (the automatic raids' hub patience) a forced raid goes with half of what it needs
    /// (<see cref="DeadlineStartPercent"/>, at least <see cref="MinimumRaidBots"/>): a forced raid never waits forever.</summary>
    public const long ForcedLastCallMilliseconds = HubPatienceMilliseconds;

    /// <summary>
    /// #412, owner decision A (2026-12-03 09:09 ET): a raid gathers at its hub and its staging by the forced rule
    /// (<see cref="ForcedGoesNow"/>, counted from when it left the hub) when it was forced, play tests (/epictest) included;
    /// otherwise by the automatic clocks (late start at 75 minutes, the staging deadline). rc.5 PC log (build e3e9016370dd):
    /// play tests held Caer Sidi at 79 of 80 for an hour and Marfoirwort at 15 of 32 for 55 minutes on the automatic path,
    /// while their status line already promised the forced one. (pure)
    /// </summary>
    public static bool StagingClocked(bool forced, bool playtest) => !forced || playtest;

    /// <summary>The raid's battle runs on the automatic raid's clock (the 60-minute stall rule): automatic raids and play
    /// tests, which end the way a real raid does; a raid forced from the launcher has the forced limit. Unchanged by #412.
    /// (pure)</summary>
    public static bool BattleClocked(bool forced, bool playtest) => !forced || playtest;

    /// <summary>The forced gathering rule in words, for the status line and the start notice (#412).</summary>
    public static string ForcedGatherRule =>
        $"fewer after {ForcedPatienceMilliseconds / 60_000} minutes, half (at least {MinimumRaidBots}) after {ForcedLastCallMilliseconds / 60_000}";

    /// <summary>A forced raid goes on (leaves its hub, or goes in from its staging) when everyone it needs is there, after
    /// <see cref="ForcedPatienceMilliseconds"/> with the late-start share, or after <see cref="ForcedLastCallMilliseconds"/>
    /// with half. <paramref name="waited"/>: how long it has waited at this step.</summary>
    public static bool ForcedGoesNow(int present, int required, long waited) =>
        present >= required ||
        waited >= ForcedPatienceMilliseconds && present >= LateStartMinimum(required) ||
        waited >= ForcedLastCallMilliseconds && present >= Math.Max(Math.Min(MinimumRaidBots, required), (required * DeadlineStartPercent + 99) / 100);

    /// <summary>
    /// What a forced raid must stage once its hub has no formation post left: everyone its posts hold, at most 200.
    /// PC test 2026-11-09: Caer Diogel had 25 usable posts of 38 (13 on ground too tight), so 25 parties (200 bots) formed
    /// and the other 100 reserved bots waited for a post for three hours, logging REALM_RAID_NO_MUSTER_POST every minute
    /// and kept out of every other group meanwhile. A hub with fewer posts would have needed more bots than it can hold.
    /// </summary>
    public static int ForcedRequiredForPosts(int required, int postedBots) => Math.Clamp(postedBots, 1, Math.Max(1, required));

    /// <summary>
    /// Who must be staged for a late start: 90% of a full 200 (180), but 70% of a raid scaled to the roster. The
    /// 2026-10-19 rallies had 82-91 recruited and still only 46-51 staged after 90 minutes (stragglers fighting
    /// trash at the entrance, still walking or released), so three of five scheduled raids never fought at all.
    /// The owner wants failures to come from the fight, not from the gathering: a short raid goes in and may lose.
    /// </summary>
    public const int ScaledLateStartPercent = 70;

    /// <summary>
    /// A raid scaled to the roster whose staging time has run out goes in short with half of what it needs (at least
    /// three parties, <see cref="MinimumRaidBots"/>; 40 before the period sizes) instead of failing; the stragglers follow it in as late members. 2026-10-19/20 at 600 bots per realm: three
    /// Albion rallies failed with 90/132, 101/149 and 103/150 staged, and in each about 90 more recruits were still on
    /// the road ("following the validated exterior corridor"), not lost. A full 200 raid goes in short the same way at
    /// its deadline (2026-10-21 at 900 per realm, where every raid is a full 200: the Hibernian Darkness Falls rally
    /// failed with 170 of 200 staged, short of the 180 late start).
    /// </summary>
    public const int DeadlineStartPercent = 50;
    /// <remarks>
    /// 2026-11-11 (owner, after his PC's soak on build e17a92b): "go with who came". With the raid sized up after losses
    /// (145.6% and 165.6%), Midgard's and Hibernia's epic rallies needed 134 and 142, gathered 55 and 69 in 90 minutes,
    /// never left their hubs (half of what they needed was 67 and 71) and ended "Failed rally" without a fight. An
    /// automatic raid now goes with whoever came, three parties at least (<see cref="MinimumRaidBots"/>): from its hub
    /// after the hub's patience, and in from its staging at its deadline. A loss it takes under strength
    /// (<see cref="UnderStrength"/>) is not a result for its size or the Special Forces, so sizes do not climb on
    /// raids the realm could not fill.
    /// </remarks>
    public static bool GoesInShortAtDeadline(bool forced, int present, int required) =>
        !forced && present >= Math.Min(MinimumRaidBots, Math.Max(1, required));

    /// <summary>The raid never had the bots it was sized for: the most it recruited at any time is under what it must
    /// stage (pure). Its defeat or time-out is then no result for the next raid's size (RealmEventRecordStore.RecordOutcome).</summary>
    public static bool UnderStrength(int mostRecruited, int required) => mostRecruited < required;
    public static int LateStartMinimum(int required) => required >= AutonomousMinimumPresent
        ? required * AutonomousLateStartMinimumPresent / AutonomousMinimumPresent
        : (required * ScaledLateStartPercent + 99) / 100;

    // 2026-10-16 (owner's session): the automatic Tuscaran rally needed 84 minutes to gather 200 at Hagall, so the one
    // 90-minute staging clock left 6 minutes for the trip to the dungeon and it failed with 93 there. A slow hub leaves
    // after HubPatienceMilliseconds with HubEarlyDepartureMinimum present (late arrivals join the expedition directly),
    // and after leaving the raid always gets PostDepartureStagingMilliseconds to stage.
    public const long HubPatienceMilliseconds = 30 * 60_000L;
    public const int HubEarlyDepartureMinimum = 120;
    public const long PostDepartureStagingMilliseconds = 45 * 60_000L;

    /// <remarks>2026-10-21 at 900 per realm: the Midgard Summoner's Hall rally recruited 102 for a full 200 raid, never
    /// reached the 120 early departure and failed with nobody staged. After the hub's patience a raid leaves with half
    /// of what it needs, the share it may go in short with at its deadline.</remarks>
    /// <remarks>A forced raid (<paramref name="forced"/>) leaves by <see cref="ForcedGoesNow"/>, <paramref name="elapsed"/> being
    /// how long its rally has run (it used to need every one of its 200, with no time limit: PC 2026-11-09).</remarks>
    public static bool DepartHub(bool alreadyDeparted, int presentBots, long elapsed = 0, int required = AutonomousMinimumPresent,
        bool forced = false) =>
        alreadyDeparted || presentBots >= required || forced && ForcedGoesNow(presentBots, required, elapsed) ||
        !forced &&
        elapsed >= HubPatienceMilliseconds && presentBots >= Math.Min(MinimumRaidBots, Math.Max(1, required));

    public static bool StagingExpired(bool forced, long elapsed, int present = 0, bool landed = true) =>
        !forced && elapsed >= AutonomousStagingLimitMilliseconds &&
        !(present >= AutonomousMinimumPresent && !landed);

    /// <summary>When an automatic rally's staging ends: 90 minutes after it opened, but never sooner than 45 minutes
    /// after its parties left the hub (departedTick 0 = not yet).</summary>
    public static long StagingDeadline(long created, long departedTick) =>
        Math.Max(created + AutonomousStagingLimitMilliseconds,
            departedTick > 0 ? departedTick + PostDepartureStagingMilliseconds : 0);

    public static bool StagingExpired(bool forced, long now, long created, long departedTick, int present, bool landed,
        int required = AutonomousMinimumPresent) =>
        !forced && now >= StagingDeadline(created, departedTick) &&
        !(present >= required && !landed);

    // Owner 2026-10-29: rallies failed with bots still arriving (Albion dragon: 170 there, 84 on the way). A bot that
    // arrives with less than 10 minutes left gives the rally 10 more minutes, up to 30 minutes past its deadline.
    public const long ArrivalExtensionMilliseconds = 10 * 60_000L;
    public const long MaximumExtensionMilliseconds = 30 * 60_000L;

    /// <summary>The staging deadline after arrivals: lastArrival + 10 min when that is later, never past deadline + 30 min.</summary>
    public static long ExtendedStagingDeadline(long deadline, long lastArrivalTick) =>
        lastArrivalTick <= 0 ? deadline :
        Math.Min(deadline + MaximumExtensionMilliseconds, Math.Max(deadline, lastArrivalTick + ArrivalExtensionMilliseconds));

    public static bool StagingExpired(bool forced, long now, long created, long departedTick, int present, bool landed,
        long lastArrivalTick) =>
        !forced && now >= ExtendedStagingDeadline(StagingDeadline(created, departedTick), lastArrivalTick) &&
        !(present >= AutonomousMinimumPresent && !landed);

    // Merge of 2026-11-01: the base's arrival extension and Living Server's scaled raid size (required) together.
    public static bool StagingExpired(bool forced, long now, long created, long departedTick, int present, bool landed,
        int required, long lastArrivalTick) =>
        !forced && now >= ExtendedStagingDeadline(StagingDeadline(created, departedTick), lastArrivalTick) &&
        !(present >= required && !landed);

    public static bool BattleExpired(bool forced, long now, long deadline) => !forced && now >= deadline;

    /// <summary>
    /// A raid in battle has no time limit (owner 2026-11-13: "if that's what it takes to get through the dungeon, we
    /// shouldn't have time outs"); it ends when it is beaten, blocked, or stalled: this long with no named or boss kill, no
    /// new low on the named or boss it fights and no wipe. Before, every automatic raid ended four hours after it went in.
    /// </summary>
    public const long StalledMilliseconds = 60 * 60_000L;

    /// <summary>
    /// A raid forced from the launcher waits longer, but not forever (audit 2026-11-13): a raid truly stuck in one room held
    /// its 100+ bots until /epictest stop or a restart.
    /// </summary>
    public const long ForcedStalledMilliseconds = 3 * 60 * 60_000L;

    public static bool Stalled(bool forced, long now, long lastProgress) =>
        now - lastProgress >= (forced ? ForcedStalledMilliseconds : StalledMilliseconds);

    /// <summary>Whether the raid moved forward since the last look: a named or boss down, a wipe (the fight goes on), or the
    /// named or boss it fights lower than it has been in this raid. Pure.</summary>
    public static bool MadeProgress(int namedBefore, int named, int wipesBefore, int wipes, string targetBefore, string target,
        int lowestBefore, int healthPercent) =>
        named > namedBefore || wipes > wipesBefore || target != null && target == targetBefore && healthPercent < lowestBefore;

    /// <summary>What the stall rule remembers of the raid's last look (<see cref="WatchStep"/>): named and wipes so far, the
    /// retry pulls after a wipe so far, the named or boss it fights, the lowest health seen on it, and whether a wipe re-arms
    /// that low once the encounter is back at full.</summary>
    public readonly record struct ProgressWatch(int Named, int Wipes, int Retries, string Target, int Lowest, bool LowRearmed)
    {
        public static ProgressWatch Start => new(0, 0, 0, null, 101, false);
    }

    /// <summary>An encounter at this health or more after a wipe has reset: its low is the new attempt's from here.</summary>
    public const int ResetLowPercent = 95;

    /// <summary>
    /// One look of the stall rule (pure). Progress as <see cref="MadeProgress"/>, and two more, each at most once per wipe (so
    /// bounded by the raid's two tries): the raid's retry pull after a wipe, and a new low of the retry. Owner's PC, build
    /// ccba364, 2026-11-17 (Trollheim, #411): the raid wiped at Nosdoden at 00:12 and ended "Timed out" at 01:12 with no kill,
    /// no new low and no wipe in the hour. A wipe resets the boss to full, but the rule kept the first attempt's low, so the
    /// retry's damage counted only once it went below it (or after his first essence wave changed the route's target), and
    /// its pull was no progress at all: a retry that came late in the hour was ended in its first minutes. Now the pull
    /// restarts the clock and, once the boss is back at <see cref="ResetLowPercent"/> or more, his low is the retry's.
    /// </summary>
    public static (ProgressWatch Next, bool Progress, bool LowReset) WatchStep(ProgressWatch before, int named, int wipes,
        int retries, string target, int healthPercent)
    {
        bool progress = MadeProgress(before.Named, named, before.Wipes, wipes, before.Target, target, before.Lowest, healthPercent) ||
                        retries > before.Retries;
        bool rearmed = before.LowRearmed || wipes > before.Wipes;
        bool reset = false;
        int lowest;
        if (target != before.Target)
        {
            lowest = healthPercent;
            rearmed = false;
        }
        else if (rearmed && target != null && healthPercent >= ResetLowPercent && healthPercent > before.Lowest)
        {
            lowest = healthPercent;
            rearmed = false;
            reset = true;
        }
        else lowest = Math.Min(before.Lowest, healthPercent);
        return (new ProgressWatch(named, wipes, retries, target, lowest, rearmed), progress, reset);
    }

    /// <summary>A raid party that lost members (but still exists) takes replacements up to its size when it joined.</summary>
    public static bool NeedsReplacement(int target, int members) => members > 0 && members < target;

    /// <summary>
    /// Formation slots a raid has: the realm's 38 parties plus the Epic Special Forces' three. In-game check 2026-11-04:
    /// an automatic Summoner's Hall raid of small parties (34 at the hub, four more joining on the road) held all 38 slots
    /// with 277 bots, and after its wipe at Grand Summoner Govannon all three Special Forces parties were refused.
    /// </summary>
    public const int FormationSlots = MaximumParties + AutonomousEpicSpecialForces.MaximumParties;

    /// <summary>The slots a new party may take, in order: the realm's parties take 0-37; the Special Forces take their
    /// own 38-40 first, then any slot the realm left free.</summary>
    public static IEnumerable<int> SlotOrder(bool specialForces)
    {
        if (specialForces)
            for (int slot = MaximumParties; slot < FormationSlots; slot++) yield return slot;
        for (int slot = 0; slot < MaximumParties; slot++) yield return slot;
    }

    /// <summary>
    /// Why a raid cannot take another party, or null when it can. The realm's limits (38 parties, 300 bots) count only
    /// the realm's own parties and bots; the Epic Special Forces come on top of them, up to their own three parties.
    /// <paramref name="recruitCap"/>: an automatic raid's own cap (its sized RecruitCap), which a party that answers on
    /// its own (TryJoin) is held to as well; before 2026-11-04 those parties could fill any raid to 300, so a raid
    /// trimmed after its wins would have grown back to full size by itself.
    /// </summary>
    public static string PartyCapRefusal(bool specialForces, int realmParties, int realmBots, int specialForcesParties, int joining,
        int recruitCap = MaximumBots) =>
        specialForces
            ? specialForcesParties >= AutonomousEpicSpecialForces.MaximumParties
                ? $"the raid already has {specialForcesParties} Special Forces parties" : null
            : realmParties >= MaximumParties ? $"the raid already has its {MaximumParties} parties"
            : realmBots + joining > Math.Min(MaximumBots, recruitCap)
                ? $"the raid would have {realmBots + joining} of its {Math.Min(MaximumBots, recruitCap)} bots" : null;
}
