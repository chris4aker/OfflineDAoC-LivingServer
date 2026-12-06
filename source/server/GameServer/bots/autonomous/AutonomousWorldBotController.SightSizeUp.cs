using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS.ServerProperties;

namespace DOL.GS;

// #662 (owner decision 2026-11-26): a solo or duo gamebot sizes up a fight when enemies come into its perception range, and
// opens or backs off (RvrSightSizeUp). Backing off: it walks out of range, waits nearby, calls its close friends, then goes
// back to what it was doing. Each decision is a log row.
public sealed partial class AutonomousWorldBotController
{
    private long _sightHoldUntil;
    private Vector3? _sightBackOffPoint;
    // #766: the back-off walk ordered for this hold (kept after a failed walk clears _sightBackOffPoint), so its own failure
    // is never charged to the route the hold paused.
    private Vector3? _sightBackOffOrder;
    private RvrSightCall? _sightLastCall;
    private long _sightLastLogTick = long.MinValue / 2;
    private int _sightRepaths;
    // #766 part 2: the last contact backed off from (its enemies' centre, how many, when), so a repeat on it is quiet; and
    // the running hold's start and kind, for the resume row. _sightFreshTick is the last fresh back-off's time: quiet
    // repeats keep it, so the resume row's sinceFreshSeconds= measures a whole chain of holds on one contact.
    private Vector2? _sightContactCentre;
    private int _sightContactEnemies, _sightRepeats;
    private long _sightContactTick, _sightHoldStarted, _sightFreshTick;
    private bool _sightHoldQuiet;
    private string _sightRollKey;
    // #766 step 2: the hold on the remembered contact ran its cap, so a repeat on it no longer holds or stops the bot (it
    // still doesn't open on them); and the fall-back walk toward the bot's own keep, portal keep or milegate.
    private bool _sightCapped;
    private Vector3[] _sightFallBack;
    private int _sightFallBackIndex;
    private long _sightFallBackUntil;
    private string _sightResumeNext;
    // #766 step 2 (review of #970): the RvR objective given up at a cap (its id and place), kept out of the bot's picks for
    // AutonomousFailedGoalMemory.CooldownMilliseconds, so it doesn't plan the same route again after the fall-back.
    private string _sightAvoidId;
    private ushort _sightAvoidRegion;
    private Vector2 _sightAvoidAt;
    private long _sightAvoidUntil;
    // Where a capped bot falls back to (RvrRetreatPoint); a field so a test can stand in for the world's keeps.
    private Func<GameBot, Vector3, Vector3, RvrRetreatChoice> _sightRetreatChoice = DefaultSightRetreatChoice;
    private static readonly Func<GameBot, Vector3, Vector3, RvrRetreatChoice> DefaultSightRetreatChoice =
        (bot, here, enemies) => RvrRetreatPoint.ChooseFor(bot, bot.CurrentRegionID, bot.Realm, here, enemies);

    /// <summary>Whether this bot sizes up a fight on sight: an autonomous gamebot (never a companion) in the frontier or a
    /// battleground (keep assaults included), with bot_rvr_sight_size_up on; alone, or a duo the stance machine doesn't
    /// cover (RvrSightSizeUp.CoversParty).</summary>
    internal static bool SightSizeUpApplies(GameBot bot, BotBrain brain)
    {
        if (!Properties.BOT_RVR_SIGHT_SIZE_UP || bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper ||
            bot.IsHiredCompanion || bot.IsPlayerLedGroup ||
            !(bot.CurrentRegionID is 1 or 100 or 200 || BattlegroundBrackets.IsBattlegroundRegion(bot.CurrentRegionID)))
            return false;
        int members = bot.Group?.MemberCount ?? 1;
        // #600 step 3: a group at a keep fight (siege fighters, defenders) fights on there (owner 101B): no size-up fall-back.
        return RvrSightSizeUp.CoversParty(members, members >= 2 && RvrStanceSwitchesOn && brain?.RvrTacticsActive() == true &&
            RvrKeepFight.SizesUpOnSight(brain.RvrTacticsProfileNow()) && RvrPlayerGroupProfile.PlanMoves(brain.RvrTacticsProfileNow()));
    }

    /// <summary>The same roll for a bot and its contact for a minute, so the call does not flicker scan to scan.</summary>
    private double SightRoll(GameBot bot, GameLiving nearest) =>
        RvrRoamCircuits.Roll(_sightRollKey ??= $"sight|{bot.DatabaseID}", nearest.ObjectID * 1_000L + GameLoop.GameLoopTime / 60_000);

    /// <summary>A realm-mate who would really fight beside the bot: its group, its warband or a bond friend.</summary>
    private static bool FightsBeside(GameBot bot, GameBot mate, GameLiving[] warband) =>
        mate.Group != null && mate.Group == bot.Group || warband != null && Array.IndexOf(warband, mate) >= 0 ||
        AutonomousBotBonds.On && AutonomousBotBonds.ScoreBetween(mate, bot) is int score && AutonomousBotBonds.IsFriend(score);

    private static RvrSightFacts SightFacts(GameBot bot, GameLiving[] enemies, int count)
    {
        int allies = 1, allyLevels = bot.Level, fighters = 1;
        GameLiving[] warband = RealmWarbandSupport.Get(bot)?.Members;
        foreach (GamePlayer player in bot.GetPlayersInRadius(RvrSightSizeUp.AllyRadius))
            if (player.IsAlive && player.Realm == bot.Realm) { allies++; fighters++; allyLevels += player.Level; }
        foreach (GameNPC npc in bot.GetNPCsInRadius(RvrSightSizeUp.AllyRadius))
            if (npc is GameBot mate && mate != bot && mate.IsAlive && mate.Realm == bot.Realm)
            {
                allies++;
                allyLevels += mate.Level;
                if (FightsBeside(bot, mate, warband)) fighters++;
            }
        int levels = 0, top = 0, healers = 0;
        bool attacked = false;
        for (int i = 0; i < count; i++)
        {
            GameLiving enemy = enemies[i];
            levels += enemy.Level;
            top = Math.Max(top, enemy.Level);
            if (MainHealer(enemy)) healers++;
            attacked |= FiringOnRealm(bot, enemy);
        }
        return new RvrSightFacts
        {
            OwnLevel = bot.Level,
            Allies = allies,
            Fighters = fighters,
            AllyAverageLevel = allyLevels / allies,
            Enemies = count,
            EnemyHealers = healers,
            EnemyAverageLevel = count == 0 ? 0 : levels / count,
            EnemyTopLevel = top,
            Attacked = attacked,
        };
    }

    /// <summary>
    /// Hook: TryEngageFrontierThreat, right after perception. The noticed targets this bot may open on: all of them, or
    /// none when it sizes the fight up and backs off. Bots this rule doesn't cover get the same array.
    /// </summary>
    private GameLiving[] SightSizeUpGate(BotBrain brain, GameBot bot, GameLiving[] perceived, long now)
    {
        if (perceived.Length == 0 || !SightSizeUpApplies(bot, brain))
            return perceived;
        // The enemy people (players and gamebots) and the nearest, in one pass with no allocation unless one is found.
        GameLiving nearest = null;
        int nearestDistance = int.MaxValue, count = 0;
        GameLiving[] people = null;
        foreach (GameLiving target in perceived)
        {
            if (target is not (GamePlayer or GameBot))
                continue;
            people ??= new GameLiving[perceived.Length];
            people[count++] = target;
            int distance = bot.GetDistanceTo(target);
            if (distance < nearestDistance) { nearestDistance = distance; nearest = target; }
        }
        if (count == 0)
            return perceived;
        using var profile = AiProfile.Scope(AiSystem.RvrTactics);
        RvrSightFacts facts = SightFacts(bot, people, count);
        double boldness = AutonomousRvrPerception.Boldness(
            AutonomousBotPersonality.Applies(bot) ? AutonomousBotPersonality.For(bot) : null);
        RvrSkillTier tier = RvrFightBoards.DefaultSkillTier(bot);
        RvrSightDecision decision = RvrSightSizeUp.Decide(facts, boldness, tier, SightRoll(bot, nearest));
        if (_sightLastCall != decision.Call || now - _sightLastLogTick >= RvrSightSizeUp.RelogMilliseconds)
        {
            _sightLastCall = decision.Call;
            _sightLastLogTick = now;
            if (Log.IsInfoEnabled)
                Log.Info($"RVR_SIGHT_SIZE_UP bot={bot.Name} id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                         $"region={bot.CurrentRegionID} level={bot.Level} allies={facts.Allies} fighters={facts.Fighters} allyLevel={facts.AllyAverageLevel} " +
                         $"enemies={facts.Enemies} healers={facts.EnemyHealers} enemyLevel={facts.EnemyAverageLevel} " +
                         $"enemyTop={facts.EnemyTopLevel} nearest={(int)bot.GetDistanceTo(nearest)} odds={decision.Odds:0.00} " +
                         $"line={decision.Line:0.00} boldness={boldness:0.00} tier={tier} mistake={decision.Mistake} " +
                         $"reason={decision.Reason} call={(decision.Call == RvrSightCall.Engage ? "engage" : "back_off")}");
        }
        if (decision.Call == RvrSightCall.Engage)
        {
            EndSightFallBack(bot, now);
            EndSightHold(bot, "engage", now);
            return perceived;
        }
        StartSightBackOff(bot, people.AsSpan(0, count).ToArray(), nearest, now);
        return [];
    }

    private void StartSightBackOff(GameBot bot, GameLiving[] enemies, GameLiving nearest, long now)
    {
        Vector2 centre = EnemyCentre(enemies);
        bool repeat = RvrSightSizeUp.IsRepeat(_sightContactCentre, _sightContactEnemies, _sightContactTick, now, centre, enemies.Length);
        // #766 step 2: the hold on this contact already ran its cap: a repeat on it neither holds nor stops the bot (it is
        // walking a route clear of them, or falling back); it still doesn't open on them.
        if (_sightCapped && repeat)
        {
            _sightContactTick = now;
            // Review of #970: the cap ends the wait, never the distance. A bot walking toward them inside the back-off
            // distance (a new destination past them) turns away: its way meets the contact, as at the cap.
            if (_sightFallBack == null && _sightHoldUntil == 0 &&
                RvrSightSizeUp.ClosesOn(new(bot.X, bot.Y), SightNextPoint(), centre))
                TurnAwayFromContact(bot, centre, now);
            return;
        }
        (long until, bool fresh) = RvrSightSizeUp.Rearm(now, _sightHoldUntil);
        _sightHoldUntil = until;
        // A re-arm while holding is just that, unless the hold is a quiet one and this is new sight (more enemies, another
        // place): the bot stands at notice range, so it backs off now as a fresh call would.
        if (!fresh && !(_sightHoldQuiet && !repeat))
            return;
        _sightRepaths = 0;
        _sightBackOffOrder = null;
        _sightHoldStarted = now;
        // #766 part 2: the same contact again within the cooldown (its route walked it back to them): no new walk, call or
        // row. The bot stops and keeps its distance where it stands; it still doesn't open on them. The memory slides with
        // each repeat, but keeps the first call's place and count, so the contact can't creep or grow into a repeat.
        if (repeat)
        {
            _sightContactTick = now;
            _sightRepeats++;
            _sightHoldQuiet = true;
            _sightBackOffPoint = null;
            bot.StopAttack();
            bot.StopMovingOnPath();
            bot.StopMoving();
            return;
        }
        // New sight: the cap and any fall-back belong to the old contact.
        _sightCapped = false;
        EndSightFallBack(bot, now);
        _sightContactCentre = centre;
        _sightContactEnemies = enemies.Length;
        _sightContactTick = now;
        _sightFreshTick = now;
        _sightRepeats = 0;
        _sightHoldQuiet = false;
        _sightBackOffPoint = SightBackOffPoint(bot, enemies, nearest);
        int called = CallSightFriends(bot, enemies, now);
        if (_sightBackOffPoint is Vector3 point)
        {
            bot.StopAttack();
            _sightBackOffOrder = point;
            bot.PathTo(point, bot.MaxSpeed);
        }
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_SIGHT_BACK_OFF bot={bot.Name} id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                     $"region={bot.CurrentRegionID} enemies={enemies.Length} nearest={(int)bot.GetDistanceTo(nearest)} " +
                     $"to={(_sightBackOffPoint is Vector3 p ? $"{(int)p.X},{(int)p.Y},{(int)p.Z}" : "none")} " +
                     $"waitSeconds={RvrSightSizeUp.WaitMilliseconds / 1000} called={called}");
    }

    private static Vector2 EnemyCentre(GameLiving[] enemies)
    {
        Vector2 centre = Vector2.Zero;
        foreach (GameLiving enemy in enemies)
            centre += new Vector2(enemy.X, enemy.Y);
        return enemies.Length == 0 ? centre : centre / enemies.Length;
    }

    /// <summary>A walkable point straight away from the enemies, past <see cref="RvrSightSizeUp.BackOffDistance"/> from the
    /// nearest; null when the mesh has none (the bot then just holds where it is).</summary>
    private static Vector3? SightBackOffPoint(GameBot bot, GameLiving[] enemies, GameLiving nearest)
    {
        var nav = PathfindingProvider.Instance;
        if (nav?.IsAvailable != true || !nav.HasNavmesh(bot.CurrentZone))
            return null;
        Vector2 centre = EnemyCentre(enemies);
        Vector2 away = new Vector2(bot.X, bot.Y) - centre;
        away = away.LengthSquared() < 1 ? new Vector2(1, 0) : Vector2.Normalize(away);
        float step = Math.Max(500, RvrSightSizeUp.BackOffDistance - bot.GetDistanceTo(nearest) + 200);
        foreach (float turn in new[] { 0f, 0.5f, -0.5f, 1f, -1f })
        {
            Vector2 direction = Vector2.Transform(away, Matrix3x2.CreateRotation(turn));
            Vector3 raw = new(bot.X + direction.X * step, bot.Y + direction.Y * step, bot.Z);
            if (nav.GetClosestPoint(bot.CurrentZone, raw, 256, 256, 1024, nav.DefaultFilters) is Vector3 floor)
                return floor;
        }
        return null;
    }

    /// <summary>
    /// The close friends hear of the enemies, through the RvR spot memory every gamebot already reads: its group or warband
    /// mates and its bond friends (AutonomousBotBonds), realm-mates within the spotter radius who may answer a call. Each
    /// then notices the enemies after its own reaction delay and sizes the fight up itself. Returns how many were told.
    /// </summary>
    private static int CallSightFriends(GameBot bot, GameLiving[] enemies, long now)
    {
        RvrAwarenessProfile profile = RvrProfile();
        GameLiving[] warband = RealmWarbandSupport.Get(bot)?.Members;
        int told = 0;
        foreach (GameNPC npc in bot.GetNPCsInRadius((ushort)profile.SpotterRadius))
        {
            if (npc is not GameBot mate || mate == bot || !mate.IsAlive || !CanHearRvrCall(mate, bot) || !MayAnswerRvrCall(mate) ||
                !FightsBeside(bot, mate, warband))
                continue;
            int delay = RvrReactionDelay(mate, profile);
            bool news = false;
            foreach (GameLiving enemy in enemies)
                news |= RvrPerceptionMemory.Alert(mate.DatabaseID, RvrTargetKey(enemy), now, delay);
            if (news) told++;
        }
        return told;
    }

    /// <summary>
    /// Called by BotBrain after the threat scan: true while this bot is backing off or waiting nearby (it owns the turn, so
    /// its route doesn't walk it back into the enemies). The hold ends when it is attacked (it fights back), after the wait,
    /// or when the rule no longer covers it; then it goes back to what it was doing.
    /// </summary>
    internal bool HoldsForSightSizeUp(BotBrain brain)
    {
        GameBot bot = brain?.BotBody;
        long now = GameLoop.GameLoopTime;
        if (bot == null)
            return false;
        if (_sightFallBack != null)
            return FollowSightFallBack(bot, brain, now);
        if (_sightHoldUntil == 0)
            return false;
        string resume = RvrSightSizeUp.HoldStep(now, _sightHoldUntil, bot.IsAlive,
            bot.InCombat || brain.HasAggro || GroupMateInCombat(bot), SightSizeUpApplies(bot, brain));
        if (resume != null)
        {
            EndSightHold(bot, resume, now);
            return false;
        }
        // #766 step 2: the hold on this contact has run its cap (a capped bot's own standing hold has no second cap).
        if (!_sightCapped && RvrSightSizeUp.CapReached(now, _sightFreshTick, SightHoldCap(bot)))
            return CapSightHold(bot, now);
        // #766: a back-off walk the mover could not path ends here: the bot holds where it stands instead of ordering the same
        // walk again, and the failure stays with the hold (it is not the paused route's).
        if (TakeBackOffFailure(bot))
            _sightBackOffPoint = null;
        if (_sightBackOffPoint is Vector3 point && !bot.IsMoving &&
            Vector2.Distance(new(bot.X, bot.Y), new(point.X, point.Y)) > 150 && _sightRepaths < 3)
        {
            _sightRepaths++;
            bot.PathTo(point, bot.MaxSpeed);
        }
        return true;
    }

    /// <summary>#766: consumes a pending mover failure that belongs to this hold's back-off walk; true when there was one.
    /// Any other failure stays pending for the route's own recovery.</summary>
    private bool TakeBackOffFailure(GameBot bot)
    {
        if (!bot.PeekAutonomousPathFailure(out Vector3 failed) || !RvrSightSizeUp.FailureIsBackOffs(_sightBackOffOrder, failed))
            return false;
        bot.TryConsumeAutonomousPathFailure(out _, out _);
        return true;
    }

    /// <summary>A member of the bot's group (a duo's partner) is in a fight: the hold ends, and the bot fights back.</summary>
    private static bool GroupMateInCombat(GameBot bot)
    {
        Group group = bot.Group;
        if (group == null)
            return false;
        foreach (GameLiving member in group.GetMembersInTheGroup())
            if (member != bot && member.IsAlive && (member.InCombat || member.IsAttacking))
                return true;
        return false;
    }

    /// <summary>#766 step 2: this bot's cap: by its skill tier, or a hidden stealther's, with its own jitter.</summary>
    private static long SightHoldCap(GameBot bot) =>
        RvrSightSizeUp.HoldCapMilliseconds(RvrFightBoards.DefaultSkillTier(bot), bot.IsStealthed,
            RvrRoamCircuits.Roll($"sightcap|{bot.DatabaseID}", 0));

    /// <summary>
    /// #766 step 2 (the owner's answer, 2026-11-27): the hold ran its cap. The bot never walks on into the enemies: when its
    /// route's destination lies at the contact or the way there passes it (RvrSightSizeUp.RouteMeetsContact), it gives that
    /// destination up (the failed-goal memory, so its next pick is another one) and falls back toward its own keep, portal
    /// keep or milegate along the planner's walk (RvrRetreatPoint); with no such place in reach it only picks anew.
    /// Otherwise it resumes. Either way a repeat on this contact no longer holds it. True while the fall-back owns the turn.
    /// </summary>
    private bool CapSightHold(GameBot bot, long now)
    {
        Vector3 here = new(bot.X, bot.Y, bot.Z);
        Vector2 centre = _sightContactCentre ?? new Vector2(bot.X, bot.Y);
        string next = "resume";
        // Review of #970: the whole remaining route, not only the leg being walked (for keep travel that is one leg).
        if (RvrSightSizeUp.PathMeetsContact(new(here.X, here.Y), SightRemainingRoute(bot), centre))
        {
            GiveUpCappedDestination(bot, now);
            next = TryStartSightFallBack(bot, centre, now) ? "fall_back" : "new_destination";
        }
        _sightCapped = true;
        _sightResumeNext = next;
        EndSightHold(bot, "cap", now);
        return _sightFallBack != null;
    }

    /// <summary>#766 step 2: starts the fall-back toward the bot's own keep, portal keep or milegate (RvrRetreatPoint), when
    /// one is in reach, else to its other retreat point: back the way it came, its bindstone, or straight away from them
    /// (third review of #970). True when it did; false only when that point is no walk at all
    /// (<see cref="RvrSightSizeUp.FallBackWorth"/>).</summary>
    private bool TryStartSightFallBack(GameBot bot, Vector2 centre, long now)
    {
        Vector3 here = new(bot.X, bot.Y, bot.Z);
        RvrRetreatChoice choice = _sightRetreatChoice(bot, here, new Vector3(centre.X, centre.Y, here.Z));
        if (!RvrSightSizeUp.FallBackWorth(new(here.X, here.Y), new(choice.Point.X, choice.Point.Y), centre))
            return false;
        _sightFallBack = choice.Route.IsDefaultOrEmpty ? [choice.Point] : choice.Route.ToArray();
        _sightFallBackIndex = 0;
        _sightFallBackUntil = now + RvrSightSizeUp.FallBackMilliseconds;
        return true;
    }

    /// <summary>
    /// #766 step 2 (re-review of #970): a capped bot walking back toward the same enemies inside the back-off distance. A
    /// plain stop lasted one think: nothing owned the turn and the route walked it on. Now it gives the destination up (as
    /// at the cap) and falls back toward a friendly place or its other retreat point, which owns the turn; with no point to
    /// walk to it stands in a quiet hold that the brain sees (HoldsForSightSizeUp) for the wait (30 s), or until it is
    /// attacked. Logs
    /// RVR_SIGHT_TURN_AWAY.
    /// </summary>
    private void TurnAwayFromContact(GameBot bot, Vector2 centre, long now)
    {
        bot.StopMovingOnPath();
        bot.StopMoving();
        GiveUpCappedDestination(bot, now);
        ResetRouteOrderState();
        bool fallBack = TryStartSightFallBack(bot, centre, now);
        if (!fallBack)
        {
            _sightHoldUntil = now + RvrSightSizeUp.WaitMilliseconds;
            _sightHoldStarted = now;
            _sightHoldQuiet = true;
            _sightBackOffPoint = null;
        }
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_SIGHT_TURN_AWAY bot={bot.Name} id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                     $"region={bot.CurrentRegionID} toContact={(int)Vector2.Distance(new(bot.X, bot.Y), centre)} " +
                     $"next={(fallBack ? "fall_back" : "hold")}");
    }

    /// <summary>
    /// #766 step 2 (re-review of #970): a pick whose straight way runs through the enemies a capped bot is keeping clear of
    /// (the remembered contact, while it is still being seen) is not taken.
    /// </summary>
    private bool SightContactBlocks(GameBot bot, ushort region, int x, int y, long now) =>
        _sightCapped && _sightContactCentre is Vector2 contact && bot != null && region == bot.CurrentRegionID &&
        now - _sightContactTick < RvrSightSizeUp.RepeatCooldownMilliseconds &&
        RvrSightSizeUp.RouteMeetsContact(new(bot.X, bot.Y), new(x, y), contact);

    /// <summary>#766 step 2: the rest of the bot's walk, in order: the keep route's remaining points, else the leg it was
    /// sent on; then its RvR objective's own place.</summary>
    private List<Vector2> SightRemainingRoute(GameBot bot)
    {
        var route = new List<Vector2>();
        if (_keepTravelPoints != null && _keepTravelIndex < _keepTravelPoints.Length)
            for (int i = _keepTravelIndex; i < _keepTravelPoints.Length; i++)
                route.Add(new(_keepTravelPoints[i].X, _keepTravelPoints[i].Y));
        else if (_issuedRouteDestination is Vector3 leg)
            route.Add(new(leg.X, leg.Y));
        if (_rvrDestination is { } objective && objective.RegionId == bot.CurrentRegionID)
            route.Add(new(objective.X, objective.Y));
        return route;
    }

    /// <summary>Where the bot is walking now: its fall-back waypoint, its keep route's next point, or its issued leg.</summary>
    private Vector2? SightNextPoint() =>
        _sightFallBack != null && _sightFallBackIndex < _sightFallBack.Length
            ? new Vector2(_sightFallBack[_sightFallBackIndex].X, _sightFallBack[_sightFallBackIndex].Y)
            : _keepTravelPoints != null && _keepTravelIndex < _keepTravelPoints.Length
                ? new Vector2(_keepTravelPoints[_keepTravelIndex].X, _keepTravelPoints[_keepTravelIndex].Y)
                : _issuedRouteDestination is Vector3 leg ? new Vector2(leg.X, leg.Y) : null;

    /// <summary>
    /// #766 step 2 (review of #970): gives up the destination whose way runs through the contact. An RvR objective (a keep
    /// too, which a route give-up never drops) is dropped, kept out of this bot's picks for the failed-goal cooldown
    /// (<see cref="SightAvoids"/>), and a lone bot's or warband leader's force leaves that objective's event; the keep
    /// route is cleared, so the bot plans anew instead of walking the same route after the fall-back. A camp is abandoned.
    /// </summary>
    private void GiveUpCappedDestination(GameBot bot, long now)
    {
        if (_rvrDestination is { } objective)
        {
            Vector3 at = new(objective.X, objective.Y, objective.Z);
            NoteRouteGiveUp(bot, at, _issuedRouteDestination ?? at);
            _sightAvoidId = objective.Id;
            _sightAvoidRegion = objective.RegionId;
            _sightAvoidAt = new(objective.X, objective.Y);
            _sightAvoidUntil = now + AutonomousFailedGoalMemory.CooldownMilliseconds;
            if (IsRvrForceWriter(bot))
                AutonomousRvrEventLayer.RemoveForce(RvrForceId(bot));
            _rvrDestination = null;
            _rvrApproachDestination = null;
            _keepTravelKey = null; _keepTravelPoints = null; _keepPlanning = null; _keepHop = null;
            _nextRvrPlanReview = 0;
        }
        else if (_issuedRouteDestination is Vector3 destination)
            NoteRouteGiveUp(bot, destination, destination);
        if (_camp != null)
            AbandonCamp(bot, "Enemies held the way to this camp past the size-up cap");
    }

    /// <summary>#766 step 2: an RvR pick the bot gave up at a cap (the same id, or a pick at its place) while the cooldown
    /// runs.</summary>
    private bool SightAvoids(string id, ushort region, int x, int y, long now) =>
        _sightAvoidId != null && now < _sightAvoidUntil &&
        (id == _sightAvoidId || region == _sightAvoidRegion &&
         Vector2.DistanceSquared(new(x, y), _sightAvoidAt) <= AutonomousFailedGoalMemory.Radius * AutonomousFailedGoalMemory.Radius);

    /// <summary>
    /// #766 step 2: one turn of the fall-back walk, waypoint by waypoint (RvrRetreatPoint.WaypointReach). It ends at the last
    /// waypoint, after <see cref="RvrSightSizeUp.FallBackMilliseconds"/>, when the walk fails, when the bot dies, or when it
    /// or its group is in a fight (it fights back). True while it owns the turn.
    /// </summary>
    private bool FollowSightFallBack(GameBot bot, BotBrain brain, long now)
    {
        Vector3[] route = _sightFallBack;
        bool failed = TakeBackOffFailure(bot);
        if (!bot.IsAlive || bot.InCombat || brain.HasAggro || GroupMateInCombat(bot) || failed || now >= _sightFallBackUntil)
        {
            EndSightFallBack(bot, now);
            return false;
        }
        while (_sightFallBackIndex < route.Length &&
               Vector2.Distance(new(bot.X, bot.Y), new(route[_sightFallBackIndex].X, route[_sightFallBackIndex].Y)) <=
               RvrRetreatPoint.WaypointReach)
            _sightFallBackIndex++;
        if (_sightFallBackIndex >= route.Length)
        {
            EndSightFallBack(bot, now);
            return false;
        }
        Vector3 waypoint = route[_sightFallBackIndex];
        if (!bot.IsMoving || _sightBackOffOrder != waypoint)
        {
            _sightBackOffOrder = waypoint;
            bot.PathTo(waypoint, bot.MaxSpeed);
        }
        SetRvrStatus(bot, "Falling back", "Enemies hold the way",
            $"Toward a friendly place, waypoint {_sightFallBackIndex + 1}/{route.Length}");
        return true;
    }

    /// <summary>#766 step 2: ends the fall-back walk; the route it paused resumes clean, as after a hold.</summary>
    private void EndSightFallBack(GameBot bot, long now)
    {
        if (_sightFallBack == null)
            return;
        _sightFallBack = null;
        _sightFallBackIndex = 0;
        if (bot != null)
        {
            TakeBackOffFailure(bot);
            _lastRoutePosition = new Vector3(bot.X, bot.Y, bot.Z);
            _lastRouteProgressTick = now;
        }
        _sightBackOffOrder = null;
    }

    private void EndSightHold(GameBot bot, string why, long now)
    {
        // #766 step 2: what a capped bot does next, for the resume row (resume, new_destination or fall_back).
        string next = _sightResumeNext;
        _sightResumeNext = null;
        if (_sightHoldUntil == 0)
            return;
        _sightHoldUntil = 0;
        _sightBackOffPoint = null;
        if (bot != null)
        {
            // #766: the route the hold paused resumes clean. A failed back-off walk is not a failure of the travel goal (the
            // route recovery used to count it, aim its corners at the back-off point and drop the goal after three), and the
            // wait is not a route stall (a bot that could not walk away resumed with a 30-second-old progress clock).
            TakeBackOffFailure(bot);
            _lastRoutePosition = new Vector3(bot.X, bot.Y, bot.Z);
            _lastRouteProgressTick = now;
        }
        _sightBackOffOrder = null;
        if (Log.IsInfoEnabled && bot != null)
            Log.Info($"RVR_SIGHT_RESUME bot={bot.Name} id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                     $"region={bot.CurrentRegionID} why={why} repeat={(_sightHoldQuiet ? "true" : "false")} repeats={_sightRepeats} " +
                     $"heldSeconds={(_sightHoldStarted == 0 ? 0 : Math.Max(0, now - _sightHoldStarted) / 1000)} " +
                     $"sinceFreshSeconds={(_sightFreshTick == 0 ? 0 : Math.Max(0, now - _sightFreshTick) / 1000)}" +
                     (next != null ? $" next={next}" : string.Empty));
        _sightHoldStarted = 0;
        _sightHoldQuiet = false;
    }
}
