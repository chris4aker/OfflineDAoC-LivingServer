using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace DOL.GS;

/// <summary>
/// #603: mez/stun chain coordination. When a mezzer (Sorcerer, Healer, Bard) is in a group with a stunner,
/// they coordinate: the mezzer mezzes first, then the stunner stuns the mezzed target for the follow-up.
/// This prevents the stun from landing before the mez (wasting both), and ensures the target is locked
/// down through the mez immunity into a stun.
///
/// The chain is: mez lands -> target is mezzed -> stunner waits for the mez to nearly expire -> stun lands
/// -> target wakes from mez into stun. The coordination is tracked per enemy in the fight plan.
///
/// Pure rules. The planner calls <see cref="PlanChains"/> after the CC plan assigns jobs.
/// </summary>
public static class RvrMezStunChain
{
    /// <summary>
    /// How long before the mez expires the stunner should start casting its stun (ms).
    /// A stun takes about 2.5s to cast; the chain fires at 3s before mez end to account for latency.
    /// </summary>
    public const long StunLeadTimeMs = 3_000;

    /// <summary>
    /// Minimum mez duration remaining to start a chain (ms). If the mez has less than this left,
    /// the stun is better used fresh rather than trying to chain.
    /// </summary>
    public const long MinMezRemainingMs = 4_000;

    /// <summary>A planned chain: a mezzer's target that a stunner should follow up on.</summary>
    public readonly record struct Chain(
        /// <summary>The mezzer (the CC plan's controller for this target).</summary>
        GameLiving Mezzer,
        /// <summary>The stunner who follows up.</summary>
        GameLiving Stunner,
        /// <summary>The target both act on.</summary>
        GameLiving Target,
        /// <summary>When the chain was planned (GameLoop time).</summary>
        long PlannedAt);

    /// <summary>
    /// After the CC plan assigns jobs, find mezzers whose target has a free stunner in the group
    /// and pair them. A stunner already assigned to its own CC job is not free. Pure.
    /// </summary>
    public static ImmutableArray<Chain> PlanChains(
        ImmutableArray<RvrAssignment> ccJobs,
        RvrFieldFacts facts,
        IReadOnlyList<RvrCombatant> members,
        long now)
    {
        if (ccJobs.IsDefaultOrEmpty || facts == null || members == null || members.Count < 2)
            return ImmutableArray<Chain>.Empty;

        // Find mezzers with active mez jobs.
        var mezzers = new List<(RvrAssignment Job, RvrCombatant Member)>();
        var busyMembers = new HashSet<GameLiving>(ReferenceEqualityComparer.Instance);
        foreach (RvrAssignment job in ccJobs)
        {
            busyMembers.Add(job.Member);
            if (job.Kind == RvrControlKind.Mez)
            {
                RvrCombatant member = members.FirstOrDefault(m => ReferenceEquals(m?.Living, job.Member));
                if (member != null)
                    mezzers.Add((job, member));
            }
        }

        if (mezzers.Count == 0)
            return ImmutableArray<Chain>.Empty;

        // Find free stunners (not already assigned a CC job).
        var freeStunners = new List<RvrCombatant>();
        foreach (RvrCombatant m in members)
        {
            if (m?.Living == null || busyMembers.Contains(m.Living))
                continue;
            RvrMemberFacts mf = facts.Member(m);
            if (mf.CanStun)
                freeStunners.Add(m);
        }

        if (freeStunners.Count == 0)
            return ImmutableArray<Chain>.Empty;

        // Pair each mezzer with the nearest free stunner, one stunner per mezzer.
        var chains = ImmutableArray.CreateBuilder<Chain>();
        var usedStunners = new HashSet<GameLiving>(ReferenceEqualityComparer.Instance);
        foreach ((RvrAssignment job, RvrCombatant mezzer) in mezzers)
        {
            RvrCombatant bestStunner = null;
            long bestDist = long.MaxValue;
            foreach (RvrCombatant stunner in freeStunners)
            {
                if (usedStunners.Contains(stunner.Living))
                    continue;
                long dx = mezzer.X - stunner.X, dy = mezzer.Y - stunner.Y;
                long dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestStunner = stunner;
                    bestDist = dist;
                }
            }
            if (bestStunner != null)
            {
                chains.Add(new Chain(job.Member, bestStunner.Living, job.Subject, now));
                usedStunners.Add(bestStunner.Living);
            }
        }

        return chains.ToImmutable();
    }

    /// <summary>
    /// Whether the stunner should fire its stun now on a mezzed target. The target must be mezzed
    /// and the mez must have less than <see cref="MinMezRemainingMs"/> left, or the target must have
    /// just come out of mez (the immunity window is about to start). Pure.
    /// </summary>
    public static bool ShouldStunNow(long mezEndTime, long now)
    {
        if (mezEndTime <= 0)
            return false;
        long remaining = mezEndTime - now;
        // Fire when the mez is about to end (within StunLeadTimeMs) or just ended.
        return remaining <= StunLeadTimeMs && remaining > -2_000;
    }

    /// <summary>
    /// Whether a chain is still valid: the mezzer and stunner are alive and in the group, the target exists.
    /// Not pure (checks Living references).
    /// </summary>
    public static bool IsValid(in Chain chain) =>
        chain.Mezzer is GameLiving { IsAlive: true } &&
        chain.Stunner is GameLiving { IsAlive: true } &&
        chain.Target is GameLiving { IsAlive: true };

    // System.Linq-free FirstOrDefault for IReadOnlyList.
    private static RvrCombatant FirstOrDefault(this IReadOnlyList<RvrCombatant> list, Func<RvrCombatant, bool> pred)
    {
        for (int i = 0; i < list.Count; i++)
            if (pred(list[i]))
                return list[i];
        return null;
    }
}
