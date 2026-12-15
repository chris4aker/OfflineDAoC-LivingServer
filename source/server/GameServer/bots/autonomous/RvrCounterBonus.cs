using System;

namespace DOL.GS;

/// <summary>
/// #1203 (part of #1073): what a group's orders read of the counter table: the plan, the group's sightings the plan's
/// seen-bomber and striking-stealther bonuses key on, and when the group last confirmed it. Immutable, published in
/// <see cref="RvrGroupState.Counter"/> (so the orders read it from the board without a lock).
/// </summary>
public sealed record RvrCounterRead(RvrCounterPlan Plan, RvrBuildSeen Seen, long At)
{
    /// <summary>No plan: every order is what it is without the counter table.</summary>
    public static RvrCounterRead None { get; } = new(RvrBuildCounter.None, RvrBuildSeen.None, 0);

    /// <summary>Whether this changes nothing (no plan, or <see cref="RvrBuildCounter.None"/> itself).</summary>
    public bool IsNone => Plan == null || ReferenceEquals(Plan, RvrBuildCounter.None);
}

/// <summary>#1203: the pair of builds a group's plan was made from (its own, the enemy's) and what held the stealth overlay on (#1230).</summary>
public readonly record struct RvrCounterKey(RvrGroupBuild Ours, RvrGroupBuild Theirs, RvrOverlayTrigger Trigger)
{
    /// <summary>Whether the stealth overlay was on.</summary>
    public bool Overlay => Trigger != RvrOverlayTrigger.None;
}

/// <summary>
/// #1203: the plan a group last worked out, the pair of builds it came from (so the plan is made again only when they
/// change) and what RVR_COUNTER_PLAN last wrote: the same bookkeeping as <see cref="RvrBuildLedger"/>.
/// </summary>
public readonly record struct RvrCounterLedger(RvrCounterKey Key, RvrCounterPlan Plan, string LoggedSource, long LoggedAt, int Unlogged)
{
    public static RvrCounterLedger Empty { get; } = new(default, RvrBuildCounter.None, RvrBuildCounter.None.Source, long.MinValue / 2, 0);
}

/// <summary>#1203: the ledger after one read, whether RVR_COUNTER_PLAN is written, the source written before and the changes skipped since.</summary>
public readonly record struct RvrCounterStep(RvrCounterLedger Next, bool Log, string Was, int Unlogged);

/// <summary>
/// #1203 (part of #1073): the counter table's kill, hold and interrupt bonuses, as pure functions of the plan, the enemy
/// and the group's sightings, and the rule that gives an order its plan. With <see cref="RvrBuildCounter.None"/> every
/// function gives 0. A pet gets 0. Every number is in the plan (<see cref="RvrBuildCounter"/>), approved by the owner on
/// 2026-12-10 (#1073).
/// Allocation-free: the orders call these for every enemy on every call.
/// </summary>
public static class RvrCounterBonus
{
    /// <summary>The kit tags whose kill bonuses add up. The bomber's is counted once, with the seen bomber's (<see cref="Kill"/>), so it is not here.</summary>
    private static readonly RvrKitTag[] SummedTags =
    [
        RvrKitTag.Nuker, RvrKitTag.Archer, RvrKitTag.MainHealer, RvrKitTag.Singer, RvrKitTag.ShieldTank, RvrKitTag.Melee,
        RvrKitTag.Stealther, RvrKitTag.PetClass, RvrKitTag.Support,
    ];

    private static bool Counts(RvrCounterPlan plan, RvrCombatant enemy) =>
        plan != null && !ReferenceEquals(plan, RvrBuildCounter.None) && enemy != null && !enemy.IsPet;

    /// <summary>
    /// Kill-order points: the sum of the plan's kill bonuses over the enemy's kit tags (<see cref="RvrClassKit.Of(RvrCombatant)"/>),
    /// except that the bomber's is given once whether the head carries the Bomber tag, was seen casting a point-blank spell
    /// (<see cref="RvrBuildSeen.PbaoeCasters"/>) or both; plus the striking stealther's when it was seen striking
    /// (<see cref="RvrBuildSeen.AssassinStrikes"/>: an Infiltrator, Shadowblade or Nightshade; an archer's shot is not one, owner, 2026-12-15, #1234). Pure.
    /// </summary>
    public static int Kill(RvrCounterPlan plan, RvrCombatant enemy, RvrBuildSeen seen)
    {
        if (!Counts(plan, enemy))
            return 0;
        seen ??= RvrBuildSeen.None;
        RvrKitTag tags = RvrClassKit.Of(enemy);
        int total = 0;
        if (!plan.KillOrderBonus.IsEmpty)
        {
            foreach (RvrKitTag tag in SummedTags)
                if ((tags & tag) != 0 && plan.KillOrderBonus.TryGetValue(tag, out int points))
                    total += points;
            int bomber = 0;
            if ((tags & RvrKitTag.Bomber) != 0 && plan.KillOrderBonus.TryGetValue(RvrKitTag.Bomber, out int tagged))
                bomber = tagged;
            if (plan.SeenBomberKillBonus != 0 && seen.PbaoeCasters.Contains(enemy.Key))
                bomber = Math.Max(bomber, plan.SeenBomberKillBonus);
            total += bomber;
        }
        else if (plan.SeenBomberKillBonus != 0 && seen.PbaoeCasters.Contains(enemy.Key))
            total += plan.SeenBomberKillBonus;
        if (plan.StrikingStealtherKillBonus != 0 && seen.AssassinStrikes.Contains(enemy.Key))
            total += plan.StrikingStealtherKillBonus;
        return total;
    }

    /// <summary>
    /// Hold-order points for a mez or a stun (never a root: <see cref="RvrTargetPriority.RootScore"/> does not read a plan;
    /// owner, 2026-12-10, #1073): the seen bomber's and the striking assassin's (<see cref="RvrBuildSeen.AssassinStrikes"/>, #1234). Pure.
    /// </summary>
    public static int Hold(RvrCounterPlan plan, RvrCombatant enemy, RvrBuildSeen seen)
    {
        if (!Counts(plan, enemy))
            return 0;
        seen ??= RvrBuildSeen.None;
        int total = 0;
        if (plan.SeenBomberHoldBonus != 0 && seen.PbaoeCasters.Contains(enemy.Key))
            total += plan.SeenBomberHoldBonus;
        if (plan.StrikingStealtherHoldBonus != 0 && seen.AssassinStrikes.Contains(enemy.Key))
            total += plan.StrikingStealtherHoldBonus;
        return total;
    }

    /// <summary>Interrupt-order points: the seen bomber's. Pure.</summary>
    public static int Interrupt(RvrCounterPlan plan, RvrCombatant enemy, RvrBuildSeen seen)
    {
        if (!Counts(plan, enemy) || plan.SeenBomberInterruptBonus == 0)
            return 0;
        return (seen ?? RvrBuildSeen.None).PbaoeCasters.Contains(enemy.Key) ? plan.SeenBomberInterruptBonus : 0;
    }

    /// <summary>
    /// Whether a group of this fight profile has a counter plan at all: an autonomous gamebot group's. Not
    /// <see cref="RvrTacticsProfile.Off"/> (companions, helpers, hired companions, raids) and not
    /// <see cref="RvrTacticsProfile.PlayerGroup"/>. The one rule, for what is published and for what is read. Pure.
    /// </summary>
    public static bool Applies(RvrTacticsProfile profile) => profile is not (RvrTacticsProfile.Off or RvrTacticsProfile.PlayerGroup);

    /// <summary>
    /// What a board's orders read: the group's stored counter (<see cref="RvrGroupState.Counter"/>), or none when the board's
    /// profile is not an autonomous gamebot group's (<see cref="RvrTacticsProfile.Off"/>: companions, helpers, hired
    /// companions, raids; <see cref="RvrTacticsProfile.PlayerGroup"/>), or the group has not confirmed it within the
    /// sightings window (<see cref="RvrEnemyBuild.SeenMilliseconds"/>: a group that left a fight must not carry its plan into
    /// the next). Pure.
    /// </summary>
    public static RvrCounterRead Of(RvrFightBoard board)
    {
        if (board == null || !Applies(board.Profile))
            return RvrCounterRead.None;
        RvrCounterRead counter = board.State?.Counter;
        if (counter == null || counter.IsNone || board.BuiltAt - counter.At > RvrEnemyBuild.SeenMilliseconds)
            return RvrCounterRead.None;
        return counter;
    }

    /// <summary>
    /// The plan after one read of the enemy's build (<paramref name="read"/>) with our own build (<paramref name="ours"/>)
    /// at <paramref name="now"/>: worked out only when the pair of builds or the overlay changed, else the ledger's. The
    /// row is written (<see cref="RvrCounterStep.Log"/>) when the plan's <see cref="RvrCounterPlan.Source"/> differs from the
    /// one last written, at most once per <see cref="RvrEnemyBuild.LogGapMilliseconds"/> (a change inside the gap is
    /// counted and written when the gap is over, if the plan still differs), as <see cref="RvrEnemyBuild.Track"/> does. Pure.
    /// </summary>
    public static RvrCounterStep Track(RvrCounterLedger ledger, in RvrBuildRead read, RvrGroupBuild ours, long now)
    {
        var key = new RvrCounterKey(ours, read.Build, RvrBuildCounter.OverlayTrigger(read));
        RvrCounterPlan plan = key == ledger.Key && ledger.Plan != null ? ledger.Plan : RvrBuildCounter.For(ours, read.Build, key.Overlay);
        return Step(ledger, key, plan, now, force: false);
    }

    /// <summary>
    /// The ledger after the group's plan is dropped at <paramref name="now"/> (the group is not in the counter's scope any
    /// more, or its fight is over). A plan that was written is closed with a row whatever the gap says, so the log never
    /// ends a plan without its end. Pure.
    /// </summary>
    public static RvrCounterStep Clear(RvrCounterLedger ledger, long now) =>
        Step(ledger, ledger.Key with { Theirs = RvrGroupBuild.Unknown, Trigger = RvrOverlayTrigger.None }, RvrBuildCounter.None, now, force: true);

    private static RvrCounterStep Step(RvrCounterLedger ledger, RvrCounterKey key, RvrCounterPlan plan, long now, bool force)
    {
        if (string.Equals(plan.Source, ledger.LoggedSource, StringComparison.Ordinal))
            return new RvrCounterStep(ledger with { Key = key, Plan = plan }, false, ledger.LoggedSource, 0);
        if (!force && now - ledger.LoggedAt < RvrEnemyBuild.LogGapMilliseconds)
            return new RvrCounterStep(ledger with { Key = key, Plan = plan, Unlogged = ledger.Unlogged + 1 }, false, ledger.LoggedSource, 0);
        return new RvrCounterStep(new RvrCounterLedger(key, plan, plan.Source, now, 0), true, ledger.LoggedSource, ledger.Unlogged);
    }

    /// <summary>The RVR_COUNTER_PLAN row: the group (its leader's id, as RVR_ENEMY_BUILD), our build, theirs, the plan's source and its callout key ("-" for none), the changes not written since the last row and, last, which trigger holds the stealth overlay (#1230: <c>overlay=none|group|remembered|strike</c>, lower case). No names. Pure.</summary>
    public static string Describe(string group, in RvrCounterKey key, RvrCounterPlan plan, int unlogged) =>
        $"RVR_COUNTER_PLAN group={group} ours={key.Ours} theirs={key.Theirs} source=\"{plan.Source}\" " +
        $"callout={(string.IsNullOrEmpty(plan.Callout) ? "-" : plan.Callout)} unlogged={unlogged} " +
        $"overlay={OverlayName(key.Trigger)}";

    private static string OverlayName(RvrOverlayTrigger trigger) => trigger switch
    {
        RvrOverlayTrigger.Group => "group",
        RvrOverlayTrigger.Remembered => "remembered",
        RvrOverlayTrigger.Strike => "strike",
        _ => "none",
    };
}
