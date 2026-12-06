using System.Collections.Generic;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS.ServerProperties;

namespace DOL.GS;

// Open-field RvR tactics, work package 4 (docs/RVR-FIELD-1.2.md, "Mind": stances): what the group's stance means for the
// world controller's turn. The threat gate lets a watching, holding, regrouping or retreating group take only an enemy
// that is on it (a bot that is hit always fights back); the travel hold stops a watching group, lets a holding group's
// stragglers catch up, and walks a regrouping group to its rally point to rest there. The rules are RvrEngagement's.
public sealed partial class AutonomousWorldBotController
{
    private long _rvrStanceNextMove;
    private long _rvrStanceRestUntil;
    private Vector3 _rvrStanceRallyRaw;
    private Vector3? _rvrStanceRallySnapped;
    private bool _rvrStanceRallyKnown;
    private long _rvrStanceRallyCheckedAt;

    /// <summary>While a regroup rest owns the bot, the turn's start does not wake it (the rest is kept for this long after each turn).</summary>
    private const long RvrStanceRestKeepMilliseconds = 3_000;

    private static bool RvrStanceSwitchesOn =>
        Properties.RVR_BOT_SIZE_UP || Properties.RVR_BOT_DISENGAGE || Properties.RVR_BOT_REGROUP;

    /// <summary>A regroup rest owns the bot now: the start of the controller turn leaves its rest alone.</summary>
    private bool RvrStanceRestHolds(long now) => now < _rvrStanceRestUntil;

    /// <summary>
    /// Work package 4's part of the frontier threat gate: the noticed targets this bot may take under its group's stance.
    /// A notice is stored first (it opens an encounter), so a group that has just noticed an enemy group watches before
    /// anyone engages. A bot-only group in scope only; the same array for no opinion.
    /// </summary>
    private GameLiving[] RvrStanceGateThreats(BotBrain brain, GameBot bot, GameLiving[] visible)
    {
        if (visible == null || visible.Length == 0 || bot?.Group == null || !RvrStanceSwitchesOn || brain?.RvrTacticsActive() != true ||
            !RvrPlayerGroupProfile.PlanMoves(brain.RvrTacticsProfileNow()))
            return visible;
        using var aiProfile = AiProfile.Scope(AiSystem.RvrTactics);
        long now = GameLoop.GameLoopTime;
        RvrGroupState state = RvrEngagementRuntime.NoteNoticed(bot, now);
        RvrFightBoard board = RvrFightBoards.Get(bot);
        if (board == null)
            return visible;
        RvrEngagementRuntime.Observe(bot, board, now);
        RvrStance stance = RvrEngagementRuntime.CurrentStance(board, state, now);
        bool hit = RvrEngagementRuntime.Hit(bot, now);
        List<GameLiving> kept = null;
        for (int i = 0; i < visible.Length; i++)
        {
            GameLiving target = visible[i];
            bool allowed = RvrEngagement.MayTakeTarget(stance, hit, RvrEnemyUponGroup(bot, target)) &&
                           (hit || !brain.RvrStanceLeashed(target, now));
            if (!allowed && kept == null)
            {
                kept = new List<GameLiving>(visible.Length);
                for (int j = 0; j < i; j++)
                    kept.Add(visible[j]);
            }
            else if (allowed && kept != null)
                kept.Add(target);
        }
        return kept == null ? visible : kept.ToArray();
    }

    /// <summary>The enemy is on the group: it targets the bot, a member or a member's pet, or it is within 350 units.</summary>
    private static bool RvrEnemyUponGroup(GameBot bot, GameLiving enemy)
    {
        if (enemy == null)
            return false;
        if (enemy.TargetObject is GameLiving victim && (victim == bot || bot.Group != null && victim.Group == bot.Group ||
                victim is GameNPC { Brain: IControlledBrain pet } && pet.GetLivingOwner() is { } owner &&
                (owner == bot || bot.Group != null && owner.Group == bot.Group)))
            return true;
        return bot.IsWithinRadius(enemy, RvrEngagement.UponGroupRadius);
    }

    /// <summary>
    /// Work package 4's travel hold: true when the group's stance owns this turn. Observe: stand and watch. Hold: those
    /// with the group wait for the rest (the stragglers keep following). Regroup: walk to the rally point and rest there.
    /// A bot that is fighting or was just hit is never held; the coordinator's own casualty regroup comes first.
    /// </summary>
    private bool RvrStanceTravelHold(BotBrain brain, GameBot bot)
    {
        if (brain == null || bot?.Group == null || !(Properties.RVR_BOT_SIZE_UP || Properties.RVR_BOT_REGROUP) ||
            _groupDirective?.Phase == "Regrouping")
            return false;
        long now = GameLoop.GameLoopTime;
        if (bot.InCombat || bot.IsAttacking || brain.HasAggro || RvrEngagementRuntime.Hit(bot, now))
            return false;
        using var aiProfile = AiProfile.Scope(AiSystem.RvrTactics);
        RvrFightBoard board;
        if (RvrEngagementRuntime.NeedsUpkeep(bot, now))
        {
            RvrEngagementRuntime.EnsureFacts(bot);
            board = RvrFightBoards.Get(bot);
        }
        else
            board = RvrFightBoards.Peek(bot);
        if (board?.Plan == null)
            return false;
        RvrEngagementRuntime.Observe(bot, board, now);
        switch (board.Plan.Stance)
        {
            case RvrStance.Observe when Properties.RVR_BOT_SIZE_UP:
                RvrStanceStop(bot);
                if (board.EnemyCentroid is { } enemy)
                    bot.TurnTo((int)enemy.X, (int)enemy.Y);
                SetRvrStatus(bot, "Watching the enemy", "Sizing up",
                    $"Counting heads before joining: {board.Enemy.Count} enemies{(board.ThirdPartyFight ? ", two other realms fighting" : string.Empty)}");
                return true;
            case RvrStance.Hold when Properties.RVR_BOT_REGROUP:
                if (Vector2.Distance(new(bot.X, bot.Y), new(board.FriendlyCentroid.X, board.FriendlyCentroid.Y)) > RvrEngagement.HoldRadius)
                    return false;   // a straggler: the formation follow brings it in
                RvrStanceStop(bot);
                SetRvrStatus(bot, "Holding for the group", "Staying together", "Members are strung out; waiting for the rest");
                return true;
            case RvrStance.Regroup when Properties.RVR_BOT_REGROUP:
                return RvrStanceRegroupTurn(brain, bot, board, now);
            default:
                return false;
        }
    }

    private static void RvrStanceStop(GameBot bot)
    {
        AutonomousGroupFormationFollow.Release(bot);
        if (bot.IsMovingOnPath || bot.IsMoving)
        {
            bot.StopMovingOnPath();
            bot.StopMoving();
        }
    }

    private bool RvrStanceRegroupTurn(BotBrain brain, GameBot bot, RvrFightBoard board, long now)
    {
        RvrFightPlan plan = board.Plan;
        // #766: with no retreat point the group meets where most of it stands, not at the mean of everyone.
        Vector3 rally = plan.RallyPoint is { } point && plan.RallyRegion == bot.CurrentRegionID ? point : board.FriendlyMainBody;
        // #766: null when the rally has no floor or no walk from here: the bot rests where it stands instead of pathing
        // to it every 3 s (each NoPathFound counted against its route; three dropped its goal).
        Vector3? walkTo = RvrStanceSnapRally(bot, rally, now);
        float distance = walkTo is Vector3 target ? Vector2.Distance(new(bot.X, bot.Y), new(target.X, target.Y)) : 0;
        if (walkTo is Vector3 to && distance > RvrEngagement.RallyArriveRadius)
        {
            bool moving = bot.IsMoving || bot.IsMovingOnPath;
            if (!moving || now >= _rvrStanceNextMove)
            {
                _rvrStanceNextMove = now + 3_000;
                if (bot.IsRecoveryResting)
                    bot.WakeRecoveryRest();
                moving = IssuePath(bot, to);
            }
            if (moving)
            {
                SetRvrStatus(bot, "Regrouping", "Meeting the group", $"Rally point {(int)distance} away");
                return true;
            }
            // no way there: rest where it stands
        }
        RvrStanceStop(bot);
        if (brain.CheckHeals())
            return true;
        bool full = AutonomousRestPolicy.IsFullyRecovered(bot.HealthPercent, bot.ManaPercent, bot.EndurancePercent, bot.MaxMana > 0);
        if (full)
            bot.WakeRecoveryRest();
        else if (!BotRestRecovery.BlocksRest(bot))
        {
            bot.BeginRecoveryRest();
            _rvrStanceRestUntil = now + RvrStanceRestKeepMilliseconds;
        }
        SetRvrStatus(bot, "Regrouping", "Resting with the group",
            $"At the rally point: HP {bot.HealthPercent}% • power {bot.ManaPercent}% • endurance {bot.EndurancePercent}%");
        AutonomousBotBodyLanguage.Idle(bot, BodySpot.Resting, default);
        return true;
    }

    /// <summary>
    /// #766: the rally point on the navigation mesh of its own zone (AutonomousGoalSnap: the pick box, then the wider boxes),
    /// walkable from the bot when both stand in one zone (AutonomousGoalSnap.IsReachableFrom); null when it has no floor or
    /// no walk (RvrRegroupRally.Target). The point itself without a navmesh. Kept while the rally stays within
    /// <see cref="RvrRegroupRally.SameRally"/> for <see cref="RvrRegroupRally.RecheckMilliseconds"/>.
    /// </summary>
    private Vector3? RvrStanceSnapRally(GameBot bot, Vector3 rally, long now)
    {
        if (_rvrStanceRallyKnown && RvrRegroupRally.Keeps(_rvrStanceRallyRaw, rally, _rvrStanceRallyCheckedAt, now))
            return _rvrStanceRallySnapped;
        var nav = PathfindingProvider.Instance;
        Region region = bot.CurrentRegion;
        Zone zone = region?.GetZone((int)rally.X, (int)rally.Y);
        Vector3? walkTo;
        if (nav == null || !nav.IsAvailable || zone == null || !nav.HasNavmesh(zone))
            walkTo = rally;
        else
        {
            AutonomousGoalSnap.Outcome outcome = AutonomousGoalSnap.TrySnap(nav, zone, rally,
                p => region.GetZone((int)p.X, (int)p.Y) == zone, out Vector3 floor);
            Vector3 current = new(bot.X, bot.Y, bot.Z);
            bool reachable = outcome is AutonomousGoalSnap.Outcome.NoFloor ||
                AutonomousGoalSnap.IsReachableFrom(nav, bot.CurrentZone == zone ? zone : null, current, floor);
            walkTo = RvrRegroupRally.Target(outcome, rally, floor, reachable);
        }
        _rvrStanceRallyKnown = true;
        _rvrStanceRallyRaw = rally;
        _rvrStanceRallyCheckedAt = now;
        _rvrStanceRallySnapped = walkTo;
        return walkTo;
    }
}

/// <summary>
/// #766: where a regrouping member walks. rc.3 (1226c04e6f56): 5,923 of region 200's 7,776 route recoveries (and 3,712 of
/// region 1's, 2,714 of region 100's) were aimed at a regroup rally or retreat point; 1,979 of the 2,004 region-200
/// regroup-only rallies lay more than 512 above or below every floor of their column. The regroup turn snapped the rally
/// only in the bot's own zone and pathed to the raw point when that failed, every 3 s. Pure.
/// </summary>
public static class RvrRegroupRally
{
    /// <summary>A rally that moved less than this keeps its last answer.</summary>
    public const float SameRally = 256f;
    /// <summary>The answer is checked again after this long (members move, a walk opens).</summary>
    public const long RecheckMilliseconds = 5_000;

    /// <summary>The point to walk to: the rally on the mesh, or its floor in the wider boxes when the bot can walk there;
    /// null when there is no floor or no walk (the bot rests where it stands).</summary>
    public static Vector3? Target(AutonomousGoalSnap.Outcome outcome, Vector3 rally, Vector3 floor, bool reachable) => outcome switch
    {
        AutonomousGoalSnap.Outcome.OnMesh => reachable ? rally : null,
        AutonomousGoalSnap.Outcome.Snapped => reachable ? floor : null,
        _ => null,
    };

    /// <summary>Whether the last answer still stands for this rally.</summary>
    public static bool Keeps(Vector3 lastRally, Vector3 rally, long checkedAt, long now) =>
        now - checkedAt < RecheckMilliseconds &&
        Vector2.DistanceSquared(new(lastRally.X, lastRally.Y), new(rally.X, rally.Y)) <= SameRally * SameRally;
}
