using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using DOL.AI.Brain;

namespace DOL.GS;

/// <summary>
/// In-memory coordination for already-assigned RvR groups. A committed force
/// remains attached through travel, deaths, and regrouping until the objective
/// resolves or its four-hour battle window expires. This layer neither writes
/// objective tenure nor changes keeps, relics, damage, or
/// rewards.  It only tells existing groups where real world combat can happen.
/// </summary>
public static partial class AutonomousRvrEventLayer
{
    private static readonly Logging.Logger Log = Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
    public const long BattleLifetimeMilliseconds = 4 * 60 * 60_000L;
    /// <summary>Time a marching relic army has to reach its keep (a keep siege has the usual hour).</summary>
    public const long RelicMarchMilliseconds = 2 * 60 * 60_000L;

    [DOL.GS.ServerProperties.ServerProperty("autonomous", "rvr_siege_staged_assault",
        "Keep sieges gather the attackers at a siege camp and assault together (108 present, or a viable force at the one-hour deadline) instead of each warband walking in alone.", true)]
    public static bool StagedAssault = true;
    public const long AttendanceFreshnessMilliseconds = 15_000;
    /// <summary>
    /// A bot siege ends as defended once its attackers, having reached the keep, have been gone from it for ten minutes
    /// (run 2026-10-07: Midgard was wiped at Caer Erasleigh and Albion at Blendrake Faste, yet both events held 55+
    /// defenders on post for the rest of a four-hour timer). A player's own attack keeps its defense rules.
    /// </summary>
    public const long RepelMilliseconds = 10 * 60_000;
    public const long StragglerTimeoutMilliseconds = 8 * 60_000L;
    public const long TargetCooldownMilliseconds = 12 * 60_000;
    public const int OrdinaryAssaultCap = 128;
    public const int RelicAssaultCap = 240;
    public const int RelicCarrierRealmCap = 240;

    public enum Intent { Roam, HuntEnemy, AssaultKeep, AssaultRelicKeep, DefendEvent }

    /// <summary>A warband choosing its next objective. RecentWipes: its group's wipes in the last ten minutes (1.2 WP4,
    /// RvrEngagement.RecentWipes); with <see cref="RvrEngagement.RepeatedWipes"/> or more it does not go hunting.</summary>
    /// <remarks><c>Healers</c>: healers and support healers by <see cref="RvrRoles.For"/> (<see cref="ForceStrength.Of"/>).
    /// <c>CanSupplySiege</c> is the force's own say (not a roaming eight, a siege crew it can supply); the size and level
    /// rule is <see cref="ForceStrength.CanSiege"/>, here only (#530).</remarks>
    public sealed record Force(string GroupId, eRealm Realm, int MemberCount, int AverageLevel, int Healers,
        bool CanSupplySiege = true, bool RoamingReserve = false, long[] MemberIds = null, int MinimumMemberLevel = 50,
        int RecentWipes = 0, bool RoamingEight = false)
    {
        public ForceStrength Strength => new(MemberCount, AverageLevel, MinimumMemberLevel, Healers);
        /// <summary>The one "can this force open a siege" rule: <see cref="ForceStrength.CanSiege"/> and its own say.</summary>
        public bool SiegeCapable => Strength.CanSiege && CanSupplySiege;
    }
    public sealed record LiveObjective(string Id, string Name, Intent Kind, eRealm OwningRealm, ushort RegionId,
        int X, int Y, int Z, bool IsRelicKeep, int EnemyCount, int FriendlyCount, int GuardStrength, int ClosedDoors,
        bool IsRelicCarrier = false, bool IsPortalKeep = false, bool UnderAttack = false);
    public sealed record Plan(Intent Intent, string TargetId, string Name, ushort RegionId, int X, int Y, int Z,
        bool IsSharedEvent, string Reason);

    private sealed class ActiveEvent
    {
        public required string TargetId;
        public required LiveObjective Target;
        public required eRealm AttackerRealm;
        public required eRealm DefenderRealm;
        public required bool RelicKeep;
        public required long ExpiresTick;
        public bool BattleStarted;
        public bool PreparationNoticeSent;
        public long CreatedTick;
        public bool AttackObserved;
        /// <summary>Started by a player or the test harness (ForceStart): joined first, and it takes the army of an
        /// automatic siege by the same realm that has not begun fighting yet.</summary>
        public bool Forced;
        public bool ThirdRealmIntervenes = Random.Shared.NextDouble() < RealmEventPolicy.ThirdRealmChance;
        public bool DefenseMustering, DefenseMarching;
        public long DefenseMusterDeadlineTick, DefenseMusterStartTick;
        /// <summary>When scouts saw the attacking army march and the keep's realm was called (0: not yet). CallDefendersAtMarch.</summary>
        public long DefenseCalledTick;
        /// <summary>The losing realm's one counterattack after a player took its keep (StartRetake).</summary>
        public bool Retake;
        public int RetakeCap;
        /// <summary>#530 step 5c: a small strike (keep-strike) of up to three eights on a thinly held keep: a short muster, no
        /// reinforcement draw once the battle is on (RealmEventPolicy.StrikeAttackers, StrikeMusterMilliseconds).</summary>
        public bool Strike;
        public bool DefenseMusterExtended;
        public readonly Dictionary<long, (string Force, long Tick, GameBot Bot)> DefenseMustered = new();
        public long BattleStartedTick;
        /// <summary>Attackers gathered when the army marched (sizes the defense, DefenderCapFor).</summary>
        public int MarchedAttackers;
        /// <summary>Last time any attacker was present at the target after the battle began (RepelMilliseconds).</summary>
        public long AttackersLastSeenTick;
        /// <summary>Who was at the keep during the battle, for the logs (RVR_SIEGE_PRESENCE, RVR_EVENT_ENDED).</summary>
        public long DefendersFirstPresentTick, NextPresenceSampleTick, NextPresenceLogTick;
        public int PeakPresentAttackers, PeakPresentDefenders;
        public bool DefenseReaction;
        public DefenseScale DefenseScale;
        /// <summary>#603 (134A): the player's attacking force last seen at the keep (SeenForceSize), for the PvE call.</summary>
        public int SeenAttackers;
        public long LastPressureTick;
        public string PlayerAccount;
        /// <summary>The player whose attack raised this defense (DefenseReaction); while they or their group are at the
        /// keep, the attackers have not left (PlayerAttackLastSeen).</summary>
        public GamePlayer AttackingPlayer;
        // Staged assault, first stage: the attacking warbands gather at their own border keep and
        // march together once enough are there (or at the muster deadline).
        public bool Marching = true;
        public long MusterDeadlineTick;
        public bool MusterExtended;
        public int MusterExtensions;
        public readonly Dictionary<long, (string Force, long Tick, GameBot Bot, Vector3 Position)> Mustered = new();
        // The marching column: one leader walks the route, the mustered army keeps with it (run 17: armies that
        // walked 50,000+ units one by one lost half their strength to roaming enemies before the siege camp).
        public GameBot MarchLeader;
        // The leader reports each turn it actually leads (TryMarchWithArmy); a leader held by something else (its
        // group's rendezvous, resting, shopping) is replaced, and set aside for a while.
        public long MarchLeaderSinceTick, MarchLeaderHeartbeatTick;
        public readonly Dictionary<long, long> StaleLeaders = new();
        // Last tick each marcher actually took a march turn (its group's own rendezvous can hold it instead).
        public readonly Dictionary<long, long> MarchTurns = new();
        // #766: each marcher's own keep route failing as of its last march turn; a new leader is taken from the others.
        public readonly Dictionary<long, bool> MarchRouteFailing = new();
        public readonly Dictionary<long, (string Force, eRealm Realm, long Tick, GameBot Bot, Vector3 Position, ushort Region)> Present = new();
        public readonly Dictionary<string, int[]> Slots = new(StringComparer.Ordinal);
        public readonly Dictionary<long, (string Force, long ProgressTick, double BestDistance, Vector3 Position, ushort Region)> Travel = new();
        public readonly Dictionary<string, int> Attackers = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> Defenders = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> ThirdRealm = new(StringComparer.Ordinal);
    }

    private static readonly object Sync = new();
    private static readonly Dictionary<string, ActiveEvent> Events = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (long ExpiresTick, Dictionary<eRealm, Dictionary<string, int>> Participants)> CarrierEvents = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, LiveObjective> CarrierTargets = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, long> Cooldowns = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ReleasedForces = new(StringComparer.Ordinal);
    private static long _nextStragglerSweep;
    private static readonly HashSet<string> SelectedKeeps = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SelectedRelics = new(StringComparer.Ordinal);

    // ---- relic campaigns (owner 2026-10-30): every frontier keep a realm holds stands a 3x-health sentinel at its relic
    // temple (RelicGuardManager, the live rule), and a forced relic army that marched straight in was wiped by them
    // (run 2: 125 of 173 deaths at Hibernia's relic keep were guards, 63 of them sentinels). As players did, the
    // attackers first take the keeps whose sentinels still stand there; the relic siege follows once at most
    // MaxSentinelsForRelicAssault are left.
    public const int MaxSentinelsForRelicAssault = 2;
    public const long CampaignRetryMilliseconds = 5 * 60_000;
    /// <summary>Longest wait between two retries of a step that could not start (5, 10, 20, then 30 minutes).</summary>
    public const long CampaignRetryMaximumMilliseconds = 30 * 60_000;
    /// <summary>
    /// A campaign ends after this long without progress (a sentinel keep taken), not six hours after it began (relic
    /// audit 2026-10-31, L1: every step is a full muster, march and siege, 1-2 hours, and at least four of
    /// the six sentinel keeps must fall). Scaled with the travel time.
    /// </summary>
    public static long CampaignIdleMilliseconds => 6 * 60 * 60_000L;
    /// <summary>A campaign whose last three steps took no sentinel keep (or lost them again) gives up.</summary>
    public const int CampaignMaxStepsWithoutProgress = 3;
    private sealed class RelicCampaign
    {
        public required LiveObjective Relic;
        public required eRealm Attacker;
        public string StepId;
        public long ContinueAt;     // 0 = waiting for the current step to end
        public long DeadlineTick;   // no progress by then: the campaign ends
        public bool StepEnded;      // the last step's event ended (EndEvent); judged at the next continuation
        public int LastHeld = -1;   // sentinel keeps held when the last step began
        public int StepsWithoutProgress;
        public int Retries;         // consecutive continuations that could not start a step
    }
    private static readonly Dictionary<string, RelicCampaign> Campaigns = new(StringComparer.Ordinal);

    /// <summary>The frontier keeps whose sentinels still stand at this relic keep.</summary>
    public static int[] HeldSentinelKeeps(LiveObjective relic) =>
        relic?.IsRelicKeep == true
            ? DOL.GS.GameEvents.RelicGuardManager.SentinelKeepsAt(relic.OwningRealm, relic.RegionId, relic.X, relic.Y)
            : [];

    public static LiveObjective ObjectiveForKeep(DOL.GS.Keeps.AbstractGameKeep keep) =>
        new($"rvr-keep-{keep.KeepID}", keep.Name, keep.IsRelic ? Intent.AssaultRelicKeep : Intent.AssaultKeep,
            keep.Realm, keep.Region, keep.X, keep.Y, keep.Z, keep.IsRelic, 0, 0,
            keep.Guards.Values.Count(g => g.IsAlive), keep.Doors.Values.Count(d => d.IsAlive && d.State == eDoorState.Closed));

    private static DOL.GS.Keeps.AbstractGameKeep NextSentinelKeep(LiveObjective relic, long now) =>
        HeldSentinelKeeps(relic)
            .Select(id => GameServer.KeepManager.GetKeepByID(id))
            .Where(k => k != null && !Events.ContainsKey($"rvr-keep-{k.KeepID}") && !OnCooldown($"rvr-keep-{k.KeepID}", now))
            .OrderBy(k => (long)(k.X - relic.X) * (k.X - relic.X) + (long)(k.Y - relic.Y) * (k.Y - relic.Y))
            .FirstOrDefault();

    public static bool ForceStart(LiveObjective target, eRealm attacker, long now, out string reason)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (target?.IsRelicKeep == true && target.OwningRealm != attacker &&
                attacker is eRealm.Albion or eRealm.Midgard or eRealm.Hibernia)
            {
                // One relic campaign per relic keep: another realm's would have its steps taken over.
                if (Campaigns.TryGetValue(target.Id, out RelicCampaign other) && other.Attacker != attacker)
                {
                    reason = $"{GlobalConstants.RealmToName(other.Attacker)} is already on a relic campaign against {target.Name}.";
                    return false;
                }
                int[] held = HeldSentinelKeeps(target);
                if (held.Length > MaxSentinelsForRelicAssault)
                {
                    var next = NextSentinelKeep(target, now);
                    if (next == null)
                    {
                        reason = $"{target.Name} still has {held.Length} sentinels, and none of their keeps can be attacked right now (a siege or a cooldown).";
                        return false;
                    }
                    LiveObjective step = ObjectiveForKeep(next);
                    if (!ForceStartCore(step, attacker, now, out string stepReason))
                    {
                        reason = $"{target.Name} still has {held.Length} sentinels; the first step, {next.Name}, could not start: {stepReason}";
                        return false;
                    }
                    if (!Campaigns.TryGetValue(target.Id, out RelicCampaign campaign))
                        Campaigns[target.Id] = campaign = new RelicCampaign { Relic = target, Attacker = attacker, DeadlineTick = now + CampaignIdleMilliseconds };
                    campaign.StepId = step.Id;
                    campaign.ContinueAt = 0;
                    campaign.StepEnded = false;
                    campaign.Retries = 0;
                    campaign.LastHeld = held.Length;
                    DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer)).Info(
                        $"RVR_RELIC_CAMPAIGN relic={target.Id} attacker={attacker} sentinels={held.Length} step={step.Id} (\"{next.Name}\")");
                    reason = $"{target.Name} still has {held.Length} sentinels. The army takes {next.Name} first; the relic siege follows by itself once at most {MaxSentinelsForRelicAssault} are left.";
                    return true;
                }
                // The relic siege itself. Relic audit 2026-10-31 (B4): the campaign was removed BEFORE the siege was tried, so
                // a siege that could not start (an automatic siege on the keep, or its cooldown) ended the campaign silently.
                // It now stays (and is retried) until the siege really starts.
                bool ownCampaign = Campaigns.ContainsKey(target.Id);
                if (ownCampaign && Events.TryGetValue(target.Id, out ActiveEvent running) &&
                    running.AttackerRealm == attacker && !running.DefenseReaction)
                {
                    Campaigns.Remove(target.Id);
                    reason = $"{target.Name}: the relic siege by {GlobalConstants.RealmToName(attacker)} is already under way.";
                    if (DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer)) is { IsInfoEnabled: true } endedLog) endedLog.Info(
                        $"RVR_RELIC_CAMPAIGN_ENDED relic={target.Id} attacker={attacker} reason=\"relic siege already running\"");
                    return true;
                }
                bool started = ForceStartCore(target, attacker, now, out reason);
                if (started && ownCampaign && Campaigns.Remove(target.Id) &&
                    DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer)) is { IsInfoEnabled: true } siegeLog)
                    siegeLog.Info(
                        $"RVR_RELIC_CAMPAIGN_SIEGE relic={target.Id} attacker={attacker} sentinels={held.Length} reason=\"relic siege started\"");
                return started;
            }
            return ForceStartCore(target, attacker, now, out reason);
        }
    }

    /// <summary>A campaign whose step has ended goes on: the next sentinel keep, or the relic siege itself.</summary>
    private static void ContinueRelicCampaigns(long now)
    {
        if (Campaigns.Count == 0) return;
        foreach ((string relicId, RelicCampaign campaign) in Campaigns.ToArray())
        {
            // A step whose event vanished without EndEvent (it cannot be found any more) has ended too.
            if (campaign.ContinueAt == 0 && campaign.StepId != null && !Events.ContainsKey(campaign.StepId))
            {
                campaign.ContinueAt = now + 60_000;
                campaign.StepEnded = true;
            }
            if (campaign.ContinueAt == 0 || now < campaign.ContinueAt)
                continue;
            var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
            var relicKeep = int.TryParse(relicId["rvr-keep-".Length..], out int relicKeepId) ? GameServer.KeepManager?.GetKeepByID(relicKeepId) : null;
            if (relicKeep == null || relicKeep.Realm == campaign.Attacker)
            {
                Campaigns.Remove(relicId);
                if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CAMPAIGN_ENDED relic={relicId} attacker={campaign.Attacker} reason=\"{(relicKeep == null ? "relic keep not found" : "relic keep changed hands")}\"");
                continue;
            }
            LiveObjective relic = ObjectiveForKeep(relicKeep);
            if (campaign.StepEnded)
            {
                // L1: judge the step that just ended: did the realm's held sentinel keeps go down?
                campaign.StepEnded = false;
                int held = HeldSentinelKeeps(relic).Length;
                if (campaign.LastHeld < 0 || held < campaign.LastHeld)
                {
                    campaign.StepsWithoutProgress = 0;
                    campaign.DeadlineTick = now + CampaignIdleMilliseconds;
                    if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CAMPAIGN_PROGRESS relic={relicId} attacker={campaign.Attacker} step={campaign.StepId} sentinels={held} " +
                        $"(was {campaign.LastHeld}) idleHours={CampaignIdleMilliseconds / 3_600_000d:0.#}");
                }
                else campaign.StepsWithoutProgress++;
                campaign.LastHeld = held;
            }
            if (now > campaign.DeadlineTick || campaign.StepsWithoutProgress >= CampaignMaxStepsWithoutProgress)
            {
                Campaigns.Remove(relicId);
                if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CAMPAIGN_ENDED relic={relicId} attacker={campaign.Attacker} reason=\"" +
                    (now > campaign.DeadlineTick ? $"no progress for {CampaignIdleMilliseconds / 3_600_000d:0.#} hours"
                        : $"no sentinel keep taken in {campaign.StepsWithoutProgress} steps") + "\"");
                continue;
            }
            bool started = ForceStart(relic, campaign.Attacker, now, out string why);
            if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CAMPAIGN_CONTINUE relic={relicId} attacker={campaign.Attacker} started={started} reason=\"{why}\"");
            if (!started && Campaigns.TryGetValue(relicId, out RelicCampaign still))
            {
                // B4: a siege or cooldown in the way: try again, backing off (5, 10, 20, then every 30 minutes).
                still.Retries++;
                still.ContinueAt = now + CampaignRetryDelay(still.Retries);
                if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CAMPAIGN_RETRY relic={relicId} attacker={still.Attacker} attempt={still.Retries} " +
                    $"nextMinutes={CampaignRetryDelay(still.Retries) / 60_000}");
            }
        }
    }

    /// <summary>Wait before retry number <paramref name="attempt"/> (1-based) of a campaign step that could not start.</summary>
    public static long CampaignRetryDelay(int attempt) =>
        Math.Min(CampaignRetryMaximumMilliseconds, CampaignRetryMilliseconds << Math.Clamp(attempt - 1, 0, 3));

    private static bool ForceStartCore(LiveObjective target, eRealm attacker, long now, out string reason)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (target == null || target.IsPortalKeep || target.IsRelicCarrier ||
                attacker is not (eRealm.Albion or eRealm.Midgard or eRealm.Hibernia) ||
                target.OwningRealm == attacker)
            { reason = "Choose an enemy capturable keep and an attacking realm."; return false; }
            if (Events.ContainsKey(target.Id) || OnCooldown(target.Id, now))
            { reason = "This objective already has an event or an active cooldown."; return false; }
            // A player may force as many sieges as they like (owner, 2026-10-07); the automatic
            // scheduler's one-attack-per-realm and start-chance limits never apply here.
            Events[target.Id] = new ActiveEvent
            {
                TargetId = target.Id, Target = target, AttackerRealm = attacker,
                DefenderRealm = target.OwningRealm, RelicKeep = target.IsRelicKeep, Forced = true,
                CreatedTick = now, ExpiresTick = now + RealmEventPolicy.RecruitmentMilliseconds(Random.Shared.NextDouble())
            };
            SupersedeAutomaticSieges(Events[target.Id], now);
            // News topics by stage (chat audit 2026-11-18: "outer door at ailinne is down" was said while the army mustered):
            // siege_muster and siege_warning before the battle, siege_attack and siege_defend once it has begun.
            // #523 (i): a staged siege names where its army musters.
            string musterPlace = StagedAssault ? MusterPlace(attacker, target.RegionId) : null;
            RealmEventNotices.Queue(target.Id, attacker, musterPlace != null
                    ? $"Warbands are gathering at {musterPlace} to assault {Place(target.Name)}. Join them there!"
                    : $"Warbands are marching on {Place(target.Name)}. Join the assault as you arrive!",
                "siege_muster", RealmEventNotices.KeepSlots(target.Name, target.OwningRealm));
            RealmEventRecords.Begin(target.Id, target.Name, target.IsRelicKeep ? "Relic keep" : "Keep", GlobalConstants.RealmToName(attacker), "Forced continuous siege; defender: " + GlobalConstants.RealmToName(target.OwningRealm));
            // Staged assault: the attackers gather at their physical siege camp and the battle opens
            // when enough are there (or at the one-hour deadline with a viable force). Arriving one
            // at a time, attackers fed a defended keep piecemeal and no keep was ever taken.
            if (!StagedAssault)
                StartBattle(Events[target.Id], now, "forced assault opened; forces converge without formation staging");
            else
            {
                BeginMuster(Events[target.Id], now);
                RealmEventRecords.Progress(target.Id, "Rally", "Forced siege: attackers muster at their border keep, then march to the siege camp", 0, 0);
            }
            reason = "Assault opened. Reinforcements travel immediately; existing battles and roaming reserves are preserved.";
            return true;
        }
    }

    public static bool ResetCooldown(string id)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (Events.ContainsKey(id) || CarrierEvents.ContainsKey(id)) return false;
            Cooldowns.Remove(id);
            return true;
        }
    }

    public static long CooldownRemaining(string id, long now)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents)) return Math.Max(0, Cooldowns.GetValueOrDefault(id) - now);
    }

    public static Dictionary<string, string> ForceTargets()
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in Events.Values)
                foreach (string force in e.Attackers.Keys.Concat(e.Defenders.Keys).Concat(e.ThirdRealm.Keys))
                    result[force] = e.TargetId;
            foreach (var e in CarrierEvents)
                foreach (string force in e.Value.Participants.Values.SelectMany(p => p.Keys)) result[force] = e.Key;
            return result;
        }
    }

    public static LiveObjective ChooseVariedTarget(IEnumerable<LiveObjective> candidates, ISet<string> used, Random random = null)
    {
        var eligible = candidates.ToArray();
        if (eligible.Length == 0) return null;
        var fresh = eligible.Where(candidate => !used.Contains(candidate.Id)).ToArray();
        if (fresh.Length == 0) { used.Clear(); fresh = eligible; }
        return fresh[(random ?? Random.Shared).Next(fresh.Length)];
    }

    public static double MajorAssaultWeight(int memberCount, int averageLevel)
    {
        double size = Math.Clamp((memberCount - 2d) / 6d, 0d, 1d);
        double level = Math.Clamp((averageLevel - 25d) / 25d, 0d, 1d);
        return Math.Clamp(size * 0.55d + level * 0.45d, 0d, 1d);
    }

    /// <summary>
    /// Event notices create an inclination, never conscription.  The ceiling
    /// deliberately leaves a roaming reserve even while an event has open
    /// capacity; a force that opened an assault is already recorded and is not
    /// evaluated by this gate again.
    /// </summary>
    public static bool ShouldJoinActiveEvent(Force force, int existingParticipants, int cap,
        bool relicImportance, bool defending, double roll)
    {
        if (force == null || cap <= 0 || existingParticipants + force.MemberCount > cap)
            return false;

        double forceStrength = MajorAssaultWeight(force.MemberCount, force.AverageLevel);
        double importance = relicImportance ? 0.33d : 0.19d;
        double defenderNeed = defending ? 0.12d : 0d;
        double attendance = Math.Clamp(existingParticipants / (double)cap, 0d, 1d);
        // Attendance raises the attraction so established rallies fill before
        // new forces scatter across sparse objectives. A roaming reserve still
        // remains outside the event system.
        double probability = Math.Clamp(0.18d + importance + defenderNeed + forceStrength * 0.20d + attendance * 0.36d,
            0.12d, 0.78d);
        return Math.Clamp(roll, 0d, 1d) < probability;
    }

    public static Intent ChooseIntent(Force force, bool hasEnemy, bool hasOrdinaryKeep, bool hasRelicKeep, double roll)
    {
        roll = Math.Clamp(roll, 0d, 1d);
        // The old director's wipe rule (1.2 WP4): a force that wiped repeatedly regroups (roams) before it hunts again.
        if (RvrEngagement.WipedRepeatedly(force.RecentWipes))
            return Intent.Roam;
        if (!force.SiegeCapable)
            return hasEnemy ? Intent.HuntEnemy : Intent.Roam;

        double weight = MajorAssaultWeight(force.MemberCount, force.AverageLevel);
        if (hasRelicKeep && force.MemberCount >= RelicSiegeMinimumMembers && force.Strength.CanSiege && roll < weight * 0.15d)
            return Intent.AssaultRelicKeep;
        if (hasOrdinaryKeep && roll < weight)
            return Intent.AssaultKeep;
        return hasEnemy ? Intent.HuntEnemy : Intent.Roam;
    }

    public const double RelicSiegeShare = 0.12;
    /// <summary>A relic siege needs a bigger force than a keep siege (six, beside <see cref="ForceStrength.CanSiege"/>).</summary>
    public const int RelicSiegeMinimumMembers = 6;

    // Chance-based concurrent sieges (one attack per realm). Off in the legacy event-layer tests, which
    // document the one-siege-at-a-time ChooseIntent rules.
    public static bool SiegeScheduling = true;
    private static long _lastSiegeActiveTick;

    /// <summary>Chance per minute that a new siege starts, by how many are running and how long none has.</summary>
    public static double SiegeStartChancePerMinute(int active, double idleMinutes) => active switch
    {
        0 => Math.Min(1, 0.25 + 0.25 * Math.Max(0, idleMinutes)),
        1 => 0.04,
        2 => 0.012,
        _ => 0,
    };

    /// <summary>
    /// A realm's own catch-up chance per minute once it has gone 30 minutes without opening a siege (2% more per minute,
    /// at most 50%). On 2026-10-19 one server-wide roll let Albion open all four sieges: its warbands formed first
    /// after each raid (Albion's raids run ten minutes ahead), and with one siege running the next had a 4% chance a minute.
    /// </summary>
    public static double RealmCatchUpChance(double realmIdleMinutes) =>
        realmIdleMinutes <= 30 ? 0 : Math.Min(0.5, (realmIdleMinutes - 30) * 0.02);

    public static double RealmSiegeStartChancePerMinute(int active, double idleMinutes, double realmIdleMinutes) =>
        Math.Min(1, SiegeStartChancePerMinute(active, idleMinutes) + RealmCatchUpChance(realmIdleMinutes));

    private static readonly Dictionary<eRealm, long> NextRealmSiegeRoll = new();
    private static readonly Dictionary<eRealm, long> RealmLastAttackTick = new();
    private static readonly HashSet<eRealm> RealmSiegeReady = new();

    // Called under Sync. Each realm rolls once a minute for its own next attack; a won roll waits for that realm's next
    // siege-capable force (one attack per realm at a time is enforced by the caller).
    private static bool SiegeStartAllowed(long nowTick, eRealm realm)
    {
        int active = Events.Values.Count(entry => !entry.DefenseReaction);
        if (active > 0) _lastSiegeActiveTick = nowTick;
        if (RealmSiegeReady.Contains(realm)) return true;
        if (nowTick < NextRealmSiegeRoll.GetValueOrDefault(realm)) return false;
        NextRealmSiegeRoll[realm] = nowTick + 60_000;
        double idleMinutes = active == 0 ? (nowTick - _lastSiegeActiveTick) / 60_000d : 0;
        double realmIdleMinutes = (nowTick - RealmLastAttackTick.GetValueOrDefault(realm)) / 60_000d;
        bool ready = Random.Shared.NextDouble() < RealmSiegeStartChancePerMinute(active, idleMinutes, realmIdleMinutes);
        if (ready) RealmSiegeReady.Add(realm);
        return ready;
    }

    public static Plan ChooseOrJoin(Force force, IReadOnlyCollection<LiveObjective> objectives, long nowTick, double roll)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            // Defensive boundary: protected hubs cannot become new events,
            // reinforcements or reserve patrols, even if a caller supplies one.
            Plan plan = ChooseCore(force, objectives?.Where(objective => !objective.IsPortalKeep).ToArray(), nowTick, roll);
            if (force != null)
            {
                if (plan?.IsSharedEvent == true && force.MemberIds != null && Events.TryGetValue(plan.TargetId, out var joined))
                    foreach (long id in force.MemberIds)
                        joined.Travel.TryAdd(id, (force.GroupId, nowTick, double.PositiveInfinity, default, 0));
                // A warband occupies exactly one event reservation, including
                // when switching from the siege to a moving relic carrier.
                foreach (ActiveEvent active in Events.Values.Where(active => active.TargetId != plan?.TargetId || plan?.IsSharedEvent != true))
                {
                    active.Attackers.Remove(force.GroupId);
                    active.Defenders.Remove(force.GroupId);
                    active.ThirdRealm.Remove(force.GroupId);
                    active.Slots.Remove(force.GroupId);
                }
                foreach (var entry in CarrierEvents.Where(entry => entry.Key != plan?.TargetId || plan?.IsSharedEvent != true))
                    foreach (var realm in entry.Value.Participants.Values) realm.Remove(force.GroupId);
                LeaveClaimHold(force.GroupId, plan?.IsSharedEvent == true ? plan.TargetId : null, nowTick);
            }
            return plan;
        }
    }

    private static Plan ChooseCore(Force force, IReadOnlyCollection<LiveObjective> objectives, long nowTick, double roll)
    {
        if (force == null || string.IsNullOrWhiteSpace(force.GroupId) || force.Realm == eRealm.None || objectives == null)
            return null;

        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Cleanup(nowTick, objectives);
            if (!force.Strength.AtSiegeLevel)
                return ReservePlan(force, objectives.Where(o => !o.IsRelicCarrier && o.Kind is not Intent.AssaultKeep and not Intent.AssaultRelicKeep).ToArray());
            if (ReleasedForces.ContainsKey(force.GroupId)) return null;

            Plan committed = CommittedPlan(force, objectives, nowTick);
            if (committed != null)
                return committed;

            if (force.RoamingReserve)
                return ReservePlan(force, objectives);

            LiveObjective carrier = objectives.FirstOrDefault(objective => objective.IsRelicCarrier && !OnCooldown(objective.Id, nowTick));
            if (carrier != null)
            {
                if (TryJoinCarrier(carrier, force, nowTick, roll))
                    return ToPlan(force.Realm == carrier.OwningRealm ? Intent.DefendEvent : Intent.HuntEnemy, carrier, true,
                        force.Realm == carrier.OwningRealm
                            ? "Escorting the live allied relic carrier with capped support."
                            : "Contesting the live enemy relic carrier with capped three-realm participation.");
                // #523 (f): a force that stays out of the relic chase is not held in reserve for it. It may join a running
                // siege, or open one outside the carrier's frontier (CarrierBlocksSiege below).
                objectives = objectives.Where(objective => objective.Id != carrier.Id).ToArray();
            }

            // Prefer completing the best-attended compatible rally instead of
            // spreading warbands across several nearly empty objectives.
            foreach (ActiveEvent active in Events.Values
                         .Where(active => !active.DefenseReaction)
                         .OrderByDescending(active => active.Forced)
                         .ThenBy(active => active.BattleStarted)
                         .ThenByDescending(active => JoinPriority(active, force))
                         .ThenBy(active => active.TargetId, StringComparer.Ordinal))
            {
                LiveObjective target = objectives.FirstOrDefault(objective => objective.Id == active.TargetId);
                if (target == null)
                    continue;
                if (!IsLatestDefenseFocus(active)) continue;
                if (target.UnderAttack) active.AttackObserved = true;
                // 1.2: a roaming eight defends its realm's keeps but is not drafted into another realm's keep event.
                if (!RvrRoamSplit.MayJoinKeepEvent(force.RoamingEight, force.Realm == active.DefenderRealm)) continue;
                // The attacking commitment raises the alarm before combat. Defenders
                // form next; the third realm joins after both primary forces exist.
                if (force.Realm != active.AttackerRealm && !(SiegeScheduling
                        ? RealmEventPolicy.CanRespond(force.Realm == active.DefenderRealm, active.AttackObserved,
                            active.BattleStarted, active.ThirdRealmIntervenes, nowTick - active.BattleStartedTick)
                        : RealmEventPolicy.CanRecruitRealm(force.Realm == active.DefenderRealm, active.AttackObserved || active.BattleStarted,
                            active.Attackers.Values.Sum(), active.Defenders.Values.Sum(), Capacity(active))))
                    continue;
                if (force.Realm == active.AttackerRealm)
                {
                    // #530 step 5c: a strike draws no reinforcements once its battle is on.
                    if (force.AverageLevel >= ForceStrength.SiegeMinimumLevel && (!active.BattleStarted || active.Attackers.ContainsKey(force.GroupId) ||
                        !active.Strike && ShouldJoinActiveEvent(force, active.Attackers.Values.Sum(), AttackerCapFor(active), active.RelicKeep, false, roll)) &&
                        TryJoin(active.Attackers, force, AttackerCapFor(active)))
                        return ToPlan(Intent: active.RelicKeep ? Intent.AssaultRelicKeep : Intent.AssaultKeep, target, true,
                            $"Choosing to rally to the active {(active.RelicKeep ? "relic-keep" : "keep")} assault; participation is capped.");
                    continue;
                }
                if (force.Realm == active.DefenderRealm)
                {
                    if (force.AverageLevel >= ForceStrength.SiegeMinimumLevel && (!active.BattleStarted || active.Defenders.ContainsKey(force.GroupId) ||
                        ShouldJoinActiveEvent(force, active.Defenders.Values.Sum(), Capacity(active), active.RelicKeep, true, roll)) &&
                        TryJoin(active.Defenders, force, DefenderCapFor(active)))
                    {
                        if (SiegeScheduling && !active.DefenseMustering) BeginDefenseMuster(active, nowTick);
                        GoStraightInWhenUnderFire(active, nowTick);
                        return ToPlan(Intent.DefendEvent, target, true,
                            "Choosing to converge to defend the live opposing-realm assault; participation is capped.");
                    }
                    continue;
                }
                // The third realm contests the same event under its own cap;
                // it must never overwrite the first attacker's registration.
                if (force.AverageLevel >= ForceStrength.SiegeMinimumLevel && (!active.BattleStarted || active.ThirdRealm.ContainsKey(force.GroupId) ||
                    ShouldJoinActiveEvent(force, active.ThirdRealm.Values.Sum(), Capacity(active), active.RelicKeep, false, roll)) &&
                    TryJoin(active.ThirdRealm, force, SiegeScheduling ? RealmEventPolicy.ThirdRealmCap(active.RelicKeep) : Capacity(active)))
                    return ToPlan(active.RelicKeep ? Intent.AssaultRelicKeep : Intent.AssaultKeep,
                        target, true, "Third-realm force contesting the siege under its own participation cap.");
            }

            // Concentrate the available siege forces on one objective. Realms
            // waiting for their alarm retain roaming, not a second empty rally.
            // Several sieges can run at once, one attack per realm (Midgard on Albion while Hibernia hits
            // Midgard). A new one starts on a once-a-minute roll: likely within minutes when none is
            // running, occasional with one, rare with two (owner, 2026-10-07).
            if (Events.Values.Any(active => !active.DefenseReaction &&
                    (!SiegeScheduling || active.AttackerRealm == force.Realm)))
                return ReservePlan(force, objectives);
            // #523 (f): a relic in motion holds only its own frontier (the period: the relic run drew the zerg, the other
            // fronts still fought). It used to send every force on the server to the reserve for the two hours or more a
            // carrier event lives.
            IReadOnlyCollection<ushort> carrierFrontiers = CarrierFrontiers(objectives);
            if (carrierFrontiers == null)
                return ReservePlan(force, objectives);

            bool hasEnemy = objectives.Any(objective => objective.Kind == Intent.HuntEnemy && objective.EnemyCount > 0);
            LiveObjective[] relicCandidates = objectives.Where(objective => objective.Kind == Intent.AssaultRelicKeep && objective.IsRelicKeep &&
                                                               objective.OwningRealm != force.Realm && !Events.ContainsKey(objective.Id) && !OnCooldown(objective.Id, nowTick) &&
                                                               !CarrierBlocksSiege(objective.RegionId, carrierFrontiers))
                .ToArray();
            // Relic audit 2026-10-31 (M5): a realm whose own relic sits in an enemy relic keep goes for that keep first.
            LiveObjective[] retakes = relicCandidates.Where(candidate => HoldsRelicOf(candidate, force.Realm)).ToArray();
            LiveObjective relic = ChooseVariedTarget(retakes.Length > 0 ? retakes : relicCandidates, SelectedRelics);
            LiveObjective keep = ChooseVariedTarget(objectives.Where(objective => objective.Kind == Intent.AssaultKeep && !objective.IsRelicKeep &&
                                                              objective.OwningRealm != force.Realm && !Events.ContainsKey(objective.Id) && !OnCooldown(objective.Id, nowTick) &&
                                                              !CarrierBlocksSiege(objective.RegionId, carrierFrontiers))
                , SelectedKeeps);
            if (relic != null && HeldSentinelKeeps(relic) is { Length: > MaxSentinelsForRelicAssault } held)
            {
                // Too many sentinels at that relic keep: a warband that would go for it takes one of their keeps instead
                // (owner 2026-10-30, the live way to open a relic siege). Ordinary keep choices are left alone.
                LiveObjective feeder = objectives
                    .Where(o => o.Kind == Intent.AssaultKeep && !o.IsRelicKeep && o.OwningRealm == relic.OwningRealm &&
                                !Events.ContainsKey(o.Id) && !OnCooldown(o.Id, nowTick) &&
                                !CarrierBlocksSiege(o.RegionId, carrierFrontiers) &&
                                held.Any(id => o.Id == $"rvr-keep-{id}"))
                    .OrderBy(o => (long)(o.X - relic.X) * (o.X - relic.X) + (long)(o.Y - relic.Y) * (o.Y - relic.Y))
                    .FirstOrDefault();
                if (feeder != null && Random.Shared.NextDouble() < RelicSiegeShare)
                    keep = feeder;
                relic = null;
            }
            bool siegeCapable = force.SiegeCapable;
            if (SiegeScheduling && (keep != null || relic != null) && siegeCapable && !SiegeStartAllowed(nowTick, force.Realm))
                return ReservePlan(force, objectives);
            // Relic sieges are the larger, rarer event: about one new siege in eight, strong warbands only.
            Intent intent = !SiegeScheduling ? ChooseIntent(force, hasEnemy, keep != null, relic != null, roll)
                : !siegeCapable || keep == null && relic == null ? ChooseIntent(force, hasEnemy, false, false, roll)
                : relic != null && force.MemberCount >= RelicSiegeMinimumMembers && force.Strength.CanSiege && (keep == null || Random.Shared.NextDouble() < RelicSiegeShare)
                    ? Intent.AssaultRelicKeep : keep != null ? Intent.AssaultKeep : ChooseIntent(force, hasEnemy, false, false, roll);
            LiveObjective selected = intent switch
            {
                Intent.AssaultRelicKeep => relic,
                Intent.AssaultKeep => keep,
                Intent.HuntEnemy => objectives.Where(objective => objective.Kind == Intent.HuntEnemy && objective.EnemyCount > 0)
                    .OrderBy(objective => Math.Abs(objective.EnemyCount - force.MemberCount)).FirstOrDefault(),
                _ => objectives.Where(objective => objective.Kind == Intent.Roam).OrderBy(_ => Random.Shared.Next()).FirstOrDefault() ??
                     objectives.Where(objective => objective.Kind == Intent.HuntEnemy).OrderBy(_ => Random.Shared.Next()).FirstOrDefault(),
            };
            if (selected == null)
                return null;

            if (intent is Intent.AssaultKeep or Intent.AssaultRelicKeep)
            {
                // #530 step 5c: a thinly held keep may draw a small strike instead of a full siege. The count is read only when
                // a strike can open (the share is 0 until the owner answers question 138).
                int defendersNear = intent == Intent.AssaultKeep && !selected.IsRelicKeep && StrikeShareNow > 0 ? DefendersNearKeep(selected) : -1;
                bool strike = defendersNear >= 0 && RealmEventPolicy.OpensStrike(selected.IsRelicKeep, defendersNear, StrikeRoll(), StrikeShareNow);
                ActiveEvent active = new()
                {
                    TargetId = selected.Id,
                    Target = selected,
                    AttackerRealm = force.Realm,
                    DefenderRealm = selected.OwningRealm,
                    RelicKeep = selected.IsRelicKeep,
                    ExpiresTick = nowTick + RealmEventPolicy.RecruitmentMilliseconds(Random.Shared.NextDouble()),
                    CreatedTick = nowTick,
                    Strike = strike,
                };
                active.Attackers[force.GroupId] = force.MemberCount;
                Events[selected.Id] = active;
                RealmSiegeReady.Remove(force.Realm);
                RealmLastAttackTick[force.Realm] = nowTick;
                if (Log.IsInfoEnabled) Log.Info($"RVR_EVENT_OPENED target={selected.Id} name=\"{selected.Name}\" relic={selected.IsRelicKeep} " +
                         $"attacker={GlobalConstants.RealmToName(force.Realm)} defender={GlobalConstants.RealmToName(selected.OwningRealm)} warband={force.GroupId} size={force.MemberCount} kind={SiegeKind(active)} defendersNear={defendersNear}");
                // A strike is its own ledger kind, so the siege balance's replay (Keep and Relic keep rows) leaves it out.
                RealmEventRecords.Begin(selected.Id, selected.Name, LedgerKind(strike, selected.IsRelicKeep), GlobalConstants.RealmToName(force.Realm), "Automatic continuous siege; defender: " + GlobalConstants.RealmToName(selected.OwningRealm));
                if (!StagedAssault)
                    StartBattle(active, nowTick, "automatic assault opened; each assigned bot converges without formation staging");
                else
                {
                    BeginMuster(active, nowTick, strike ? RealmEventPolicy.StrikeMusterMilliseconds : HomeMusterMilliseconds);
                    RealmEventRecords.Progress(selected.Id, "Rally", strike
                        ? "Small strike: up to three warbands muster at their border keep for a few minutes, then march"
                        : "Automatic siege: attackers muster at their border keep, then march to the siege camp", force.MemberCount, 0);
                }
                // #523 (i): the notice names the muster place (the portal outpost in the target frontier, else the border keep).
                string musterPlace = StagedAssault ? MusterPlace(force.Realm, selected.RegionId) : null;
                RealmEventNotices.Queue(active.TargetId, force.Realm, musterPlace != null
                    ? $"Warbands are gathering at {musterPlace} to assault {Place(selected.Name)}. Join them there!"
                    : StagedAssault
                    ? $"Warbands are gathering to assault {Place(selected.Name)}. Join them at the siege camp!"
                    : $"Warbands are marching on {Place(selected.Name)}. Reinforcements join the battle on arrival.",
                    StagedAssault ? "siege_muster" : "siege_attack", RealmEventNotices.KeepSlots(selected.Name, selected.OwningRealm));
                (selected.IsRelicKeep ? SelectedRelics : SelectedKeeps).Add(selected.Id);
                return ToPlan(intent, selected, true,
                    $"Opening a time-limited {(selected.IsRelicKeep ? "relic-keep" : "keep")} assault; same-realm warbands may rally and defenders may answer.");
            }

            return ToPlan(intent, selected, false,
                intent == Intent.HuntEnemy ? "Small or lower-level warband is hunting a live opposing force." :
                "No major assault selected; roaming a live frontier objective.");
        }
    }

    /// <summary>The ledger kind of a small strike (#530 step 5c): not "Keep", so the siege balance's replay leaves it out.</summary>
    public const string StrikeLedgerKind = "Keep strike";

    /// <summary>
    /// The ledger kind an automatic keep siege is recorded under (#530 owner 139A): a strike as <see cref="StrikeLedgerKind"/>,
    /// never "Keep" or "Relic keep", the two kinds the siege balance's start-up replay reads
    /// (RealmEventRecordStore.SiegeResultsWithDetails). Pure.
    /// </summary>
    public static string LedgerKind(bool strike, bool relic) => strike ? StrikeLedgerKind : relic ? "Relic keep" : "Keep";

    private static Plan ToPlan(Intent Intent, LiveObjective target, bool shared, string reason) =>
        new(Intent, target.Id, target.Name, target.RegionId, target.X, target.Y, target.Z, shared, reason);

    private static Plan ReservePlan(Force force, IReadOnlyCollection<LiveObjective> objectives)
    {
        LiveObjective target = objectives.Where(objective => objective.Kind == Intent.Roam)
            .OrderBy(_ => Random.Shared.Next()).FirstOrDefault()
            ?? objectives.Where(objective => objective.Kind == Intent.HuntEnemy && !objective.IsRelicCarrier && objective.EnemyCount > 0)
                .OrderBy(_ => Random.Shared.Next()).FirstOrDefault();
        return target == null ? null : ToPlan(target.Kind == Intent.HuntEnemy ? Intent.HuntEnemy : Intent.Roam, target, false,
            "Keeping a deliberate roaming reserve instead of automatically joining the active event.");
    }

    /// <summary>
    /// Each realm's share of a bot siege. Run 2026-10-07: battle reinforcements filled defenders and the third realm to
    /// the attacker cap (64 each), so armies that marched with 33-34 met 54-56 defenders plus the keep's guards and every
    /// siege failed. Defenders answer the army that actually marched (DefenseRatio of it, at least 8); the third realm
    /// keeps its own cap.
    /// </summary>
    private static int SiegeRealmCap(ActiveEvent active, eRealm realm) =>
        realm == active.AttackerRealm ? AttackerCapFor(active) : realm == active.DefenderRealm ? DefenderCapFor(active) :
        SiegeScheduling ? RealmEventPolicy.ThirdRealmCap(active.RelicKeep) : Capacity(active);

    private static int DefenderCapFor(ActiveEvent active)
    {
        if (!SiegeScheduling) return Capacity(active);
        int cap = RealmEventPolicy.DefenderCap(active.RelicKeep, active.DefenderRealm);
        return active.MarchedAttackers <= 0 ? cap
            : RealmEventPolicy.DefendersFor(active.MarchedAttackers, active.Attackers.Values.Sum(),
                RealmEventPolicy.EffectiveDefenseRatioFor(active.DefenderRealm), cap);
    }

    /// <summary>
    /// The attackers a bot siege may draw. 2026-11-06: once the defenders' share is at its limit and attackers still take
    /// most keeps, the siege balance trims this cap (SiegeDefenseBalance.MaximumAttackerTrim). 2026-11-27 (#523, question 52): the
    /// defending realm's own record sets the trim from its third siege (the server-wide record before that), so one realm's lost keeps never shrink the armies attacking another. A forced siege, a retake and a
    /// player-attack defense keep their own caps. Posts and slots stay sized by <see cref="Capacity"/>.
    /// </summary>
    private static int AttackerCapFor(ActiveEvent active) =>
        active.Strike ? RealmEventPolicy.StrikeAttackers :
        SiegeScheduling && !active.Forced && !active.Retake && !active.DefenseReaction
            ? RealmEventPolicy.EffectiveAttackerCap(active.RelicKeep, active.DefenderRealm) : Capacity(active);

    private static int Capacity(ActiveEvent active) => active.DefenseReaction ? 240 : active.Retake ? active.RetakeCap :
        SiegeScheduling ? RealmEventPolicy.AttackerCap(active.RelicKeep) : active.RelicKeep ? RelicAssaultCap : OrdinaryAssaultCap;

    // Battle start: the dynamic sieges use 85% of their attacker cap at the posts (half on a strike or at the
    // deadline); the legacy tests keep the 108/170 and 32/48 rules.
    private static bool Ready(ActiveEvent active, bool deadline, long nowTick) =>
        // #530 step 5c: a strike starts once most of what marched stands at the keep, at least one eight. A strike still
        // mustering has marched nothing (MarchedAttackers 0, so a quorum of 8): it does not start at the keep before its march
        // order, however many of its warbands already stand there (review of #989).
        active.Strike ? active.Marching && Attendance(active, active.AttackerRealm, nowTick) >= ArrivalQuorum(active.MarchedAttackers)
        : SiegeScheduling
        ? Attendance(active, active.AttackerRealm, nowTick) >= RealmEventPolicy.DynamicStartThreshold(active.RelicKeep, deadline)
        : RealmEventPolicy.SiegeReady(active.RelicKeep, deadline, Attendance(active, active.AttackerRealm, nowTick),
            Attendance(active, active.DefenderRealm, nowTick));

    private static Plan CommittedPlan(Force force, IReadOnlyCollection<LiveObjective> objectives, long nowTick)
    {
        if (HomeDefenseBreakOff(force, objectives, nowTick) is { } home) return home;
        foreach (ActiveEvent active in Events.Values)
        {
            // A local route/candidate refresh is not an event cancellation.
            // Keep the committed destination while the normal route recovery
            // handles any temporary inability to reach it.
            LiveObjective target = objectives.FirstOrDefault(objective => objective.Id == active.TargetId) ?? active.Target;
            if (active.Attackers.ContainsKey(force.GroupId))
            {
                TryJoin(active.Attackers, force, AttackerCapFor(active));
                return ToPlan(active.RelicKeep ? Intent.AssaultRelicKeep : Intent.AssaultKeep, target, true,
                    "This force remains committed to the siege through defeat and regrouping.");
            }
            if (active.Defenders.ContainsKey(force.GroupId))
            {
                TryJoin(active.Defenders, force, DefenderCapFor(active));
                return ToPlan(Intent.DefendEvent, target, true,
                    "This force remains committed to defending the siege through defeat and regrouping.");
            }
            if (active.ThirdRealm.ContainsKey(force.GroupId))
            {
                TryJoin(active.ThirdRealm, force, SiegeRealmCap(active, OtherRealm(active)));
                return ToPlan(active.RelicKeep ? Intent.AssaultRelicKeep : Intent.AssaultKeep, target, true,
                    "This third-realm force remains committed to the siege through defeat and regrouping.");
            }
        }

        foreach (var entry in CarrierEvents)
        foreach (var realm in entry.Value.Participants)
        {
            if (!realm.Value.ContainsKey(force.GroupId))
                continue;
            LiveObjective target = objectives.FirstOrDefault(objective => objective.Id == entry.Key) ?? CarrierTargets.GetValueOrDefault(entry.Key);
            if (target == null)
                continue;
            TryJoin(realm.Value, force, RelicCarrierRealmCap);
            return ToPlan(force.Realm == target.OwningRealm ? Intent.DefendEvent : Intent.HuntEnemy, target, true,
                force.Realm == target.OwningRealm
                    ? "This force remains committed to the relic escort through defeat and regrouping."
                    : "This force remains committed to intercepting the relic through defeat and regrouping.");
        }
        // #523 (h): a force that took a keep holds it for the claim; any event it joined comes first.
        return ClaimHoldPlan(force.GroupId, objectives, nowTick);
    }

    public sealed record BattleNotice(string TargetId, string Kind, eRealm Attacker, eRealm Defender,
        int Attackers, int Defenders, int ThirdRealm, int CapPerRealm, long RemainingMilliseconds,
        bool BattleStarted = false, int PresentAttackers = 0, int PresentDefenders = 0, int PresentThirdRealm = 0,
        long MusterRemainingMilliseconds = -1);

    public static BattleNotice[] Snapshot()
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Expire(GameLoop.GameLoopTime);
            return Events.Values.Where(entry => entry.ExpiresTick > GameLoop.GameLoopTime)
                .Select(entry => new BattleNotice(entry.TargetId, entry.DefenseReaction ? "SIEGE — immediate defense response" : entry.BattleStarted ? "SIEGE — ongoing" : entry.RelicKeep ? "Relic siege rally" : "Keep siege rally",
                    entry.AttackerRealm, entry.DefenderRealm, entry.Attackers.Values.Sum(), entry.Defenders.Values.Sum(),
                    entry.ThirdRealm.Values.Sum(), Capacity(entry),
                    Math.Max(0, entry.ExpiresTick - GameLoop.GameLoopTime), entry.BattleStarted,
                    Attendance(entry, entry.AttackerRealm, GameLoop.GameLoopTime),
                    Attendance(entry, entry.DefenderRealm, GameLoop.GameLoopTime),
                    Attendance(entry, OtherRealm(entry), GameLoop.GameLoopTime),
                    // gathering: time to the march order; 0 = the army is marching; -1 = no muster stage
                    entry.BattleStarted || entry.DefenseReaction || entry.MusterDeadlineTick == 0 ? -1
                        : entry.Marching ? 0 : Math.Max(1, entry.MusterDeadlineTick - GameLoop.GameLoopTime))).ToArray();
        }
    }

    public sealed record RallyOrder(string TargetId, eRealm Attacker, eRealm Defender, int[] Slots, long RemainingMilliseconds,
        bool HomeMuster = false);

    // Quicker rallies (owner 2026-10-07: relic rallies took over an hour): 12 minutes to gather, one 5-minute extension.
    public const long HomeMusterMilliseconds = 12 * 60_000;
    public const long MusterExtensionMilliseconds = 5 * 60_000;
    // Relic sieges need the larger army (MarchThreshold 170). Run 9 (2026-10-14): the Dun Dagda muster marched at its
    // 12+5 minute deadline with 60 of 171 assigned, reached the keep with 12 and lost 186 bots to Hibernia. A relic
    // muster gets 25 minutes and, while it is under 120, up to six 10-minute extensions. Run 15 (2026-10-16): after two
    // extensions the Dun Dagda army marched with 98, about 60 reached the keep and the relic guards (three times a
    // keep guard's health, untouchable from range) and 44 defenders killed them in four minutes; run 13's 135 took the
    // gate to 3%.
    public const long RelicMusterMilliseconds = 25 * 60_000;
    public const long RelicMusterExtensionMilliseconds = 10 * 60_000;
    public const int RelicMusterExtensions = 6;
    // The army marches once it can start the battle on arrival (108 for a keep, 170 for a relic keep,
    // or 85% of the attackers assigned when fewer). Run 14: marching at 64 sent half an army against
    // full-strength defenders; it lost the field before the battle could start (34 present, then 8).
    public static int MarchThreshold(bool relic, int assigned) =>
        Math.Max(8, Math.Min(relic ? 170 : 108, assigned * 85 / 100));

    /// <summary>Attackers at their posts that open a marched siege without the leader: 60% of the army that marched, at least 8.</summary>
    public static int ArrivalQuorum(int marchedAttackers) => Math.Max(8, marchedAttackers * 6 / 10);

    /// <summary>The march leader reached the keep: the marched army attacks at once.</summary>
    public static void ReportArmyArrived(string targetId, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            if (Events.TryGetValue(targetId, out var active) && !active.BattleStarted && MarchedArmy(active))
                StartBattle(active, nowTick, "the marching army reached the keep and attacks at once; defenders and third-realm reinforcements may respond");
    }

    /// <summary>An army that mustered at home and has been given the march order (the start threshold already met).</summary>
    private static bool MarchedArmy(ActiveEvent active) =>
        active.Marching && active.MusterDeadlineTick != 0 && !active.DefenseReaction;

    /// <summary>The retake roll after a player capture (<see cref="RealmEventPolicy.RetakeFollowsPlayerCapture"/>). A field so
    /// a test can fix it.</summary>
    private static Func<double> RetakeRoll = () => Random.Shared.NextDouble();

    /// <summary>#530 step 5c: the strike roll, the share it must beat (<see cref="RealmEventPolicy.StrikeShare"/>, 0 until the
    /// owner answers question 138) and the count of the keep realm's gamebots near a keep. Fields so a test can fix them.</summary>
    private static Func<double> StrikeRoll = () => BotRandom.NextDouble();
    private static double StrikeShareNow = RealmEventPolicy.StrikeShare;
    private static Func<LiveObjective, int> DefendersNearKeep = CountDefendersNearKeep;

    /// <summary>
    /// The keep realm's live autonomous gamebots inside the keep's fighting ring (<see cref="AttackerAtKeep"/>: same region,
    /// within 9,500, Z within 2,000): what a small force would meet there. Read only when a strike can open.
    /// </summary>
    private static int CountDefendersNearKeep(LiveObjective keep)
    {
        if (keep == null) return 0;
        int near = 0;
        foreach (GameBot bot in AutonomousBotRegistry.Snapshot())
            if (bot != null && CountsAsDefender(bot.IsAutonomousWorldBot, bot.Realm, keep.OwningRealm,
                    AttackerAtKeep(bot.IsAlive, bot.ObjectState == GameObject.eObjectState.Active, bot.CurrentRegionID, keep.RegionId,
                        bot.X - keep.X, bot.Y - keep.Y, bot.Z - keep.Z)))
                near++;
        return near;
    }

    /// <summary>
    /// #530 (the #989 re-review's second pin): a bot counts toward a keep's defenders near it only when it is an autonomous
    /// gamebot of the keep's own realm inside the keep's fighting ring. An attacker's bots at the keep, a third realm's, and
    /// companions never make a keep look defended. Pure.
    /// </summary>
    public static bool CountsAsDefender(bool autonomousGamebot, eRealm botRealm, eRealm keepRealm, bool insideRing) =>
        autonomousGamebot && botRealm == keepRealm && insideRing;

    /// <summary>
    /// The realm that lost a keep to a player's attack makes one organised attempt to take it back: a short muster at
    /// its outpost, a march, then the strike on arrival, sized like the defense that failed. It ends when the keep is
    /// retaken or after 30 minutes of battle; it never repeats (a retake is not a player defense). It comes only when the
    /// retake roll does (#523 (d), RealmEventPolicy.RetakeFollowsPlayerCapture).
    /// </summary>
    private static void StartRetake(ActiveEvent lost, eRealm newOwner, long nowTick)
    {
        eRealm retaker = lost.DefenderRealm;
        if (retaker is not (eRealm.Albion or eRealm.Midgard or eRealm.Hibernia) || retaker == newOwner) return;
        Cooldowns.Remove(lost.TargetId);
        var target = lost.Target with { OwningRealm = newOwner };
        var retake = new ActiveEvent
        {
            TargetId = target.Id, Target = target, AttackerRealm = retaker, DefenderRealm = newOwner,
            RelicKeep = lost.RelicKeep, CreatedTick = nowTick, Retake = true,
            RetakeCap = Math.Max(64, ResponseCap(true, lost.DefenseScale)),
            ExpiresTick = nowTick + RetakeMusterMilliseconds + RealmEventPolicy.RecruitmentMilliseconds(0),
        };
        Events[target.Id] = retake;
        BeginMuster(retake, nowTick, RetakeMusterMilliseconds);
        string loser = GlobalConstants.RealmToName(retaker);
        string musterPlace = MusterPlace(retaker, target.RegionId) ?? "the outpost";
        RealmEventNotices.Queue(target.Id, retaker, $"{Place(target.Name)} has fallen! Rally at {musterPlace}: we take it back.",
            "keep_lost", new Dictionary<string, string>(RealmEventNotices.KeepSlots(target.Name, newOwner)) { ["winner"] = GlobalConstants.RealmToName(newOwner) });
        RealmEventNotices.QueueScreen(target.Id, retaker, $"{loser} rallies to retake {Place(target.Name)}!", AnnouncementKind.RvrBattleground);
        RealmEventNotices.QueueScreen(target.Id, newOwner, $"{loser} is rallying to take back {Place(target.Name)}!", AnnouncementKind.RvrBattleground);
        RealmEventRecords.Begin(target.Id, target.Name, target.IsRelicKeep ? "Relic keep" : "Keep", loser,
            "Retake attempt after a player captured the keep; one try");
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_RETAKE_STARTED target={target.Id} keep=\"{target.Name}\" retaker={loser} " +
            $"holder={GlobalConstants.RealmToName(newOwner)} cap={retake.RetakeCap} musterMinutes={RetakeMusterMilliseconds / 60_000}");
    }

    private static void BeginMuster(ActiveEvent active, long nowTick, long milliseconds = HomeMusterMilliseconds)
    {
        if (active.RelicKeep && !active.Retake && milliseconds == HomeMusterMilliseconds) milliseconds = RelicMusterMilliseconds;
        active.Marching = false;
        active.MusterDeadlineTick = nowTick + milliseconds;
        // The forward rally keeps its full hour after the march order.
        active.ExpiresTick = Math.Max(active.ExpiresTick, nowTick + Math.Max(milliseconds, HomeMusterMilliseconds) + RealmEventPolicy.RecruitmentMilliseconds(0));
    }

    // The defense gathers as one quick rally (nearest friendly keep) and goes in together: it marches at
    // 85% of its cap or after six minutes. Trickling defenders were picked off one at a time.
    public const long DefenseMusterMilliseconds = 6 * 60_000;
    public const long DefenseMusterExtensionMilliseconds = 4 * 60_000;
    /// <summary>A player's attack: the defenders gather (80% of the force, at most ten minutes), then march in together.</summary>
    public const long PlayerDefenseMusterMilliseconds = 10 * 60_000;
    /// <summary>The losing realm musters (80% of its army, at most ten minutes) for its one retake attempt, then fights for 30.</summary>
    public const long RetakeMusterMilliseconds = 10 * 60_000;
    public const long RetakeBattleMilliseconds = 30 * 60_000;

    /// <summary>
    /// How many gathered defenders a player-triggered defense (and the retake that follows a lost keep) waits for
    /// before it marches (owner 2026-10-07: a huge force matters more than speed): 80% of the force, or the
    /// 10-minute muster runs out, whichever comes first. The third realm never musters (it stays chaotic).
    /// </summary>
    public static int DefenseWaveSize(int called) => Math.Max(Math.Min(called, 6), called * 80 / 100);

    private static void BeginDefenseMuster(ActiveEvent active, long nowTick, long milliseconds = DefenseMusterMilliseconds)
    {
        active.DefenseMustering = true;
        active.DefenseMarching = false;
        active.DefenseMusterDeadlineTick = nowTick + milliseconds;
        active.DefenseMusterStartTick = nowTick;
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_DEFENSE_MUSTER target={active.TargetId} defenders={GlobalConstants.RealmToName(active.DefenderRealm)} " +
            $"cap={(active.DefenseReaction ? ResponseCap(true, active.DefenseScale) : DefenderCapFor(active))} minutes={milliseconds / 60_000}");
    }

    /// <summary>
    /// Owner, 2026-10-20: once the attackers are at the keep there is no defense muster; defenders go straight in.
    /// Blendrake Faste: the first Midgard defenders formed 26 minutes into the siege, mustered for six minutes, never
    /// marched, and the keep fell eleven minutes later with no defender there.
    /// </summary>
    private static void GoStraightInWhenUnderFire(ActiveEvent active, long nowTick)
    {
        if (active.DefenseMustering && !active.DefenseMarching &&
            RealmEventPolicy.DefendersSkipMuster(active.BattleStarted, Attendance(active, active.AttackerRealm, nowTick)))
            GiveDefenseMarch(active, nowTick, "the attackers are already at the keep; defenders go straight in");
    }

    /// <summary>
    /// Owner, 2026-10-20: home defense comes first. A warband committed to attacking an enemy keep breaks off to
    /// defend its own realm's keep when that siege has begun and the defense is under half its cap, as long as the
    /// attack keeps at least half its army. Raid members are never RvR forces, so this never pulls from a raid.
    /// 2026-10-20: about 80 Midgard bots kept attacking Caer Sursbrooke while Albion took Blendrake Faste with no
    /// Midgard defender ever arriving.
    /// </summary>
    /// <summary>
    /// Whether a warband committed to an attack should re-plan because its own realm's keep needs it (a committed
    /// warband otherwise never re-plans during a siege). 2026-10-20: Caer Hurbury fell in 13 minutes with no Albion
    /// defense while 62 Albion bots kept attacking Dun Da Behnn, and no break-off was ever evaluated.
    /// </summary>
    public static bool HomeDefenseCalls(string groupId, eRealm realm, int memberCount)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (string.IsNullOrEmpty(groupId)) return false;
            ActiveEvent attack = Events.Values.FirstOrDefault(active => active.Attackers.ContainsKey(groupId));
            if (attack != null) return HomeDefenseTarget(attack, realm, memberCount) != null;
            ActiveEvent defense = Events.Values.FirstOrDefault(active => active.Defenders.ContainsKey(groupId));
            if (defense == null) return false;
            if (OtherDefenseTarget(defense, realm, memberCount) != null) return true;
            LogDefenseBreakOffDeclined(groupId, defense, realm, memberCount, null);
            return false;
        }
    }

    /// <summary>
    /// #854 (rc.5: 60 moments when a realm had two keeps under siege, no <c>defenseLeft=</c> breakoff): one budgeted
    /// <c>RVR_DEFENSE_BREAKOFF_DECLINED</c> row when a warband defending one keep stays although its realm defends another.
    /// It names the realm's other defence nearest to drawing it (started, not a player-attack reaction, fewest defenders
    /// first; the target when <paramref name="joinRefused"/>) and the first condition that refused
    /// (<see cref="RealmEventPolicy.DefenderBreakOffRefusal"/>, or <c>join-refused</c> when the target was found but its
    /// cap refused the warband), with the numbers. Nothing when the realm has no other defence. Under the lock.
    /// </summary>
    private static void LogDefenseBreakOffDeclined(string groupId, ActiveEvent defense, eRealm realm, int memberCount,
        ActiveEvent joinRefused)
    {
        if (!SiegeScheduling || defense == null || defense.DefenderRealm != realm || !Log.IsInfoEnabled) return;
        ActiveEvent other = joinRefused ?? Events.Values
            .Where(active => active != defense && active.DefenderRealm == realm)
            .OrderBy(active => active.DefenseReaction ? 1 : 0)
            .ThenBy(active => DefendersCalled(active) ? 0 : 1)
            .ThenBy(active => active.Defenders.Values.Sum())
            .FirstOrDefault();
        if (other == null || !RvrLogBudget.Take("RVR_DEFENSE_BREAKOFF_DECLINED", GameLoop.GameLoopTime, 6)) return;
        int homeDefenders = other.Defenders.Values.Sum(), homeCap = DefenderCapFor(other);
        int sourceDefenders = defense.Defenders.Values.Sum(), sourceCap = DefenderCapFor(defense);
        int relics = MountedRelicsAt(defense.Target);
        string reason = joinRefused != null ? "join-refused" : RealmEventPolicy.DefenderBreakOffRefusal(defense.DefenseReaction,
            relics, other.DefenseReaction, DefendersCalled(other), homeDefenders, homeCap, sourceDefenders, sourceCap, memberCount);
        Log.Info(DefenseBreakOffDeclinedRow(groupId, GlobalConstants.RealmToName(realm), defense.TargetId, other.TargetId, reason,
            memberCount, other.BattleStarted, DefendersCalled(other), homeDefenders, homeCap, sourceDefenders, sourceCap, relics,
            Events.Values.Count(active => active != defense && active.DefenderRealm == realm)));
    }

    /// <summary>
    /// The text of the <c>RVR_DEFENSE_BREAKOFF_DECLINED</c> row. <c>targetStarted</c> is the target's battle;
    /// <c>targetMarching</c> (#854) is whether its defenders are called, i.e. its attackers have marched (or been seen) or its
    /// battle has begun (<see cref="RealmEventPolicy.DefendersCalled"/>). Pure.
    /// </summary>
    public static string DefenseBreakOffDeclinedRow(string groupId, string realmName, string from, string to, string reason,
        int size, bool targetStarted, bool targetMarching, int homeDefenders, int homeCap, int sourceDefenders, int sourceCap,
        int relics, int otherDefenses) =>
        $"RVR_DEFENSE_BREAKOFF_DECLINED force={groupId} realm={realmName} from={from} to={to} reason={reason} size={size} " +
        $"targetStarted={(targetStarted ? "yes" : "no")} targetMarching={(targetMarching ? "yes" : "no")} " +
        $"targetDefenders={homeDefenders}/{homeCap} sourceDefenders={sourceDefenders}/{sourceCap} " +
        $"sourceNeeds={RealmEventPolicy.SourceKeepsAtLeast(sourceDefenders, sourceCap)} sourceRelics={relics} otherDefenses={otherDefenses}";

    /// <summary>Whether this siege's defenders are called: its attackers marched (or were seen attacking) or its battle began.
    /// The same condition that lets ordinary defenders respond (<see cref="RealmEventPolicy.CanRespond"/>).</summary>
    private static bool DefendersCalled(ActiveEvent active) => RealmEventPolicy.DefendersCalled(active.AttackObserved, active.BattleStarted);

    /// <summary>
    /// #854: a warband defending one keep of its realm answers another of its realm's keeps whose attackers are marching or
    /// whose siege has begun (DefendersCalled; never one whose army still gathers at its border keep) and whose
    /// defense is under half its cap, while the defense it leaves keeps at least half its own (RealmEventPolicy.
    /// DefenderBreaksOffToDefend, the thresholds of the owner's home-defense-first rule of 2026-10-20). A player-attack
    /// defense keeps its own redirect rule (CanRedirectDefense) and is neither a source nor a target here. A keep that holds
    /// a relic right now never sends help (owner, 2026-12-01, 89A: RealmEventPolicy.DefenseSendsHelp), read live on every
    /// call so it follows relics as they move; any keep, one holding a relic included, can still receive help.
    /// </summary>
    private static ActiveEvent OtherDefenseTarget(ActiveEvent defense, eRealm realm, int memberCount) =>
        !SiegeScheduling || defense.DefenseReaction || defense.DefenderRealm != realm ||
        !RealmEventPolicy.DefenseSendsHelp(MountedRelicsAt(defense.Target)) ? null : Events.Values
            .Where(active => active != defense && active.DefenderRealm == realm && !active.DefenseReaction && DefendersCalled(active))
            .OrderBy(active => active.Defenders.Values.Sum())
            .FirstOrDefault(active => RealmEventPolicy.DefenderBreaksOffToDefend(active.Defenders.Values.Sum(), DefenderCapFor(active),
                defense.Defenders.Values.Sum(), DefenderCapFor(defense), memberCount));

    private static ActiveEvent HomeDefenseTarget(ActiveEvent attack, eRealm realm, int memberCount) =>
        !SiegeScheduling || attack.Forced ? null : Events.Values
            .Where(active => active != attack && active.DefenderRealm == realm && active.BattleStarted && IsLatestDefenseFocus(active))
            .OrderBy(active => active.Defenders.Values.Sum())
            .FirstOrDefault(active => RealmEventPolicy.BreaksOffToDefend(active.Defenders.Values.Sum(), DefenderCapFor(active),
                attack.Attackers.Values.Sum(), attack.MarchedAttackers, memberCount));

    private static Plan HomeDefenseBreakOff(Force force, IReadOnlyCollection<LiveObjective> objectives, long nowTick)
    {
        if (!SiegeScheduling || force.AverageLevel < ForceStrength.SiegeMinimumLevel) return null;
        ActiveEvent attack = Events.Values.FirstOrDefault(active => active.Attackers.ContainsKey(force.GroupId));
        // #854: a defending warband answers its realm's other, emptier defense the same way.
        ActiveEvent defense = attack == null ? Events.Values.FirstOrDefault(active => active.Defenders.ContainsKey(force.GroupId)) : null;
        if (attack == null && defense == null) return null;
        ActiveEvent home = attack != null ? HomeDefenseTarget(attack, force.Realm, force.MemberCount)
            : OtherDefenseTarget(defense, force.Realm, force.MemberCount);
        if (home == null) return null;
        if (!TryJoin(home.Defenders, force, DefenderCapFor(home)))
        {
            if (defense != null) LogDefenseBreakOffDeclined(force.GroupId, defense, force.Realm, force.MemberCount, home);
            return null;
        }
        ActiveEvent source = attack ?? defense;
        (attack != null ? attack.Attackers : defense.Defenders).Remove(force.GroupId);
        source.Slots.Remove(force.GroupId);
        if (defense != null)
            foreach (long id in force.MemberIds ?? []) defense.Present.Remove(id);
        if (!home.DefenseMustering) BeginDefenseMuster(home, nowTick);
        GoStraightInWhenUnderFire(home, nowTick);
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_HOME_DEFENSE_BREAKOFF force={force.GroupId} realm={GlobalConstants.RealmToName(force.Realm)} " +
            $"from={source.TargetId} to={home.TargetId} size={force.MemberCount} defenders={home.Defenders.Values.Sum()}/{DefenderCapFor(home)} " +
            (attack != null ? $"attackLeft={attack.Attackers.Values.Sum()}" : $"defenseLeft={defense.Defenders.Values.Sum()}/{DefenderCapFor(defense)}"));
        LiveObjective target = objectives.FirstOrDefault(objective => objective.Id == home.TargetId) ?? home.Target;
        return ToPlan(Intent.DefendEvent, target, true, attack != null
            ? "Breaking off the attack to defend our own keep under siege."
            : "Leaving a well-held defense to defend another of our keeps under siege.");
    }

    private static int DefenseMusterAttendance(ActiveEvent active, long nowTick) => active.DefenseMustered.Values
        .Count(entry => nowTick - entry.Tick <= AttendanceFreshnessMilliseconds && entry.Bot?.IsAlive == true &&
            entry.Bot.ObjectState == GameObject.eObjectState.Active && active.Defenders.ContainsKey(entry.Force));

    private static void GiveDefenseMarch(ActiveEvent active, long nowTick, string reason)
    {
        if (active.DefenseMarching) return;
        active.DefenseMarching = true;
        RealmEventNotices.Queue(active.TargetId, active.DefenderRealm, $"The defense rally marches to relieve {Place(active.Target.Name)}!",
            SiegeNewsTopic(false, active.BattleStarted), RealmEventNotices.KeepSlots(active.Target.Name, active.AttackerRealm));
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        // assigned= is every defender of the event: after the battle has begun they go straight in, so mustered=0 there is
        // not an empty march (aa537ce, 16:38:53: "marched with 0" could not tell the two apart).
        if (log.IsInfoEnabled) log.Info($"RVR_DEFENSE_MARCH target={active.TargetId} mustered={DefenseMusterAttendance(active, nowTick)} " +
            $"assigned={active.Defenders.Values.Sum()} battle={active.BattleStarted} reason=\"{reason}\"");
    }

    public enum DefenseMusterDeadlineOutcome { March, Extend, StandDown }

    /// <summary>
    /// What a defense muster does at its deadline: stand down when no defense force is assigned any more (no march with
    /// nobody), wait once more (4 minutes) when a bot siege's muster is under half its cap, else march.
    /// </summary>
    public static DefenseMusterDeadlineOutcome DefenseMusterDeadline(int assignedDefenders, int gathered, int cap,
        bool playerDefense, bool extended)
    {
        if (assignedDefenders <= 0) return DefenseMusterDeadlineOutcome.StandDown;
        if (!playerDefense && !extended && gathered < cap / 2) return DefenseMusterDeadlineOutcome.Extend;
        return DefenseMusterDeadlineOutcome.March;
    }

    private static int MusterAttendance(ActiveEvent active, long nowTick) => active.Mustered.Values
        .Count(entry => nowTick - entry.Tick <= AttendanceFreshnessMilliseconds && entry.Bot?.IsAlive == true &&
            entry.Bot.ObjectState == GameObject.eObjectState.Active && active.Attackers.ContainsKey(entry.Force));

    private static void GiveMarchOrder(ActiveEvent active, long nowTick, string reason)
    {
        if (active.Marching) return;
        active.Marching = true;
        active.MarchedAttackers = MusterAttendance(active, nowTick);
        // A relic keep lies deep in the enemy realm: the Dun Dagda army (run 4) needed well over an hour from its
        // Emain Macha muster through the defenders on the way and failed at the one-hour mark.
        active.ExpiresTick = Math.Max(active.ExpiresTick, nowTick + (active.RelicKeep ? RelicMarchMilliseconds
            : RealmEventPolicy.RecruitmentMilliseconds(0)));
        RealmEventNotices.Queue(active.TargetId, active.AttackerRealm, $"The army marches on {Place(active.Target.Name)}! Form up at the siege camp.",
            "siege_muster", RealmEventNotices.KeepSlots(active.Target.Name, active.DefenderRealm));
        CallDefendersAtMarch(active, nowTick);
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled)
        {
            var pool = SiegePool(AutonomousBotRegistry.Snapshot().Select(bot => (bot.Realm, (int)bot.Level,
                AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.RvR))), active.AttackerRealm);
            int elsewhere = Events.Values.Where(other => other != active && other.AttackerRealm == active.AttackerRealm)
                .Sum(other => other.Attackers.Values.Sum());
            log.Info($"RVR_SIEGE_MARCH target={active.TargetId} mustered={active.MarchedAttackers} " +
                     SiegeArmyFields(SiegeKind(active), active.MarchedAttackers, MusterNeeded(active),
                         active.Attackers.Values.Sum(), pool.Level50, pool.Rvr, elsewhere, RealmEventPolicy.EffectiveDefenseRatioFor(active.DefenderRealm)) +
                     $" reason=\"{reason}\"");
        }
    }

    /// <summary>
    /// Scouts see the army leave its border keep, and the keep's realm is called to defend it now, not when the attackers
    /// reach its walls. Owner's PC, 1.1.3 RC nights (2026-11-08/09): of 18 bot sieges 12 keeps fell, in 4-11 minutes of
    /// battle for 8 of them; the defenders were called only as the battle began (RVR_DEFENSE_MUSTER in the same second as
    /// RVR_SIEGE_STARTED), and the first one reached the keep 3-14 minutes later (7 captures), or never (5). Every siege whose
    /// defenders were there within two minutes of the battle's start was held (3 of 3). The march itself took 9-37 minutes,
    /// time the defenders now have to gather and man the walls. The third realm still joins only once the battle is on.
    /// </summary>
    private static void CallDefendersAtMarch(ActiveEvent active, long nowTick)
    {
        if (!RealmEventPolicy.DefendersCalledAtMarch(SiegeScheduling, active.DefenseReaction, active.Retake) ||
            active.DefenseCalledTick > 0) return;
        active.AttackObserved = true;
        active.DefenseCalledTick = nowTick;
        RealmEventNotices.Queue(active.TargetId, active.DefenderRealm,
            $"Scouts report {GlobalConstants.RealmToName(active.AttackerRealm)}'s army marching on {Place(active.Target.Name)}! Gather to defend it.",
            "siege_warning", RealmEventNotices.KeepSlots(active.Target.Name, active.AttackerRealm));
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_DEFENSE_CALLED target={active.TargetId} defenders={GlobalConstants.RealmToName(active.DefenderRealm)} " +
            $"marched={active.MarchedAttackers} cap={DefenderCapFor(active)} reason=\"scouts saw the army march\"");
    }

    /// <summary>A bot siege whose defenders are being gathered: its battle is on, or scouts saw its army march.</summary>
    private static bool RecruitsDefenders(ActiveEvent active) =>
        active.BattleStarted || !active.DefenseReaction && active.DefenseCalledTick > 0;

    /// <summary>
    /// The attacking realm's level-50 gamebots online and how many of them are on RvR duty: what a siege muster can draw
    /// on. Overnight 2026-11-04/05 nine of eleven sieges marched with 9-45 attackers (two captured) while the realms kept
    /// 581-597 level 50s online all night, and nothing logged how many were in the frontier (docs/NIGHT-SIEGES-AND-MARFACH.md).
    /// </summary>
    public static (int Level50, int Rvr) SiegePool(IEnumerable<(eRealm Realm, int Level, bool Rvr)> bots, eRealm realm)
    {
        int level50 = 0, rvr = 0;
        foreach (var (botRealm, level, onRvr) in bots ?? [])
        {
            if (botRealm != realm || level < 50) continue;
            level50++;
            if (onRvr) rvr++;
        }
        return (level50, rvr);
    }

    /// <summary>
    /// What kind of attack this is, for the logs. A full siege musters for <see cref="MusterNeeded(bool)"/>; a deliberate small
    /// strike (#530 step 5c; owner, 2026-11-05: "small raiding parties or attacks are still realistic from time to time",
    /// lightly held keeps, docs/NIGHT-SIEGES-AND-MARFACH.md) logs its own kind, keep-strike, so its results are told apart
    /// from a siege that marched thin by accident (<see cref="MarchedThin"/> is never true for it).
    /// </summary>
    public static string SiegeKind(bool relic, bool retake = false, bool defenseReaction = false, bool strike = false) =>
        defenseReaction ? "player-attack-defense" : retake ? "retake" : relic ? "relic-siege" : strike ? "keep-strike" : "keep-siege";

    private static string SiegeKind(ActiveEvent active) => SiegeKind(active.RelicKeep, active.Retake, active.DefenseReaction, active.Strike);

    /// <summary>What the muster of this attack waited for, for the logs' needed=: a strike's three eights, else <see cref="MusterNeeded(bool)"/>.</summary>
    private static int MusterNeeded(ActiveEvent active) => active.Strike ? RealmEventPolicy.StrikeAttackers : MusterNeeded(active.RelicKeep);

    /// <summary>The army a siege muster waits for (64 for a keep, 120 for a relic keep).</summary>
    public static int MusterNeeded(bool relic) => RealmEventPolicy.DynamicStartThreshold(relic, true);

    /// <summary>A siege that marched short of the army its muster waited for: thin by accident, not a planned small strike.</summary>
    public static bool MarchedThin(string kind, int marched, int needed) =>
        kind is "keep-siege" or "relic-siege" && marched > 0 && marched < needed;

    /// <summary>The army fields of RVR_SIEGE_MARCH: the kind of attack, what the muster waited for and whether the march
    /// fell short of it, the forces assigned, the realm's pool, its other sieges, the defense share.</summary>
    public static string SiegeArmyFields(string kind, int marched, int needed, int assigned, int realmLevel50, int realmRvr,
        int inOtherSieges, double defenseShare) =>
        $"kind={kind} needed={needed} thin={(MarchedThin(kind, marched, needed) ? "true" : "false")} " +
        $"assigned={assigned} realmLevel50={realmLevel50} realmRvr={realmRvr} inOtherSieges={inOtherSieges} " +
        $"defenseShare={defenseShare.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>
    /// The live leader of a marching army (the mustered attacker with the lowest id; the next one takes over if it
    /// falls). Null before the march, once the battle has started, or for an event without a muster.
    /// </summary>
    /// <summary>
    /// A siege objective's name as players read it in announcements. Objectives are labelled "keep Caer Sursbrooke" /
    /// "relic keep Dun Dagda" (bot goal lists), and the announcements added "the keep" again: "Our army has laid siege to
    /// the keep keep Caer Sursbrooke!" (owner report 2026-10-16).
    /// </summary>

    /// <summary>
    /// The chat news topic of a siege notice by its stage: before the battle the attackers muster ("siege_muster") and the
    /// defenders are warned ("siege_warning"); once it has begun, "siege_attack" and "siege_defend" (chat audit 2026-11-18:
    /// door, ram and lord-room lines were said during the muster). Pure.
    /// </summary>
    public static string SiegeNewsTopic(bool attackers, bool battleStarted) =>
        attackers ? battleStarted ? "siege_attack" : "siege_muster" : battleStarted ? "siege_defend" : "siege_warning";

    /// <summary>
    /// The news a siege's end is to each realm (the talking update): the keep taken ("keep_won", "keep_lost", "keep_other"),
    /// or held ("siege_held" for the defenders, "siege_failed" for the attackers, nothing for the third realm).
    /// </summary>
    public static (string Topic, Dictionary<string, string> Slots) SiegeOutcomeNews(string keep, eRealm attacker, eRealm defender,
        eRealm audience, eRealm winner, bool captured)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal) { ["keep"] = Place(keep) };
        if (captured && winner != eRealm.None && winner != defender)
        {
            slots["winner"] = GlobalConstants.RealmToName(winner);
            slots["loser"] = GlobalConstants.RealmToName(defender);
            slots["enemy"] = GlobalConstants.RealmToName(audience == winner ? defender : winner);
            return (audience == winner ? "keep_won" : audience == defender ? "keep_lost" : "keep_other", slots);
        }
        if (audience == defender)
        {
            slots["enemy"] = GlobalConstants.RealmToName(attacker);
            return ("siege_held", slots);
        }
        if (audience == attacker)
        {
            slots["enemy"] = GlobalConstants.RealmToName(defender);
            return ("siege_failed", slots);
        }
        return (null, slots);
    }

    /// <summary>
    /// #523 (i): where a realm's siege army musters for a target in this region, as a notice names it ("the portal outpost
    /// in Hadrian's Wall", "Castle Sauvage"), or null. The same point the army gathers at (AutonomousRvrStaging.TryGetSiegeMuster).
    /// </summary>
    public static string MusterPlace(eRealm realm, ushort targetRegion) =>
        AutonomousRvrStaging.TryGetSiegeMuster(realm, targetRegion, out AutonomousRvrStaging.BorderKeep muster) &&
        !string.IsNullOrWhiteSpace(muster.Name) ? muster.Name : null;

    public static string Place(string objectiveName)
    {
        if (string.IsNullOrEmpty(objectiveName)) return objectiveName;
        foreach (string prefix in new[] { "relic keep ", "keep " })
            if (objectiveName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return objectiveName.Substring(prefix.Length);
        return objectiveName;
    }

    public static GameBot MarchLeader(string targetId)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (!Events.TryGetValue(targetId, out var active) || active.BattleStarted || !active.Marching || active.Mustered.Count == 0)
                return null;
            long now = GameLoop.GameLoopTime;
            if (IsLiveArmyMember(active, active.MarchLeader))
            {
                // Run 2026-10-13: the relic army for Castle Excalibur waited 45 minutes at Hadrian's Wall
                // ("Waiting with the army") behind a leader whose group sat at its rendezvous and never led.
                // A leader in a fight is leading too: the column holds or joins it (run 6: armies fought all the way
                // and their leaders were replaced every minute).
                if (now - Math.Max(active.MarchLeaderSinceTick, active.MarchLeaderHeartbeatTick) < MarchLeaderSilenceMilliseconds ||
                    active.MarchLeader.InCombatInLast((int)MarchLeaderSilenceMilliseconds))
                    return active.MarchLeader;
                active.StaleLeaders[active.MarchLeader.DatabaseID] = now + MarchLeaderStaleMilliseconds;
                var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
                if (log.IsInfoEnabled) log.Info($"RVR_MARCH_LEADER_REPLACED target={targetId} leader={active.MarchLeader.Name} " +
                    $"reason=\"no leading turn for {MarchLeaderSilenceMilliseconds / 1000} seconds\"");
            }
            foreach (long id in active.StaleLeaders.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
                active.StaleLeaders.Remove(id);
            // Run 5: most of the Castle Excalibur army sat at its parties' rendezvous, and picking leaders by id
            // replaced one every 30 seconds for an hour. Prefer a marcher that is actually taking march turns.
            GameBot[] candidates = active.Mustered.Values.Select(entry => entry.Bot)
                .Where(bot => IsLiveArmyMember(active, bot) && !active.StaleLeaders.ContainsKey(bot.DatabaseID)).ToArray();
            // Run 28 (2026-10-20): the next leader was the marcher with the lowest id, wherever it stood. A straggler 64,000
            // units behind the head of Dun Dagda's column became leader, the front walked back to it, and the siege opened
            // with 62 of 170 at the keep. The leader is now the marcher with most of the army around it (the main body),
            // then the one nearest the target.
            // #766: a marcher whose own keep route is failing leads only when every candidate's is (review of #970: a route
            // that failed for the leader often failed for the marcher next to him too).
            GameBot[] routed = candidates.Where(bot => !RouteFailing(active, bot)).ToArray();
            if (routed.Length > 0)
                candidates = routed;
            GameBot[] turning = candidates
                .Where(bot => active.MarchTurns.TryGetValue(bot.DatabaseID, out long turn) && now - turn < MarchLeaderSilenceMilliseconds)
                .ToArray();
            active.MarchLeader = MainBodyLeader(turning.Length > 0 ? turning : candidates, active.Target);
            active.MarchLeaderSinceTick = now;
            return active.MarchLeader;
        }
    }

    /// <summary>The marcher with the most of the column within <see cref="MainBodyRadius"/>, then the one nearest the target.</summary>
    public static GameBot MainBodyLeader(GameBot[] marchers, LiveObjective target)
    {
        GameBot best = null;
        int bestNear = -1;
        long bestDistance = long.MaxValue;
        foreach (GameBot bot in marchers)
        {
            int near = 0;
            foreach (GameBot other in marchers)
                if (other != bot && other.CurrentRegionID == bot.CurrentRegionID && bot.IsWithinRadius(other, MainBodyRadius))
                    near++;
            long dx = bot.X - (target?.X ?? bot.X), dy = bot.Y - (target?.Y ?? bot.Y);
            long distance = bot.CurrentRegionID == (target?.RegionId ?? bot.CurrentRegionID) ? dx * dx + dy * dy : long.MaxValue / 2;
            if (near > bestNear || near == bestNear && (distance < bestDistance || distance == bestDistance && bot.DatabaseID < best.DatabaseID))
            {
                best = bot;
                bestNear = near;
                bestDistance = distance;
            }
        }
        return best;
    }

    public const int MainBodyRadius = 2_500;

    public const long MarchLeaderSilenceMilliseconds = 30_000;
    public const long MarchLeaderStaleMilliseconds = 10 * 60_000;

    /// <summary>
    /// #766: the march leader can't lead: its own keep route just failed where it stands. It steps down at once (into
    /// <c>StaleLeaders</c> for <see cref="MarchLeaderStaleMilliseconds"/>), and the next <see cref="MarchLeader"/> call picks
    /// another marcher. A leader reports a leading turn every turn, so only silence replaced one before: rc.3 (1226c04e6f56),
    /// rvr-keep-56, Captainsnore's route failed at 600379,350293 ("No connected exterior route") and the column of 23
    /// kept pathing to him: 860 route recoveries in 14 minutes, all aimed at his spot. True when it stepped down.
    /// </summary>
    public static bool StepDownMarchLeader(string targetId, GameBot bot, string reason)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (bot == null || !Events.TryGetValue(targetId, out var active) || active.MarchLeader != bot)
                return false;
            // Only for a marcher who can walk on: when every other marcher's route fails too, stepping down would only run
            // through the whole column one leader at a time (review of #970).
            long now = GameLoop.GameLoopTime;
            if (!active.Mustered.Values.Any(entry => entry.Bot != bot && IsLiveArmyMember(active, entry.Bot) &&
                    !(active.StaleLeaders.TryGetValue(entry.Bot.DatabaseID, out long until) && until > now) &&
                    !RouteFailing(active, entry.Bot)))
                return false;
            active.StaleLeaders[bot.DatabaseID] = GameLoop.GameLoopTime + MarchLeaderStaleMilliseconds;
            active.MarchLeader = null;
            var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
            if (log.IsInfoEnabled) log.Info($"RVR_MARCH_LEADER_REPLACED target={targetId} leader={bot.Name} " +
                $"reason=\"{reason}\" at={bot.X},{bot.Y},{bot.Z}");
            return true;
        }
    }

    private static bool RouteFailing(ActiveEvent active, GameBot bot) =>
        bot != null && active.MarchRouteFailing.TryGetValue(bot.DatabaseID, out bool failing) && failing;

    /// <summary>#766: whether a march leader steps down: its keep route has no plan and its last plan failed. Pure.</summary>
    public static bool LeaderStepsDown(bool hasRoute, int failedPlans) => !hasRoute && failedPlans > 0;

    /// <summary>A marcher took a march turn; for the leader that is a leading turn (walking, regrouping or holding).</summary>
    public static void ReportMarchLeading(string targetId, GameBot bot, bool? routeFailing = null)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            if (Events.TryGetValue(targetId, out var active) && bot != null)
            {
                active.MarchTurns[bot.DatabaseID] = GameLoop.GameLoopTime;
                if (routeFailing is bool failing)
                    active.MarchRouteFailing[bot.DatabaseID] = failing;
                if (active.MarchLeader == bot) active.MarchLeaderHeartbeatTick = GameLoop.GameLoopTime;
            }
    }

    /// <summary>The mustered attackers still alive and in the world (the marching column).</summary>
    public static GameBot[] ArmyMembers(string targetId)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.TryGetValue(targetId, out var active) && !active.BattleStarted
                ? active.Mustered.Values.Select(entry => entry.Bot).Where(bot => IsLiveArmyMember(active, bot)).Distinct().ToArray()
                : [];
    }

    private static bool IsLiveArmyMember(ActiveEvent active, GameBot bot) =>
        bot != null && bot.IsAlive && bot.ObjectState == GameObject.eObjectState.Active &&
        active.Attackers.ContainsKey(bot.TempProperties.GetProperty<string>("RvrEventForce") ?? $"rvr-{bot.DatabaseID}");

    /// <summary>An attacker at (or leaving) its border-keep muster post.</summary>
    public static void ReportMusterAttendance(string targetId, string forceId, long botId, bool inPosition, long nowTick,
        GameBot bot, Vector3 position)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (!Events.TryGetValue(targetId, out var active)) return;
            if (active.DefenseMustering && !active.DefenseMarching && active.Defenders.ContainsKey(forceId))
            {
                if (inPosition) active.DefenseMustered[botId] = (forceId, nowTick, bot);
                else active.DefenseMustered.Remove(botId);
                int needed = active.DefenseReaction
                    ? DefenseWaveSize(active.Defenders.Values.Sum())
                    : Math.Max(4, DefenderCapFor(active) * 85 / 100);
                if (DefenseMusterAttendance(active, nowTick) >= needed)
                    GiveDefenseMarch(active, nowTick, "the defense rally has gathered");
                return;
            }
            if (active.Marching || !active.Attackers.ContainsKey(forceId)) return;
            if (inPosition) active.Mustered[botId] = (forceId, nowTick, bot, position);
            else active.Mustered.Remove(botId);
            int assigned = active.Attackers.Values.Sum();
            if (MusterAttendance(active, nowTick) >= (active.Retake ? DefenseWaveSize(assigned) : MarchThreshold(active.RelicKeep, assigned)))
                GiveMarchOrder(active, nowTick, "enough attackers mustered at the border keep");
        }
    }

    private static eRealm OtherRealm(ActiveEvent active) =>
        new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia }.First(realm => realm != active.AttackerRealm && realm != active.DefenderRealm);

    private static Dictionary<string, int> Participants(ActiveEvent active, eRealm realm) =>
        realm == active.AttackerRealm ? active.Attackers : realm == active.DefenderRealm ? active.Defenders : active.ThirdRealm;

    /// <summary>
    /// Where a dead attacker of a running siege releases: its realm's muster for that frontier (the portal outpost the
    /// army gathered at, where its frontier teleporter lands), not the capital. Run 17 (2026-10-17): the Dun Dagda army
    /// fell from 121 at the keep to 39 in an hour; every dead Midgard attacker released in Jordheim and was still on
    /// the road when the battle was lost. Defenders release at their own realm's bind points nearby as before.
    /// </summary>
    public static bool TrySiegeRelease(string forceId, eRealm realm, long nowTick, out ushort region, out Point3D point)
    {
        region = 0; point = null;
        LiveObjective target;
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Expire(nowTick);
            var active = Events.Values.FirstOrDefault(entry => realm == entry.AttackerRealm && entry.Attackers.ContainsKey(forceId));
            if (active == null) return false;
            target = active.Target;
        }
        if (!AutonomousRvrStaging.TryGetSiegeMuster(realm, target.RegionId, out AutonomousRvrStaging.BorderKeep muster))
            return false;
        region = muster.RegionId;
        point = new Point3D((int)muster.Position.X, (int)muster.Position.Y, (int)muster.Position.Z);
        return true;
    }

    public static RallyOrder GetRallyOrder(string forceId, eRealm realm, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Expire(nowTick);
            // Owner 2026-10-07: a player-triggered defense must answer as one organised wave, not a trickle (run 24:
            // 240 Midgard defenders came in a few at a time and 109 died before forming a line). Its defenders get
            // muster orders although the battle is already on; allied helpers and the third realm stay chaotic.
            var active = Events.Values.FirstOrDefault(entry => (!entry.BattleStarted ||
                    entry.DefenseReaction && realm == entry.DefenderRealm && entry.DefenseMustering && !entry.DefenseMarching) &&
                Participants(entry, realm).ContainsKey(forceId));
            if (active == null) return null;
            var participants = Participants(active, realm);
            int count = participants[forceId];
            // Reuse freed posts even when differently sized warbands leave
            // gaps. Exact 128 attendance must not depend on divisibility by eight.
            if (!active.Slots.TryGetValue(forceId, out int[] slots) || slots.Length != count)
            {
                var used = participants.Keys.Where(id => id != forceId && active.Slots.ContainsKey(id))
                    .SelectMany(id => active.Slots[id]).ToHashSet();
                slots = Enumerable.Range(0, Capacity(active)).Where(slot => !used.Contains(slot)).Take(count).ToArray();
                active.Slots[forceId] = slots;
            }
            return new(active.TargetId, active.AttackerRealm, active.DefenderRealm, slots, active.ExpiresTick - nowTick,
                !active.Marching && realm == active.AttackerRealm ||
                (SiegeScheduling || active.DefenseReaction) && realm == active.DefenderRealm && active.DefenseMustering && !active.DefenseMarching);
        }
    }

    public static bool IsRallying(string forceId, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.Values.Any(entry => !entry.BattleStarted && entry.ExpiresTick > nowTick &&
                (entry.Attackers.ContainsKey(forceId) || entry.Defenders.ContainsKey(forceId) || entry.ThirdRealm.ContainsKey(forceId)));
    }

    /// <summary>
    /// A force in any running siege, mustering and marching included. Run 8 (2026-10-14): the relic army for Dun Dagda
    /// spent ninety minutes "Marching with the army" while its groups' rendezvous held them ("Meeting up with group",
    /// "Waiting for regroup leader"), some still in Midgard; the rendezvous stood aside only once a battle had begun.
    /// </summary>
    public static bool IsEventForce(string forceId, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.Values.Any(entry => entry.ExpiresTick > nowTick &&
                (entry.Attackers.ContainsKey(forceId) || entry.Defenders.ContainsKey(forceId) || entry.ThirdRealm.ContainsKey(forceId))) ||
                CarrierEvents.Values.Any(entry => entry.ExpiresTick > nowTick && entry.Participants.Values.Any(realm => realm.ContainsKey(forceId))) ||
                IsClaimHoldForce(forceId, nowTick);
    }

    public static bool IsBattleForce(string forceId, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.Values.Any(entry => entry.BattleStarted && entry.ExpiresTick > nowTick &&
                (entry.Attackers.ContainsKey(forceId) || entry.Defenders.ContainsKey(forceId) || entry.ThirdRealm.ContainsKey(forceId))) ||
                CarrierEvents.Values.Any(entry => entry.ExpiresTick > nowTick && entry.Participants.Values.Any(realm => realm.ContainsKey(forceId)));
    }

    public static Plan KeepPlan(string forceId, eRealm realm, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            var active = Events.Values.FirstOrDefault(entry => entry.ExpiresTick > nowTick && Participants(entry, realm).ContainsKey(forceId));
            if (active == null && ClaimHolds.TryGetValue(forceId, out var hold) && hold.Target.OwningRealm == realm)
                return ClaimHoldPlan(forceId, null, nowTick);
            return active == null ? null : ToPlan(realm == active.DefenderRealm ? Intent.DefendEvent :
                active.RelicKeep ? Intent.AssaultRelicKeep : Intent.AssaultKeep, active.Target, true,
                active.BattleStarted ? "Return to the ongoing siege" : "Assemble at the physical siege rally");
        }
    }

    private static int Attendance(ActiveEvent active, eRealm realm, long nowTick) => active.Present.Values
        .Where(entry => entry.Realm == realm && nowTick - entry.Tick <= AttendanceFreshnessMilliseconds && entry.Tick <= nowTick &&
            (entry.Bot == null || entry.Bot.IsAlive && entry.Bot.ObjectState == GameObject.eObjectState.Active &&
                entry.Bot.CurrentRegionID == entry.Region && (active.BattleStarted || FightingAtTarget(active, entry.Bot) ||
                !entry.Bot.InCombat && !entry.Bot.IsMoving && (entry.Bot.Brain as BotBrain)?.HasAggro != true &&
                Vector3.DistanceSquared(new(entry.Bot.X, entry.Bot.Y, entry.Bot.Z), entry.Position) <= AutonomousRvrRally.ArrivalRadius * AutonomousRvrRally.ArrivalRadius)))
        .GroupBy(entry => entry.Force).Sum(group => Math.Min(group.Count(), Participants(active, realm).GetValueOrDefault(group.Key)));

    /// <summary>
    /// Fighting inside the rally-post ring of the target counts as physically there (run 12/13: attackers
    /// fought defenders 2,000-9,500 units from the keep and were not counted because they had left
    /// their posts to fight).
    /// </summary>
    public const int FightingAttendanceRadius = 9_500;

    private static bool FightingAtTarget(ActiveEvent active, GameBot bot) =>
        (bot.InCombat || bot.IsAttacking || (bot.Brain as BotBrain)?.HasAggro == true) &&
        bot.CurrentRegionID == active.Target.RegionId &&
        Vector2.DistanceSquared(new(bot.X, bot.Y), new(active.Target.X, active.Target.Y)) <=
        (float)FightingAttendanceRadius * FightingAttendanceRadius;

    public static bool ProtectsParticipantFromInactivity(GameBot bot, long nowTick)
    {
        if (bot?.IsAutonomousWorldBot != true || !bot.IsAlive ||
            bot.ObjectState != GameObject.eObjectState.Active ||
            !AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.RvR)) return false;
        string force = bot.TempProperties.GetProperty<string>("RvrEventForce") ?? $"rvr-{bot.DatabaseID}";
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            foreach (var active in Events.Values)
            {
                if (active.ExpiresTick <= nowTick || !Participants(active, bot.Realm).ContainsKey(force)) continue;
                if (active.BattleStarted)
                {
                    // Real combat is intentional participation, even without a kill.
                    if (IsParticipatingInBattleCombat(bot)) return true;
                    // The army may be waiting at its assigned rally post, or a
                    // defender may be holding an interior wall with no current
                    // attacker. Neither is an abandoned travel objective.
                    if (active.Present.TryGetValue(bot.DatabaseID, out var staged) &&
                        staged.Force == force && ReferenceEquals(staged.Bot, bot) &&
                        nowTick >= staged.Tick && nowTick - staged.Tick <= AttendanceFreshnessMilliseconds &&
                        bot.CurrentRegionID == staged.Region &&
                        Vector3.DistanceSquared(new(bot.X, bot.Y, bot.Z), staged.Position) <=
                            AutonomousRvrRally.ArrivalRadius * AutonomousRvrRally.ArrivalRadius)
                        return true;
                    if (IsHoldingSiegeDefense(bot.Realm == active.DefenderRealm, bot.CurrentRegionID == active.Target.RegionId,
                        Vector2.DistanceSquared(new(bot.X, bot.Y), new(active.Target.X, active.Target.Y)),
                        Math.Abs(bot.Z - active.Target.Z))) return true;
                    continue;
                }
                if (active.Present.TryGetValue(bot.DatabaseID, out var present) &&
                    present.Force == force && present.Realm == bot.Realm && ReferenceEquals(present.Bot, bot) &&
                    present.Tick <= nowTick && nowTick - present.Tick <= AttendanceFreshnessMilliseconds &&
                    bot.CurrentRegionID == present.Region &&
                    Vector3.DistanceSquared(new(bot.X, bot.Y, bot.Z), present.Position) <=
                        AutonomousRvrRally.ArrivalRadius * AutonomousRvrRally.ArrivalRadius)
                    return true;
            }
            if (HoldsClaimPost(bot, force, nowTick)) return true;
            return IsParticipatingInBattleCombat(bot) && CarrierEvents.Values.Any(entry =>
                entry.ExpiresTick > nowTick && entry.Participants.TryGetValue(bot.Realm, out var forces) && forces.ContainsKey(force));
        }
    }

    private static bool IsParticipatingInBattleCombat(GameBot bot) => bot.InCombat || bot.IsAttacking ||
        bot.Group?.GetMembersInTheGroup().Any(member => member != bot && member.IsAlive &&
            member.CurrentRegionID == bot.CurrentRegionID && bot.IsWithinRadius(member, 2000) &&
            (member.InCombat || member.IsAttacking)) == true;

    public static bool IsHoldingSiegeDefense(bool defender, bool sameRegion, float distanceSquared, int heightDifference) =>
        defender && sameRegion && float.IsFinite(distanceSquared) && distanceSquared >= 0 &&
        distanceSquared <= 3000 * 3000 && heightDifference >= 0 && heightDifference <= 1500;

    public static void ReportAttendance(string targetId, string forceId, eRealm realm, long botId, bool inPosition, long nowTick,
        GameBot bot = null, Vector3 position = default)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Expire(nowTick);
            if (!Events.TryGetValue(targetId, out var active) ||
                !Participants(active, realm).ContainsKey(forceId)) return;
            if (inPosition) active.Present[botId] = (forceId, realm, nowTick, bot, position, bot?.CurrentRegionID ?? 0);
            else active.Present.Remove(botId);
            if (active.BattleStarted) return;
            // Run 18: the army that marched in (43 mustered, 48 at the posts) then sat at Nottmoor's posts
            // waiting for 85% of the cap (54) while it was whittled down to 19. Owner 2026-10-07 (all RvR, relic and
            // battleground sieges): once the threshold is reached the siege starts, no waiting at the keep. The
            // muster threshold was met before the march, so the army attacks as soon as it reaches the keep.
            // Run 2026-10-13: a straggler that walked in on its own opened Caer Sursbrooke with one attacker present
            // (the column far behind) and the siege was repelled. Posts open it only once most of the army that marched
            // stands there; the march leader's arrival (ReportArmyArrived) still opens it for the whole column.
            if (MarchedArmy(active) && inPosition && realm == active.AttackerRealm &&
                Attendance(active, active.AttackerRealm, nowTick) >= ArrivalQuorum(active.MarchedAttackers))
                StartBattle(active, nowTick, "the marching army reached the keep and attacks at once; defenders and third-realm reinforcements may respond");
            else if (nowTick - active.CreatedTick >= RealmEventPolicy.EarliestAssaultMilliseconds &&
                Ready(active, active.Marching, nowTick))
                StartBattle(active, nowTick, "the attacking force is physically staged; defenders and third-realm reinforcements may respond");
        }
    }

    public static bool TryConsumeRelease(string forceId, long nowTick, out string reason)
    {
        // Called for every solo actor. With no siege, carrier event or pending
        // release there is nothing Expire could end or release, so answer
        // without the layer-wide lock. (Unsynchronized Count reads: a stale
        // zero only defers a brand-new release to the next check.)
        if (Events.Count == 0 && CarrierEvents.Count == 0 && ReleasedForces.Count == 0 && ClaimHolds.Count == 0)
        {
            reason = null;
            return false;
        }
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            Expire(nowTick);
            return ReleasedForces.Remove(forceId, out reason);
        }
    }

    /// <summary>When the member last reported itself at its muster post (attack or defense muster), or null.</summary>
    private static long? HeldPostTick(ActiveEvent active, long memberId)
    {
        long? tick = null;
        // Only a living bot at its post reports itself there (HandleSiegeMuster); the attendance window does the rest.
        if (active.Mustered.TryGetValue(memberId, out var attack)) tick = attack.Tick;
        if (active.DefenseMustered.TryGetValue(memberId, out var defense)) tick = Math.Max(tick ?? long.MinValue, defense.Tick);
        return tick;
    }

    public static void ReportTravel(string targetId, string forceId, long memberId, double distance, bool arrived, long nowTick, GameBot bot = null)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (!Events.TryGetValue(targetId, out var active) || active.BattleStarted ||
                !(active.Attackers.ContainsKey(forceId) || active.Defenders.ContainsKey(forceId) || active.ThirdRealm.ContainsKey(forceId))) return;
            if (!active.Travel.TryGetValue(memberId, out var previous))
                previous = (forceId, nowTick, double.PositiveInfinity, default, 0);
            Vector3 position = bot == null ? previous.Position : new(bot.X, bot.Y, bot.Z);
            ushort region = bot?.CurrentRegionID ?? previous.Region;
            // Long multi-region journeys and real horse travel must not look
            // stalled merely because their coordinates are on another map.
            bool moved = bot?.IsAlive == true && (region != previous.Region ||
                Vector3.DistanceSquared(position, previous.Position) >= 256 * 256);
            if (arrived || moved || distance < previous.BestDistance - 128)
                active.Travel[memberId] = (forceId, nowTick, distance, position, region);
            else active.Travel[memberId] = previous;
        }
    }

    public static void RemoveForce(string forceId)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            foreach (var active in Events.Values)
            {
                active.Attackers.Remove(forceId);
                active.Defenders.Remove(forceId);
                active.ThirdRealm.Remove(forceId);
                active.Slots.Remove(forceId);
                foreach (long id in active.Travel.Where(pair => pair.Value.Force == forceId).Select(pair => pair.Key).ToArray())
                    active.Travel.Remove(id);
                foreach (long id in active.Present.Where(pair => pair.Value.Force == forceId).Select(pair => pair.Key).ToArray())
                    active.Present.Remove(id);
            }
            foreach (var active in CarrierEvents.Values)
                foreach (var realm in active.Participants.Values) realm.Remove(forceId);
        }
        BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, forceId);
    }

    /// <summary>
    /// Siege recruits who joined alone ("rvr-&lt;id&gt;" forces), per event and side, for the coordinator to merge into full
    /// parties (owner 2026-10-07: attackers and defenders move as full groups). Marching: the army has left its muster
    /// (or the battle is on), so smaller leftover parties are formed too.
    /// </summary>
    public sealed record SoloSiegeRoster(string EventId, eRealm Realm, bool Marching, long[] MemberIds);

    public static List<SoloSiegeRoster> SoloSiegeRosters(long nowTick)
    {
        var result = new List<SoloSiegeRoster>();
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            foreach (ActiveEvent active in Events.Values.Where(entry => entry.ExpiresTick > nowTick))
            {
                bool marching = active.BattleStarted || active.Marching;
                foreach ((eRealm realm, Dictionary<string, int> side) in new[]
                         { (active.AttackerRealm, active.Attackers), (active.DefenderRealm, active.Defenders), (OtherRealm(active), active.ThirdRealm) })
                {
                    long[] solos = side.Keys.Where(force => force.StartsWith("rvr-", StringComparison.Ordinal))
                        .Select(force => long.TryParse(force.AsSpan(4), out long id) ? id : 0).Where(id => id > 0).ToArray();
                    if (solos.Length > 0) result.Add(new(active.TargetId, realm, marching, solos));
                }
            }
            foreach (var entry in CarrierEvents.Where(entry => entry.Value.ExpiresTick > nowTick))
                foreach ((eRealm realm, Dictionary<string, int> side) in entry.Value.Participants)
                {
                    long[] solos = side.Keys.Where(force => force.StartsWith("rvr-", StringComparison.Ordinal))
                        .Select(force => long.TryParse(force.AsSpan(4), out long id) ? id : 0).Where(id => id > 0).ToArray();
                    if (solos.Length > 0) result.Add(new(entry.Key, realm, true, solos));
                }
        }
        return result;
    }

    /// <summary>
    /// The coordinator formed a party from solo recruits of one event: their reservations become the party's (same cap),
    /// and every per-bot record (travel, presence, muster) now names the party's force.
    /// </summary>
    public static bool MergeSoloForces(string eventId, eRealm realm, long[] memberIds, string partyForceId)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            string[] solos = memberIds.Select(id => $"rvr-{id}").ToArray();
            Dictionary<string, int> side = null;
            if (Events.TryGetValue(eventId, out ActiveEvent active))
                side = realm == active.AttackerRealm ? active.Attackers : realm == active.DefenderRealm ? active.Defenders : active.ThirdRealm;
            else if (CarrierEvents.TryGetValue(eventId, out var carrier))
                carrier.Participants.TryGetValue(realm, out side);
            if (side == null || solos.Any(force => !side.ContainsKey(force))) return false;
            foreach (string force in solos) side.Remove(force);
            side[partyForceId] = solos.Length;
            ReleasedForces.Remove(partyForceId);
            if (active != null)
            {
                foreach (string force in solos) active.Slots.Remove(force);
                var ids = memberIds.ToHashSet();
                foreach (long id in active.Travel.Keys.Where(ids.Contains).ToArray())
                    active.Travel[id] = active.Travel[id] with { Force = partyForceId };
                foreach (long id in active.Present.Keys.Where(ids.Contains).ToArray())
                    active.Present[id] = active.Present[id] with { Force = partyForceId };
                foreach (long id in active.Mustered.Keys.Where(ids.Contains).ToArray())
                    active.Mustered[id] = active.Mustered[id] with { Force = partyForceId };
                foreach (long id in active.DefenseMustered.Keys.Where(ids.Contains).ToArray())
                    active.DefenseMustered[id] = active.DefenseMustered[id] with { Force = partyForceId };
            }
            return true;
        }
    }

    public static long CarrierRemainingMilliseconds(string targetId, long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return CarrierEvents.TryGetValue(targetId, out var active) ? Math.Max(0, active.ExpiresTick - nowTick) : 0;
    }

    private static void StartBattle(ActiveEvent active, long nowTick, string reason)
    {
        active.BattleStarted = true;
        active.BattleStartedTick = nowTick;
        active.ExpiresTick = nowTick + (active.Retake ? RetakeBattleMilliseconds : BattleLifetimeMilliseconds);
        RealmEventRecords.Progress(active.TargetId, "Battle", reason,
            active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum(),
            Attendance(active, active.AttackerRealm, nowTick) + Attendance(active, active.DefenderRealm, nowTick) + Attendance(active, OtherRealm(active), nowTick));
        RealmEventNotices.Queue(active.TargetId, active.AttackerRealm,
            $"The assault on {Place(active.Target.Name)} is advancing. Reinforcements are welcome.",
            "siege_attack", RealmEventNotices.KeepSlots(active.Target.Name, active.DefenderRealm));
        RealmEventNotices.Queue(active.TargetId, active.DefenderRealm,
            $"The assault on {Place(active.Target.Name)} has begun! Hold the walls and stand by your realm.",
            "siege_defend", RealmEventNotices.KeepSlots(active.Target.Name, active.AttackerRealm));
        if (active.ThirdRealm.Count > 0) RealmEventNotices.Queue(active.TargetId, OtherRealm(active),
            $"The armies at {Place(active.Target.Name)} are committed to battle. Watch their flanks, warbands!");
        string attacker = GlobalConstants.RealmToName(active.AttackerRealm);
        RealmEventNotices.QueueScreen(active.TargetId, active.AttackerRealm, $"Our army has laid siege to {(active.RelicKeep ? "the relic keep " : "")}{Place(active.Target.Name)}!", AnnouncementKind.RvrBattleground);
        RealmEventNotices.QueueScreen(active.TargetId, active.DefenderRealm, $"{Place(active.Target.Name)} is under siege by {attacker}!", AnnouncementKind.RvrBattleground);
        RealmEventNotices.QueueScreen(active.TargetId, OtherRealm(active),
            $"{attacker} has laid siege to {GlobalConstants.RealmToName(active.DefenderRealm)}'s {(active.RelicKeep ? "relic keep " : "")}{Place(active.Target.Name)}.", AnnouncementKind.RvrBattleground);
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_SIEGE_STARTED target={active.TargetId} reason=\"{reason}\" " +
            $"present={Attendance(active, active.AttackerRealm, nowTick)}/{Attendance(active, active.DefenderRealm, nowTick)}/{Attendance(active, OtherRealm(active), nowTick)}");
    }

    // Expire runs from many places on every bot's turn; deadlines are minutes long, so twice a second is plenty
    // (28 MB of iterators and closures in a 30 s allocation trace, 2026-10-17).
    public const long ExpireIntervalMilliseconds = 500;
    private static long _lastExpireTick = long.MinValue;

    /// <summary>
    /// True while the last live-clock pass is under <see cref="ExpireIntervalMilliseconds"/> old. Before the first pass
    /// (<c>long.MinValue</c>) <c>now - last</c> overflowed to a negative number, so every live call returned early and
    /// muster deadlines, the march after them, repels and the four-hour cap never ran on the live clock.
    /// </summary>
    public static bool ExpireThrottled(long nowTick, long lastTick) =>
        lastTick != long.MinValue && nowTick >= lastTick && nowTick - lastTick < ExpireIntervalMilliseconds;

    private static void Expire(long nowTick)
    {
        // Only the live clock is throttled; a caller asking about another moment (tests step time by a millisecond) runs.
        if (nowTick == GameLoop.GameLoopTime)
        {
            long last = System.Threading.Interlocked.Read(ref _lastExpireTick);
            if (ExpireThrottled(nowTick, last))
                return;
            if (System.Threading.Interlocked.CompareExchange(ref _lastExpireTick, nowTick, last) != last)
                return;
        }
        ContinueRelicCampaigns(nowTick);
        ExpireClaimHolds(nowTick);
        RefreshCarrierEvents(nowTick);
        foreach (var active in Events.Values)
        {
            if (!RealmEventBanter.ReminderDue(active.BattleStarted, active.PreparationNoticeSent, active.ExpiresTick - nowTick)) continue;
            active.PreparationNoticeSent = true;
            RealmEventNotices.Queue(active.TargetId, active.AttackerRealm, RealmEventBanter.SiegeReminder(Place(active.Target.Name), false),
                SiegeNewsTopic(true, active.BattleStarted), RealmEventNotices.KeepSlots(active.Target.Name, active.DefenderRealm));
            RealmEventNotices.Queue(active.TargetId, active.DefenderRealm, RealmEventBanter.SiegeReminder(Place(active.Target.Name), true),
                SiegeNewsTopic(false, active.BattleStarted), RealmEventNotices.KeepSlots(active.Target.Name, active.AttackerRealm));
            if (active.ThirdRealm.Count > 0) RealmEventNotices.Queue(active.TargetId, OtherRealm(active),
                $"The armies at {Place(active.Target.Name)} have about twenty minutes left to muster. Keep watch for an opening, scouts.");
        }
        foreach (var active in Events.Values.Where(entry => !entry.Marching && nowTick >= entry.MusterDeadlineTick).ToArray())
        {
            // Run 15: the 20-minute deadline sent 21 of 64 to Caer Erasleigh while the rest were still on the
            // road (medallions, frontier teleporter); too few to ever start the battle. A thin muster waits
            // once more, ten minutes, for the army that is genuinely on its way.
            int gathered = active.Mustered.Count;
            bool mayExtend = active.RelicKeep ? active.MusterExtensions < RelicMusterExtensions : !active.MusterExtended;
            if (!active.Retake && !active.Strike && mayExtend && gathered < RealmEventPolicy.DynamicStartThreshold(active.RelicKeep, true))
            {
                active.MusterExtended = true;
                active.MusterExtensions++;
                active.MusterDeadlineTick = nowTick + (active.RelicKeep ? RelicMusterExtensionMilliseconds : MusterExtensionMilliseconds);
                active.ExpiresTick = Math.Max(active.ExpiresTick, active.MusterDeadlineTick + RealmEventPolicy.RecruitmentMilliseconds(0));
                var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
                if (log.IsInfoEnabled) log.Info($"RVR_MUSTER_EXTENDED target={active.TargetId} mustered={gathered} " +
                    $"needed={RealmEventPolicy.DynamicStartThreshold(active.RelicKeep, true)} minutes={(active.RelicKeep ? RelicMusterExtensionMilliseconds : MusterExtensionMilliseconds) / 60_000}");
                continue;
            }
            GiveMarchOrder(active, nowTick, "muster deadline reached; marching with the attackers gathered");
        }
        foreach (var active in Events.Values.Where(entry => entry.DefenseMustering && !entry.DefenseMarching &&
                     nowTick >= entry.DefenseMusterDeadlineTick).ToArray())
        {
            // Run 16: the 6-minute defense muster marched 4 of 32 to Nottmoor; the owner wants one quick rally
            // that goes in together, not a trickle. A muster under half strong waits once more (4 minutes).
            // Run 25: a 3-minute player-defense muster marched with 1 of 175 (the rest were still walking in from 60k
            // away). A player's attack now musters until 80% have gathered or ten minutes pass (owner: a huge force
            // matters more than speed); there is no further extension.
            var outcome = DefenseMusterDeadline(active.Defenders.Values.Sum(), active.DefenseMustered.Count, DefenderCapFor(active),
                active.DefenseReaction, active.DefenseMusterExtended);
            if (outcome == DefenseMusterDeadlineOutcome.StandDown)
            {
                // Owner's PC, 2026-11-19 (build 1.2-aa537ce, 16:38:53): Midgard's defence of Dun nGed "marched" with 0 bots.
                // Every defense force that joined the muster had left it (re-planned, disbanded) before its deadline. A march
                // order with no defender behind it is not given: the muster stands down, and the next defense force to join
                // starts a fresh one (BeginDefenseMuster runs when no muster is on).
                active.DefenseMustering = false;
                active.DefenseMusterExtended = false;
                active.DefenseMustered.Clear();
                var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
                if (log.IsInfoEnabled) log.Info($"RVR_DEFENSE_MUSTER_EMPTY target={active.TargetId} defenders={GlobalConstants.RealmToName(active.DefenderRealm)} " +
                    "reason=\"no defense force assigned at the muster deadline; standing down until one joins\"");
                continue;
            }
            if (outcome == DefenseMusterDeadlineOutcome.Extend)
            {
                active.DefenseMusterExtended = true;
                active.DefenseMusterDeadlineTick = nowTick + DefenseMusterExtensionMilliseconds;
                var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
                if (log.IsInfoEnabled) log.Info($"RVR_DEFENSE_MUSTER_EXTENDED target={active.TargetId} mustered={active.DefenseMustered.Count} " +
                    $"cap={DefenderCapFor(active)} minutes={DefenseMusterExtensionMilliseconds / 60_000}");
                continue;
            }
            GiveDefenseMarch(active, nowTick, "defense muster deadline reached; marching with the defenders gathered");
        }
        foreach (var active in Events.Values.Where(entry => entry.BattleStarted && !entry.DefenseReaction).ToArray())
        {
            NotePresence(active, nowTick);
            // Only an army that reached the keep and was then driven off: a battle can begin before its attackers
            // arrive (continuous assault, deadline start), and an army still on the road is not repelled.
            if (Attendance(active, active.AttackerRealm, nowTick) > 0) { active.AttackersLastSeenTick = nowTick; continue; }
            if (active.AttackersLastSeenTick > 0 && nowTick - active.AttackersLastSeenTick >= RepelMilliseconds)
                EndEvent(active, nowTick, $"Siege defended: no attacker reached the keep for {RepelMilliseconds / 60_000} minutes", active.DefenderRealm);
        }
        // #523 step 1 (a), owner 2026-11-24: a defense against a player's attack ends about ten minutes after the
        // attackers leave, like a bot siege. Before, it held the realm's defenders at the keep for four hours.
        foreach (var active in Events.Values.Where(entry => entry.DefenseReaction).ToArray())
        {
            long seen = PlayerAttackLastSeen(active, nowTick);
            if (PlayerAttackRepelled(nowTick, seen))
                EndEvent(active, nowTick, $"Siege defended: the attackers left the keep {RepelMilliseconds / 60_000} minutes ago", active.DefenderRealm);
        }
        foreach (var active in Events.Values.Where(entry => entry.ExpiresTick <= nowTick).ToArray())
        {
            if (active.BattleStarted)
                EndEvent(active, nowTick, active.DefenseReaction ? "Siege defended: four-hour defense response expired" : "Siege defended: four-hour battle timer expired");
            else if (Ready(active, true, nowTick))
                StartBattle(active, nowTick, "preparation deadline reached with a viable attacking force");
            else
                EndEvent(active, nowTick, "Rally failed: insufficient physical attackers at the one-hour deadline");
        }
        if (nowTick >= _nextStragglerSweep)
        {
            _nextStragglerSweep = nowTick + 10_000;
            foreach (var active in Events.Values.Where(entry => !entry.BattleStarted).ToArray())
            {
                // A member holding its muster post (reported at it within the attendance window) is where it was told to
                // be: that counts as progress. Owner's PC, 2026-11-19 (build 1.2-43c43aa): 39 of 50 RVR_RALLY_DELAY lines
                // named siege and defense parties standing at their posts in the muster, 8 minutes after their last step.
                foreach (long id in active.Travel.Keys.ToArray())
                    if (RallyStragglerPolicy.HoldsMusterPost(nowTick, HeldPostTick(active, id)))
                        active.Travel[id] = active.Travel[id] with { ProgressTick = nowTick };
                foreach (var stalled in active.Travel.Where(pair => RallyStragglerPolicy.IsStalled(nowTick, pair.Value.ProgressTick))
                             .GroupBy(pair => pair.Value.Force).ToArray())
                {
                    // Missing members remain assigned so they can reinforce the
                    // deadline-started battle. Keep bounded diagnostics, not eviction.
                    string reason = $"Assigned members {string.Join(",", stalled.Select(pair => pair.Key))} made no approach progress for eight minutes; retaining siege assignment";
                    foreach (var member in stalled)
                        active.Travel[member.Key] = member.Value with { ProgressTick = nowTick };
                    Log.Warn($"RVR_RALLY_DELAY target={active.TargetId} force={stalled.Key} reason=\"{reason}\"");
                }
            }
        }
        foreach (var entry in CarrierEvents.Where(pair => pair.Value.ExpiresTick <= nowTick).ToArray())
        {
            foreach (eRealm realm in entry.Value.Participants.Keys)
                RealmEventNotices.Queue(entry.Key, realm, $"Our time in the struggle for {CarrierTargets.GetValueOrDefault(entry.Key)?.Name ?? "the relic"} has run out. The escort and interception forces are standing down.");
            RealmEventRecords.Finish(entry.Key, "Timed out", "Relic escort/interception: four-hour battle timer expired.");
            foreach (string force in entry.Value.Participants.Values.SelectMany(realm => realm.Keys))
            {
                ReleasedForces[force] = "Relic event ended: four-hour battle timer expired";
                BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, force);
            }
            CarrierEvents.Remove(entry.Key);
            CarrierTargets.Remove(entry.Key);
            CarrierOrigins.Remove(entry.Key);
            Cooldowns[entry.Key] = nowTick + TargetCooldownMilliseconds;
            LogCarrierEnded(entry.Key, "timed out", eRealm.None);
        }
    }

    /// <summary>
    /// The realm record of a siege that was neither captured nor defended, named by why it ended (owner 2026-10-29: it
    /// read "Ended (unconfirmed)", nearly always because the keep stopped being a target, e.g. another realm took it).
    /// </summary>
    public static string SiegeEndOutcome(string reason) =>
        reason?.StartsWith("Siege objective is no longer available") == true ? "Ended: keep no longer a target" :
        reason?.Contains("four-hour") == true || reason?.Contains("timer") == true ? "Timed out" :
        string.IsNullOrWhiteSpace(reason) ? "Ended" : "Ended: " + reason.Split(':', '.')[0].Trim();

    /// <summary>
    /// The details a finished keep event leaves in the ledger: the end reason, then "; defender: Realm" (#523 step 2). Progress
    /// and Finish replace a row's details, so the "defender:" of Begin was gone by the end and every finished siege read back
    /// with no defending realm after a restart; the siege balance rebuilds each realm's record from this part
    /// (<see cref="SiegeDefenseBalance.DefenderOf"/>). A player's attack keeps <see cref="RealmEventRecordStore.PlayerAttackPrefix"/>
    /// at the front, so the balance still leaves it out. Pure.
    /// </summary>
    public static string FinishedSiegeDetails(bool playerAttack, string reason, eRealm defender)
    {
        string details = (playerAttack ? RealmEventRecordStore.PlayerAttackPrefix : "") + reason;
        return SiegeDefenseBalance.HasRealmRecord(defender) ? $"{details}; defender: {GlobalConstants.RealmToName(defender)}" : details;
    }

    private static void EndEvent(ActiveEvent active, long nowTick, string reason, eRealm winner = eRealm.None)
    {
        // #530 step 5c: a strike leaves the siege balance alone (owner 139A: full sieges stay its measure).
        if (!active.DefenseReaction && !active.Strike && (reason.StartsWith("Keep captured") || reason.StartsWith("Siege defended")))
            SiegeDefenseBalance.Record(reason.StartsWith("Keep captured") && (winner == eRealm.None || winner == active.AttackerRealm),
                active.DefenderRealm);
        foreach (eRealm realm in new[] { active.AttackerRealm, active.DefenderRealm, OtherRealm(active) })
        {
            (string topic, Dictionary<string, string> slots) = SiegeOutcomeNews(active.Target.Name, active.AttackerRealm, active.DefenderRealm,
                realm, winner, reason.StartsWith("Keep captured"));
            RealmEventNotices.Queue(active.TargetId, realm, RealmEventBanter.SiegeOutcome(Place(active.Target.Name),
                realm == active.DefenderRealm, reason.StartsWith("Siege defended"), reason.StartsWith("Rally failed"), winner, realm,
                attacker: realm == active.AttackerRealm), topic, slots);
        }
        RealmEventRecords.Finish(active.TargetId, reason.StartsWith("Rally failed") ? "Failed rally" : reason.StartsWith("Keep captured") ? "Captured" :
            reason.StartsWith("Siege defended") ? reason.Contains("expired") ? "Defended (timeout)" : "Defended" : SiegeEndOutcome(reason),
            // A player's attack is marked so the siege balance, rebuilt from this ledger after a restart, leaves it out.
            FinishedSiegeDetails(active.DefenseReaction, reason, active.DefenderRealm),
            active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum());
        // #523 (h): the army that took the keep holds it for the claim; the defenders and the third realm go at once.
        bool hold = HoldsForClaim(active.DefenseReaction, active.RelicKeep, reason.StartsWith("Keep captured"), active.AttackerRealm, winner);
        if (hold) BeginClaimHold(active, nowTick, reason);
        foreach (string force in (hold ? Enumerable.Empty<string>() : active.Attackers.Keys).Concat(active.Defenders.Keys).Concat(active.ThirdRealm.Keys))
        {
            ReleasedForces[force] = reason;
            BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, force);
        }
        Events.Remove(active.TargetId);
        Cooldowns[active.TargetId] = nowTick + TargetCooldownMilliseconds;
        Campaigns.Remove(active.TargetId);   // the relic siege itself has ended
        foreach (RelicCampaign campaign in Campaigns.Values.Where(c => c.StepId == active.TargetId && c.ContinueAt == 0))
        {
            campaign.ContinueAt = nowTick + 60_000;   // a minute for the army to regroup
            campaign.StepEnded = true;
        }
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_EVENT_ENDED target={active.TargetId} kind={SiegeKind(active)} " +
            $"thin={(MarchedThin(SiegeKind(active), active.MarchedAttackers, MusterNeeded(active)) ? "true" : "false")} " +
            $"marched={active.MarchedAttackers} " +
            $"attackers={active.Attackers.Values.Sum()} defenders={active.Defenders.Values.Sum()} thirdRealm={active.ThirdRealm.Values.Sum()} " +
            // #603 (134A): the PvE gamebots called to this defence; each goes back to its PvE task now.
            $"pveCalled={AutonomousRvrPvePull.CalledTo(active.TargetId)} " +
            BattleEndFields(active.BattleStarted ? nowTick - active.BattleStartedTick : -1,
                Attendance(active, active.AttackerRealm, nowTick), Attendance(active, active.DefenderRealm, nowTick),
                Attendance(active, OtherRealm(active), nowTick), active.PeakPresentAttackers, active.PeakPresentDefenders,
                active.DefendersFirstPresentTick > 0 ? active.DefendersFirstPresentTick - active.BattleStartedTick : -1,
                AttackerCapFor(active)) +
            $" reason=\"{reason}\"");
    }

    /// <summary>How often a running bot siege logs who is at the keep (RVR_SIEGE_PRESENCE), and samples it (as often as
    /// PulseDefense refreshes who is there).</summary>
    public const long PresenceLogMilliseconds = 5 * 60_000, PresenceSampleMilliseconds = 5_000;

    /// <summary>
    /// Who is at the keep, not only who is committed. 2026-11-06: RVR_EVENT_ENDED gave committed forces only, so the logs
    /// could not say whether the defenders of the five keeps that fell in 9-13 minutes ever arrived; only the kill lines
    /// hinted they did not (docs/NIGHT-SIEGES-AND-MARFACH.md, section 4).
    /// </summary>
    private static void NotePresence(ActiveEvent active, long nowTick)
    {
        if (nowTick < active.NextPresenceSampleTick) return;
        active.NextPresenceSampleTick = nowTick + PresenceSampleMilliseconds;
        int attackers = Attendance(active, active.AttackerRealm, nowTick), defenders = Attendance(active, active.DefenderRealm, nowTick);
        active.PeakPresentAttackers = Math.Max(active.PeakPresentAttackers, attackers);
        active.PeakPresentDefenders = Math.Max(active.PeakPresentDefenders, defenders);
        if (defenders > 0 && active.DefendersFirstPresentTick == 0) active.DefendersFirstPresentTick = nowTick;
        if (nowTick < active.NextPresenceLogTick) return;
        active.NextPresenceLogTick = nowTick + PresenceLogMilliseconds;
        var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
        if (log.IsInfoEnabled) log.Info($"RVR_SIEGE_PRESENCE target={active.TargetId} minute={(nowTick - active.BattleStartedTick) / 60_000} " +
            PresenceFields(active.Attackers.Values.Sum(), active.Defenders.Values.Sum(), active.ThirdRealm.Values.Sum(),
                attackers, defenders, Attendance(active, OtherRealm(active), nowTick)));
    }

    /// <summary>The fields of RVR_SIEGE_PRESENCE: committed and present (at the keep) attackers / defenders / third realm.</summary>
    public static string PresenceFields(int committedAttackers, int committedDefenders, int committedThirdRealm,
        int presentAttackers, int presentDefenders, int presentThirdRealm) =>
        $"committed={committedAttackers}/{committedDefenders}/{committedThirdRealm} " +
        $"present={presentAttackers}/{presentDefenders}/{presentThirdRealm}";

    /// <summary>
    /// The battle fields of RVR_EVENT_ENDED: how long the battle ran (-1: it never began), who was at the keep at the end
    /// and at most, when the first defender got there (minutes after the battle began, or none), and the attackers' cap.
    /// </summary>
    public static string BattleEndFields(long battleMilliseconds, int presentAttackers, int presentDefenders, int presentThirdRealm,
        int peakAttackers, int peakDefenders, long defendersFirstMilliseconds, int attackerCap) =>
        $"battleMinutes={(battleMilliseconds < 0 ? "none" : (battleMilliseconds / 60_000).ToString(System.Globalization.CultureInfo.InvariantCulture))} " +
        $"present={presentAttackers}/{presentDefenders}/{presentThirdRealm} peakPresent={peakAttackers}/{peakDefenders} " +
        $"defendersFirstAt={(defendersFirstMilliseconds < 0 ? "none" : (defendersFirstMilliseconds / 60_000).ToString(System.Globalization.CultureInfo.InvariantCulture))} " +
        $"attackerCap={attackerCap}";

    /// <summary>
    /// Run 7 (2026-10-14): a relic siege forced on Dun Dagda got no attackers at all, because Midgard's warbands were
    /// already committed to an automatic siege of Dun Crauchon that had not begun. A forced siege takes over such a
    /// rally: its warbands are recorded as the forced siege's attackers and muster for it instead.
    /// </summary>
    private static void SupersedeAutomaticSieges(ActiveEvent forced, long nowTick)
    {
        foreach (ActiveEvent active in Events.Values.Where(active => active != forced && !active.Forced && !active.DefenseReaction &&
                     !active.BattleStarted && active.AttackerRealm == forced.AttackerRealm).ToArray())
        {
            foreach (var (force, members) in active.Attackers)
                if (forced.Attackers.Values.Sum() + members <= Capacity(forced)) forced.Attackers[force] = members;
            int moved = active.Attackers.Count;
            RealmEventRecords.Finish(active.TargetId, "Superseded", $"A forced siege of {forced.Target.Name} took this rally's army",
                active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum());
            // Its defenders and third realm go back to their own choices (not released: nothing ended for them).
            foreach (string force in active.Defenders.Keys.Concat(active.ThirdRealm.Keys))
                BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, force);
            Events.Remove(active.TargetId);
            Cooldowns[active.TargetId] = nowTick + TargetCooldownMilliseconds;
            var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
            if (log.IsInfoEnabled)
                log.Info($"RVR_EVENT_SUPERSEDED target={active.TargetId} by={forced.TargetId} warbands={moved}");
        }
    }

    private static bool TryJoin(Dictionary<string, int> participants, Force force, int cap)
    {
        if (participants.Values.Sum() - participants.GetValueOrDefault(force.GroupId) + force.MemberCount > cap)
            return false;
        participants[force.GroupId] = force.MemberCount;
        return true;
    }

    private static int AssaultPressure(Force force, LiveObjective objective) =>
        objective.EnemyCount * 4 + objective.GuardStrength * 2 + objective.ClosedDoors * 3 - force.MemberCount * 2;

    private static double JoinPriority(ActiveEvent active, Force force)
    {
        // #854: a free defender answers its realm's emptiest defense first. "The best-attended rally first" sent free defenders
        // to the fuller of two defenses (rc.3: Dun Bolg held by 89-121 Hibernians while Dun Crauchon fell with 2 of 96).
        if (SiegeScheduling && force.Realm == active.DefenderRealm && !active.DefenseReaction)
            return 1d - RealmEventPolicy.DefenseFill(active.Defenders.Values.Sum(), DefenderCapFor(active));
        Dictionary<string, int> compatible = force.Realm == active.AttackerRealm ? active.Attackers :
            force.Realm == active.DefenderRealm ? active.Defenders : active.ThirdRealm;
        double compatibleFill = compatible.Values.Sum() / (double)Capacity(active);
        double totalFill = (active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum()) /
                           (double)(Capacity(active) * 3);
        return compatibleFill * 0.8d + totalFill * 0.2d;
    }

    private static bool OnCooldown(string targetId, long nowTick) => Cooldowns.TryGetValue(targetId, out long until) && until > nowTick;

    /// <summary>Whether the relic keep holds a relic that belongs to this realm (a retake target).</summary>
    /// <summary>
    /// The relics mounted at <paramref name="keep"/> right now, of any realm (HoldsRelicOf without its realm filter): in the
    /// keep's region and within AutonomousRelicShrine.PadKeepRadius of it. #854, 89A. A field so a test can fix it.
    /// </summary>
    private static Func<LiveObjective, int> MountedRelicsAt = CountMountedRelicsAt;

    private static int CountMountedRelicsAt(LiveObjective keep)
    {
        if (keep == null) return 0;
        int count = 0;
        foreach (GameRelic relic in RelicMgr.GetRelics() ?? [])
            if (relic != null && relic.IsMounted && relic.CurrentRegionID == keep.RegionId &&
                Math.Abs(relic.X - keep.X) <= AutonomousRelicShrine.PadKeepRadius &&
                Math.Abs(relic.Y - keep.Y) <= AutonomousRelicShrine.PadKeepRadius)
                count++;
        return count;
    }

    private static bool HoldsRelicOf(LiveObjective relicKeep, eRealm realm)
    {
        foreach (GameRelic relic in RelicMgr.GetRelics())
            if (relic.IsMounted && relic.OriginalRealm == realm && relic.Realm == relicKeep.OwningRealm &&
                relic.CurrentRegionID == relicKeep.RegionId &&
                Math.Abs(relic.X - relicKeep.X) <= AutonomousRelicShrine.PadKeepRadius &&
                Math.Abs(relic.Y - relicKeep.Y) <= AutonomousRelicShrine.PadKeepRadius)
                return true;
        return false;
    }

    private static bool TryJoinCarrier(LiveObjective carrier, Force force, long nowTick, double roll)
    {
        string carrierId = carrier.Id;
        CarrierTargets[carrierId] = carrier;
        if (!CarrierEvents.TryGetValue(carrierId, out var active))
        {
            active = (nowTick + BattleLifetimeMilliseconds, new Dictionary<eRealm, Dictionary<string, int>>());
            CarrierEvents[carrierId] = active;
            RealmEventRecords.Begin(carrierId, carrier.Name, "Relic", GlobalConstants.RealmToName(carrier.OwningRealm), "Relic escort / interception");
            RealmEventRecords.Progress(carrierId, "Battle", "Relic escort / interception", 0, 0);
        }
        if (!active.Participants.TryGetValue(force.Realm, out Dictionary<string, int> realmParticipants))
            active.Participants[force.Realm] = realmParticipants = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!realmParticipants.ContainsKey(force.GroupId) &&
            !ShouldJoinActiveEvent(force, realmParticipants.Values.Sum(), RelicCarrierRealmCap, true, false, roll))
            return false;
        return TryJoin(realmParticipants, force, RelicCarrierRealmCap);
    }

    private static void Cleanup(long nowTick, IReadOnlyCollection<LiveObjective> objectives)
    {
        Expire(nowTick);
        foreach (LiveObjective carrier in objectives.Where(o => o.IsRelicCarrier && CarrierEvents.ContainsKey(o.Id)))
            CarrierTargets[carrier.Id] = carrier;
        foreach (ActiveEvent active in Events.Values)
        {
            if (objectives.Any(target => target.Id == active.TargetId && target.UnderAttack))
            {
                if (!active.AttackObserved)
                {
                    active.AttackObserved = true;
                    RealmEventNotices.Queue(active.TargetId, active.DefenderRealm,
                        $"{Place(active.Target.Name)} is under attack! Available warbands can reinforce the defenders.",
                        "siege_defend", RealmEventNotices.KeepSlots(active.Target.Name, active.AttackerRealm));
                    RealmEventNotices.Queue(active.TargetId, OtherRealm(active),
                        $"Fighting has broken out at {Place(active.Target.Name)}. There is an opportunity to intervene.");
                }
                // The marching army striking the keep starts the siege once most of the army that marched is
                // there (ArrivalQuorum, as at the rally posts). Run 17 (2026-10-17): the first bot of Albion's column
                // to hit Caer Berkstead's guards opened the siege with 1 attacker present, and a relic army that
                // fights its way in piecemeal is what falls to the keep's guards. Incidental combat before the
                // march still cannot start it.
                if (!active.BattleStarted && (MarchedArmy(active) &&
                        Attendance(active, active.AttackerRealm, nowTick) >= ArrivalQuorum(active.MarchedAttackers) ||
                        active.Marching && !active.DefenseReaction &&
                        nowTick - active.CreatedTick >= RealmEventPolicy.EarliestAssaultMilliseconds && Ready(active, true, nowTick)))
                    StartBattle(active, nowTick, "the marching army's attack on the keep has begun");
            }
        }
        // Each caller supplies only objectives it can reach, not an authoritative
        // world inventory. An absent row cannot cancel another force's expedition.
        foreach (string id in Events.Where(pair => pair.Value.ExpiresTick <= nowTick ||
                     objectives.Any(target => target.Id == pair.Key && target.OwningRealm != pair.Value.DefenderRealm))
                     .Select(pair => pair.Key).ToArray())
        {
            var changed = objectives.FirstOrDefault(target => target.Id == id && target.OwningRealm != Events[id].DefenderRealm);
            EndEvent(Events[id], nowTick, changed == null ? "Siege objective is no longer available" : "Keep captured: ownership changed",
                changed?.OwningRealm ?? eRealm.None);
        }
        foreach (string id in Cooldowns.Where(pair => pair.Value <= nowTick).Select(pair => pair.Key).ToArray())
            Cooldowns.Remove(id);
        foreach (string id in CarrierEvents.Where(pair => pair.Value.ExpiresTick <= nowTick)
                     .Select(pair => pair.Key).ToArray())
        {
            RealmEventRecords.Finish(id, "Timed out", "Relic event expired during objective cleanup.");
            foreach (string force in CarrierEvents[id].Participants.Values.SelectMany(realm => realm.Keys))
            {
                ReleasedForces[force] = "Relic captured or event no longer available";
                BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, force);
            }
            CarrierEvents.Remove(id);
            CarrierTargets.Remove(id);
            CarrierOrigins.Remove(id);
            Cooldowns[id] = nowTick + TargetCooldownMilliseconds;
            LogCarrierEnded(id, "timed out", eRealm.None);
        }
    }

    public static bool IsForceCommitted(string forceId, long nowTick)
    {
        if (string.IsNullOrWhiteSpace(forceId))
            return false;
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.Values.Any(active => active.ExpiresTick > nowTick &&
                       (active.Attackers.ContainsKey(forceId) || active.Defenders.ContainsKey(forceId) ||
                        active.ThirdRealm.ContainsKey(forceId))) ||
                   CarrierEvents.Values.Any(active => active.ExpiresTick > nowTick &&
                       active.Participants.Values.Any(realm => realm.ContainsKey(forceId))) ||
                   IsClaimHoldForce(forceId, nowTick);
    }

    public static bool IsPlayerDefenseResponse(string targetId, long nowTick)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return false;
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.TryGetValue(targetId, out var active) && active.ExpiresTick > nowTick &&
                (active.DefenseReaction || !string.IsNullOrEmpty(active.PlayerAccount));
    }

    /// <summary>A siege as chat may describe it (the talking update): which keep, who attacks, who defends, and whether the
    /// fighting at the walls has begun. A snapshot; it never changes the event.</summary>
    public sealed record SiegeView(string TargetId, string KeepName, eRealm Attacker, eRealm Defender, ushort RegionId, int X, int Y,
        bool BattleStarted, bool Marching, bool RelicKeep, bool AttackObserved = false)
    {
        /// <summary>#528: the attackers present at the keep now (the event's fresh attendance), for a true inc count; 0 when none counted.</summary>
        public int AttackersPresent { get; init; }
    }

    /// <summary>The sieges going on now, for chat (AutonomousChatNews): only keep sieges that have not expired.</summary>
    public static SiegeView[] ActiveSieges(long nowTick)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return Events.Values.Where(e => e.ExpiresTick > nowTick && e.Target != null && !e.Target.IsRelicCarrier)
                .Select(e => new SiegeView(e.TargetId, e.Target.Name, e.AttackerRealm, e.DefenderRealm, e.Target.RegionId, e.Target.X,
                    e.Target.Y, e.BattleStarted, e.Marching, e.RelicKeep, e.AttackObserved || e.DefenseReaction)
                    { AttackersPresent = Attendance(e, e.AttackerRealm, nowTick) })
                .ToArray();
    }

    public static bool IsTargetActive(string targetId, long nowTick)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return false;
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            return (Events.TryGetValue(targetId, out ActiveEvent active) && active.ExpiresTick > nowTick) ||
                   (CarrierEvents.TryGetValue(targetId, out var carrier) && carrier.ExpiresTick > nowTick) ||
                   IsClaimHoldTarget(targetId, nowTick);
    }

    public static void EndTarget(string targetId, long nowTick, eRealm winner = eRealm.None) =>
        EndTarget(targetId, nowTick, winner, winner == eRealm.None ? "ended" : "captured");

    /// <param name="carrierOutcome">For a relic carrier event: "captured" (carried onto a shrine), "returned" (back on its
    /// pad by itself) or "ended"; it goes into the RVR_RELIC_CARRIER_ENDED log line.</param>
    public static void EndTarget(string targetId, long nowTick, eRealm winner, string carrierOutcome)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return;
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (Events.TryGetValue(targetId, out var active))
            {
                EndEvent(active, nowTick, "Keep captured: siege ended", winner);
                // Owner 2026-10-07: when a player takes the keep, the realm that lost it comes back once to retake it;
                // #523 (d), owner 2026-11-27 (47A): on a roll, not every time.
                if (active.DefenseReaction && winner != eRealm.None && winner == active.AttackerRealm &&
                    RealmEventPolicy.RetakeFollowsPlayerCapture(RetakeRoll()))
                    StartRetake(active, winner, nowTick);
            }
            if (CarrierEvents.TryGetValue(targetId, out var escort))
            {
                string name = CarrierTargets.GetValueOrDefault(targetId)?.Name ?? "The relic";
                foreach (eRealm realm in escort.Participants.Keys.Append(winner).Where(r => r != eRealm.None).Distinct())
                    RealmEventNotices.Queue(targetId, realm, carrierOutcome == "returned"
                        ? $"{name} has gone back to its shrine. The struggle on the road has ended."
                        : winner == eRealm.None
                        ? $"{name} has been secured at a shrine. The struggle on the road has ended."
                        : realm == winner ? $"{name} is safe in our shrine! Honor to its bearers and defenders."
                        : $"{GlobalConstants.RealmToName(winner)} has secured {name} at a shrine. Our struggle on the road is over.",
                        // The world news tells the shrine's realm in a bot's words; the other realms keep the notice.
                        realm == winner ? "-" : null);
            }
            bool removed = CarrierEvents.Remove(targetId, out var carrier);
            if (removed) RealmEventRecords.Finish(targetId, carrierOutcome == "returned" ? "Returned" : "Captured / returned",
                carrierOutcome == "returned" ? "Relic back on its pad by itself; escort/interception ended."
                    : "Relic mounted or recovered; escort/interception ended.");
            CarrierTargets.Remove(targetId);
            CarrierOrigins.Remove(targetId);
            if (removed)
                foreach (string force in carrier.Participants.Values.SelectMany(realm => realm.Keys))
                {
                    ReleasedForces[force] = carrierOutcome == "returned" ? "Relic returned to its pad: event ended" : "Relic captured: event ended";
                    BotDutyLeases.ReleaseOwner(eDutyLeaseKind.RvrEvent, force);
                }
            if (removed)
            {
                Cooldowns[targetId] = nowTick + TargetCooldownMilliseconds;
                LogCarrierEnded(targetId, carrierOutcome, winner);
            }
        }
    }

    public static void TransferToRelicCarrier(string keepId, string carrierId, long nowTick, LiveObjective carrierAnchor = null)
    {
        using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
        {
            if (!Events.TryGetValue(keepId, out var active) || active.ExpiresTick <= nowTick) return;
            // Even if the relic left before the battle formally began, every side follows the relic now (owner
            // 2026-10-07: all sides focus the relic wherever it is, carried with an escort or not).
            // Relic audit 2026-10-31 (L6): the carrier event used to keep whatever the siege had left, so a relic taken
            // late in the battle lost its escort mid-trip. It gets its own window, kept open while the relic is carried
            // or on the ground (RefreshCarrierEvents), and ends on capture or return.
            CarrierEvents[carrierId] = (nowTick + CarrierEventMilliseconds, new()
            {
                [active.AttackerRealm] = new(active.Attackers, StringComparer.Ordinal),
                [active.DefenderRealm] = new(active.Defenders, StringComparer.Ordinal),
                [OtherRealm(active)] = new(active.ThirdRealm, StringComparer.Ordinal)
            });
            // Retain the last known native location through partial route
            // snapshots. Capture/expiry still releases the whole escort.
            CarrierTargets[carrierId] = carrierAnchor ?? active.Target with
                { Id = carrierId, IsRelicCarrier = true, OwningRealm = active.AttackerRealm };
            foreach (eRealm realm in new[] { active.AttackerRealm, active.DefenderRealm, OtherRealm(active) })
                RealmEventNotices.Queue(keepId, realm, $"The relic has left {Place(active.Target.Name)}! The battle continues on the road; its fate is not yet decided.",
                    realm == active.DefenderRealm ? "-" : null);
            RealmEventRecords.Finish(keepId, "Relic taken", "Relic removed; the battle continued as an escort/interception event.");
            RealmEventRecords.Begin(carrierId, carrierAnchor?.Name ?? active.Target.Name, "Relic", GlobalConstants.RealmToName(active.AttackerRealm), "Continued from " + active.Target.Name);
            RealmEventRecords.Progress(carrierId, "Battle", "Relic escort / interception", active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum(), 0);
            CarrierOrigins[carrierId] = (keepId, active.AttackerRealm);
            Events.Remove(keepId);
            Cooldowns[keepId] = nowTick + TargetCooldownMilliseconds;
            var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
            if (log.IsInfoEnabled) log.Info($"RVR_RELIC_CARRIER_EVENT carrier={carrierId} from={keepId} attacker={GlobalConstants.RealmToName(active.AttackerRealm)} " +
                $"escorts={active.Attackers.Values.Sum()} defenders={active.Defenders.Values.Sum()} third={active.ThirdRealm.Values.Sum()} " +
                $"windowMinutes={CarrierEventMilliseconds / 60_000}");
        }
    }

    public static string RelicCarrierTargetId(GameRelic relic)
    {
        return relic == null ? string.Empty : $"rvr-relic-carrier-{(int)relic.OriginalRealm}-{(int)relic.RelicType}";
    }
}
