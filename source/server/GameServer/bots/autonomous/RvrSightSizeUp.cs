using System;
using System.Numerics;

namespace DOL.GS;

/// <summary>What a solo or duo gamebot knows when enemies come into its perception range (#662).</summary>
public readonly record struct RvrSightFacts
{
    public int OwnLevel { get; init; }
    /// <summary>The bot and the realm-mates alive within <see cref="RvrSightSizeUp.AllyRadius"/>: everyone near, for the odds.</summary>
    public int Allies { get; init; }
    /// <summary>Of those, the bot and the ones who would really fight with it: its group, its warband, its bond friends and
    /// real players. The hard rule counts only these (a stranger in range improves the odds, never makes a bot "not alone").
    /// 0: the same as <see cref="Allies"/>.</summary>
    public int Fighters { get; init; }
    /// <summary>The average level of those allies (the bot's own level when it is alone).</summary>
    public int AllyAverageLevel { get; init; }
    /// <summary>Enemy people (players and gamebots) the bot has noticed: perceived, never off-screen.</summary>
    public int Enemies { get; init; }
    /// <summary>Of those, the main healers (Cleric, Druid, Healer).</summary>
    public int EnemyHealers { get; init; }
    public int EnemyAverageLevel { get; init; }
    public int EnemyTopLevel { get; init; }
    /// <summary>An enemy is attacking the bot or a friend near it: fighting back is always allowed.</summary>
    public bool Attacked { get; init; }
}

public enum RvrSightCall { Engage, BackOff }

/// <summary>The call and why, for the log row.</summary>
public readonly record struct RvrSightDecision(RvrSightCall Call, double Odds, double Line, bool Mistake, string Reason);

/// <summary>
/// #662 (owner decision 2026-11-26): a solo or duo autonomous gamebot sizes up a fight when the enemies come into its
/// perception range, in the frontier and the battlegrounds (keep assaults included), and either opens or backs off. The
/// odds weigh both sides by head count (a main healer counts twice) and level. Boldness (personality) moves the line: a
/// bolder bot takes worse odds; nobody needs better than even odds, so every bot takes a fair fight. A casual bot sometimes
/// makes a mild bad call: a misread opens on odds a little short of its line, never far short, and never makes it pass up a
/// fight its line takes. No solo bot ever opens on <see cref="SoloNeverOpensOn"/> or more enemies, whatever the roll. A bot
/// that is attacked always fights back. Period reading: docs/RVR-FIELD-1.2.md, "Soloers and stealthers". Pure.
/// </summary>
public static class RvrSightSizeUp
{
    public const string PropertyKey = "bot_rvr_sight_size_up";

    /// <summary>Realm-mates this close count as the bot's side (as <see cref="RvrSoloEngage.GroupRadius"/>).</summary>
    public const int AllyRadius = 1_500;
    /// <summary>Owner 2026-11-26: "no solo bot ever opens on 3 or more enemies".</summary>
    public const int SoloNeverOpensOn = 3;
    /// <summary>Each level of difference is worth this much strength (about one level in twelve: 8%).</summary>
    public const double LevelStep = 1.08;
    /// <summary>The line at <see cref="BoldnessAnchor"/>: even odds.</summary>
    public const double EvenLine = 1.0;
    /// <summary>The boldness that takes even odds: a middling Risk trait (AutonomousRvrPerception.Boldness gives an ordinary
    /// bot Risk/9 x 0.8, so Risk 4-5 is about 0.4; a bot with no personality is 0.5).</summary>
    public const double BoldnessAnchor = 0.4;
    /// <summary>How far the line falls per unit of boldness above <see cref="BoldnessAnchor"/>: a Daredevil (1.0) takes 0.64.
    /// Below the anchor the line stays at even odds.</summary>
    public const double BoldnessSlope = 0.6;
    /// <summary>A misread flips only a call this close to the line ("a mild bad call").</summary>
    public const double MistakeBand = 0.2;

    /// <summary>How far the bot backs off from the nearest enemy, past its notice range.</summary>
    public const int BackOffDistance = 2_000;
    /// <summary>How long a bot waits nearby before it goes back to what it was doing.</summary>
    public const long WaitMilliseconds = 30_000;
    /// <summary>A bot logs the same call again at most this often.</summary>
    public const long RelogMilliseconds = 30_000;

    /// <summary>
    /// Whether the rule covers a party of this size: a lone bot always; a duo only where RvrEngagement's stance machine has no
    /// opinion (field tactics off, or a battleground keep assault, where RvrTacticsScope turns them off), so a duo is never
    /// sized up twice or held by two movers. A group of three or more keeps its own stance logic (owner 2026-11-26). Pure.
    /// </summary>
    public static bool CoversParty(int members, bool stanceHasOpinion) => members <= 1 || members == 2 && !stanceHasOpinion;

    /// <summary>
    /// One step of a back-off hold: null to keep holding, or why it ends (the bot then goes back to what it was doing):
    /// "none" when no hold runs, then "dead", "attacked" (the bot or a group member is in a fight: fight back), "waited"
    /// and "out_of_scope". Pure.
    /// </summary>
    public static string HoldStep(long now, long holdUntil, bool alive, bool attacked, bool inScope) =>
        holdUntil == 0 ? "none" : !alive ? "dead" : attacked ? "attacked" : now >= holdUntil ? "waited" :
        !inScope ? "out_of_scope" : null;

    /// <summary>A back-off decision while holding or not: the new end of the hold, and whether it is a fresh back-off (only a
    /// fresh one walks away and calls friends; a repeat while waiting just extends the wait). Pure.</summary>
    public static (long Until, bool Fresh) Rearm(long now, long holdUntil) => (now + WaitMilliseconds, holdUntil <= now);

    /// <summary>#766 part 2 (owner decision 64A): a back-off call on the same contact within this long of the last one is a
    /// repeat. rc.2's 25.4 h run: 88,287 back-offs from 2,314 bots, mostly in the battlegrounds; the busiest bot backed
    /// off 425 times, about one every 3.6 min (walk away, wait, its route walks it back, the same enemies again). A design
    /// choice longer than that cycle, not a sourced timing.</summary>
    public const long RepeatCooldownMilliseconds = 300_000;
    /// <summary>#766 part 2: enemies centred this close to the remembered contact are the same contact (the back-off
    /// distance plus a margin for a group that moves about).</summary>
    public const int RepeatRadius = 2_500;

    /// <summary>
    /// #766 part 2: whether a back-off call repeats the last one: the remembered contact is within
    /// <see cref="RepeatCooldownMilliseconds"/>, its enemies were centred within <see cref="RepeatRadius"/> of these, and
    /// these are no more of them. A repeat doesn't walk away again, call friends again or log another back-off: the bot
    /// keeps its distance where it stands. New sight (more enemies, another place, or the cooldown run out) is a fresh
    /// back-off. Null: no contact remembered. Pure.
    /// </summary>
    public static bool IsRepeat(Vector2? lastCentre, int lastEnemies, long lastTick, long now, Vector2 centre, int enemies) =>
        lastCentre is Vector2 last && now - lastTick < RepeatCooldownMilliseconds && enemies <= lastEnemies &&
        Vector2.DistanceSquared(last, centre) <= (float)RepeatRadius * RepeatRadius;

    /// <summary>#766: a failed order whose destination lies this close to the back-off point is the back-off's own (as
    /// AutonomousForeignRouteFailure.RouteRadius: the mover may move the point onto its floor).</summary>
    public const float BackOffOrderRadius = 96f;

    /// <summary>
    /// #766: whether a pending mover failure belongs to the hold's back-off walk, not to the route the hold paused. The
    /// back-off is a plain PathTo outside the route's own orders, so its NoPathFound used to be charged to the travel goal
    /// when the route resumed (three of them dropped the goal: AUTONOMOUS_ROUTE_RECOVERY). Null: no back-off walk was
    /// ordered, so a failure is the route's. Pure.
    /// </summary>
    public static bool FailureIsBackOffs(Vector3? backOffOrder, Vector3 failed) =>
        backOffOrder is Vector3 order && Vector3.DistanceSquared(order, failed) <= BackOffOrderRadius * BackOffOrderRadius;

    // ---- #766 step 2 (the owner's answer, 2026-11-27): the capped hold. Design values, not sourced timings: no period source
    // gives a wait time, and Prima's RvR chapter (p. 321) favours short halts, moving again within about a minute. rc.3
    // (1226c04e6f56): 67,928 holds, median 12 s, p90 126 s, 1,508 past 5 minutes, the longest 973 s.

    /// <summary>The cap for a casual bot, from the first fresh back-off on the contact (owner: about 2 minutes).</summary>
    public const long CasualCapMilliseconds = 120_000;
    /// <summary>The cap for an average bot (owner: about 3 minutes).</summary>
    public const long AverageCapMilliseconds = 180_000;
    /// <summary>The cap for a veteran (owner: up to about 4 minutes).</summary>
    public const long VeteranCapMilliseconds = 240_000;
    /// <summary>A stealther who is hidden (owner: up to about 5 minutes).</summary>
    public const long HiddenStealtherCapMilliseconds = 300_000;
    /// <summary>Per-bot jitter, either way, so bots don't all move at once (owner: "with per-bot jitter").</summary>
    public const double CapJitter = 0.15;
    /// <summary>A hidden stealther's jitter only shortens its cap, and never below a veteran's longest (4 min + 15%).</summary>
    public const double HiddenStealtherJitter = 0.06;

    /// <summary>
    /// #766 step 2: how long a hold on one contact may run, from its first fresh back-off: by skill tier, or
    /// <see cref="HiddenStealtherCapMilliseconds"/> for a hidden stealther, times 1 ± <see cref="CapJitter"/> by
    /// <paramref name="roll"/> (0 to 1, fixed per bot). A hidden stealther's jitter (<see cref="HiddenStealtherJitter"/>) only shortens
    /// it: never past 5 minutes, and never below a veteran's longest. Pure.
    /// </summary>
    public static long HoldCapMilliseconds(RvrSkillTier tier, bool hiddenStealther, double roll)
    {
        double r = Math.Clamp(roll, 0, 1);
        if (hiddenStealther)
            return (long)(HiddenStealtherCapMilliseconds * (1 - HiddenStealtherJitter * r));
        long baseCap = tier switch
        {
            RvrSkillTier.Casual => CasualCapMilliseconds,
            RvrSkillTier.Veteran => VeteranCapMilliseconds,
            _ => AverageCapMilliseconds,
        };
        return (long)(baseCap * (1 - CapJitter + 2 * CapJitter * r));
    }

    /// <summary>#766 step 2: the hold on this contact has run its cap (<paramref name="freshTick"/>: its first fresh
    /// back-off; 0: none). Pure.</summary>
    public static bool CapReached(long now, long freshTick, long capMilliseconds) =>
        freshTick != 0 && now - freshTick >= capMilliseconds;

    /// <summary>
    /// #766 step 2: whether walking on to <paramref name="destination"/> would take the bot into the contact: the
    /// destination lies within <see cref="RepeatRadius"/> of the enemies' centre, or the straight line to it passes within
    /// that radius <b>and</b> comes closer to them than <paramref name="bot"/> is now. A bot already inside the radius (where a
    /// turn-away leaves it) may still take a way that leads off from them (third review of #970: every pick was blocked
    /// there). Then the capped bot gives the destination up and falls back instead (owner: "the bot never walks into the
    /// enemies"). Pure.
    /// </summary>
    public static bool RouteMeetsContact(Vector2 bot, Vector2 destination, Vector2 centre)
    {
        float radiusSquared = (float)RepeatRadius * RepeatRadius;
        if (Vector2.DistanceSquared(destination, centre) <= radiusSquared)
            return true;
        Vector2 leg = destination - bot;
        float length = leg.LengthSquared();
        float t = length < 1 ? 0 : Math.Clamp(Vector2.Dot(centre - bot, leg) / length, 0, 1);
        float closest = Vector2.DistanceSquared(bot + leg * t, centre);
        return closest <= radiusSquared && closest < Vector2.DistanceSquared(bot, centre) - 1;
    }

    /// <summary>
    /// #766 step 2 (review of #970): whether the rest of the bot's route meets the contact: any leg of the walk from the bot
    /// through <paramref name="route"/> in order (the keep route's remaining points, then the objective itself) passes within
    /// <see cref="RepeatRadius"/> of the enemies, or ends there (<see cref="RouteMeetsContact"/> per leg). The leg the bot
    /// is walking now can be clear while a later one crosses them. Pure.
    /// </summary>
    public static bool PathMeetsContact(Vector2 bot, System.Collections.Generic.IReadOnlyList<Vector2> route, Vector2 centre)
    {
        Vector2 from = bot;
        foreach (Vector2 point in route ?? [])
        {
            if (RouteMeetsContact(from, point, centre))
                return true;
            from = point;
        }
        return false;
    }

    /// <summary>
    /// #766 step 2 (review of #970): a capped bot seeing the same enemies again is stopped when it is closing on them: within
    /// <see cref="BackOffDistance"/> of their centre and walking toward them (its next point lies on their side of it, on or
    /// past them). The cap ends the wait, never the distance. Pure.
    /// </summary>
    public static bool ClosesOn(Vector2 bot, Vector2? next, Vector2 centre) =>
        next is Vector2 to && Vector2.DistanceSquared(bot, centre) <= (float)BackOffDistance * BackOffDistance &&
        Vector2.Dot(to - bot, centre - bot) > 0;

    /// <summary>
    /// #766 step 2 (third review of #970): whether a retreat point is worth walking to: at least
    /// <see cref="FallBackMinimumWalk"/> from the bot, outside <see cref="RepeatRadius"/> of the enemies, and not by a way that
    /// comes closer to them (<see cref="RouteMeetsContact"/>). Pure.
    /// </summary>
    public static bool FallBackWorth(Vector2 bot, Vector2 point, Vector2 centre) =>
        Vector2.DistanceSquared(bot, point) >= (float)FallBackMinimumWalk * FallBackMinimumWalk &&
        !RouteMeetsContact(bot, point, centre);

    /// <summary>A retreat point nearer than this is no walk: the bot holds where it stands instead.</summary>
    public const int FallBackMinimumWalk = 300;

    /// <summary>#766 step 2: a fall-back walk toward the bot's own keep, portal keep or milegate ends after this long.</summary>
    public const long FallBackMilliseconds = 120_000;

    /// <summary>The line the odds must reach, by boldness (0 to 1; 0.5 when the bot has no personality). Bolder: lower;
    /// never above even odds.</summary>
    public static double LineFor(double boldness) =>
        EvenLine - Math.Max(0, Math.Clamp(boldness, 0, 1) - BoldnessAnchor) * BoldnessSlope;

    /// <summary>Strength of one side: heads (a main healer twice) weighted by level against the other side's level.</summary>
    public static double Strength(int heads, int healers, int level, int otherLevel) =>
        Math.Max(0, heads + Math.Max(0, healers)) * Math.Pow(LevelStep, Math.Clamp(level - otherLevel, -20, 20));

    /// <summary>Our strength over theirs, both sides weighed against each other's average level.</summary>
    public static double Odds(in RvrSightFacts facts)
    {
        int ours = Math.Max(1, facts.Allies);
        int ourLevel = facts.AllyAverageLevel > 0 ? facts.AllyAverageLevel : facts.OwnLevel;
        // The strongest enemy counts for the whole group's level when he towers over it (a grey can't be outnumbered away).
        int theirLevel = Math.Max(facts.EnemyAverageLevel, facts.EnemyTopLevel - 3);
        double theirs = Strength(Math.Max(1, facts.Enemies), facts.EnemyHealers, theirLevel, ourLevel);
        return ours / Math.Max(0.01, theirs);
    }

    /// <summary>
    /// The decision. <paramref name="roll"/> is 0 to 1, held per bot and contact; below the tier's
    /// <see cref="RvrSoloEngage.MistakeChance"/> it flips a close call. Pure.
    /// </summary>
    public static RvrSightDecision Decide(in RvrSightFacts facts, double boldness, RvrSkillTier tier, double roll)
    {
        double line = LineFor(boldness);
        double odds = Odds(facts);
        if (facts.Attacked)
            return new(RvrSightCall.Engage, odds, line, false, "attacked");
        if (facts.Enemies <= 0)
            return new(RvrSightCall.Engage, odds, line, false, "no_enemy");
        int fighters = facts.Fighters > 0 ? facts.Fighters : facts.Allies;
        if (fighters <= 1 && facts.Enemies >= SoloNeverOpensOn)
            return new(RvrSightCall.BackOff, odds, line, false, "solo_outnumbered");
        bool read = odds >= line;
        // The bad call is the one in the report: opening on odds a little short of the line. Never far short.
        bool mistake = !read && line - odds <= MistakeBand && roll < RvrSoloEngage.MistakeChance(tier);
        bool engage = read || mistake;
        return new(engage ? RvrSightCall.Engage : RvrSightCall.BackOff, odds, line, mistake,
            mistake ? "misread" : read ? "odds" : "outmatched");
    }
}
