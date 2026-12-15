using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using DOL.GS.ServerProperties;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// Work package 4 of docs/RVR-FIELD-1.2.md, the part that touches the game: it keeps a bot group's stance facts in its
/// <see cref="RvrGroupState"/> (leader traits, notices, contact, the last fight's spot), and acts on each new plan once per
/// board: it logs the stance changes (RVR_STANCE, RVR_SIZE_UP, RVR_WATCH, RVR_REGROUP), publishes and clears the
/// group's own retreat order (BotGroupRetreat, RVR_RETREAT), and passes a retreat or regroup on to the other groups of
/// its warband. The rules are in <see cref="RvrEngagement"/> (pure). Callers check the scope first (BotBrain.RvrTacticsActive).
/// </summary>
public static class RvrEngagementRuntime
{
    private static readonly Logger Log = LoggerManager.Create(typeof(RvrEngagementRuntime));

    /// <summary>RVR_STANCE at most this often per group (the rest are counted in the next line).</summary>
    public const long StanceLogGapMilliseconds = 2_000;
    /// <summary>RVR_SIZE_UP and RVR_WATCH at most this often per group.</summary>
    public const long SizeUpLogGapMilliseconds = 10_000;
    /// <summary>A group keeps its board fresh this long after its last notice, contact or stance change.</summary>
    public const long UpkeepMilliseconds = 30_000;
    /// <summary>The reason prefix of the retreat orders the RvR stance publishes.</summary>
    public const string OrderReasonPrefix = "rvr ";

    /// <summary>One group's bookkeeping between boards. Guarded by its own lock. Public for tests (#1232): nothing outside this class uses it, and a caller must take <see cref="Lock"/> to read or change a field.</summary>
    public sealed class Runtime
    {
        public readonly object Lock = new();
        /// <summary>The group's own main record as last acted on (RvrEngagement.Track): boards of other regions never move it.</summary>
        public RvrStanceLedger Ledger = RvrStanceLedger.Empty;
        /// <summary>When the group last passed a stance on (RvrEngagement.MayRelay: once per relay window).</summary>
        public long LastRelayAt = long.MinValue / 2;
        public long UpkeepUntil = long.MinValue;
        public long LastStanceLogAt = long.MinValue / 2;
        public int SuppressedStanceLogs;
        public long LastSizeUpLogAt = long.MinValue / 2;
        public long LastWatchLogAt = long.MinValue / 2;
        public long OrderId;
        public long OrderPublishedAt;
        public long OrderUntil;
        public long RegroupStartedAt;
        public string RegroupReason = string.Empty;
        /// <summary>#1072: what the group saw lately that bears on the enemy's build (logging only).</summary>
        public RvrBuildSightings BuildSightings = RvrBuildSightings.Empty;
        /// <summary>#1072: the enemy build last logged (RVR_ENEMY_BUILD).</summary>
        public RvrBuildLedger BuildLedger = RvrBuildLedger.Empty;
        /// <summary>#1203: the counter plan last worked out (RVR_COUNTER_PLAN is written when its source changes).</summary>
        public RvrCounterLedger CounterLedger = RvrCounterLedger.Empty;
    }

    private static readonly ConditionalWeakTable<Group, Runtime> Groups = new();

    /// <summary>The group's bookkeeping, made on first use. Public for tests (#1232): production code goes through <see cref="Observe"/>; a caller of this must take <see cref="Runtime.Lock"/>.</summary>
    public static Runtime For(Group group) => Groups.GetValue(group, static _ => new Runtime());

    // ---- facts -------------------------------------------------------------------------------------------------------

    /// <summary>The group's stance facts: who leads it and how many members it has. Written only when they change.</summary>
    public static RvrGroupState EnsureFacts(GameBot bot)
    {
        Group group = bot?.Group;
        if (group == null)
            return RvrGroupState.Empty;
        RvrGroupState state = RvrFightBoards.StateOf(group);
        GameBot leader = group.LivingLeader as GameBot ?? bot;
        long key = leader.DatabaseID > 0 ? leader.DatabaseID : leader.ObjectID;
        int size = group.MemberCount;
        RvrEngagementFacts facts = state.Engagement ?? RvrEngagementFacts.Empty;
        if (facts.GroupKey == key && facts.GroupSize == size)
            return state;
        BotPersonality? personality = AutonomousBotPersonality.Applies(leader) ? AutonomousBotPersonality.For(leader) : null;
        int patience = personality?.Traits.Patience ?? 5;
        double boldness = AutonomousRvrPerception.Boldness(personality);
        return RvrFightBoards.UpdateState(group, current => current.WithEngagement(f =>
            f with { GroupKey = key, GroupSize = size, Patience = patience, Boldness = boldness }));
    }

    /// <summary>A member noticed an enemy (RvR perception let it through to the threat gate).</summary>
    public static RvrGroupState NoteNoticed(GameBot bot, long now)
    {
        EnsureFacts(bot);
        if (bot?.Group is not { } group)
            return RvrGroupState.Empty;
        lock (For(group).Lock)
            For(group).UpkeepUntil = Math.Max(For(group).UpkeepUntil, now + UpkeepMilliseconds);
        return RvrFightBoards.UpdateState(group, state => state.WithEngagement(f => Noticed(f, now)));
    }

    /// <summary>The facts after a notice at <paramref name="now"/>: a notice after a quiet spell opens a new encounter. Pure.</summary>
    public static RvrEngagementFacts Noticed(RvrEngagementFacts f, long now)
    {
        if (f.LastNoticedAt >= now)
            return f;
        return f with
        {
            LastNoticedAt = now,
            EncounterSince = now - f.LastNoticedAt > RvrEngagement.AwareMilliseconds ? now : f.EncounterSince,
        };
    }

    /// <summary>The facts after a board in contact: the fight's spot, the enemy's, and a notice. Pure.</summary>
    public static RvrEngagementFacts Contact(RvrEngagementFacts f, RvrFightBoard board) =>
        board == null || !board.InContact || f.LastContactAt >= board.BuiltAt ? f : Noticed(f, board.BuiltAt) with
        {
            LastContactAt = board.BuiltAt,
            LastFightPoint = board.FriendlyCentroid,
            LastEnemyPoint = board.EnemyCentroid ?? f.LastEnemyPoint,
        };

    /// <summary>Whether the group's board should be kept fresh even when the bot is not fighting.</summary>
    public static bool NeedsUpkeep(GameBot bot, long now)
    {
        if (bot?.Group is not { } group || !Groups.TryGetValue(group, out Runtime runtime))
            return RvrFightBoards.StateOf(bot?.Group).Engagement?.Relay != null;
        return runtime.Ledger.Stance != RvrStance.Engage || now < runtime.UpkeepUntil ||
               RvrFightBoards.StateOf(group).Engagement?.Relay != null;
    }

    /// <summary>
    /// The stance this bot acts on now: the board's, or, when facts changed after the board was built (a notice this
    /// very scan), the same rule run again on the current facts.
    /// </summary>
    public static RvrStance CurrentStance(RvrFightBoard board, RvrGroupState state, long now)
    {
        if (board?.Plan == null)
            return RvrStance.Engage;
        if (state == null || ReferenceEquals(state, board.State))
            return board.Plan.Stance;
        return RvrEngagement.PlanStance(board.Plan, board, state, RvrTacticsSwitches.Current, now).Stance;
    }

    /// <summary>The bot was hit by an enemy player or bot in the last 2.5 s.</summary>
    public static bool Hit(GameLiving living, long now) =>
        living != null && RvrEngagement.WasHit(now, living.LastAttackedByEnemyTickPvP);

    /// <summary>Hit lately with an attacker in melee: caught, so it fights back rather than run.</summary>
    public static bool HitInMelee(GameLiving living, long now) =>
        Hit(living, now) && (living.attackComponent?.AttackerTracker?.MeleeCount ?? 0) > 0;

    // ---- once per board ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Acts on a group's board once (the first member to see it): stores contact, logs a stance change, publishes or
    /// clears the group's retreat order, relays a retreat or regroup, and lets go of a used relay and a finished rally.
    /// Only the group's main body's boards count (RvrEngagement.Track): a member in another region cannot start, end or
    /// restart the group's stance.
    /// </summary>
    public static void Observe(GameBot bot, RvrFightBoard board, long now)
    {
        Group group = bot?.Group;
        if (group == null || board?.Plan == null)
            return;
        Runtime runtime = For(group);
        RvrStance previous;
        long previousSince;
        RvrFightPlan plan = board.Plan;
        bool changed;
        lock (runtime.Lock)
        {
            RvrStanceStep step = RvrEngagement.Track(runtime.Ledger, board);
            if (!step.Acted)
                return;
            runtime.Ledger = step.Next;
            previous = step.Previous;
            previousSince = step.PreviousSince;
            changed = step.Changed;
            if (board.InContact || plan.Stance != RvrStance.Engage)
                runtime.UpkeepUntil = Math.Max(runtime.UpkeepUntil, now + UpkeepMilliseconds);
        }

        // #1072: the group's read of the enemy's build, logged on a change. Logging only: nothing below reads it, and
        // nothing it does may stop the group acting on its board.
        try
        {
            ObserveBuild(runtime, bot, board, now);
        }
        catch (Exception exception)
        {
            NoteBuildFailure(exception);
        }

        RvrGroupState state = RvrFightBoards.UpdateState(group, current => current.WithEngagement(f =>
        {
            f = Contact(f, board);
            if (f.Relay is { } relay && (now >= relay.ExpiresAt ||
                    plan.Stance is RvrStance.Retreat or RvrStance.Regroup && plan.StanceSince >= relay.AppliesAt))
                f = f with { Relay = null };
            return f;
        }));

        // A new stance, or a new retreat (one that began again between two boards seen here).
        if (!changed)
        {
            KeepOrder(group, runtime, plan, now);
            return;
        }

        RvrSizeUp sizeUp = RvrEngagement.SizeUp(board, board.State.Engagement, plan.SkillTier);
        RvrEngagementOptions options = RvrEngagementOptions.From(RvrTacticsSwitches.Current, BotGroupRetreat.Enabled);
        // The reason the planner gave; recomputed only for a plan without one.
        string reason = StanceReasonOf(previous, previousSince, plan, board, sizeUp, options);
        string groupName = GroupName(bot);
        // The relay this stance acted on: the board's stored facts are the ones the planner decided from.
        string relayFrom = reason.StartsWith("relayed", StringComparison.Ordinal)
            ? board.State.Engagement?.Relay?.From ?? "?"
            : null;
        LogStance(runtime, groupName, board, previous, plan, reason, now);

        if (previous == RvrStance.Observe || plan.Stance is RvrStance.Kite or RvrStance.Retreat && previous != RvrStance.Retreat)
            LogSizeUp(runtime, groupName, board, sizeUp, plan, reason, now);
        if (plan.Stance == RvrStance.Observe)
            LogWatch(runtime, groupName, board, sizeUp, plan, now);

        if (previous == RvrStance.Retreat && plan.Stance != RvrStance.Retreat)
            ClearOrder(group, runtime);
        if (plan.Stance == RvrStance.Retreat)
            BeginRetreat(bot, group, runtime, board, sizeUp, plan, reason, relayFrom, now);

        if (previous == RvrStance.Regroup && plan.Stance != RvrStance.Regroup)
            EndRegroup(group, runtime, groupName, board, plan, reason, now);
        if (plan.Stance == RvrStance.Regroup && previous != RvrStance.Regroup)
            BeginRegroup(bot, runtime, groupName, board, plan, reason, relayFrom, now);
    }

    // ---- #1072: the enemy's build (logging only) ----------------------------------------------------------------------

    private static long _buildFailures;

    /// <summary>#1072: how many build reads threw (and were dropped) since start.</summary>
    public static long BuildFailures => System.Threading.Interlocked.Read(ref _buildFailures);

    private static void NoteBuildFailure(Exception exception)
    {
        long failures = System.Threading.Interlocked.Increment(ref _buildFailures);
        // The read threw and was dropped; the group acted on its board without it. The first and every 1,000th are logged.
        if (failures == 1 || failures % 1_000 == 0)
            Log.Warn($"RVR_ENEMY_BUILD_FAILED failures={failures}", exception);
    }

    /// <summary>
    /// #1072: reads the enemy group's build from the board the group just acted on and what the group saw in the last
    /// 30 s (<see cref="RvrBuildSightings"/>), and writes RVR_ENEMY_BUILD when the read changed (<see cref="RvrEnemyBuild.Track"/>).
    /// It reads the board's enemies only (visible ones). #1203: it also works out the counter table's plan from the read and
    /// the group's own build, and publishes it in the group's state for the kill, hold and interrupt orders
    /// (<see cref="PublishCounter"/>, RVR_COUNTER_PLAN on a change).
    /// </summary>
    private static void ObserveBuild(Runtime runtime, GameBot bot, RvrFightBoard board, long now)
    {
        // Nothing in view, nothing remembered and nothing logged: the usual board of a group between fights. A counter plan
        // does not outlive the fight: it is dropped here, whatever the read ledger says (#1203).
        bool between;
        lock (runtime.Lock)
            between = board.Enemies.IsDefaultOrEmpty && runtime.BuildSightings.IsEmpty && runtime.BuildLedger.Build == RvrGroupBuild.Unknown;
        if (between)
        {
            DropCounter(runtime, bot, now);
            return;
        }
        // Everything that reads the game or the board is done before the lock: what each enemy is casting (a game read), the
        // realm read, our own heads and our own build, and whether this group has a plan at all.
        Dictionary<long, RvrCastSeen> casts = null;
        if (!board.Enemies.IsDefaultOrEmpty)
            foreach (RvrCombatant enemy in board.Enemies)
            {
                if (enemy == null || enemy.IsPet)
                    continue;
                RvrCastSeen cast = CastSeenOf(enemy);
                if (cast != RvrCastSeen.None)
                    (casts ??= new Dictionary<long, RvrCastSeen>())[enemy.Key] = cast;
            }
        eRealm enemyRealm = RvrEnemyBuild.RealmToRead(board.Enemies);
        int ourHeads = RvrEngagement.SideStrength(board).Count;
        RvrBuildRead ours = RvrEnemyBuild.Read(board.Members);
        bool allowed = CounterAllowed(bot, board);
        BuildObservation observed = RecordSightings(runtime, bot?.Group, board, now, ourHeads, enemyRealm, ours, allowed,
            enemy => casts != null && casts.TryGetValue(enemy.Key, out RvrCastSeen cast) ? cast : RvrCastSeen.None);
        if (observed.Skipped)
            return;
        LogCounter(bot, observed.Counter);
        if (!observed.Step.Log || !Log.IsInfoEnabled)
            return;
        string groupName = GroupName(bot);
        Log.Info(RvrEnemyBuild.Describe(groupName, board.Realm, board.RegionId, enemyRealm, observed.Read, observed.Step.Was,
            ours, board.Plan.SkillTier, observed.Step.Unlogged, RvrFights.IdOfGroup(groupName)));
    }

    /// <summary>#1230: what <see cref="RecordSightings"/> worked out under the group's lock. Skipped: the board was older than one already acted on.</summary>
    public readonly record struct BuildObservation(bool Skipped, RvrBuildSeen Seen, RvrBuildRead Read, RvrBuildStep Step, RvrCounterStep Counter);

    /// <summary>
    /// #1230: THE critical section for the sightings (the #1182 review). Recording this board's sightings, reading them back,
    /// the two ledgers and the swap of the published plan happen together under the group's lock, so two members acting on
    /// boards at the same moment cannot each start from the same old memory and drop the other's sighting (a strike without
    /// its striker, or the reverse). A member that holds an OLDER board than one already acted on
    /// (<c>board.BuiltAt &lt; runtime.Ledger.LastBuild</c>) still records its sightings (the memory keeps the later time of each)
    /// but makes no read, moves no ledger and publishes no plan, so a plan cannot go back to an older board's. No game call runs
    /// under the lock (the casts are read by the caller; the only game reads left are a stealther's weak handle and IsAlive)
    /// and nothing is logged under it.
    /// </summary>
    public static BuildObservation RecordSightings(Runtime runtime, Group group, RvrFightBoard board, long now, int ourHeads,
        eRealm enemyRealm, in RvrBuildRead ours, bool allowed, Func<RvrCombatant, RvrCastSeen> castOf)
    {
        lock (runtime.Lock)
        {
            RvrBuildSightings sightings = runtime.BuildSightings.Note(board.Enemies, now, castOf);
            runtime.BuildSightings = sightings;
            if (board.BuiltAt < runtime.Ledger.LastBuild)
                return new BuildObservation(true, null, default, default, default);
            RvrBuildSeen seen = sightings.Recent(now, ourHeads, enemyRealm);
            RvrBuildRead read = RvrEnemyBuild.Read(RvrEnemyBuild.OfRealm(board.Enemies, enemyRealm), seen);
            RvrBuildStep step = RvrEnemyBuild.Track(runtime.BuildLedger, read.Build, read.Confidence, now, read.Counts.Stealthers, read.Counts.Remembered);
            runtime.BuildLedger = step.Next;
            RvrCounterStep counter = allowed ? RvrCounterBonus.Track(runtime.CounterLedger, read, ours.Build, now) : RvrCounterBonus.Clear(runtime.CounterLedger, now);
            runtime.CounterLedger = counter.Next;
            StoreCounter(group, counter.Next.Plan, allowed, seen, now);
            return new BuildObservation(false, seen, read, step, counter);
        }
    }

    /// <summary>
    /// #865 (the same leak class as the fight boards): forgets the sightings no group has refreshed within the window, and
    /// with them the handles on the enemies. Called by the departed sweep (game loop thread, every two minutes); returns how many
    /// groups' memories changed.
    /// </summary>
    public static int ReleaseIdleSightings(long now)
    {
        int released = 0;
        foreach (var pair in Groups)
        {
            Runtime runtime = pair.Value;
            lock (runtime.Lock)
            {
                if (runtime.BuildSightings.IsEmpty)
                    continue;
                RvrBuildSightings next = runtime.BuildSightings.Note(null, now);
                if (ReferenceEquals(next, runtime.BuildSightings))
                    continue;
                runtime.BuildSightings = next;
                released++;
            }
        }
        return released;
    }

    /// <summary>
    /// #1203: whether this group has a counter plan: it is in a group, its board's profile is an autonomous gamebot group's
    /// (<see cref="RvrCounterBonus.Applies"/>) and the master switch (rvr_bot_field_tactics) is on. Observe runs only while one
    /// of the stance switches (rvr_bot_size_up, rvr_bot_disengage, rvr_bot_regroup; all on by default) is on, so the plan is
    /// published only then too.
    /// </summary>
    private static bool CounterAllowed(GameBot bot, RvrFightBoard board) =>
        bot?.Group != null && RvrCounterBonus.Applies(board.Profile) && RvrTacticsSwitches.Current.FieldTactics;

    /// <summary>
    /// #1203: publishes the group's counter plan in its state, where the kill, hold and interrupt orders read it (an
    /// immutable record swapped in lock-free, as the group's other facts are). While a plan stands (and the group is in the
    /// counter's scope, <paramref name="allowed"/>) it is stored again each board, with the sightings it keys on and the time,
    /// so a group that stops being observed lets it lapse (<see cref="RvrCounterBonus.Of"/>); otherwise a stored plan is
    /// cleared. RVR_COUNTER_PLAN is written when the step says so (the caller catches a failure: <see cref="NoteBuildFailure"/>).
    /// </summary>
    private static void PublishCounter(GameBot bot, RvrCounterStep step, bool allowed, RvrBuildSeen seen, long now)
    {
        StoreCounter(bot?.Group, step.Next.Plan, allowed, seen, now);
        LogCounter(bot, step);
    }

    /// <summary>#1230: the state swap of <see cref="PublishCounter"/> (lock-free, so it may run inside the group's critical section).</summary>
    private static void StoreCounter(Group group, RvrCounterPlan plan, bool allowed, RvrBuildSeen seen, long now)
    {
        if (group == null)
            return;
        if (allowed && !ReferenceEquals(plan, RvrBuildCounter.None))
            RvrFightBoards.UpdateState(group, current => current with { Counter = new RvrCounterRead(plan, seen, now) });
        else if (!RvrFightBoards.StateOf(group).Counter.IsNone)
            RvrFightBoards.UpdateState(group, current => current with { Counter = RvrCounterRead.None });
    }

    /// <summary>#1230: the RVR_COUNTER_PLAN row of <see cref="PublishCounter"/>, written when the step says so (never under the group's lock).</summary>
    private static void LogCounter(GameBot bot, RvrCounterStep step)
    {
        if (step.Log && Log.IsInfoEnabled)
            Log.Info(RvrCounterBonus.Describe(GroupName(bot), step.Next.Key, step.Next.Plan, step.Unlogged));
    }

    /// <summary>
    /// #1203: drops the group's counter plan when its fight is over (the early return of <see cref="ObserveBuild"/>): the
    /// ledger, the stored plan and, when one was written, its closing row. Cheap when there is nothing to drop.
    /// </summary>
    private static void DropCounter(Runtime runtime, GameBot bot, long now)
    {
        RvrCounterStep step;
        lock (runtime.Lock)
        {
            bool nothing = ReferenceEquals(runtime.CounterLedger.Plan, RvrBuildCounter.None) &&
                           string.Equals(runtime.CounterLedger.LoggedSource, RvrBuildCounter.None.Source, StringComparison.Ordinal) &&
                           (bot?.Group == null || RvrFightBoards.StateOf(bot.Group).Counter.IsNone);
            if (nothing)
                return;
            step = RvrCounterBonus.Clear(runtime.CounterLedger, now);
            runtime.CounterLedger = step.Next;
        }
        PublishCounter(bot, step, false, RvrBuildSeen.None, now);
    }

    /// <summary>
    /// #1072: what a member can see an enemy on the board casting now: a point-blank area damage spell with a cast time, or
    /// a bolt at a member from beyond <see cref="RvrEnemyBuild.LongBoltRange"/> (<see cref="RvrEnemyBuild.CastSeen"/>).
    /// </summary>
    private static RvrCastSeen CastSeenOf(RvrCombatant enemy)
    {
        if (enemy?.Living is not { IsCasting: true } living || living.CurrentSpellHandler?.Spell is not { } spell)
            return RvrCastSeen.None;
        bool pointBlank = spell.IsPBAoE && spell.CastTime > 0 && spell.Target == eSpellTarget.ENEMY && BotCasterPriority.IsDamage(spell);
        double distance = enemy.Target is { } target ? Vector2.Distance(new Vector2(enemy.X, enemy.Y), new Vector2(target.X, target.Y)) : 0;
        return RvrEnemyBuild.CastSeen(pointBlank, spell.SpellType == eSpellType.Bolt, enemy.TargetsGroup, distance);
    }

    private static void KeepOrder(Group group, Runtime runtime, RvrFightPlan plan, long now)
    {
        // The stance left Retreat on a board nobody here saw change: still clear our order.
        if (plan.Stance != RvrStance.Retreat && runtime.OrderId != 0)
            ClearOrder(group, runtime);
    }

    /// <summary>Whether this order is the RvR stance's own, and when it was published.</summary>
    public static bool IsOwnOrder(Group group, BotGroupRetreat.Order order, out long publishedAt)
    {
        publishedAt = 0;
        if (group == null || order == null || !Groups.TryGetValue(group, out Runtime runtime))
            return false;
        lock (runtime.Lock)
        {
            if (runtime.OrderId != order.Id)
                return false;
            publishedAt = runtime.OrderPublishedAt;
            return true;
        }
    }

    private static void ClearOrder(Group group, Runtime runtime)
    {
        long id;
        lock (runtime.Lock)
        {
            id = runtime.OrderId;
            runtime.OrderId = 0;
        }
        if (id != 0 && BotGroupRetreat.Active(group, GameLoop.GameLoopTime) is { } active && active.Id == id)
            BotGroupRetreat.Clear(group);
    }

    private static void BeginRetreat(GameBot bot, Group group, Runtime runtime, RvrFightBoard board, in RvrSizeUp sizeUp,
        RvrFightPlan plan, string reason, string relayFrom, long now)
    {
        if (!BotGroupRetreat.Enabled || !Properties.RVR_BOT_DISENGAGE)
            return;
        Vector3 fight = board.FriendlyCentroid;
        Vector3 enemies = board.EnemyCentroid ?? fight;
        // #533 step 2: to the nearest friendly keep, portal keep or own milegate the planner walks to, else back the way the
        // group came, else the bind, else straight away; the members path again every 3 s along the route
        RvrRetreatChoice choice = RvrRetreatPoint.ChooseFor(bot, board.RegionId, board.Realm, fight, enemies);
        Vector3 point = choice.Point;
        var order = new BotGroupRetreat.Order
        {
            Region = board.RegionId,
            Point = point,
            Until = now + RvrEngagement.MaxRetreatMilliseconds,
            Reason = $"{OrderReasonPrefix}{reason} odds={sizeUp.Odds:0.00}",
            Route = choice.Route,
            Repath = true,
        };
        lock (runtime.Lock)
        {
            runtime.OrderId = order.Id;
            runtime.OrderPublishedAt = now;
            runtime.OrderUntil = order.Until;
        }
        BotGroupRetreat.Publish(group, order);
        RvrFightBoards.UpdateState(group, state => state.WithRally(point, board.RegionId)
            .WithEngagement(f => f with { LastRetreatAt = now }));

        int holdouts = 0, runners = 0, slowest = 0;
        foreach (RvrCombatant member in board.Members)
        {
            if (member == null || member.IsPet || member.Living == null)
                continue;
            (int delay, bool holdsOut) = RvrEngagement.RetreatReaction(plan.SkillTier, MemberKey(member.Living), order.Id);
            if (holdsOut)
                holdouts++;
            else
            {
                runners++;
                slowest = Math.Max(slowest, delay);
            }
        }
        bool relayedHere = reason.StartsWith("relayed", StringComparison.Ordinal);
        int relayed = Relay(bot, group, runtime, board, plan, RvrStance.Retreat, now, out string relay);
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_RETREAT group={GroupName(bot)} realm={GlobalConstants.RealmToName(board.Realm)} region={board.RegionId} " +
                     $"reason=\"{reason}\" odds={sizeUp.Odds:0.00} read={sizeUp.PerceivedOdds:0.00} friendly=\"{sizeUp.Friendly}\" " +
                     $"enemy=\"{sizeUp.Enemy}\" skill={plan.SkillTier} runners={runners} holdouts={holdouts} slowestMs={slowest} " +
                     $"to={board.RegionId}:{(int)point.X},{(int)point.Y} toKind={choice.KindName} toName=\"{choice.Name}\" " +
                     $"routePoints={choice.Route.Length} routesTried={choice.RoutesTried} relayedTo={relayed} relay={relay} relayed={relayedHere}" +
                     (relayFrom != null ? $" from={relayFrom}" : string.Empty) + $" fight={RvrFights.IdOf(bot)}");
        RvrDecide.Event(bot, "plan", "flee", $"{board.RegionId}:{(int)point.X},{(int)point.Y}",
            relayedHere ? "flee.stanceRelayed" : "flee.stance", reason);
    }

    private static void BeginRegroup(GameBot bot, Runtime runtime, string groupName, RvrFightBoard board, RvrFightPlan plan,
        string reason, string relayFrom, long now)
    {
        lock (runtime.Lock)
        {
            runtime.RegroupStartedAt = now;
            runtime.RegroupReason = reason;
        }
        int relayed = Relay(bot, bot.Group, runtime, board, plan, RvrStance.Regroup, now, out string relay);
        Vector3 rally = plan.RallyPoint ?? board.FriendlyMainBody;   // #766: what the regroup turn walks to
        RvrEngagementFacts facts = board.State.Engagement ?? RvrEngagementFacts.Empty;
        double fromFight = Vector2.Distance(new Vector2(rally.X, rally.Y), new Vector2(facts.LastFightPoint.X, facts.LastFightPoint.Y));
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_REGROUP phase=start group={groupName} realm={GlobalConstants.RealmToName(board.Realm)} region={board.RegionId} " +
                     $"reason=\"{reason}\" skill={plan.SkillTier} members={board.Friendly.Count} health={board.Friendly.HealthPercent} " +
                     $"power={board.Friendly.PowerPercent} rally={board.RegionId}:{(int)rally.X},{(int)rally.Y} " +
                     $"fromFight={(facts.LastContactAt > long.MinValue / 2 ? ((int)fromFight).ToString() : "-")} relayedTo={relayed} relay={relay} " +
                     $"minSeconds={RvrEngagement.MinRegroupMilliseconds(plan.SkillTier) / 1000}" +
                     (relayFrom != null ? $" from={relayFrom}" : string.Empty));
    }

    private static void EndRegroup(Group group, Runtime runtime, string groupName, RvrFightBoard board, RvrFightPlan plan,
        string reason, long now)
    {
        long started;
        string why;
        lock (runtime.Lock)
        {
            started = runtime.RegroupStartedAt;
            why = runtime.RegroupReason;
            runtime.RegroupStartedAt = 0;
        }
        if (plan.Stance != RvrStance.Retreat)   // a new retreat sets its own
            RvrFightBoards.UpdateState(group, state => state.RallyPoint == null ? state : state.WithRally(null, 0));
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_REGROUP phase=end group={groupName} region={board.RegionId} next={plan.Stance} reason=\"{reason}\" " +
                     $"started=\"{why}\" seconds={(started > 0 ? (now - started) / 1000 : -1)} members={board.Friendly.Count} " +
                     $"health={board.Friendly.HealthPercent} power={board.Friendly.PowerPercent}");
    }

    /// <summary>
    /// Passes a retreat or regroup to the other groups of the bot's warband: only when the plan started it for a real
    /// reason, at most once per relay window, and only to groups whose main body is in this board's region within
    /// <see cref="RvrEngagement.RelayRadius"/> (half of them, 4 s later). Returns how many; <paramref name="outcome"/> is
    /// the log word: "none" (no real reason), "window" (relayed lately), "sent".
    /// </summary>
    private static int Relay(GameBot bot, Group own, Runtime runtime, RvrFightBoard board, RvrFightPlan plan, RvrStance stance,
        long now, out string outcome)
    {
        lock (runtime.Lock)
        {
            if (!plan.StanceRelays)
            {
                outcome = "none";
                return 0;
            }
            if (!RvrEngagement.MayRelay(true, runtime.LastRelayAt, now))
            {
                outcome = "window";
                return 0;
            }
            runtime.LastRelayAt = now;
        }
        outcome = "sent";
        GameLiving[] members = RealmWarbandSupport.Get(bot)?.Members;
        if (members == null || members.Length == 0)
            return 0;
        var groups = new HashSet<Group>();
        foreach (GameLiving member in members)
            if (member?.Group is { } other && other != own)
                groups.Add(other);
        var from = new Vector2(board.FriendlyCentroid.X, board.FriendlyCentroid.Y);
        string sender = GroupName(bot);
        int told = 0;
        foreach (Group other in groups)
        {
            if (!RvrEngagement.RelayReaches(board.RegionId, from, BodyOf(other)))
                continue;
            if (RvrEngagement.RelayTo(stance, now, BotRandom.NextDouble(), sender) is not { } relay)
                continue;
            RvrFightBoards.UpdateState(other, state => state.WithEngagement(f => f with { Relay = relay }));
            told++;
        }
        return told;
    }

    /// <summary>A group's main body (RvrEngagement.MainBody) from its living members.</summary>
    private static RvrGroupBody BodyOf(Group group)
    {
        GameLiving leader = group.LivingLeader;
        var spots = new List<RvrMemberSpot>(8);
        foreach (GameLiving member in group.GetMembersInTheGroup())
            if (member?.IsAlive == true)
                spots.Add(new RvrMemberSpot(member.CurrentRegionID, member.X, member.Y, member == leader));
        return RvrEngagement.MainBody(spots);
    }

    // ---- logs ----------------------------------------------------------------------------------------------------------

    private static void LogStance(Runtime runtime, string groupName, RvrFightBoard board, RvrStance previous, RvrFightPlan plan,
        string reason, long now)
    {
        int suppressed;
        lock (runtime.Lock)
        {
            if (now - runtime.LastStanceLogAt < StanceLogGapMilliseconds)
            {
                runtime.SuppressedStanceLogs++;
                return;
            }
            runtime.LastStanceLogAt = now;
            suppressed = runtime.SuppressedStanceLogs;
            runtime.SuppressedStanceLogs = 0;
        }
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_STANCE group={groupName} realm={GlobalConstants.RealmToName(board.Realm)} region={board.RegionId} " +
                     $"from={previous} to={plan.Stance} reason=\"{reason}\" skill={plan.SkillTier} members={board.Friendly.Count} " +
                     $"enemies={board.Enemy.Count} contact={board.InContact} wipes={board.State.WipesWithin(now)} unlogged={suppressed} " +
                     $"fight={RvrFights.IdOfGroup(groupName)}");
    }

    private static void LogSizeUp(Runtime runtime, string groupName, RvrFightBoard board, in RvrSizeUp s, RvrFightPlan plan,
        string reason, long now)
    {
        lock (runtime.Lock)
        {
            if (now - runtime.LastSizeUpLogAt < SizeUpLogGapMilliseconds)
                return;
            runtime.LastSizeUpLogAt = now;
        }
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_SIZE_UP group={groupName} realm={GlobalConstants.RealmToName(board.Realm)} region={board.RegionId} " +
                     $"friendly=\"{s.Friendly}\" enemy=\"{s.Enemy}\" friendlyPower={s.FriendlyPower:0.00} enemyPower={s.EnemyPower:0.00} " +
                     $"odds={s.Odds:0.00} read={s.PerceivedOdds:0.00} thirdParty={s.ThirdParty} bigger={s.EnemyBigger} " +
                     $"kiteMelee={s.KiteMelee} contact={s.InContact} decision={plan.Stance} reason=\"{reason}\" skill={plan.SkillTier} " +
                     $"wipes={board.State.WipesWithin(now)} partners={s.Partners}");
    }

    /// <summary>
    /// The reason a stance change is logged with: the planner's own, else the one <see cref="RvrEngagement.Decide(RvrStance, long, in RvrSizeUp, RvrEngagementFacts, RvrGroupState, RvrEngagementOptions, RvrSkillTier, long, RvrStancePush)"/>
    /// gives again on the board's facts and counter plan. Extracted so a test can reach it (#1234); behaviour as before. Pure.
    /// </summary>
    public static string StanceReasonOf(RvrStance previous, long previousSince, RvrFightPlan plan, RvrFightBoard board, in RvrSizeUp sizeUp,
        RvrEngagementOptions options) =>
        !string.IsNullOrEmpty(plan.StanceReason) ? plan.StanceReason : RvrEngagement.Decide(previous,
            previousSince == long.MinValue ? plan.StanceSince : previousSince,
            sizeUp, board.State.Engagement, board.State, options, plan.SkillTier, board.BuiltAt, RvrEngagement.PushOf(board)).Reason;

    /// <summary>The RVR_WATCH row of a board and its plan: the arguments <see cref="LogWatch"/> gathers, extracted so a test can read them (#1234). Pure.</summary>
    public static string WatchRowOf(string groupName, RvrFightBoard board, in RvrSizeUp s, RvrFightPlan plan) =>
        WatchRow(groupName, GlobalConstants.RealmToName(board.Realm), board.RegionId, s, board.State.Engagement ?? RvrEngagementFacts.Empty,
            plan.SkillTier, plan.StanceSince, RvrEngagement.PushOf(board));

    private static void LogWatch(Runtime runtime, string groupName, RvrFightBoard board, in RvrSizeUp s, RvrFightPlan plan, long now)
    {
        lock (runtime.Lock)
        {
            if (now - runtime.LastWatchLogAt < SizeUpLogGapMilliseconds)
                return;
            runtime.LastWatchLogAt = now;
        }
        if (Log.IsInfoEnabled)
            Log.Info(WatchRowOf(groupName, board, s, plan));
    }

    /// <summary>
    /// The RVR_WATCH row. #1234: <c>watchMs=</c> is the watch the group applies (scaled by its counter plan's percent while it
    /// pushes), <c>watchPct=</c> the percent applied (100 = as today) and <c>oddsShift=</c> the shift added to the engage
    /// threshold (0.00 = as today), so a PC log shows whether a group watched and engaged as a push. No names. Pure.
    /// </summary>
    public static string WatchRow(string groupName, string realm, int region, in RvrSizeUp s, RvrEngagementFacts f, RvrSkillTier skill,
        long since, RvrStancePush push)
    {
        f ??= RvrEngagementFacts.Empty;
        int pct = push.WatchPercent < 1 ? RvrBuildCounter.FullPercent : push.WatchPercent;
        return $"RVR_WATCH group={groupName} realm={realm} region={region} " +
               $"enemies={s.Enemy.Count} thirdParty={s.ThirdParty} distance={(double.IsInfinity(s.EnemyDistance) ? -1 : (int)s.EnemyDistance)} " +
               $"watchMs={RvrEngagement.WatchMilliseconds(f, skill, since, push)} " +
               $"patience={f.Patience} skill={skill} odds={s.Odds:0.00} watchPct={pct} oddsShift={push.OddsShift:0.00}";
    }

    /// <summary>The group's name in the logs: its leader's database id (as RVR_FIGHT_BOARD).</summary>
    public static string GroupName(GameBot bot)
    {
        GameLiving leader = bot?.Group?.LivingLeader ?? bot;
        return (leader is GameBot leaderBot ? leaderBot.DatabaseID : leader?.ObjectID ?? 0).ToString();
    }

    /// <summary>A member's key for its rolls.</summary>
    public static long MemberKey(GameLiving living) => living is GameBot bot && bot.DatabaseID > 0 ? bot.DatabaseID : living?.ObjectID ?? 0;
}
