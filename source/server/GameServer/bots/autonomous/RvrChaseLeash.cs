using System;
using System.Collections.Generic;
using System.Numerics;

namespace DOL.GS;

/// <summary>What the chase leash is measured from (the RVR_CHASE row's <c>anchor=</c>).</summary>
public enum RvrChaseAnchorKind : byte
{
    /// <summary>No anchor: the group's centre, as before #533 (only when there is neither a healer nor a contact point).</summary>
    Centre,
    /// <summary>The centre of the group's living healers (not counting the chaser).</summary>
    Healers,
    /// <summary>Where the group stood when the fight began (its first board in contact).</summary>
    Contact,
    /// <summary>A companion's player (no healer near him).</summary>
    Player,
}

/// <summary>Why a chase ended (the RVR_CHASE row's <c>why=</c>); None: it goes on.</summary>
public enum RvrChaseStop : byte
{
    None,
    /// <summary>The chaser ran past its leash from the anchor.</summary>
    Leash,
    /// <summary>The chase ran longer than the tier's time limit.</summary>
    Time,
    /// <summary>The chaser or the runner is within reach of an enemy keep's, tower's or portal keep's guards.</summary>
    Guards,
}

/// <summary>
/// One bot's chase of one runner: when the runner was first seen moving away, the last time it was, and how far from the
/// anchor it was at the last sample. Immutable; <see cref="RvrChaseLeash.Tick"/> makes the next one.
/// </summary>
public readonly record struct RvrChaseClock(long TargetKey, long Since, long LastFleeingAt, long SampledAt, double LastEnemyFrom)
{
    /// <summary>How long the runner has been chased at <paramref name="now"/> (0: not chased).</summary>
    public long ChaseMilliseconds(long now) => Since <= 0 ? 0 : Math.Max(0, now - Since);
}

/// <summary>
/// #533 step 1, the chase leash: one rule for autonomous gamebots in the open field (BotBrain.MaintainRvrChaseLeash) and
/// for the companions of a player's group in the war zones (TemporaryCompanionRecovery.FrontierChaseLeash,
/// CompanionRvrEngage.MayFight). Real players are not touched.
///
/// Before #533 the leash was measured from the group's centre, which moves with the chasers: when all eight run after one
/// runner, the centre runs too and the leash never ends the chase. Now:
/// <list type="bullet">
/// <item>The anchor is the centre of the group's living healers (they stay with the group), else the point where the
/// fight began (<see cref="PlanContact"/>), else the group's centre as before. A companion's anchor is his group's healers
/// near the player, else the player.</item>
/// <item>A chase has a time limit by tier from when the runner is first seen moving away: Veteran 10 s, Average 15 s,
/// Casual 25 s, a bold bot half as long again (design values, #533 plan).</item>
/// <item>A chase ends at once within <see cref="GuardReach"/> of an enemy keep, tower or portal keep: its guards
/// (period sources: "an enemy who chases there dies"; chasing into guards is a period mistake). Guards are not
/// changed.</item>
/// </list>
/// A bot that is hit, or whose runner turns on the group, is not chasing: it fights back. Pure; tests only until seen in
/// a PC log.
/// </summary>
public static class RvrChaseLeash
{
    /// <summary>The time limit of a Veteran's chase.</summary>
    public const long VeteranChaseMilliseconds = 10_000;
    /// <summary>The time limit of an Average chase.</summary>
    public const long AverageChaseMilliseconds = 15_000;
    /// <summary>The time limit of a Casual chase.</summary>
    public const long CasualChaseMilliseconds = 25_000;
    /// <summary>A bold bot (<see cref="RvrEngagement.BoldChaser"/>) chases this many times as long.</summary>
    public const double BoldTimeFactor = 1.5;
    /// <summary>A chase ends inside this of an enemy keep, tower or portal keep: its guards' reach.</summary>
    public const int GuardReach = 2_500;
    /// <summary>The runner is sampled at most this often (a chase clock read many times in one tick stays put).</summary>
    public const long SampleMilliseconds = 500;
    /// <summary>A runner that stops moving away for this long is no longer being chased: the clock starts again.</summary>
    public const long ResetMilliseconds = 3_000;
    /// <summary>
    /// The group's centre this far from the contact point means the fight moved on: the point is renewed. Twice the
    /// longest ordinary leash, so a chase (which the leash stops at 2,500 at most from the anchor, a bold bot's aside,
    /// and which pulls the centre only part of the way) never moves it.
    /// </summary>
    public const int ContactRenewDistance = 2 * RvrEngagement.CasualLeash;
    /// <summary>The runner must gain at least this on the anchor between samples to count as moving away.</summary>
    public const double MinimumGain = 10;

    /// <summary>The time limit of a chase by tier; half as long again for a bold bot. Pure.</summary>
    public static long TimeLimitMilliseconds(RvrSkillTier tier, double boldness)
    {
        long limit = tier switch
        {
            RvrSkillTier.Veteran => VeteranChaseMilliseconds,
            RvrSkillTier.Casual => CasualChaseMilliseconds,
            _ => AverageChaseMilliseconds,
        };
        return boldness >= RvrEngagement.BoldChaser ? (long)Math.Round(limit * BoldTimeFactor) : limit;
    }

    /// <summary>
    /// #1232 (part of #1073): <see cref="TimeLimitMilliseconds(RvrSkillTier, double)"/> scaled by <paramref name="percent"/> (the
    /// leash percent that applies to the chasing member, <see cref="LeashPercent"/>). 100 percent (or less than 1) returns today's
    /// value untouched. Pure.
    /// </summary>
    public static long TimeLimitMilliseconds(RvrSkillTier tier, double boldness, int percent) =>
        Scale(TimeLimitMilliseconds(tier, boldness), percent);

    /// <summary>
    /// #1232: a leash distance or time scaled by <paramref name="percent"/> in integer arithmetic: (value x percent + 50) / 100
    /// in 64 bits (half rounds up). 100 percent returns <paramref name="value"/> itself, not a recomputed value, and so does a
    /// percent below 1 (no plan sets one; a tick path must not throw). A plan with a percent below 1 would therefore run as the full
    /// leash, the opposite of what it says, so the tests check every plan <see cref="RvrBuildCounter.For"/> can return for it
    /// (UT_RvrChaseLeash1232). Pure.
    /// </summary>
    public static long Scale(long value, int percent) =>
        percent == RvrBuildCounter.FullPercent || percent < 1 ? value : (value * percent + 50) / 100;

    /// <summary>#1232: <see cref="Scale(long, int)"/> for a distance.</summary>
    public static int Scale(int value, int percent) => (int)Scale((long)value, percent);

    /// <summary>
    /// #1232 (part of #1073, the counter table's "Chase leash" column): the percent of today's chase leash, distance and time,
    /// that applies to <paramref name="chaser"/> chasing the enemy with target key <paramref name="targetKey"/> (<paramref name="targetStealthed"/>: the live target is stealthed now, the engine flag the board leaves stealthers off by) on
    /// <paramref name="board"/>. The plan is read as the orders read it (<see cref="RvrCounterBonus.Of"/>, one board behind):
    /// no plan (<see cref="RvrBuildCounter.None"/>, a companion's or a player group's board, a stale plan) is 100.
    /// Otherwise the plan's melee percent when the chaser's own entry on the board is melee
    /// (<see cref="IsMelee"/>), else its other percent; and the plan's stealth-target percent instead of that one when it is
    /// lower (and set: a stealth-target percent of 100 is the plan saying "as the row" and changes nothing), the target is stealthed now (a visible runner also drops off the board when it is beyond the scan radius of the member that built it, so being off the board is not enough) and it is a stealth-class enemy noted by the sightings and no longer on the board (<see cref="VanishedStealther"/>).
    /// No allocation, no lock. Pure.
    /// </summary>
    public static int LeashPercent(RvrFightBoard board, GameLiving chaser, long targetKey, bool targetStealthed)
    {
        RvrCounterRead counter = RvrCounterBonus.Of(board);
        if (counter.IsNone)
            return RvrBuildCounter.FullPercent;
        RvrCounterPlan plan = counter.Plan;
        int percent = IsMelee(board, chaser) ? plan.MeleeLeashScalePercent : plan.OtherLeashScalePercent;
        if (plan.StealthTargetLeashScalePercent < RvrBuildCounter.FullPercent && plan.StealthTargetLeashScalePercent < percent &&
            targetStealthed && VanishedStealther(board, counter.Seen, targetKey))
            percent = plan.StealthTargetLeashScalePercent;
        return percent;
    }

    /// <summary>
    /// #1232 (owner, 2026-12-15): the chaser's own entry on the board carries the class kit's Melee tag (<see cref="RvrClassKit.Of(RvrCombatant)"/>:
    /// the class table, the board role only for a class without a row) or has the Tank role. A chaser not on the board is not. Pure.
    /// </summary>
    public static bool IsMelee(RvrFightBoard board, GameLiving chaser)
    {
        if (board == null || chaser == null || board.Members.IsDefaultOrEmpty)
            return false;
        for (int i = 0; i < board.Members.Length; i++)
        {
            RvrCombatant member = board.Members[i];
            if (member != null && ReferenceEquals(member.Living, chaser))
                return (RvrClassKit.Of(member) & RvrKitTag.Melee) != 0 || member.Role == RvrRole.Tank;
        }
        return false;
    }

    /// <summary>
    /// #1232, #1247 (owner, 2026-12-17: a chase rule depends on what the chaser can see now, not on how the target left): the target is a
    /// stealth-class enemy the group's sightings hold (<see cref="RvrBuildSeen.Stealthers"/>: seen within the window and not dead-marked) that the board no
    /// longer lists. A target still listed (visible) is never one. The <see cref="RvrBuildSeen.Ran"/> mark is NOT read here (it is for the
    /// remembered count, <see cref="RvrEnemyBuild.Count"/>); the live "stealthed now" check is in <see cref="LeashPercent"/>. Pure.
    /// </summary>
    public static bool VanishedStealther(RvrFightBoard board, RvrBuildSeen seen, long targetKey)
    {
        if (board == null || seen == null || !seen.Stealthers.Contains(targetKey) || seen.Ran.Contains(targetKey))
            return false;
        if (board.Enemies.IsDefaultOrEmpty)
            return true;
        for (int i = 0; i < board.Enemies.Length; i++)
            if (board.Enemies[i] != null && board.Enemies[i].Key == targetKey)
                return false;
        return true;
    }

    /// <summary>
    /// The RVR_CHASE row of an autonomous gamebot's give-up (#533 step 1; #1232 adds <c>leashPct=</c>, the percent of today's
    /// leash that applied, 100 when none). <paramref name="keep"/> is the distance to the nearest enemy keep, already clamped. Pure.
    /// </summary>
    public static string DescribeGamebot(string group, string bot, string target, RvrChaseStop stop, RvrChaseAnchorKind anchor,
        int fromGroup, int targetFromGroup, int leash, int leashPercent, long chasedMilliseconds, long limitMilliseconds, int keep,
        double boldness, RvrSkillTier? skill) =>
        $"RVR_CHASE who=gamebot group={group} bot=\"{bot}\" target=\"{target}\" " +
        $"why={Word(stop)} anchor={Word(anchor)} " +
        $"fromGroup={fromGroup} targetFromGroup={targetFromGroup} leash={leash} leashPct={leashPercent} " +
        $"chaseS={chasedMilliseconds / 1000.0:0.0} limitS={limitMilliseconds / 1000.0:0.0} " +
        $"keep={keep} boldness={boldness:0.00} " +
        $"skill={skill}";

    /// <summary>
    /// The centre of the living healers among <paramref name="members"/> (pets never count), leaving out the chaser
    /// itself (<paramref name="exclude"/>, a live object or null): a healer who chases must not drag its own anchor.
    /// Null when there is none. Pure.
    /// </summary>
    public static Vector3? HealerCentre(IEnumerable<RvrCombatant> members, GameLiving exclude = null)
    {
        if (members == null)
            return null;
        double x = 0, y = 0, z = 0;
        int count = 0;
        foreach (RvrCombatant member in members)
        {
            if (member == null || member.IsPet || member.Role != RvrRole.Healer || member.HealthPercent <= 0 ||
                exclude != null && ReferenceEquals(member.Living, exclude))
                continue;
            x += member.X;
            y += member.Y;
            z += member.Z;
            count++;
        }
        return count == 0 ? null : new Vector3((float)(x / count), (float)(y / count), (float)(z / count));
    }

    /// <summary>The anchor: the healers' centre, else the fight's contact point, else the group's centre. Pure.</summary>
    public static (Vector3 Point, RvrChaseAnchorKind Kind) Anchor(Vector3? healers, Vector3? contact, Vector3 centre) =>
        healers.HasValue ? (healers.Value, RvrChaseAnchorKind.Healers) :
        contact.HasValue ? (contact.Value, RvrChaseAnchorKind.Contact) :
        (centre, RvrChaseAnchorKind.Centre);

    /// <summary>A gamebot group's anchor from its board, for the chaser <paramref name="chaser"/>. Pure.</summary>
    public static (Vector3 Point, RvrChaseAnchorKind Kind) Anchor(RvrFightBoard board, GameLiving chaser) =>
        board == null ? (default, RvrChaseAnchorKind.Centre) :
        Anchor(HealerCentre(board.Members, chaser), board.Plan?.ContactPoint, board.FriendlyCentroid);

    /// <summary>Flat distance between two points (the leash ignores height). Pure.</summary>
    public static double Distance(Vector3 a, float x, float y) => Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(x, y));

    /// <summary>
    /// The plan step (RvrFightPlanner.PlanChaseAnchor): a fight's contact point is where the group's centre stood on its
    /// first board in contact after <see cref="RvrAssist.NewFightGapMilliseconds"/> without one. It stays put through a
    /// chase; it is renewed when the whole group has moved on more than <see cref="ContactRenewDistance"/> from it (a
    /// run of fights without a quiet gap, a group that moved its fight elsewhere). Pure.
    /// </summary>
    public static RvrFightPlan PlanContact(RvrFightPlan plan, RvrFightBoard board, long now)
    {
        if (plan == null || board == null || !board.InContact)
            return plan;
        bool newFight = plan.ContactSeenAt == 0 || now - plan.ContactSeenAt > RvrAssist.NewFightGapMilliseconds ||
                        !plan.ContactPoint.HasValue ||
                        Distance(plan.ContactPoint.Value, board.FriendlyCentroid.X, board.FriendlyCentroid.Y) > ContactRenewDistance;
        return newFight
            ? plan with { ContactPoint = board.FriendlyCentroid, ContactSeenAt = now }
            : plan with { ContactSeenAt = now };
    }

    /// <summary>
    /// The runner is further from the anchor than the chaser (the old leash's chase test): a bot between its group and
    /// the enemy. Pure.
    /// </summary>
    public static bool Outbound(double botFromAnchor, double enemyFromAnchor) => enemyFromAnchor >= botFromAnchor;

    /// <summary>
    /// The next chase clock: a new target starts a new clock; a runner that is moving, further out than the chaser and
    /// gaining on the anchor since the last sample is fleeing (the clock starts on the first such sample); one that has
    /// not fled for <see cref="ResetMilliseconds"/> is not chased any more (the clock stops), and neither is one not
    /// sampled for that long (a gap starts a new chase). Sampled at most every <see cref="SampleMilliseconds"/>. Pure.
    /// </summary>
    public static RvrChaseClock Tick(RvrChaseClock clock, long targetKey, double botFromAnchor, double enemyFromAnchor,
        bool enemyMoving, long now)
    {
        if (clock.TargetKey != targetKey || clock.SampledAt <= 0)
            clock = new RvrChaseClock(targetKey, 0, 0, 0, enemyFromAnchor);
        else if (now - clock.SampledAt < SampleMilliseconds)
            return clock;
        else if (now - clock.SampledAt > ResetMilliseconds)
            // Not sampled for a while (a retreat order, a spell out of combat): whatever ran before is over, so a flight
            // seen now starts a new chase instead of counting the whole gap.
            clock = clock with { Since = 0, LastFleeingAt = 0 };
        bool fleeing = clock.SampledAt > 0 && enemyMoving && Outbound(botFromAnchor, enemyFromAnchor) &&
                       enemyFromAnchor >= clock.LastEnemyFrom + MinimumGain;
        long since = clock.Since, lastFleeing = clock.LastFleeingAt;
        if (fleeing)
        {
            if (since <= 0)
                since = now;
            lastFleeing = now;
        }
        else if (since > 0 && now - lastFleeing > ResetMilliseconds)
            since = 0;
        return new RvrChaseClock(targetKey, since, lastFleeing, now, enemyFromAnchor);
    }

    /// <summary>
    /// Whether the chase ends, and why. Not while the chaser is hit or the runner is not outbound (it is coming back: a
    /// fight, not a chase). Then: on a running chase (the clock started: the runner was seen fleeing) within
    /// <see cref="GuardReach"/> of an enemy keep (the chaser or the runner); past the leash from the anchor; or a running
    /// chase longer than the time limit. An enemy standing, or fighting in place, near an enemy keep or tower is never
    /// a chase: bots near a tower keep their targets, and companions in a keep assault keep the wall defenders. <paramref name="botToEnemyKeep"/> and
    /// <paramref name="enemyToEnemyKeep"/> are the distances to the nearest enemy keep, tower or portal keep
    /// (<see cref="double.MaxValue"/>: none in the region). Pure.
    /// </summary>
    public static RvrChaseStop Decide(double botFromAnchor, double enemyFromAnchor, int leash, bool hit, long chaseMilliseconds,
        long timeLimitMilliseconds, double botToEnemyKeep = double.MaxValue, double enemyToEnemyKeep = double.MaxValue)
    {
        if (hit || !Outbound(botFromAnchor, enemyFromAnchor))
            return RvrChaseStop.None;
        bool chasing = chaseMilliseconds > 0;
        if (chasing && Math.Min(botToEnemyKeep, enemyToEnemyKeep) <= GuardReach)
            return RvrChaseStop.Guards;
        if (botFromAnchor > leash)
            return RvrChaseStop.Leash;
        if (chasing && chaseMilliseconds >= timeLimitMilliseconds)
            return RvrChaseStop.Time;
        return RvrChaseStop.None;
    }

    /// <summary>
    /// The flat distances from two points (the chaser <paramref name="a"/>, the runner <paramref name="b"/>) to the
    /// nearest keep, tower or portal keep held by a realm other than <paramref name="own"/>; a keep of the own realm or
    /// of no realm (unclaimed) is skipped. <see cref="double.MaxValue"/> when there is none. Pure.
    /// </summary>
    public static (double A, double B) NearestEnemyKeep(IEnumerable<(eRealm Realm, int X, int Y)> keeps, eRealm own,
        float ax, float ay, float bx, float by)
    {
        double a = double.MaxValue, b = double.MaxValue;
        if (keeps == null)
            return (a, b);
        foreach ((eRealm realm, int x, int y) in keeps)
        {
            if (realm == eRealm.None || realm == own)
                continue;
            a = Math.Min(a, Distance(new Vector3(x, y, 0), ax, ay));
            b = Math.Min(b, Distance(new Vector3(x, y, 0), bx, by));
        }
        return (a, b);
    }

    /// <summary>
    /// A companion never gives up as a chase: an enemy hitting the bot (or its pet), the player's own target, a target
    /// the player ordered, or an enemy hitting someone of the player's group. Pure.
    /// </summary>
    public static bool CompanionNeverDrops(bool hitsUs, bool playersTarget, bool ordered, bool hittingGroup) =>
        hitsUs || playersTarget || ordered || hittingGroup;

    /// <summary>The log word for a stop (the RVR_CHASE row's <c>why=</c>). Pure.</summary>
    public static string Word(RvrChaseStop stop) => stop switch
    {
        RvrChaseStop.Leash => "leash",
        RvrChaseStop.Time => "time",
        RvrChaseStop.Guards => "guards",
        _ => "none",
    };

    /// <summary>The log word for an anchor (the RVR_CHASE row's <c>anchor=</c>). Pure.</summary>
    public static string Word(RvrChaseAnchorKind kind) => kind switch
    {
        RvrChaseAnchorKind.Healers => "healers",
        RvrChaseAnchorKind.Contact => "contact",
        RvrChaseAnchorKind.Player => "player",
        _ => "centre",
    };
}
