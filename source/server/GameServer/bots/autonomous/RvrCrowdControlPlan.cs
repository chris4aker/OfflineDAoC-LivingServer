using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;

namespace DOL.GS;

/// <summary>What a crowd controller puts on its subject.</summary>
public enum RvrControlKind : byte
{
    None,
    Mez,
    Stun,
    Root,
}

/// <summary>
/// The group's crowd-control plan (work package 2, docs/RVR-FIELD-1.2.md "Mind" and "Hands"; ERA-RESEARCH.md section 3).
/// The group's mezzers, stunners and rooters each get one enemy that is not the kill target: the kill target is never
/// mezzed; the mezzer opens on the charge (its job exists from first contact, and it casts as soon as it is in range);
/// a resisted mez is cast again (the job stands while the subject is free and not immune); the 1.65 RvR immunity is
/// the server's own (an immunity effect after a mez, stun or root ends; for bots the NPC diminishing immunity): a
/// subject the server would refuse is not assigned for that kind. Pure, apart from the immunity readers at the end,
/// which ask the same effects as the server's spell handlers.
///
/// Human errors (our design values): a crowd-controlled crowd controller keeps its job, uncovered, for 2-4 s by tier
/// before another may take its subject; and a bot's area damage sometimes breaks a mez
/// (<see cref="AreaDamageBreaksMez"/>): "average ones use AEO to break mezz" (FH Jan 2003, satire).
/// </summary>
public static class RvrCrowdControlPlan
{
    private const ulong ReplaceSalt = 0x5245504c;
    private const ulong BreakSalt = 0x42524b4d;

    /// <summary>
    /// How long a mezzed or stunned crowd controller keeps its job before another member may take its subject:
    /// Veteran 2-2.8 s, Average 2.5-3.5 s, Casual 3.2-4 s ("a mezzed mezzer is not covered for 2-4 s").
    /// </summary>
    public static (long Min, long Max) ReplaceDelayRange(RvrSkillTier tier) => tier switch
    {
        RvrSkillTier.Veteran => (2_000, 2_800),
        RvrSkillTier.Casual => (3_200, 4_000),
        _ => (2_500, 3_500),
    };

    public static long ReplaceDelay(RvrSkillTier tier, long memberKey, long controlledSince)
    {
        (long min, long max) = ReplaceDelayRange(tier);
        return min + (long)Math.Round(RvrAssist.Roll((ulong)memberKey, controlledSince, 3, ReplaceSalt) * (max - min));
    }

    /// <summary>The chance that a bot's area damage spell ignores a mez it would break: Casual 25%, Average 12%, Veteran 4%.</summary>
    public static double AreaBreakShare(RvrSkillTier tier) => tier switch
    {
        RvrSkillTier.Casual => 0.25,
        RvrSkillTier.Veteran => 0.04,
        _ => 0.12,
    };

    /// <summary>
    /// Pure: whether bot <paramref name="casterKey"/> lets its area damage reach the mezzed <paramref name="subjectKey"/>
    /// in the 10-second window of <paramref name="now"/> (one roll per caster, subject and window, so a bot does not
    /// flip its mind every think).
    /// </summary>
    public static bool AreaDamageBreaksMez(RvrSkillTier tier, long casterKey, long subjectKey, long now) =>
        RvrAssist.Roll((ulong)casterKey, subjectKey, now / 10_000, BreakSalt) < AreaBreakShare(tier);

    /// <summary>Pure: an area mez centred on <paramref name="centre"/> with <paramref name="radius"/> leaves the kill target out.</summary>
    public static bool AreaSpareKillTarget(Vector3 centre, int radius, Vector3? killTarget) =>
        killTarget is not { } kill || Vector3.DistanceSquared(new Vector3(centre.X, centre.Y, 0), new Vector3(kill.X, kill.Y, 0)) >
        (float)(radius + 50) * (radius + 50);

    /// <summary>#861: the shortest gap between two RVR_CC_ASSIGN recast rows of one bot.</summary>
    public const long RecastLogMilliseconds = 3_000;

    /// <summary>
    /// Pure (#861): whether a RVR_CC_ASSIGN row with <paramref name="action"/> is written. Assign, open and opener rows are
    /// one per job or per fight and always written; recast rows at most once per <see cref="RecastLogMilliseconds"/>,
    /// on their own clock (before, the assign row set the shared clock and hid the first cast that followed it).
    /// </summary>
    public static bool LogsCrowdControlRow(string action, long now, long lastRecastLogAt) =>
        action != "recast" || now - lastRecastLogAt >= RecastLogMilliseconds;

    /// <summary>
    /// Pure (#603 step 2): the RVR_CC_ASSIGN action of a new job: "chain" when it follows a hold that ended (mez, then
    /// stun, then root), "requeue" when a mezzer takes a chained root back, else "assign".
    /// </summary>
    public static string AssignAction(RvrControlKind chainFrom) => chainFrom switch
    {
        RvrControlKind.None => "assign",
        RvrControlKind.Root => "requeue",
        _ => "chain",
    };

    /// <summary>Pure (#603 step 2): a stun spell's order key, higher first: on a pile an area stun before a single one; otherwise none.</summary>
    public static int StunOrder(bool pile, int radius) => pile && radius > 0 ? 1 : 0;

    /// <summary>Pure (#861): the actions that are a crowd-control cast and stamp the fight's firstCcS (not an assignment).</summary>
    public static bool StampsFirstCrowdControl(string action) => action is "open" or "recast" or "opener";

    /// <summary>The kinds a member can apply to an enemy with these facts, best first: mez, stun, root. Pure.</summary>
    public static RvrControlKind BestKind(in RvrMemberFacts member, in RvrEnemyFacts enemy)
    {
        if (member.CanMez && !enemy.MezImmune)
            return RvrControlKind.Mez;
        if (member.CanStun && !enemy.StunImmune)
            return RvrControlKind.Stun;
        if (member.CanRoot && !enemy.RootImmune)
            return RvrControlKind.Root;
        return RvrControlKind.None;
    }

    /// <summary>
    /// #861: how much farther than its spell's range a subject may stand and still count as in reach (the board is up
    /// to a second old, and the bot closes a little while it thinks).
    /// </summary>
    public const int ReachSlack = 100;

    /// <summary>
    /// Pure (#861): <paramref name="subject"/> stands within <paramref name="member"/>'s crowd-control reach
    /// (<see cref="RvrMemberFacts.ControlRange"/> plus <see cref="ReachSlack"/>, on the ground plane). An unknown reach
    /// (0) reaches everyone.
    /// </summary>
    public static bool InReach(RvrCombatant member, in RvrMemberFacts facts, RvrCombatant subject)
    {
        if (facts.ControlRange <= 0 || member == null || subject == null)
            return true;
        long dx = member.X - subject.X, dy = member.Y - subject.Y, reach = facts.ControlRange + ReachSlack;
        return dx * dx + dy * dy <= reach * reach;
    }

    private static bool HeldBy(RvrCombatant enemy) => (enemy.Control & (RvrControlState.Mezzed | RvrControlState.Stunned)) != 0;

    /// <summary>
    /// Pure (#603 step 2): the server refuses <paramref name="kind"/> on a subject with these facts now (its immunity
    /// after that kind ended; per kind, as the server keeps it).
    /// </summary>
    public static bool ImmuneTo(in RvrEnemyFacts enemy, RvrControlKind kind) => kind switch
    {
        RvrControlKind.Mez => enemy.MezImmune,
        RvrControlKind.Stun => enemy.StunImmune,
        RvrControlKind.Root => enemy.RootImmune,
        _ => false,
    };

    /// <summary>
    /// Pure (#603 step 2): a job's hold has ended and the chain moves on. The job held its subject with a mez or a stun,
    /// the subject is free again, and the server now refuses that kind on it (its immunity). A free subject that is not
    /// immune was resisted, or the monster rule still allows a shorter one: that is a recast, not a chain.
    /// </summary>
    public static bool HoldEnded(RvrControlKind jobKind, bool held, in RvrEnemyFacts enemy) =>
        !held && jobKind is RvrControlKind.Mez or RvrControlKind.Stun && ImmuneTo(enemy, jobKind);

    /// <summary>
    /// Pure (#603 step 2): a chained root job goes back to a mezzer once the subject's mez immunity has run out ("an enemy
    /// is mezzed again once its immunity has run out"): the mez holds it fully, the root only stops its feet.
    /// </summary>
    public static bool RequeuesForMez(in RvrAssignment job, bool held, in RvrEnemyFacts enemy) =>
        !held && job.ChainFrom != RvrControlKind.None && job.Kind == RvrControlKind.Root && !enemy.MezImmune;

    /// <summary>
    /// Pure (#603 step 2): the hold a free subject with no job has come out of, read from the server's immunity: mez
    /// immune but not stun immune, a mez (the stun is next); mez and stun immune, a stun (the root is next); not mez
    /// immune, none (a mezzer takes it as usual).
    /// </summary>
    public static RvrControlKind LooseAfter(in RvrEnemyFacts enemy) =>
        !enemy.MezImmune ? RvrControlKind.None : enemy.StunImmune ? RvrControlKind.Stun : RvrControlKind.Mez;

    /// <summary>#603 step 2: a broken area mez counts as a pile for an area stun when this many chain subjects stand in its radius.</summary>
    public const int PileMinimum = 2;

    /// <summary>Pure (#603 step 2): how many of <paramref name="others"/> stand within <paramref name="radius"/> of <paramref name="centre"/> (ground plane, the centre included when listed).</summary>
    public static int InRadius(RvrCombatant centre, IReadOnlyList<RvrCombatant> others, int radius)
    {
        if (centre == null || radius <= 0)
            return 0;
        int count = 0;
        long r2 = (long)radius * radius;
        foreach (RvrCombatant other in others)
        {
            long dx = other.X - centre.X, dy = other.Y - centre.Y;
            if (dx * dx + dy * dy <= r2)
                count++;
        }
        return count;
    }

    /// <summary>
    /// Pure (#603 step 2, #992 review): an area stun centred on <paramref name="centre"/> with <paramref name="radius"/>
    /// reaches none of <paramref name="spared"/> (enemies still mezzed or stunned, whose hold the stun would break, and
    /// the kill target). The same 50-unit margin as <see cref="AreaSpareKillTarget"/>.
    /// </summary>
    public static bool PileCentreSpares(RvrCombatant centre, IReadOnlyList<RvrCombatant> spared, int radius)
    {
        foreach (RvrCombatant enemy in spared)
            if (!ReferenceEquals(enemy, centre) && InRadius(centre, new[] { enemy }, radius + 50) == 1)
                return false;
        return true;
    }

    /// <summary>
    /// The plan step (RvrFightPlanner.PlanCrowdControl). Jobs that still stand are kept (and keep their start). #603 step
    /// 2, the chain: a subject whose mez or stun has ended and that the server now refuses that kind on is handed on, in
    /// the same board, to a free controller with the next kind (mez, then stun, then root; a controller that has the
    /// next kind itself keeps the subject), a broken area mez of two or more to an area stunner first, and a chained
    /// root goes back to a free mezzer once the mez immunity has run out. A free crowd controller then takes the best
    /// free subject for its best kind. A subject already held by someone outside the plan is left alone, and no subject
    /// has two controllers. Pure.
    /// </summary>
    public static RvrFightPlan Plan(RvrFightPlan plan, RvrFightBoard board, RvrTacticsSwitches switches, long now,
        RvrFieldFacts facts)
    {
        if (plan == null)
            return null;
        facts ??= RvrFieldFacts.Empty;
        if (!switches.FieldTactics || !switches.CrowdControlPlan || board == null || !RvrAssist.StanceRunsPlan(plan.Stance) ||
            RvrAssist.Heads(board).Count < 2 || !RvrPlayerGroupProfile.PlanRunsControl(plan, board))
            return plan.CrowdControl.IsEmpty ? plan : plan with { CrowdControl = ImmutableArray<RvrAssignment>.Empty };

        List<RvrCombatant> noticed = RvrAssist.Noticed(board);
        var subjects = new List<RvrCombatant>();
        foreach (RvrCombatant enemy in noticed)
            if (!enemy.IsPet && !ReferenceEquals(enemy.Living, plan.CalledTarget))
                subjects.Add(enemy);
        var controllers = new List<RvrCombatant>();
        foreach (RvrCombatant member in RvrAssist.Heads(board))
            if (facts.Member(member).CanControl && !ReferenceEquals(member.Living, plan.MainAssist))
                controllers.Add(member);
        if (subjects.Count == 0 || controllers.Count == 0)
            return plan.CrowdControl.IsEmpty ? plan : plan with { CrowdControl = ImmutableArray<RvrAssignment>.Empty };

        var jobs = ImmutableArray.CreateBuilder<RvrAssignment>();
        var busyMembers = new HashSet<GameLiving>(ReferenceEqualityComparer.Instance);
        var takenSubjects = new HashSet<GameLiving>(ReferenceEqualityComparer.Instance);
        // #603 step 2: subjects whose hold ended this board (with the kind that held them), and chained roots to re-queue.
        var chain = new List<(RvrCombatant Subject, RvrControlKind From)>();
        var requeue = new List<(RvrAssignment Job, RvrCombatant Member, RvrCombatant Subject)>();
        RvrSkillTier tier = plan.SkillTier;
        // #1203: the counter table's plan for this group; its hold bonuses go on a mez or a stun, never a root.
        RvrCounterRead counter = RvrCounterBonus.Of(board);

        void Take(RvrAssignment job, RvrCombatant member, RvrCombatant subject)
        {
            jobs.Add(job);
            busyMembers.Add(member.Living);
            takenSubjects.Add(subject.Living);
        }

        // 1. Jobs that still stand.
        foreach (RvrAssignment job in plan.CrowdControl)
        {
            RvrCombatant member = controllers.Find(m => ReferenceEquals(m.Living, job.Member));
            RvrCombatant subject = subjects.Find(e => ReferenceEquals(e.Living, job.Subject));
            if (member == null || subject == null || takenSubjects.Contains(subject.Living))
                continue;
            RvrMemberFacts memberFacts = facts.Member(member);
            RvrEnemyFacts enemyFacts = facts.Enemy(subject);
            bool held = HeldBy(subject);
            // A controlled controller keeps its job, uncovered, until the tier's delay has passed.
            if (memberFacts.ControlledSince != 0 && now - memberFacts.ControlledSince >= ReplaceDelay(tier, member.Key, memberFacts.ControlledSince))
            {
                if (HoldEnded(job.Kind, held, enemyFacts))
                    chain.Add((subject, job.Kind));
                continue;
            }
            RvrControlKind kind = BestKind(memberFacts, enemyFacts);
            // #603 step 2: the hold ended. The member's own next kind keeps the subject (a self-chain, a new job);
            // without one the subject is handed on below.
            if (HoldEnded(job.Kind, held, enemyFacts))
            {
                if (kind == RvrControlKind.None)
                    chain.Add((subject, job.Kind));
                else
                    Take(new RvrAssignment(member.Living, subject.Living, now) { Kind = kind, ChainFrom = job.Kind }, member, subject);
                continue;
            }
            // #603 step 2: a chained root whose subject can be mezzed again: a free mezzer may take it back (below).
            if (RequeuesForMez(job, held, enemyFacts))
            {
                if (kind == RvrControlKind.Mez)
                    Take(new RvrAssignment(member.Living, subject.Living, now) { Kind = kind, ChainFrom = RvrControlKind.Root }, member, subject);
                else
                {
                    requeue.Add((job, member, subject));
                    busyMembers.Add(member.Living);
                    takenSubjects.Add(subject.Living);
                }
                continue;
            }
            // Held (by this job): kept. Free: kept while the member can still apply something (a resist is cast again).
            if (!held && kind == RvrControlKind.None)
                continue;
            // #861: a free subject out of the member's reach is given up when another free subject is in reach (the
            // controller would otherwise stand idle on a backline healer it cannot reach); with none, the job stands.
            if (!held && !InReach(member, memberFacts, subject) &&
                subjects.Exists(other => !ReferenceEquals(other, subject) && !takenSubjects.Contains(other.Living) &&
                    !HeldBy(other) && InReach(member, memberFacts, other) &&
                    BestKind(memberFacts, facts.Enemy(other)) != RvrControlKind.None))
                continue;
            // A held subject keeps the kind that holds it (its immunity may already run under the monster rule).
            Take(held || kind == RvrControlKind.None ? job : job with { Kind = kind }, member, subject);
        }

        // #603 step 2: a free subject with no job that the server will not mez now came out of a mez (the opener's area
        // mez, another member's, or a job given up above): it joins the chain too.
        foreach (RvrCombatant subject in subjects)
        {
            if (takenSubjects.Contains(subject.Living) || HeldBy(subject) || chain.Exists(c => ReferenceEquals(c.Subject, subject)))
                continue;
            RvrControlKind loose = LooseAfter(facts.Enemy(subject));
            if (loose != RvrControlKind.None)
                chain.Add((subject, loose));
        }

        controllers.Sort((a, b) => Rank(facts.Member(a)).CompareTo(Rank(facts.Member(b))));
        bool Free(RvrCombatant member) => !busyMembers.Contains(member.Living) && facts.Member(member).ControlledSince == 0;

        // 2a. #603 step 2: re-queue. A chained root goes to a free mezzer in reach; with none, the rooter keeps it.
        foreach ((RvrAssignment job, RvrCombatant rooter, RvrCombatant subject) in requeue)
        {
            RvrCombatant mezzer = controllers.Find(m => Free(m) && BestKind(facts.Member(m), facts.Enemy(subject)) == RvrControlKind.Mez &&
                InReach(m, facts.Member(m), subject));
            if (mezzer == null)
            {
                jobs.Add(job);
                continue;
            }
            busyMembers.Remove(rooter.Living);
            jobs.Add(new RvrAssignment(mezzer.Living, subject.Living, now) { Kind = RvrControlKind.Mez, ChainFrom = RvrControlKind.Root });
            busyMembers.Add(mezzer.Living);
        }

        // 2b. #603 step 2: a broken area mez (two or more chain subjects the area stun will hold, together) goes to a free
        // area stunner first, on the subject with the most of them in its radius; those it covers are taken (one
        // controller each). A stun breaks a mez (GameLiving.HandleCrowdControlOnAttacked), so no centre is chosen whose
        // radius holds an enemy still mezzed or stunned, or the kill target (#992 review).
        if (chain.Count >= PileMinimum)
        {
            var spared = new List<RvrCombatant>();
            foreach (RvrCombatant enemy in board.Enemies)
                if (enemy != null && (HeldBy(enemy) || ReferenceEquals(enemy.Living, plan.CalledTarget)))
                    spared.Add(enemy);
            foreach (RvrCombatant member in controllers)
            {
                RvrMemberFacts memberFacts = facts.Member(member);
                if (!Free(member) || !memberFacts.AoeStun)
                    continue;
                // Only subjects this stun would hold count and are covered: a stun-immune one keeps its rooter.
                var pile = new List<RvrCombatant>();
                foreach ((RvrCombatant subject, _) in chain)
                    if (!takenSubjects.Contains(subject.Living) && BestKind(memberFacts, facts.Enemy(subject)) == RvrControlKind.Stun)
                        pile.Add(subject);
                if (pile.Count < PileMinimum)
                    continue;
                RvrCombatant best = null;
                int bestCount = 0;
                bool bestInReach = false;
                foreach (RvrCombatant subject in pile)
                {
                    if (!PileCentreSpares(subject, spared, memberFacts.AoeStunRadius))
                        continue;
                    int count = InRadius(subject, pile, memberFacts.AoeStunRadius);
                    bool inReach = InReach(member, memberFacts, subject);
                    if (count >= PileMinimum && (inReach && !bestInReach || inReach == bestInReach && count > bestCount))
                    {
                        best = subject;
                        bestCount = count;
                        bestInReach = inReach;
                    }
                }
                if (best == null)
                    continue;
                RvrControlKind from = chain.Find(c => ReferenceEquals(c.Subject, best)).From;
                Take(new RvrAssignment(member.Living, best.Living, now) { Kind = RvrControlKind.Stun, ChainFrom = from, Pile = true }, member, best);
                foreach (RvrCombatant covered in pile)
                    if (InRadius(best, new[] { covered }, memberFacts.AoeStunRadius) == 1)
                        takenSubjects.Add(covered.Living);
            }
        }

        // 2c. #603 step 2: each chain subject, best first, goes to the free controller with the best next kind (stun
        // before root), in reach first, then by rank.
        // #1203: when the counter plan's hold bonus changes the order of the chain, the stunners (and mezzers) take the
        // subjects in the bonus order and the rooters take what is left in today's order, so the bonus never decides whom
        // a rooter holds (owner, 2026-12-10, #1073: mez and stun only, not roots). Without a bonus on any chain subject it
        // is today's single pass, exactly.
        void TakeChain(RvrCombatant subject, RvrControlKind from, bool allowRoot)
        {
            if (takenSubjects.Contains(subject.Living))
                return;
            RvrCombatant best = null;
            RvrControlKind bestKind = RvrControlKind.None;
            bool bestInReach = false;
            foreach (RvrCombatant member in controllers)
            {
                if (!Free(member))
                    continue;
                RvrControlKind kind = BestKind(facts.Member(member), facts.Enemy(subject));
                if (kind == RvrControlKind.None || kind == RvrControlKind.Root && !allowRoot)
                    continue;
                bool inReach = InReach(member, facts.Member(member), subject);
                // Controllers are in rank order, so the first of equal kind and reach wins.
                if (best == null || kind < bestKind || kind == bestKind && inReach && !bestInReach)
                {
                    best = member;
                    bestKind = kind;
                    bestInReach = inReach;
                }
            }
            if (best != null)
                Take(new RvrAssignment(best.Living, subject.Living, now) { Kind = bestKind, ChainFrom = from }, best, subject);
        }

        bool bonusOrder = false;
        if (!counter.IsNone)
            foreach ((RvrCombatant subject, _) in chain)
                if (RvrTargetPriority.HoldScore(subject, counter) != RvrTargetPriority.HoldScore(subject))
                {
                    bonusOrder = true;
                    break;
                }
        if (bonusOrder)
        {
            chain.Sort((a, b) => RvrTargetPriority.HoldScore(b.Subject, counter).CompareTo(RvrTargetPriority.HoldScore(a.Subject, counter)));
            foreach ((RvrCombatant subject, RvrControlKind from) in chain)
                TakeChain(subject, from, allowRoot: false);
        }
        chain.Sort((a, b) => RvrTargetPriority.HoldScore(b.Subject).CompareTo(RvrTargetPriority.HoldScore(a.Subject)));
        foreach ((RvrCombatant subject, RvrControlKind from) in chain)
            TakeChain(subject, from, allowRoot: true);

        // 3. Free controllers, mezzers first (area mezzers before single), each takes the best free subject.
        foreach (RvrCombatant member in controllers)
        {
            RvrMemberFacts memberFacts = facts.Member(member);
            if (!Free(member))
                continue;
            RvrCombatant best = null;
            RvrControlKind bestKind = RvrControlKind.None;
            bool bestInReach = false;
            double bestScore = double.MinValue;
            foreach (RvrCombatant subject in subjects)
            {
                // Held by someone outside the plan (another group's mezzer): left alone.
                if (takenSubjects.Contains(subject.Living) || HeldBy(subject))
                    continue;
                RvrControlKind kind = BestKind(memberFacts, facts.Enemy(subject));
                if (kind == RvrControlKind.None)
                    continue;
                // #861: a subject within the member's reach before any out of it, then by score.
                bool inReach = InReach(member, memberFacts, subject);
                double score = kind == RvrControlKind.Root ? RvrTargetPriority.RootScore(subject) : RvrTargetPriority.HoldScore(subject, counter);
                if (inReach && !bestInReach || inReach == bestInReach && score > bestScore)
                {
                    best = subject;
                    bestKind = kind;
                    bestInReach = inReach;
                    bestScore = score;
                }
            }
            if (best == null)
                continue;
            Take(new RvrAssignment(member.Living, best.Living, now) { Kind = bestKind }, member, best);
        }
        return plan with { CrowdControl = jobs.ToImmutable() };
    }

    private static int Rank(in RvrMemberFacts facts) => facts.AoeMez ? 0 : facts.CanMez ? 1 : facts.CanStun ? 2 : 3;

    // ---- the server's immunity rules, read as its spell handlers read them --------------------------------------------

    /// <summary>
    /// The server would refuse a mez of <paramref name="duration"/> ms from <paramref name="caster"/>: the spell handler's
    /// own reading (CrowdControlImmunity.MezRefused, #521; the planner's copy is gone). A target already mezzed is held,
    /// not free: the plan does not ask. Not pure (reads effects).
    /// </summary>
    public static bool MezImmune(GameLiving target, int duration, GameLiving caster = null) =>
        CrowdControlImmunity.MezRefused(caster, target, duration, out _, stillMezzedCounts: false);

    /// <summary>The server would refuse a stun of <paramref name="duration"/> ms (CrowdControlImmunity.StunRefused). Not pure.</summary>
    public static bool StunImmune(GameLiving target, int duration, GameLiving caster = null) =>
        CrowdControlImmunity.StunRefused(caster, target, duration, stillStunnedCounts: false);

    /// <summary>
    /// #603 step 2: when the player-rule mez immunity on <paramref name="target"/> ends (its effect's expiry tick); 0 with
    /// none (the monster rule's diminishing immunity has no fixed end for the next mez). Not pure (reads effects).
    /// </summary>
    public static long MezImmuneUntil(GameLiving target) =>
        target?.effectListComponent == null ? 0
            : EffectListService.GetEffectOnTarget(target, eEffect.MezImmunity) is ECSGameEffect immunity ? immunity.ExpireTick : 0;

    /// <summary>The server would refuse a root (SpeedDecreaseSpellHandler.ApplyEffectOnTarget), or Speed of Sound would ignore it while it lasts (MaxSpeedCalculator). Not pure.</summary>
    public static bool RootImmune(GameLiving target)
    {
        if (target?.effectListComponent == null)
            return false;
        return target.HasAbility(Abilities.CCImmunity) || target.HasAbility(Abilities.RootImmunity) ||
            target.effectListComponent.ContainsEffectForEffectType(eEffect.SnareImmunity) ||
            target.effectListComponent.ContainsEffectForEffectType(eEffect.SpeedOfSound);
    }
}
