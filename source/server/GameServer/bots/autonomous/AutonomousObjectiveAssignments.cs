using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DOL.GS;

/// <summary>
/// Owns durable population work allocation.  A bot's displayed activity is not
/// authority: this record is the source of truth across reloads and is consumed
/// by both PvE and RvR matchmaking.
/// </summary>
public enum eAutonomousObjectiveKind
{
    SoloPve,
    GroupPve,
    RvR,
    // Roam and siege inside the battleground of the bot's level bracket (levels 15-35).
    Battleground,
}

public enum eAutonomousPveCompletionMode
{
    Time,
    Kills,
}

public static class AutonomousObjectiveAssignments
{
    private const long RebalanceIntervalMilliseconds = 60_000;
    public static readonly TimeSpan MinimumRvrTenure = TimeSpan.FromMinutes(45);
    public static readonly TimeSpan MaximumRvrTenure = TimeSpan.FromMinutes(120);
    public static readonly TimeSpan MinimumPveTenure = TimeSpan.FromMinutes(45);
    public static readonly TimeSpan MaximumPveTenure = TimeSpan.FromMinutes(120);
    public static readonly TimeSpan GroupMatchmakingTimeout = TimeSpan.FromMinutes(20);
    private const string BetweenTasksPrefix = "between-pve-services-";
    /// <summary>
    /// The marker of the removed file-less rule "one solo PvE task after an RvR tour" (owner, 2026-11-26, #669: a world
    /// without bot-goals.json behaves exactly like one with saved defaults). Nothing sets or reads it any more; saved
    /// records from an earlier build may still hold it in <c>ObjectiveRvrEligibleUtc</c>, and
    /// <see cref="AutonomousBotGoalPolicy.ReconcileSavedAssignment"/> clears it when the bot loads.
    /// </summary>
    public const string PveCompletionRequired = "awaiting-completed-pve-task";
    public static readonly TimeSpan MaximumBetweenTaskDuration = TimeSpan.FromMinutes(30);
    private static readonly object Sync = new();
    private static readonly ConcurrentDictionary<long, (string Assignment, long StartedTick)> GroupWaits = new();
    private static long _nextRebalanceTick;
    private static long _epoch;

    public readonly record struct Allocation(int SoloPve, int GroupPve, int RvR, int Battlegrounds = 0);
    public readonly record struct BetweenTaskPlan(bool Train, bool Unload);

    public static BetweenTaskPlan RollBetweenTaskPlan(bool canSpendPoints, bool backpackFull, double trainRoll, double unloadRoll) =>
        new(canSpendPoints && trainRoll >= 0 && trainRoll < 0.90,
            backpackFull && unloadRoll >= 0 && unloadRoll < 0.95);

    public static eAutonomousObjectiveKind KindFor(GameBot bot) =>
        Parse(bot?.PersistentRecord?.ObjectiveKind);

    public static eAutonomousObjectiveKind Parse(string value) =>
        Enum.TryParse(value, true, out eAutonomousObjectiveKind result) ? result : eAutonomousObjectiveKind.SoloPve;

    public static bool Is(GameBot bot, eAutonomousObjectiveKind kind) => KindFor(bot) == kind;

    public static TimeSpan RollRvrTenure(Random random = null)
    {
        random ??= BotRandom.Current;
        return TimeSpan.FromMinutes(random.Next((int)MinimumRvrTenure.TotalMinutes, (int)MaximumRvrTenure.TotalMinutes + 1));
    }

    public static TimeSpan RollPveTenure(Random random = null)
    {
        random ??= BotRandom.Current;
        return TimeSpan.FromMinutes(random.Next((int)MinimumPveTenure.TotalMinutes, (int)MaximumPveTenure.TotalMinutes + 1));
    }

    public static eAutonomousPveCompletionMode RollSoloPveCompletionMode(Random random = null)
    {
        return eAutonomousPveCompletionMode.Time;
    }

    public static bool HasActivePveAssignment(OfflineWorldBotRecord record, DateTime utcNow)
    {
        if (record == null || string.IsNullOrWhiteSpace(record.ObjectiveAssignmentId))
            return false;
        eAutonomousObjectiveKind kind = Parse(record.ObjectiveKind);
        if (kind == eAutonomousObjectiveKind.RvR)
            return false;
        // Old persisted "Kills" records are also deadline-only. Real kill/XP
        // accounting remains in the normal server rules, never a task quota.
        return !IsBetweenPveTasks(record) &&
               DateTime.TryParse(record.ObjectiveExpiresUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime expiresUtc) &&
               expiresUtc.ToUniversalTime() > utcNow.ToUniversalTime();
    }

    public static void RecordPveKill(GameBot bot)
    {
        OfflineWorldBotRecord record = bot?.PersistentRecord;
        if (record == null || Parse(record.ObjectiveKind) == eAutonomousObjectiveKind.RvR)
            return;

        // Diagnostic count only; cannot finish or shorten a task.
        record.ObjectivePveKills++;
        bot.MarkAutonomousStateDirty();
        AutonomousCampDangerBench.RecordKill(record.CurrentCampId);
        // TargetName is the camp's monster while the bot works a camp (a kill elsewhere has no camp and no effect).
        if (!string.IsNullOrWhiteSpace(record.CurrentCampId))
            AutonomousCampDangerBench.RecordKill(AutonomousCampDangerBench.SpeciesKey(bot.CurrentRegionID, record.TargetName));
        // Kills offset empty hunts in the camp memory
        if (AutonomousCampCompetition.TryGetSpot(record.CurrentCampId, out AutonomousCampCompetition.CampSpot spot) && !spot.Dungeon)
            AutonomousCampEmptyMemory.RecordKill(AutonomousCampEmptyMemory.Key(spot.Region, spot.Name, spot.X, spot.Y),
                GameLoop.GameLoopTime);
    }

    public static bool HasActiveRvrTenure(OfflineWorldBotRecord record, DateTime utcNow)
    {
        return record != null && Parse(record.ObjectiveKind) == eAutonomousObjectiveKind.RvR &&
               DateTime.TryParse(record.ObjectiveExpiresUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime expiresUtc) &&
               expiresUtc.ToUniversalTime() > utcNow.ToUniversalTime();
    }

    public static bool NormalizeLegacyTimedAssignment(OfflineWorldBotRecord record, DateTime utcNow)
    {
        if (record == null || string.IsNullOrWhiteSpace(record.ObjectiveAssignmentId) || IsBetweenPveTasks(record))
            return false;
        bool changed = false;
        if (Parse(record.ObjectiveKind) != eAutonomousObjectiveKind.RvR && record.ObjectivePveMode != "Time")
        {
            record.ObjectivePveMode = "Time";
            changed = true;
        }
        if (record.ObjectivePveKillTarget != 0) { record.ObjectivePveKillTarget = 0; changed = true; }
        if (!DateTime.TryParse(record.ObjectiveAssignedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime assigned))
        {
            assigned = utcNow;
            record.ObjectiveAssignedUtc = assigned.ToString("O");
            changed = true;
        }
        bool validExpiry = DateTime.TryParse(record.ObjectiveExpiresUtc, null,
            System.Globalization.DateTimeStyles.RoundtripKind, out DateTime expiry);
        double duration = validExpiry ? (expiry.ToUniversalTime() - assigned.ToUniversalTime()).TotalMinutes : 45;
        if (!validExpiry || duration < 45 || duration > 120)
        {
            record.ObjectiveExpiresUtc = assigned.ToUniversalTime().AddMinutes(Math.Clamp(duration, 45, 120)).ToString("O");
            changed = true;
        }
        return changed;
    }

    // #669 (owner, 2026-11-26): the RvR share decides, with or without a file (then the defaults). The file-less
    // "one PvE task after an RvR tour" rule is gone, so a stale PveCompletionRequired or time in
    // ObjectiveRvrEligibleUtc is ignored here. utcNow is kept for the callers.
    // #857: only at 45-50: at 15-35 the RvR share is played in the battleground, at 36-44 as PvE.
    public static bool IsRvrEligible(OfflineWorldBotRecord record, DateTime utcNow) =>
        record == null || AutonomousBotGoalPolicy.AllowsFrontierRvr(record.Level);

    /// <summary>Selects only PvE work, retaining the current bucket's solo/group balance.</summary>
    public static eAutonomousObjectiveKind ChoosePveObjective(Allocation target, int assignedSolo, int assignedGroup, Random random = null)
    {
        random ??= BotRandom.Current;
        int soloNeeded = Math.Max(0, target.SoloPve - assignedSolo);
        int groupNeeded = Math.Max(0, target.GroupPve - assignedGroup);
        if (soloNeeded + groupNeeded == 0)
        {
            if (target.SoloPve + target.GroupPve == 0) return eAutonomousObjectiveKind.RvR;
            return random.Next(target.SoloPve + target.GroupPve) < target.SoloPve
                ? eAutonomousObjectiveKind.SoloPve : eAutonomousObjectiveKind.GroupPve;
        }
        return random.Next(soloNeeded + groupNeeded) < soloNeeded ? eAutonomousObjectiveKind.SoloPve : eAutonomousObjectiveKind.GroupPve;
    }

    /// <summary>
    /// The pass's goal for an RvR-pool bot the planner left open: RvR with the odds of the open RvR need, else a
    /// battleground slot (<paramref name="takesBattleground"/>, given the open solo/group need), else, when the bot is
    /// over every target of the pass, <paramref name="overQuotaDraw"/> (the Bot Goals shares, personality-tilted), else
    /// solo/group by the open need. #669 (owner, 2026-11-26): the over-quota draw is the same with or without
    /// bot-goals.json (without one the shares are the defaults); until 1.2.3 a world without the file used
    /// <see cref="ChoosePveObjective"/> there.
    /// </summary>
    public static eAutonomousObjectiveKind RvrPoolGoal(Allocation target, Allocation assigned, Func<int, bool> takesBattleground,
        Func<eAutonomousObjectiveKind> overQuotaDraw, Random random = null)
    {
        random ??= BotRandom.Current;
        int rvrNeeded = Math.Max(0, target.RvR - assigned.RvR);
        int soloNeeded = Math.Max(0, target.SoloPve - assigned.SoloPve);
        int groupNeeded = Math.Max(0, target.GroupPve - assigned.GroupPve);
        if (rvrNeeded > 0 && random.Next(rvrNeeded + soloNeeded + groupNeeded) < rvrNeeded)
            return eAutonomousObjectiveKind.RvR;
        if (takesBattleground(soloNeeded + groupNeeded))
            return eAutonomousObjectiveKind.Battleground;
        if (rvrNeeded + soloNeeded + groupNeeded == 0)
            return overQuotaDraw();
        return ChoosePveObjective(target, assigned.SoloPve, assigned.GroupPve, random);
    }

    /// <summary>Returns exact integer targets from the startup goal policy.</summary>
    public static Allocation TargetForPopulation(int count, bool levelFifty)
    {
        var weights = AutonomousBotGoalPolicy.Settings.ForLevel(levelFifty ? 50 : 20);
        return Allocate(count, weights.SoloPve / 100d, weights.GroupPve / 100d, weights.RvR / 100d, weights.Battlegrounds / 100d);
    }

    /// <summary>Below level 20 only the configured solo/group weights are used.</summary>
    public static Allocation TargetForLowLevelPopulation(int count)
    {
        var weights = AutonomousBotGoalPolicy.Settings.Levels1To19;
        return Allocate(count, weights.SoloPve / 100d, weights.GroupPve / 100d, 0, weights.Battlegrounds / 100d);
    }

    /// <summary>
    /// Battleground slots can only go to bots whose level fits a bracket (levels 15-35), and the Battlegrounds %
    /// applies to those bots alone: of a band's <paramref name="count"/> bots, the <paramref name="eligible"/> ones in a
    /// bracket get that share, and the share of the rest goes back to solo/group PvE in their ratio (the launcher's
    /// Bot Goals text and the 0.35 changelog: "Bots outside those levels do solo or group PvE with that share instead"; the
    /// per-bot draw at a task break, <see cref="BotGoalWeights.Choose"/>, does the same). The band's whole share used to
    /// go to its bracket bots, so this pass aimed at 10% of all of levels 1-19 (about 90 a realm) while the task-break draw
    /// gave 10% of the 15-19 bots; on 1.2.2 the draw won and each realm's battleground count was about a tenth of its
    /// 15-19 headcount, never the pass's target.
    /// </summary>
    public static Allocation LimitBattlegrounds(Allocation target, int eligible, int count)
    {
        eligible = Math.Clamp(eligible, 0, Math.Max(0, count));
        int share = count <= 0 ? 0 : (int)Math.Round(target.Battlegrounds * (double)eligible / count, MidpointRounding.AwayFromZero);
        int surplus = target.Battlegrounds - Math.Clamp(share, 0, target.Battlegrounds);
        if (surplus <= 0) return target;
        int pve = target.SoloPve + target.GroupPve;
        int toSolo = pve == 0 ? surplus : (int)Math.Round(surplus * (double)target.SoloPve / pve);
        return target with { SoloPve = target.SoloPve + toSolo, GroupPve = target.GroupPve + surplus - toSolo,
            Battlegrounds = target.Battlegrounds - surplus };
    }

    /// <summary>
    /// #857 (owner decision 1B): of a band's <paramref name="count"/> bots, the <paramref name="bracketLevel"/> ones (a level
    /// with a battleground bracket, 15-35) play their RvR share in their battleground, so that share of the band's RvR target
    /// becomes battleground slots. Without it the band's whole RvR target would fall on its 45-49 bots. Pure.
    /// </summary>
    public static Allocation BracketRvrToBattlegrounds(Allocation target, int bracketLevel, int count) =>
        LimitFrontierRvr(target, bracketLevel, 0, count);

    /// <summary>
    /// #857: the band's RvR target is for its frontier bots (45-49) only. The share of the <paramref name="bracketLevel"/>
    /// bots (15-35) becomes battleground slots, and the share of the <paramref name="pveLevel"/> bots (36-44; owner,
    /// 2026-12-01) becomes solo/group slots in the target's solo/group ratio (all solo when both are 0). Both shares are
    /// taken from the same RvR target, so the order of the two groups doesn't matter. Pure.
    /// </summary>
    public static Allocation LimitFrontierRvr(Allocation target, int bracketLevel, int pveLevel, int count)
    {
        count = Math.Max(0, count);
        bracketLevel = Math.Clamp(bracketLevel, 0, count);
        pveLevel = Math.Clamp(pveLevel, 0, count - bracketLevel);
        if (target.RvR <= 0 || bracketLevel + pveLevel == 0) return target;
        int toBattlegrounds = Math.Clamp((int)Math.Round(target.RvR * (double)bracketLevel / count, MidpointRounding.AwayFromZero), 0, target.RvR);
        int toPve = Math.Clamp((int)Math.Round(target.RvR * (double)pveLevel / count, MidpointRounding.AwayFromZero), 0,
            target.RvR - toBattlegrounds);
        int pve = target.SoloPve + target.GroupPve;
        int toSolo = pve == 0 ? toPve : (int)Math.Round(toPve * (double)target.SoloPve / pve, MidpointRounding.AwayFromZero);
        return target with { RvR = target.RvR - toBattlegrounds - toPve, Battlegrounds = target.Battlegrounds + toBattlegrounds,
            SoloPve = target.SoloPve + toSolo, GroupPve = target.GroupPve + toPve - toSolo };
    }

    /// <summary>A battleground slot fits the bot's level, and the bot was not just forced out of a battleground (#572 step 4:
    /// 30 minutes, so a stuck bot does not loop between the entry and the exit).</summary>
    public static bool CanTakeBattleground(GameBot bot) =>
        bot != null && AutonomousBotGoalPolicy.Allows(bot.Level, eAutonomousObjectiveKind.Battleground) &&
        !AutonomousBattlegroundExit.ReentryBlocked(bot.DatabaseID);

    private static Allocation Allocate(int count, double soloWeight, double groupWeight, double rvrWeight, double battlegroundWeight = 0)
    {
        count = Math.Max(0, count);
        double[] desired = { count * soloWeight, count * groupWeight, count * rvrWeight, count * battlegroundWeight };
        int[] target = desired.Select(value => (int)Math.Floor(value)).ToArray();
        foreach (int index in Enumerable.Range(0, target.Length)
                     .OrderByDescending(index => desired[index] - target[index])
                     .ThenBy(index => index)
                     .Take(count - target.Sum()))
            target[index]++;
        return new Allocation(target[0], target[1], target[2], target[3]);
    }

    /// <summary>
    /// Rebalances by realm and level band. A stable allocation lives for one
    /// minute (and is persisted), avoiding per-think thrash while distributing
    /// all valid members without travel, density, or class preference.
    /// </summary>
    public static void ReconcileIfDue()
    {
        // This method is called by every active bot's group pulse. The old
        // implementation took the global lock and rebuilt the full roster
        // before checking its seven-minute timer, turning population growth
        // into O(N^2) work. The lock-free gate makes non-due calls constant
        // time; the inner gate prevents two due callers from duplicating work.
        long nowTick = GameLoop.GameLoopTime;
        if (nowTick < Interlocked.Read(ref _nextRebalanceTick))
            return;

        lock (Sync)
        {
            nowTick = GameLoop.GameLoopTime;
            if (nowTick < _nextRebalanceTick)
                return;

            DateTime utcNow = DateTime.UtcNow;
            GameBot[] roster = AutonomousBotRegistry.Snapshot()
                .Where(bot => bot.IsAutonomousWorldBot && !bot.IsTemporaryGroupHelper && !BotDutyLeases.IsSpokenForByPlayer(bot) &&
                              bot.PersistentRecord != null && !AutonomousBeggars.Is(bot))
                .ToArray();
            // The existing one-minute pass is also a backstop for a service bot
            // whose own movement/maintenance branch is delayed. No new timer.
            foreach (GameBot bot in roster.Where(BetweenTaskServiceExpired))
                CompleteBetweenTaskServices(bot);
            roster = roster.Where(bot => !IsBetweenPveTasks(bot)).ToArray();
            // Group/warband deadlines belong to the coordinator, not individual
            // members' old allocation timestamps. Snapshot once per allocation pass.
            var groupOwned = roster.Where(bot => bot.Group != null &&
                (!bot.Group.GetMembersInTheGroup().Any(member => member is GamePlayer) || BotLedGroups.IsHostedGroup(bot.Group))).ToHashSet();
            foreach (GameBot bot in roster.Where(bot => !groupOwned.Contains(bot)))
                if (NormalizeLegacyTimedAssignment(bot.PersistentRecord, utcNow))
                {
                    bot.MarkAutonomousStateDirty();
                    AutonomousBotStatusPersistence.Queue(bot);
                }
            GameBot[] expiredRvr = roster.Where(bot => Parse(bot.PersistentRecord.ObjectiveKind) == eAutonomousObjectiveKind.RvR &&
                                                       !string.IsNullOrWhiteSpace(bot.PersistentRecord.ObjectiveAssignmentId) &&
                                                       !groupOwned.Contains(bot) &&
                                                       !AutonomousRvrEventLayer.IsForceCommitted($"rvr-{bot.DatabaseID}", GameLoop.GameLoopTime) &&
                                                       // #603 (134A): a defence call nothing holds any more (a restart lost
                                                       // it) ends now, not at its backstop expiry: the bot goes back to PvE.
                                                       (!HasActiveRvrTenure(bot.PersistentRecord, utcNow) ||
                                                        RvrPvePull.IsOrphanedCall(bot.PersistentRecord.ObjectiveAssignmentId,
                                                            AutonomousRvrPvePull.IsPulled(bot))))
                .ToArray();
            foreach (GameBot bot in expiredRvr)
            {
                // Solo roaming retains its own clock. Warbands expire together.
                BeginPveIntermission(bot);
            }
            GameBot[] completedPve = roster.Where(bot => Parse(bot.PersistentRecord.ObjectiveKind) != eAutonomousObjectiveKind.RvR &&
                                                          !IsBetweenPveTasks(bot) &&
                                                          !groupOwned.Contains(bot) &&
                                                          !string.IsNullOrWhiteSpace(bot.PersistentRecord.ObjectiveAssignmentId) &&
                                                          !HasActivePveAssignment(bot.PersistentRecord, utcNow))
                .ToArray();
            foreach (GameBot bot in completedPve)
            {
                MarkPveTaskCompleted(bot);
                if (TryBeginBetweenTaskServices(bot))
                    continue;
                bot.PersistentRecord.ObjectiveAssignmentId = string.Empty;
                bot.PersistentRecord.CurrentCampId = string.Empty;
                bot.PersistentRecord.TargetName = string.Empty;
                bot.PersistentRecord.TravelDestination = string.Empty;
                bot.MarkAutonomousStateDirty();
            }
            _epoch++;
            Interlocked.Exchange(ref _nextRebalanceTick, nowTick + RebalanceIntervalMilliseconds);
            // #670: GOAL_PASS rows, on one pass in five minutes (logging only).
            bool goalPassRows = BotGoalRows.PassDue(nowTick);
            foreach (IGrouping<(eRealm Realm, int Band), GameBot> bucket in roster.GroupBy(bot =>
                         (bot.Realm, bot.Level >= 50 ? 50 : bot.Level >= 20 ? 20 : 0)))
            {
                GameBot[] members = bucket.Where(bot => !IsBetweenPveTasks(bot)).ToArray();
                // Fisher-Yates, rather than a scored ordering: among the legal
                // realm/level bucket every bot has equal selection probability.
                for (int index = members.Length - 1; index > 0; index--)
                {
                    int other = BotRandom.Current.Next(index + 1);
                    (members[index], members[other]) = (members[other], members[index]);
                }

                Allocation target = bucket.Key.Band == 0
                    ? TargetForLowLevelPopulation(members.Length)
                    : TargetForPopulation(members.Length, bucket.Key.Band == 50);
                target = LimitBattlegrounds(target, members.Count(CanTakeBattleground), members.Length);
                target = LimitFrontierRvr(target, members.Count(bot => BattlegroundBrackets.LevelHasBracket(bot.Level)),
                    members.Count(bot => AutonomousBotGoalPolicy.RvrShareIsPve(bot.Level)), members.Length);
                int currentRvr = members.Count(bot => Is(bot, eAutonomousObjectiveKind.RvR));
                foreach (GameBot bot in members.Where(bot => bot.Group == null &&
                             Is(bot, eAutonomousObjectiveKind.GroupPve) &&
                             GroupMatchmakingTimedOutOnline(bot)).ToArray())
                {
                    bool useRvr = IsRvrEligible(bot.PersistentRecord, utcNow) && currentRvr < target.RvR;
                    eAutonomousObjectiveKind fallback = useRvr
                        ? eAutonomousObjectiveKind.RvR : eAutonomousObjectiveKind.SoloPve;
                    // #669: the shares govern with or without a file (the defaults allow both fallbacks, so a file-less
                    // world is unchanged here).
                    if (!AutonomousBotGoalPolicy.Allows(bot.Level, fallback))
                        fallback = AutonomousBotGoalPolicy.Choose(bot.Level, excludeGroup: true);
                    if (useRvr) currentRvr++;
                    DOL.Logging.LoggerManager.Create(typeof(AutonomousObjectiveAssignments)).Warn(
                        $"AUTONOMOUS_GROUP_MATCHMAKING_TIMEOUT bot=\"{bot.Name}\" id={bot.DatabaseID} " +
                        $"realm={GlobalConstants.RealmToName(bot.Realm)} level={bot.Level} waitedMinutes=20 fallback={fallback}");
                    Assign(bot, fallback, bucket.Key, ++_epoch);
                    bot.PersistentRecord.CurrentCampId = string.Empty;
                    bot.PersistentRecord.TargetName = string.Empty;
                    bot.PersistentRecord.TravelDestination = string.Empty;
                    bot.PersistentRecord.ObjectivePhase =
                        fallback == eAutonomousObjectiveKind.GroupPve
                            ? "Group-only setting: no complete role roster yet; restarting the 20-minute queue"
                            : $"No complete eight-member role roster formed within 20 minutes; assigned {fallback}";
                    bot.MarkAutonomousStateDirty();
                    AutonomousBotStatusPersistence.Queue(bot);
                }
                // A live RvR tour is per bot and is never disturbed by the
                // shared seven-minute allocator. It continues through reloads
                // because its expiry is held by the persistent record.
                GameBot[] lockedRvr = members.Where(bot => HasActiveRvrTenure(bot.PersistentRecord, utcNow) ||
                    groupOwned.Contains(bot) && Is(bot, eAutonomousObjectiveKind.RvR)).ToArray();
                GameBot[] lockedPve = members.Where(bot => HasActivePveAssignment(bot.PersistentRecord, utcNow) ||
                    groupOwned.Contains(bot) && !Is(bot, eAutonomousObjectiveKind.RvR)).ToArray();
                int assignedSolo = lockedPve.Count(bot => Parse(bot.PersistentRecord.ObjectiveKind) == eAutonomousObjectiveKind.SoloPve);
                int assignedGroup = lockedPve.Count(bot => Parse(bot.PersistentRecord.ObjectiveKind) == eAutonomousObjectiveKind.GroupPve);
                int assignedBattleground = lockedPve.Count(bot => Parse(bot.PersistentRecord.ObjectiveKind) == eAutonomousObjectiveKind.Battleground);
                int assignedRvr = lockedRvr.Length;
                // A battleground slot is drawn with the same odds as the remaining solo/group need.
                bool TakesBattleground(GameBot bot, int otherNeeded)
                {
                    int needed = Math.Max(0, target.Battlegrounds - assignedBattleground);
                    return needed > 0 && CanTakeBattleground(bot) && BotRandom.Current.Next(needed + Math.Max(0, otherNeeded)) < needed;
                }
                // With personalities on, a pool's open slots are planned together so the type decides WHO takes
                // each goal (No-lifers and Daredevils to RvR, Socialites to groups...); the mix still decides how
                // many (AutonomousBotPersonality.PlanGoals, review of goals 2026-10-17). Off: the old draw, unchanged.
                eAutonomousObjectiveKind?[] Plan(GameBot[] pool, bool withRvr) =>
                    AutonomousBotPersonality.Enabled
                        ? AutonomousBotPersonality.PlanGoals(pool.Select(AutonomousBotPersonality.PlannerType).ToArray(),
                            pool.Select(CanTakeBattleground).ToArray(), target.SoloPve - assignedSolo, target.GroupPve - assignedGroup,
                            withRvr ? target.RvR - assignedRvr : 0, target.Battlegrounds - assignedBattleground, BotRandom.Current,
                            withRvr ? pool.Select(BotMilestoneLife.RvrLean).ToArray() : null) // Bots as people WP6: realm rank 5 leans to RvR
                        : new eAutonomousObjectiveKind?[pool.Length];

                GameBot[] pvePool = members.Where(bot => !groupOwned.Contains(bot) && !HasActiveRvrTenure(bot.PersistentRecord, utcNow) &&
                                                         !HasActivePveAssignment(bot.PersistentRecord, utcNow) &&
                                                         !IsRvrEligible(bot.PersistentRecord, utcNow)).ToArray();
                var held = new Allocation(assignedSolo, assignedGroup, assignedRvr, assignedBattleground);
                eAutonomousObjectiveKind?[] pvePlan = Plan(pvePool, false);
                foreach (int i in AutonomousBotPersonality.PlannedFirst(pvePlan))
                {
                    GameBot bot = pvePool[i];
                    eAutonomousObjectiveKind kind = pvePlan[i] ?? (TakesBattleground(bot,
                        Math.Max(0, target.SoloPve - assignedSolo) + Math.Max(0, target.GroupPve - assignedGroup))
                        ? eAutonomousObjectiveKind.Battleground
                        : ChoosePveObjective(target, assignedSolo, assignedGroup));
                    if (kind == eAutonomousObjectiveKind.Battleground)
                        assignedBattleground++;
                    else if (kind == eAutonomousObjectiveKind.SoloPve)
                        assignedSolo++;
                    else
                        assignedGroup++;
                    Assign(bot, kind, bucket.Key, _epoch);
                }

                GameBot[] rvrPool = members.Where(bot => !groupOwned.Contains(bot) && !HasActiveRvrTenure(bot.PersistentRecord, utcNow) &&
                                                         !HasActivePveAssignment(bot.PersistentRecord, utcNow) &&
                                                         IsRvrEligible(bot.PersistentRecord, utcNow)).ToArray();
                eAutonomousObjectiveKind?[] rvrPlan = Plan(rvrPool, true);
                foreach (int i in AutonomousBotPersonality.PlannedFirst(rvrPlan))
                {
                    GameBot bot = rvrPool[i];
                    eAutonomousObjectiveKind kind = rvrPlan[i] ?? RvrPoolGoal(target,
                        new Allocation(assignedSolo, assignedGroup, assignedRvr, assignedBattleground),
                        otherNeeded => TakesBattleground(bot, otherNeeded),
                        () => AutonomousBotPersonality.ChooseGoal(bot, () => AutonomousBotGoalPolicy.Choose(bot.Level)));

                    switch (kind)
                    {
                        case eAutonomousObjectiveKind.SoloPve: assignedSolo++; break;
                        case eAutonomousObjectiveKind.GroupPve: assignedGroup++; break;
                        case eAutonomousObjectiveKind.RvR: assignedRvr++; break;
                        case eAutonomousObjectiveKind.Battleground: assignedBattleground++; break;
                    }
                    Assign(bot, kind, bucket.Key, _epoch);
                }
                if (goalPassRows)
                {
                    GameBot[] pool = pvePool.Concat(rvrPool).ToArray();
                    int Planned(eAutonomousObjectiveKind kind) => pool.Count(bot => Is(bot, kind));
                    BotGoalRows.EmitPass(BotGoalRows.Pass(nowTick, bucket.Key.Realm, bucket.Key.Band, members.Length, pool.Length,
                        pool.Count(CanTakeBattleground), target, held,
                        new Allocation(Planned(eAutonomousObjectiveKind.SoloPve), Planned(eAutonomousObjectiveKind.GroupPve),
                            Planned(eAutonomousObjectiveKind.RvR), Planned(eAutonomousObjectiveKind.Battleground)),
                        AutonomousBotPersonality.Enabled));
                }
                // #598 C: what this pass left open, for a bot group that finishes its task before the next pass.
                PublishOpenSlots(bucket.Key, new OpenSlots(Math.Max(0, target.Battlegrounds - assignedBattleground),
                    Math.Max(0, target.SoloPve - assignedSolo) + Math.Max(0, target.GroupPve - assignedGroup) +
                    Math.Max(0, target.RvR - assignedRvr)));
            }
        }
    }

    /// <summary>
    /// The goal slots a realm and level band still had open after the last one-minute pass: battleground slots, and the
    /// other goals' (solo, group, RvR) open slots together.
    /// </summary>
    public readonly record struct OpenSlots(int Battlegrounds, int Other);

    private static readonly object OpenSlotsSync = new();
    private static readonly Dictionary<(eRealm Realm, int Band), OpenSlots> LastOpenSlots = new();

    private static void PublishOpenSlots((eRealm Realm, int Band) bucket, OpenSlots open)
    {
        lock (OpenSlotsSync) LastOpenSlots[bucket] = open;
    }

    /// <summary>The level band the allocator files a bot level under (0: 1-19, 20: 20-49, 50).</summary>
    public static int BandOf(int level) => level >= 50 ? 50 : level >= 20 ? 20 : 0;

    /// <summary>
    /// #598 C, pure: does a bot group of <paramref name="size"/> take the battleground goal together? Only when the band's
    /// open battleground slots hold the whole group (its members count against the share, as single bots do), and then
    /// with the same odds the pass gives a single bot: the battleground's open slots against all open slots.
    /// </summary>
    public static bool GroupTakesBattleground(OpenSlots open, int size, double roll) =>
        size >= 2 && open.Battlegrounds >= size && roll >= 0 && roll < 1 &&
        roll < open.Battlegrounds / (double)(open.Battlegrounds + Math.Max(0, open.Other));

    /// <summary>
    /// #598 C: reserves <paramref name="size"/> battleground slots of the realm's band for a bot group when
    /// <see cref="GroupTakesBattleground"/> says it goes (so two groups in one minute cannot both take the last slots). The
    /// next pass counts the group's members as battleground goals, as it counts any group's members. Never takes the
    /// allocation lock (the coordinator calls it).
    /// </summary>
    public static bool TryReserveGroupBattleground(eRealm realm, int band, int size, double roll)
    {
        lock (OpenSlotsSync)
        {
            if (!LastOpenSlots.TryGetValue((realm, band), out OpenSlots open) || !GroupTakesBattleground(open, size, roll))
                return false;
            LastOpenSlots[(realm, band)] = open with { Battlegrounds = open.Battlegrounds - size };
            return true;
        }
    }

    /// <summary>Test seam: the open slots a pass would have published.</summary>
    public static void SetOpenSlotsForTest(eRealm realm, int band, OpenSlots open) => PublishOpenSlots((realm, band), open);

    /// <summary>
    /// #598 C: a member of a bot group that goes to a battleground together. One battleground task for the whole group (one
    /// assignment id and one end), kept by the group coordinator like any group's clock.
    /// </summary>
    public static void AssignGroupBattleground(GameBot bot, string tripId, DateTime expiresUtc, string leaderName, string bracketName)
    {
        OfflineWorldBotRecord record = bot?.PersistentRecord;
        if (record == null) return;
        AssignGroupBattleground(record, tripId, expiresUtc, leaderName, bracketName);
        GroupWaits.TryRemove(bot.DatabaseID > 0 ? bot.DatabaseID : bot.ObjectID, out _);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    /// <summary>The record side of <see cref="AssignGroupBattleground(GameBot, string, DateTime, string, string)"/>. Pure.</summary>
    public static void AssignGroupBattleground(OfflineWorldBotRecord record, string tripId, DateTime expiresUtc, string leaderName, string bracketName)
    {
        record.ObjectiveKind = eAutonomousObjectiveKind.Battleground.ToString();
        record.ObjectiveAssignmentId = tripId;
        record.ObjectiveAssignedUtc = DateTime.UtcNow.ToString("O");
        record.ObjectiveExpiresUtc = expiresUtc.ToString("O");
        record.ObjectivePveMode = eAutonomousPveCompletionMode.Time.ToString();
        record.ObjectivePveKills = 0;
        record.ObjectivePveKillTarget = 0;
        record.CurrentCampId = record.TargetName = record.TravelDestination = string.Empty;
        record.ObjectivePhase = $"Battleground trip with {leaderName}'s group";
        record.ObjectiveProgress = $"Group battleground trip to {bracketName} ends {record.ObjectiveExpiresUtc}";
    }

    private static void BeginPveIntermission(GameBot bot)
    {
        // #603 (134A): a PvE bot called to a defence whose call has lapsed goes back to its PvE task.
        if (AutonomousRvrPvePull.TryReturn(bot, "The defence call lapsed"))
            return;
        OfflineWorldBotRecord record = bot.PersistentRecord;
        record.ObjectiveExpiresUtc = string.Empty;
        record.ObjectivePveMode = string.Empty;
        record.ObjectivePveKillTarget = 0;
        record.ObjectivePveKills = 0;
        record.ObjectiveRvrEligibleUtc = string.Empty; // #669: no PvE-after-RvR marker, with or without a file
        record.ObjectiveAssignmentId = string.Empty;
        record.ObjectivePhase = "Returning to PvE after frontier tour";
        record.CurrentCampId = string.Empty;
        record.TargetName = string.Empty;
        record.TravelDestination = string.Empty;
        record.ObjectiveProgress = "Frontier tenure complete; choosing a PvE objective";
        TryBeginBetweenTaskServices(bot);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    public static void BeginSoloAfterGroupTask(GameBot bot, string reason)
    {
        if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.Group != null || bot.PersistentRecord == null)
            return;
        // #603 (132B, 134A): a PvE bot called to a keep defence goes back to the PvE task it left, not to a fresh one.
        if (AutonomousRvrPvePull.TryReturn(bot, reason))
            return;
        // Do not acquire the allocation lock from the group coordinator: the
        // allocation pass itself can remove group members. A fresh independent
        // task resets only work, never progress/items. #669: leaving RvR sets no
        // PvE-after-RvR marker any more; the next goal follows the shares.
        if (Is(bot, eAutonomousObjectiveKind.RvR))
            bot.PersistentRecord.ObjectiveRvrEligibleUtc = string.Empty;
        if (TryBeginBetweenTaskServices(bot))
            return;
        Assign(bot, TaskBreakGoal(bot), (bot.Realm, bot.Level >= 50 ? 50 : bot.Level >= 20 ? 20 : 0), GameLoop.GameLoopTime);
        bot.PersistentRecord.CurrentCampId = string.Empty;
        bot.PersistentRecord.TargetName = string.Empty;
        bot.PersistentRecord.TravelDestination = string.Empty;
        bot.PersistentRecord.ObjectivePhase = reason;
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    /// <summary>Ends a battleground tour early (out-levelled, or no teleporter reachable) with a new non-battleground goal.</summary>
    public static void EndBattlegroundTour(GameBot bot, string reason)
    {
        if (bot?.PersistentRecord == null || !Is(bot, eAutonomousObjectiveKind.Battleground)) return;
        // #669: the shares without a battleground (untilted, as before), with or without a file.
        eAutonomousObjectiveKind next = TaskBreakGoal(
            () => AutonomousBotGoalPolicy.Choose(bot.Level, excludeBattlegrounds: true));
        Assign(bot, next, (bot.Realm, bot.Level >= 50 ? 50 : bot.Level >= 20 ? 20 : 0), GameLoop.GameLoopTime);
        bot.PersistentRecord.CurrentCampId = bot.PersistentRecord.TargetName = bot.PersistentRecord.TravelDestination = string.Empty;
        bot.PersistentRecord.ObjectivePhase = reason;
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    public static bool GroupMatchmakingTimedOut(OfflineWorldBotRecord record, DateTime utcNow) =>
        record != null && Parse(record.ObjectiveKind) == eAutonomousObjectiveKind.GroupPve &&
        DateTime.TryParse(record.ObjectiveAssignedUtc, null,
            System.Globalization.DateTimeStyles.RoundtripKind, out DateTime assignedUtc) &&
        utcNow.ToUniversalTime() - assignedUtc.ToUniversalTime() >= GroupMatchmakingTimeout;

    private static bool GroupMatchmakingTimedOutOnline(GameBot bot)
    {
        long key = bot.DatabaseID > 0 ? bot.DatabaseID : bot.ObjectID;
        string assignment = bot.PersistentRecord?.ObjectiveAssignmentId ?? string.Empty;
        if (!GroupWaits.TryGetValue(key, out var wait) ||
            !string.Equals(wait.Assignment, assignment, StringComparison.Ordinal))
        {
            GroupWaits[key] = (assignment, GameLoop.GameLoopTime);
            return false;
        }
        return GameLoop.GameLoopTime - wait.StartedTick >= GroupMatchmakingTimeout.TotalMilliseconds;
    }

    /// <summary>How long an ungrouped bot has waited on its current GroupPve assignment (0 when it isn't waiting).</summary>
    public static long GroupWaitMilliseconds(GameBot bot)
    {
        if (bot?.PersistentRecord == null || bot.Group != null || !Is(bot, eAutonomousObjectiveKind.GroupPve))
            return 0;
        long key = bot.DatabaseID > 0 ? bot.DatabaseID : bot.ObjectID;
        return GroupWaits.TryGetValue(key, out var wait) &&
               string.Equals(wait.Assignment, bot.PersistentRecord.ObjectiveAssignmentId ?? string.Empty, StringComparison.Ordinal)
            ? Math.Max(0, GameLoop.GameLoopTime - wait.StartedTick)
            : 0;
    }

    /// <summary>
    /// Matchmaking owns an ungrouped GroupPvE bot until it assigns the complete
    /// eight-member roster or performs the twenty-minute fallback.  The generic
    /// fifteen-minute no-movement watchdog must not race that authoritative
    /// deadline and turn a valid queue wait into a capital recovery.
    /// </summary>
    public static bool IsAwaitingGroupMatchmaking(GameBot bot) =>
        bot?.IsAutonomousWorldBot == true && !bot.IsTemporaryGroupHelper && bot.Group == null &&
        bot.PersistentRecord != null && Is(bot, eAutonomousObjectiveKind.GroupPve);

    /// <summary>
    /// #603 (134A): a GroupPvE bot back from a keep defence it was called to waits for its party afresh, so the time it
    /// spent defending does not count toward its 20-minute matchmaking limit.
    /// </summary>
    public static void ResumeGroupWait(GameBot bot)
    {
        if (bot?.PersistentRecord == null || !Is(bot, eAutonomousObjectiveKind.GroupPve))
            return;
        GroupWaits[bot.DatabaseID > 0 ? bot.DatabaseID : bot.ObjectID] =
            (bot.PersistentRecord.ObjectiveAssignmentId ?? string.Empty, GameLoop.GameLoopTime);
    }

    public static bool IsProtectedGroupMatchmakingState(eAutonomousObjectiveKind kind, bool hasGroup) =>
        kind == eAutonomousObjectiveKind.GroupPve && !hasGroup;

    /// <summary>
    /// A capital relocation invalidates the controller's in-memory route and
    /// therefore must also receive a genuinely new durable assignment id. This
    /// changes no inventory, equipment, coin, level, or character data.
    /// </summary>
    public static void BeginSoloAfterCapitalRecovery(GameBot bot, string reason)
    {
        if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.PersistentRecord == null)
            return;
        Assign(bot, eAutonomousObjectiveKind.SoloPve,
            (bot.Realm, bot.Level >= 50 ? 50 : bot.Level >= 20 ? 20 : 0),
            GameLoop.GameLoopTime + Math.Max(1, bot.PersistentRecord.RecoveryCount));
        bot.PersistentRecord.CurrentCampId = string.Empty;
        bot.PersistentRecord.TargetName = string.Empty;
        bot.PersistentRecord.TravelDestination = string.Empty;
        bot.PersistentRecord.ObjectivePhase = reason;
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    public static void AssignForcedRaid(GameBot bot, string eventId, bool forced = true)
    {
        if (!AutonomousRealmRaid.IsEligible(bot) || AutonomousRealmRaid.GetView(bot.Group)?.EventId != eventId) return;
        Assign(bot, eAutonomousObjectiveKind.GroupPve, (bot.Realm, 50), GameLoop.GameLoopTime, true);
        bot.PersistentRecord.ObjectiveAssignmentId = $"{(forced ? "forced" : "automatic")}-raid-{eventId}-{bot.DatabaseID}-{GameLoop.GameLoopTime}";
        bot.PersistentRecord.CurrentCampId = bot.PersistentRecord.TargetName = bot.PersistentRecord.TravelDestination = string.Empty;
        bot.PersistentRecord.ObjectivePhase = $"{(forced ? "Forced" : "Automatic")} realm event — heading to staging";
        bot.MarkAutonomousStateDirty();
    }

    private static void Assign(GameBot bot, eAutonomousObjectiveKind kind, (eRealm Realm, int Band) bucket, long epoch, bool forcedRaid = false)
    {
        // Recovery and task-boundary callers cannot reintroduce a disabled goal.
        // #669: with or without a file (the defaults then decide what is allowed).
        if (!forcedRaid)
            kind = AutonomousBotGoalPolicy.EnsureAllowed(bot.Level, kind);
        // No healer free for the queue at this level: solo instead of a 20-minute wait that ends solo anyway (AutonomousGroupSupply).
        if (kind == eAutonomousObjectiveKind.GroupPve && !forcedRaid && !AutonomousGroupSupply.ShouldQueue(bot))
        {
            eAutonomousObjectiveKind solo = AutonomousBotGoalPolicy.EnsureAllowed(bot.Level, eAutonomousObjectiveKind.SoloPve);
            if (solo != eAutonomousObjectiveKind.GroupPve)
            {
                kind = solo;
                DOL.Logging.LoggerManager.Create(typeof(AutonomousObjectiveAssignments)).Debug(
                    $"AUTONOMOUS_GROUP_HEALER_SHORT bot=\"{bot.Name}\" realm={GlobalConstants.RealmToName(bot.Realm)} level={bot.Level} assigned={kind}");
            }
        }
        OfflineWorldBotRecord record = bot.PersistentRecord;
        // eRealm.Albion and _FirstPlayerRealm share a value; ToString() labelled Albion assignments "_firstplayerrealm-...".
        string assignment = $"{GlobalConstants.RealmToName(bucket.Realm).ToLowerInvariant()}-{bucket.Band}-{epoch}-{kind}";
        if (string.Equals(record.ObjectiveKind, kind.ToString(), StringComparison.Ordinal) &&
            string.Equals(record.ObjectiveAssignmentId, assignment, StringComparison.Ordinal))
            return;

        record.ObjectiveKind = kind.ToString();
        record.ObjectiveAssignmentId = assignment;
        record.ObjectiveAssignedUtc = DateTime.UtcNow.ToString("O");
        DateTime now = DateTime.UtcNow;
        record.ObjectivePveKills = 0;
        record.ObjectivePveKillTarget = 0;
        if (kind == eAutonomousObjectiveKind.RvR)
        {
            record.ObjectiveExpiresUtc = now.Add(RollRvrTenure()).ToString("O");
            record.ObjectivePveMode = string.Empty;
        }
        else
        {
            // This is only the ungrouped matchmaking allocation lifetime.
            // A formed party's common clock replaces it once assembled.
            record.ObjectivePveMode = eAutonomousPveCompletionMode.Time.ToString();
            record.ObjectiveExpiresUtc = now.Add(RollPveTenure()).ToString("O");
        }
        if (kind == eAutonomousObjectiveKind.RvR)
            record.ObjectiveRvrEligibleUtc = string.Empty;
        record.ObjectivePhase = kind == eAutonomousObjectiveKind.RvR ? "Awaiting realm warband" : "Awaiting objective";
        record.ObjectiveProgress = kind switch
        {
            eAutonomousObjectiveKind.GroupPve => "Awaiting a party; the formed group will share one task timer",
            eAutonomousObjectiveKind.SoloPve => $"Solo timed grind ends {record.ObjectiveExpiresUtc}",
            eAutonomousObjectiveKind.Battleground => $"Battleground tour ends {record.ObjectiveExpiresUtc}",
            _ => record.ObjectiveProgress,
        };
        long waitKey = bot.DatabaseID > 0 ? bot.DatabaseID : bot.ObjectID;
        if (kind == eAutonomousObjectiveKind.GroupPve)
            GroupWaits[waitKey] = (assignment, GameLoop.GameLoopTime);
        else
            GroupWaits.TryRemove(waitKey, out _);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
    }

    public static bool IsBetweenPveTasks(OfflineWorldBotRecord record) =>
        record?.ObjectiveAssignmentId?.StartsWith(BetweenTasksPrefix, StringComparison.Ordinal) == true;

    public static bool IsBetweenPveTasks(GameBot bot) => IsBetweenPveTasks(bot?.PersistentRecord);

    public static bool WantsBetweenTaskTraining(GameBot bot) =>
        HasBetweenTaskFlag(bot?.PersistentRecord, 'T');

    public static bool WantsBetweenTaskInventory(GameBot bot) =>
        HasBetweenTaskFlag(bot?.PersistentRecord, 'I');

    public static bool WantsBetweenTaskDowntime(GameBot bot) =>
        HasBetweenTaskFlag(bot?.PersistentRecord, 'D');

    /// <summary>
    /// Closes a maintenance assignment as soon as the work it actually
    /// requested is complete.  The old path waited for the next global
    /// rebalance (or the thirty-minute lease) even after the sale/listing,
    /// purchase, or training action had succeeded, leaving stale service
    /// routes and repeated timeout messages.  Optional town downtime keeps
    /// its own controller-owned clock and is intentionally left alone here.
    /// </summary>
    public static bool TryCompleteBetweenTaskServicesIfSatisfied(GameBot bot)
    {
        if (!IsBetweenPveTasks(bot) || BetweenTaskServiceExpired(bot) || WantsBetweenTaskDowntime(bot))
            return false;

        bool trainingComplete = !WantsBetweenTaskTraining(bot) ||
            (!bot.HasSpendableAutonomousTrainingPoints && !bot.HasPendingAutonomousTraining);
        bool inventoryComplete = !WantsBetweenTaskInventory(bot) || AutonomousBotEconomy.GetNeededService(bot) == null;
        // A seam (Crafting 2.0 WP0): every registered break activity flagged in this break (the craft trip,
        // 'C') must be over too. True with none registered.
        bool activitiesComplete = DOL.GS.CraftingEconomy.BotServiceSeams.BreakActivitiesDone(bot);
        if (!trainingComplete || !inventoryComplete || !activitiesComplete)
            return false;

        CompleteBetweenTaskServices(bot);
        return true;
    }

    public static bool HasBetweenTaskFlag(OfflineWorldBotRecord record, char flag)
    {
        if (!IsBetweenPveTasks(record)) return false;
        string assignment = record.ObjectiveAssignmentId;
        int end = assignment.IndexOf('-', BetweenTasksPrefix.Length);
        return end > BetweenTasksPrefix.Length &&
            assignment.AsSpan(BetweenTasksPrefix.Length, end - BetweenTasksPrefix.Length).Contains(flag);
    }

    public static bool IsIntentionalTownIdle(OfflineWorldBotRecord record, DateTime now)
    {
        return HasBetweenTaskFlag(record, 'D') && record.ObjectivePhase == AutonomousWorldBotController.TownIdlePhase &&
            record.Activity == AutonomousWorldBotController.TownIdlePhase &&
            DateTime.TryParse(record.ObjectiveExpiresUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime end) &&
            now < end.ToUniversalTime();
    }

    /// <summary>The untilted level-50 draw from the shares. Since #669 (owner, 2026-11-26) no task break uses it: level 50
    /// draws through <see cref="TaskBreakGoal(Func{eAutonomousObjectiveKind})"/> like every other level. Kept for tests.</summary>
    public static eAutonomousObjectiveKind RollLevelFiftyObjective(Random random = null)
    {
        return AutonomousBotGoalPolicy.Choose(50, random);
    }

    public static void MarkPveTaskCompleted(GameBot bot)
    {
        if (bot?.PersistentRecord == null || Is(bot, eAutonomousObjectiveKind.RvR) || IsBetweenPveTasks(bot)) return;
        bot.PersistentRecord.ObjectiveRvrEligibleUtc = string.Empty;
        bot.MarkAutonomousStateDirty();
    }

    // Called only at a task boundary, never from loot handling. Entering this
    // durable phase commits to unloading even after the first slot is freed.
    private static bool TryBeginBetweenTaskServices(GameBot bot)
    {
        if (bot?.PersistentRecord == null)
            return false;
        // A seam (Crafting 2.0 WP0): work done at every natural task break, grouped or not (for example: deliver
        // and commission craft orders). Nothing is registered by default.
        DOL.GS.CraftingEconomy.BotServiceSeams.AtTaskBreak(bot, DOL.GS.CraftingEconomy.TaskBreakPoint.Begin);
        if (bot.Group != null)
            return false;
        // Unload at this task boundary when the bag is nearly full, not only
        // when completely full: otherwise the next task leaves loot on the ground.
        BetweenTaskPlan plan = RollBetweenTaskPlan(bot.HasSpendableAutonomousTrainingPoints,
            AutonomousBotEconomy.IsBackpackNearlyFull(bot), BotRandom.Current.NextDouble(), BotRandom.Current.NextDouble());
        bool downtime = AutonomousBotPersonality.RollTownBreak(bot, BotRandom.Current.NextDouble());
        // Seams (Crafting 2.0 WP0): registered break activities add their letter (the craft trip: 'C'), and a
        // registered town-visit need asks for the inventory stop. With none registered both are empty and draw no
        // random number, so the plan is exactly the old one.
        string activities = DOL.GS.CraftingEconomy.BotServiceSeams.RollBreakActivities(bot, BotRandom.Current,
            out bool activityInventoryStop, out string activityText);
        bool unload = plan.Unload || activityInventoryStop || DOL.GS.CraftingEconomy.BotServiceSeams.WantsVisit(bot);
        if (!plan.Train && !unload && !downtime && activities.Length == 0) return false;
        OfflineWorldBotRecord record = bot.PersistentRecord;
        record.ObjectiveKind = eAutonomousObjectiveKind.SoloPve.ToString();
        record.ObjectiveAssignmentId = BetweenTasksPrefix + (plan.Train ? "T" : "") + activities + (unload ? "I" : "") + (downtime ? "D" : "") +
            "-" + bot.DatabaseID + "-" + GameLoop.GameLoopTime;
        record.ObjectiveAssignedUtc = DateTime.UtcNow.ToString("O");
        // A failed service route cannot trap the bot forever either. Existing
        // movement/progress watchdogs still operate during the trip.
        record.ObjectiveExpiresUtc = DateTime.UtcNow.Add(MaximumBetweenTaskDuration).ToString("O");
        record.ObjectivePveMode = eAutonomousPveCompletionMode.Time.ToString();
        record.ObjectivePveKillTarget = 0;
        record.ObjectivePhase = "Between tasks";
        record.CurrentCampId = string.Empty;
        record.TargetName = string.Empty;
        record.TravelDestination = string.Empty;
        record.ObjectiveProgress = "Task complete; " + (plan.Train ? "train earned specialization points; " : "") + activityText +
            (unload ? "unload backpack; " : "") + (downtime ? "15-30 minute town break if reachable within the maintenance budget; " : "") + "then choose the next task";
        AutonomousBotEconomy.MarkInventoryChanged(bot);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
        return true;
    }

    public static bool BetweenTaskServiceExpired(GameBot bot) => IsBetweenPveTasks(bot) &&
        (!DateTime.TryParse(bot.PersistentRecord.ObjectiveExpiresUtc, null,
             System.Globalization.DateTimeStyles.RoundtripKind, out DateTime due) || due.ToUniversalTime() <= DateTime.UtcNow);

    public static void CompleteBetweenTaskServices(GameBot bot)
    {
        if (!IsBetweenPveTasks(bot)) return;
        // A seam (Crafting 2.0 WP0): the break is closing (for example: hand over what this break's craft trip made).
        DOL.GS.CraftingEconomy.BotServiceSeams.AtTaskBreak(bot, DOL.GS.CraftingEconomy.TaskBreakPoint.End);
        if (BetweenTaskServiceExpired(bot))
            DOL.Logging.LoggerManager.Create(typeof(AutonomousObjectiveAssignments)).Warn(
                $"AUTONOMOUS_BETWEEN_TASK_TIMEOUT bot=\"{bot.Name}\" id={bot.DatabaseID} level={bot.Level} " +
                $"region={bot.CurrentRegionID} x={bot.X} y={bot.Y} z={bot.Z} " +
                $"goal=\"{bot.PersistentRecord.CurrentGoal}\" activity=\"{bot.PersistentRecord.Activity}\" " +
                $"assignment=\"{bot.PersistentRecord.ObjectiveAssignmentId}\"");
        Assign(bot, TaskBreakGoal(bot), (bot.Realm, bot.Level >= 50 ? 50 : bot.Level >= 20 ? 20 : 0), GameLoop.GameLoopTime);
    }

    /// <summary>The goal a bot draws when its task break ends: <see cref="TaskBreakGoal(Func{eAutonomousObjectiveKind})"/>
    /// with the configured mix, tilted by personality.</summary>
    private static eAutonomousObjectiveKind TaskBreakGoal(GameBot bot) =>
        TaskBreakGoal(() => AutonomousBotPersonality.ChooseGoal(bot, () => AutonomousBotGoalPolicy.Choose(bot.Level)));

    /// <summary>
    /// #669 (owner, 2026-11-26): the goal at a task break follows the Bot Goals shares (<see cref="AutonomousBotGoalPolicy.Settings"/>,
    /// the defaults when there is no bot-goals.json, as the launcher shows them) through <paramref name="draw"/>, at every
    /// level and with or without a file. Until 1.2.3 a world without the file gave every bot below 50 SoloPve here, then
    /// (#674) kept level 50's untilted draw (<see cref="RollLevelFiftyObjective"/>); now a world without the file draws
    /// exactly as one with a saved defaults file does.
    /// </summary>
    public static eAutonomousObjectiveKind TaskBreakGoal(Func<eAutonomousObjectiveKind> draw) => draw();
}
