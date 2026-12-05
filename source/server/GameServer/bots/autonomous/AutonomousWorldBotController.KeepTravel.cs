using System;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;

namespace DOL.GS;

public sealed partial class AutonomousWorldBotController
{
    private string _keepTravelKey;
    private long _keepTravelGeometry, _keepTravelRetry;
    private int _keepTravelFailures, _keepTravelIndex;
    private Vector3 _keepPlanningOrigin;
    private Vector3? _keepTravelLastPosition;
    private Vector3[] _keepTravelPoints;
    private RvrPlanningNavigation _keepPlanning;
    private Vector3? _keepHop;
    private Vector3 _keepHopFor, _keepStallPosition, _keepStallAnchor;
    private long _keepStallSince;
    private int _keepTravelStalls;
    // A lane this bot's keep walk follows (RvR march or, from work package 6, a roam), and the lane that failed to join.
    private RvrLaneTravel _laneTravel;
    private string _laneTravelFailed;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> LaneJoinLogs = new(StringComparer.Ordinal);

    /// <summary>
    /// Work package 6's hook (roaming groups between catalog objectives): the keep walk to <c>travel.DestinationId</c>
    /// follows this lane (see <see cref="RvrLaneChoice.ForRoam"/>). Null returns the walk to today's route.
    /// </summary>
    private void UseLaneTravel(RvrLaneTravel travel)
    {
        if (travel?.Tag == _laneTravel?.Tag) return;
        _laneTravel = travel;
        _laneTravelFailed = null;
    }

    /// <summary>The lane for this destination, if the walk should follow one: same destination and region, not failed.</summary>
    private RvrLaneTravel ActiveLaneTravel(GameBot bot, CampDestination destination) =>
        _laneTravel is { } lane && lane.DestinationId == destination.Id && lane.Region == bot.CurrentRegionID &&
        lane.Region == destination.RegionId && _laneTravelFailed != lane.Tag ? lane : null;

    /// <summary>
    /// The keep walk along the active lane: the planner's own route onto the lane's first walk point ahead of the bot, the
    /// lane's validated walk, then the planner's route from the lane's end to the keep approach. False keeps today's route
    /// (RvrKeepRoute.TryBuild), and a lane that cannot be joined is not tried again for this walk (RVR_LANE_FALLBACK).
    /// A planner yield passes through to the caller, which retries the same work on its next slice.
    /// </summary>
    private bool TryBuildLaneTravel(GameBot bot, CampDestination destination, IPathfindingMgr nav, Vector3 origin, Vector3 endpoint,
        out Vector3[] steps)
    {
        steps = null;
        RvrLaneTravel lane = ActiveLaneTravel(bot, destination);
        if (lane == null) return false;
        RvrLaneRoute route = lane.Route;
        int join = RvrLaneChoice.JoinIndex(route, origin, _laneWalked, out float lateral);
        string failure = null;
        Vector3[] head = null, tail = [];
        if (join < 0) failure = $"{lateral:0} units from the lane";
        else if (!RvrKeepRoute.TryBuild(bot.CurrentRegion, nav, bot.Realm, origin, route.Walk[join], out head))
            failure = "no planner route onto the lane";
        else if (Vector3.DistanceSquared(route.Walk[^1], endpoint) > 80 * 80 &&
                 !RvrKeepRoute.TryBuild(bot.CurrentRegion, nav, bot.Realm, route.Walk[^1], endpoint, out tail))
            failure = "no planner route from the lane's end to the keep";
        if (failure != null)
        {
            _laneTravelFailed = lane.Tag;
            long now = GameLoop.GameLoopTime;
            // One line a minute per lane, not one per marcher.
            if (!LaneJoinLogs.TryGetValue(lane.Tag, out long last) || now - last >= 60_000)
            {
                LaneJoinLogs[lane.Tag] = now;
                if (LaneJoinLogs.Count > 512) LaneJoinLogs.Clear();
                Log.Info($"RVR_LANE_FALLBACK force=\"{destination.Id}\" bot=\"{bot.Name}\" region={bot.CurrentRegionID} " +
                         $"realm={GlobalConstants.RealmToName(bot.Realm)} lane={route.LaneIndex} reason={RvrLaneFallback.Join} " +
                         $"detail=\"{failure}\" purpose={lane.Purpose} from=\"{route.FromRef}\" to=\"{route.ToRef}\"");
            }
            return false;
        }
        var all = new System.Collections.Generic.List<Vector3>(head.Length + route.Walk.Length + tail.Length);
        all.AddRange(head);
        for (int i = join + 1; i < route.Walk.Length; i++) all.Add(route.Walk[i]);
        all.AddRange(tail);
        steps = all.ToArray();
        return true;
    }

    private static long KeepTravelGeometry(Region region, Zone destination, string targetId)
    {
        // A distant border door opening must not restart every defender's job.
        // Intermediate cached queries carry their own zone revision instead.
        long stamp = NavigationGeometryRevision.Read(destination);
        // Ownership can change permission to traverse a closed friendly gate.
        foreach (var keep in GameServer.KeepManager.GetKeepsOfRegion(region.ID))
        {
            stamp = unchecked(stamp * 31 + keep.KeepID * 7 + (int)keep.Realm);
            if ($"rvr-keep-{keep.KeepID}" != targetId) continue;
            foreach (var door in keep.Doors.Values)
                stamp = unchecked(stamp * 31 + (int)door.State * 7 + (door.IsAlive ? 1 : 0));
        }
        return stamp;
    }

    private string KeepTravelKey(GameBot bot, CampDestination destination) =>
        $"{bot.PersistentRecord?.ObjectiveAssignmentId}:{bot.CurrentRegionID}:{bot.Realm}:{destination.Id}:{destination.X}:{destination.Y}:{destination.Z}" +
        $":{ActiveLaneTravel(bot, destination)?.Tag}";

    /// <returns>True while planning/travelling/waiting. False only at the proved
    /// endpoint, so existing combat and patrol decisions retain control there.</returns>
    private bool FollowKeepTravel(GameBot bot, CampDestination destination)
    {
        long now = GameLoop.GameLoopTime;
        Vector3 current = new(bot.X, bot.Y, bot.Z);
        string key = KeepTravelKey(bot, destination);
        long geometry = KeepTravelGeometry(bot.CurrentRegion, bot.CurrentRegion.GetZone(destination.X,destination.Y),destination.Id);
        if (_keepTravelKey != key || _keepTravelGeometry != geometry ||
            _keepTravelLastPosition.HasValue && Vector3.DistanceSquared(current, _keepTravelLastPosition.Value) > 8000 * 8000 ||
            _keepTravelPoints != null && _keepTravelIndex >= _keepTravelPoints.Length && Vector3.DistanceSquared(current, _keepTravelPoints[^1]) > 650 * 650 ||
            _keepPlanning != null && Vector3.DistanceSquared(current, _keepPlanningOrigin) > 96 * 96)
        {
            _keepTravelKey = key; _keepTravelGeometry = geometry;
            _keepTravelPoints = null; _keepPlanning = null; _keepTravelIndex = 0;
            _keepTravelRetry = 0; _keepTravelFailures = 0;
            _rvrApproachDestination = null;
            _rvrTravelWaypoint = null; _patrolDestination = null;
        }
        _keepTravelLastPosition = current;
        if (_keepTravelPoints == null)
        {
            if (now < _keepTravelRetry) return true;
            if (_keepPlanning == null)
            {
                // #766: a plan from a spot off the mesh (a keep wall, above or below the floor) can't start: step to the
                // floor first, then plan from there on a later turn.
                if (TryKeepPlanFloorStep(bot, destination, current, now))
                    return true;
                // Cancel only the obsolete travel order. Otherwise a redirected
                // roamer moves the search origin every slice and never finishes.
                bot.StopMovingOnPath(); bot.StopMoving();
                _keepPlanningOrigin = current;
                _keepPlanning = new RvrPlanningNavigation(AutonomousKeepApproachNavigation.ForRealm(
                    PathfindingProvider.Instance, bot.CurrentRegion, bot.Realm));
            }
            _keepPlanning.BeginSlice();
            var planningWork = _keepPlanning;
            string failure = "No connected exterior route";
            try
            {
                // A march or roam lane (work package 5) is walked as these same keep-travel points; without one, or when
                // the lane cannot be joined, today's route.
                if (TryResolveKeepTravelApproach(bot, destination, _keepPlanning, _keepPlanningOrigin, out var endpoint) &&
                    (TryBuildLaneTravel(bot, destination, _keepPlanning, _keepPlanningOrigin, endpoint, out var steps) ||
                     RvrKeepRoute.TryBuild(bot.CurrentRegion, _keepPlanning, bot.Realm, _keepPlanningOrigin, endpoint, out steps)))
                {
                    _keepTravelPoints = steps; _keepTravelIndex = 0;
                    _rvrApproachDestination = endpoint;
                    _keepPlanning = null; _keepTravelFailures = 0;
                    // A lane that could not be joined fell back to today's route just now: keep that route.
                    _keepTravelKey = KeepTravelKey(bot, destination);
                }
            }
            catch (RvrPlanningNavigation.Yield)
            {
                _keepTravelRetry = now + 250;
                if (bot.Brain is BotBrain brain) brain.ThinkInterval = 250;
                SetRvrStatus(bot, "Planning keep route", destination.MonsterName,
                    "Continuing a bounded route search; combat remains responsive");
                return true;
            }
            catch (RvrPlanningNavigation.Limit) { failure = "Bounded route-work limit reached"; }
            finally
            {
                // Charge only work actually spent planning. Combat, casting,
                // transport and background AI cadence must not consume the
                // search's time allowance and discard a valid partial route.
                planningWork.EndSlice();
            }
            if (_keepTravelPoints == null)
            {
                int queries = _keepPlanning.Queries;
                _keepPlanning = null;
                _keepTravelFailures = Math.Min(4, _keepTravelFailures + 1);
                if (failure == "No connected exterior route" &&
                    (TryEscapeKeepPocket(bot, destination, current, queries) ||
                     TryRestartKeepTravelAtArrival(bot, destination, current, queries) ||
                     TryEscapeStrandedFloor(bot, destination, current, queries)))
                    return true;
                _keepTravelRetry = now + _keepTravelFailures * 30_000 + Math.Abs(bot.DatabaseID % 3000);
                bot.StopMovingOnPath(); bot.StopMoving();
                SetRvrStatus(bot, "Keep route retry", destination.MonsterName,
                    $"{failure}; retaining the siege and backing off before retrying");
                Log.Warn($"RVR_KEEP_ROUTE_FAILED bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                    $"target=\"{destination.Id}\" region={bot.CurrentRegionID} from={current} queries={queries} " +
                    $"reason=\"{failure}\" retryMs={_keepTravelRetry-now}");
                return true;
            }
        }
        // Retain the existing attacker's optional real stable journey. The
        // horse still owns movement exclusively; replan from its real arrival.
        if (_keepTravelIndex == 0 && _rvrIntent != AutonomousRvrEventLayer.Intent.DefendEvent &&
            IsInFrontier(bot) && Vector2.Distance(new(current.X,current.Y),
                new(_keepTravelPoints[^1].X,_keepTravelPoints[^1].Y)) > 650 &&
            TryBeginFasterStableRoute(bot,_keepTravelPoints[^1],destination.ZoneName))
        {
            _keepTravelKey = null; _keepTravelPoints = null;
            return true;
        }
        while (_keepTravelIndex < _keepTravelPoints.Length &&
            Vector3.DistanceSquared(current, _keepTravelPoints[_keepTravelIndex]) <= 80 * 80)
            _keepTravelIndex++;
        if (_keepTravelIndex >= _keepTravelPoints.Length)
        {
            _rvrApproachDestination = _keepTravelPoints[^1];
            return false;
        }
        Vector3 next = _keepTravelPoints[_keepTravelIndex];
        if (HandleKeepTravelStall(bot, destination, current, next, now))
            return true;
        Vector3 leg = KeepTravelLeg(bot, current, next);
        var zone = bot.CurrentRegion.GetZone((int)next.X, (int)next.Y);
        if (zone != bot.CurrentZone && _keepTravelIndex > 0 &&
            Vector3.DistanceSquared(current, next) <= 256 * 256)
        {
            // Only the explicit inside/outside pair of an already-proved seam.
            // No teleport, wall shortcut, or fresh cross-region chord.
            if (!bot.IsMoving) bot.WalkTo(next, bot.MaxSpeed);
        }
        // The next leg starts at once: a moving bot kept its old order, so it walked into the waypoint it had just
        // reached, stopped there and waited for its next AI turn (2.6-4.2 s) at every waypoint of the march (run 22:
        // 255 kept orders in five minutes).
        else if (!IssuePath(bot, leg, preciseArrival: leg == next, retargetWhileMoving: true))
        {
            _keepHop = null;
            _keepTravelPoints = null; _keepPlanning = null;
            _keepTravelRetry = now + 30_000;
            return true;
        }
        SetRvrStatus(bot, "Traveling to keep", destination.MonsterName,
            $"Following validated road segment {_keepTravelIndex+1}/{_keepTravelPoints.Length}" +
            (leg == next ? string.Empty : " in a shorter leg"));
        return true;
    }

    /// <summary>
    /// #766: a keep traveller standing off the navigation mesh (no polygon in the pick box) is put on the nearest floor that
    /// leads on before it plans: <see cref="AutonomousNavigationSurface.TryNearestWalkableFloor"/>, else the floor in
    /// <see cref="KeepRouteFloorStep"/>'s wider box (a wall or tower top far above it). The floor step's rules hold: an idle
    /// bot, one step per 45 s and two per destination (MayTryFloorStep), not into a keep gated to it, not in a player's
    /// sight (#532). Logs RVR_KEEP_ROUTE_FLOOR_STEP.
    /// </summary>
    private bool TryKeepPlanFloorStep(GameBot bot, CampDestination destination, Vector3 current, long now)
    {
        var nav = PathfindingProvider.Instance;
        Zone zone = bot.CurrentZone;
        if (nav == null || zone == null || !nav.IsAvailable || !nav.HasNavmesh(zone) ||
            AutonomousGoalSnap.IsOnMesh(nav, zone, current))
            return false;
        Vector3 goal = new(destination.X, destination.Y, destination.Z);
        if (!MayTryFloorStep(bot, current, goal))
            return false;
        Vector3? walkable = AutonomousNavigationSurface.TryNearestWalkableFloor(nav, zone, current, KeepRouteFloorStep.Lateral,
            out Vector3 near) ? near : null;
        Vector3? wide = walkable.HasValue ? null : nav.GetClosestPoint(zone, current, KeepRouteFloorStep.WideHorizontal,
            KeepRouteFloorStep.WideHorizontal, KeepRouteFloorStep.WideVertical, nav.DefaultFilters);
        Vector3? floor = KeepRouteFloorStep.Choose(walkable, wide, p =>
            !AutonomousZonePockets.Contains(zone.ID, p.X, p.Y, p.Z) && AutonomousRendezvousNavigation.HasLocalExit(nav, zone, p));
        if (floor is not Vector3 step || FloorEntersGatedKeep(bot, current, step))
        {
            _floorStepMissActive = true;
            _floorStepMiss = current;
            return false;
        }
        if (AutonomousRvrUnseenMove.Holds(bot, step, "keep_route_floor_step"))
        {
            _nextFloorStepTick = now + AutonomousRvrUnseenMove.HoldMilliseconds;
            return false;
        }
        bot.StopMovingOnPath();
        bot.StopMoving();
        if (!bot.MoveInRegion(bot.CurrentRegionID, (int)Math.Round(step.X), (int)Math.Round(step.Y), (int)Math.Round(step.Z),
                bot.Heading, true))
        {
            _floorStepMissActive = true;
            _floorStepMiss = current;
            return false;
        }
        _floorStepsForDestination = AutonomousStartSnap.SnapsFor(goal, _floorStepDestination, _floorStepsForDestination) + 1;
        _floorStepDestination = goal;
        _nextFloorStepTick = now + AutonomousStartSnap.CooldownMilliseconds;
        Log.Warn($"RVR_KEEP_ROUTE_FLOOR_STEP bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                 $"target=\"{destination.Id}\" region={bot.CurrentRegionID} from={(int)current.X},{(int)current.Y},{(int)current.Z} " +
                 $"to={(int)step.X},{(int)step.Y},{(int)step.Z} how={(walkable.HasValue ? "near" : "wide")}");
        _keepTravelPoints = null; _keepPlanning = null; _keepHop = null;
        _keepTravelRetry = 0;
        ResetRouteOrderState();
        bot.MarkAutonomousStateDirty();
        AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Recovery);
        return true;
    }

    /// <summary>
    /// A keep route that keeps failing from a spot by the realm's arrival point starts again from that point, the porter's
    /// drop and the muster centre (AutonomousRvrMusterPost.TryRestartPoint), instead of waiting there for the 15-minute
    /// watchdog to send the bot to its capital. Logs RVR_KEEP_ROUTE_RESTART.
    /// </summary>
    private bool TryRestartKeepTravelAtArrival(GameBot bot, CampDestination destination, Vector3 current, int queries)
    {
        if (!AutonomousRvrMusterPost.TryRestartPoint(bot.Realm, bot.CurrentRegionID, current, _keepTravelFailures, out Vector3 arrival))
            return false;
        Zone zone = bot.CurrentRegion?.GetZone((int)arrival.X, (int)arrival.Y);
        var nav = PathfindingProvider.Instance;
        Vector3 floor = zone != null && nav.IsAvailable && nav.HasNavmesh(zone)
            ? nav.GetClosestPoint(zone, arrival, 160, 160, 800, nav.DefaultFilters) ?? arrival : arrival;
        // #532 step 1a: not in sight of a player; the ordinary retry runs meanwhile and asks again at its next failure.
        if (AutonomousRvrUnseenMove.Holds(bot, floor, "keep_route_restart"))
            return false;
        if (!bot.MoveInRegion(bot.CurrentRegionID, (int)Math.Round(floor.X), (int)Math.Round(floor.Y), (int)Math.Round(floor.Z),
                bot.Heading, true))
            return false;
        Log.Warn($"RVR_KEEP_ROUTE_RESTART bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                 $"target=\"{destination.Id}\" region={bot.CurrentRegionID} from={(int)current.X},{(int)current.Y},{(int)current.Z} " +
                 $"to={(int)floor.X},{(int)floor.Y},{(int)floor.Z} failures={_keepTravelFailures} queries={queries}");
        _keepTravelKey = null; _keepTravelPoints = null; _keepPlanning = null;
        _keepTravelRetry = 0; _keepTravelFailures = 0; _keepHop = null;
        ResetRouteOrderState();
        bot.MarkAutonomousStateDirty();
        AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Recovery);
        SetRvrStatus(bot, "Keep route restart", destination.MonsterName,
            "No route from that spot; starting the keep route again from the realm's arrival point");
        return true;
    }

    /// <summary>
    /// #854, owner decision Q 854-D1 = A: a keep route that keeps failing "No connected exterior route" from a navmesh
    /// pocket inside a keep (#1130: of any realm) starts again from the connected floor straight above the pocket, within
    /// 260 (AutonomousKeepPocketEscape), under the unseen-move rule. Logs RVR_KEEP_ROUTE_RESTART with how=keep_pocket.
    /// Autonomous gamebots only: keep travel is theirs, and the unseen-move rule covers no player or companion.
    /// </summary>
    private bool TryEscapeKeepPocket(GameBot bot, CampDestination destination, Vector3 current, int queries)
    {
        if (_keepTravelFailures < AutonomousKeepPocketEscape.FailuresBeforeEscape || !bot.IsAutonomousWorldBot ||
            bot.IsHiredCompanion) return false;
        Region region = bot.CurrentRegion;
        Zone zone = region?.GetZone((int)current.X, (int)current.Y);
        var raw = PathfindingProvider.Instance;
        if (zone == null || raw == null || !raw.IsAvailable || !raw.HasNavmesh(zone)) return false;
        var keeps = GameServer.KeepManager?.GetKeepsOfRegion(bot.CurrentRegionID);
        if (keeps == null) return false;
        foreach (var keep in keeps.OfType<DOL.GS.Keeps.GameKeep>())
        {
            // #1130: any realm's keep. The planner's navigation (ForRealm) keeps another realm's shut doors shut, so a
            // floor above counts as a way out only through gates the bot may walk (broken or open ones).
            var center = new Vector3(keep.X, keep.Y, keep.Z);
            if (!AutonomousKeepPocketEscape.TryOutsidePoint(center,
                    keep.Doors.Values.Select(d => (new Vector3(d.X, d.Y, d.Z), d.Heading, d.IsPostern)),
                    out Vector3 outsideRaw, out float ring) ||
                !AutonomousKeepPocketEscape.InsideWalls(center, ring, current)) continue;
            // The bot's walk is the keep planner's: every door of a keep its realm holds is friendly, others' shut doors block.
            var nav = AutonomousKeepApproachNavigation.ForRealm(raw, region, bot.Realm);
            Zone outsideZone = region.GetZone((int)outsideRaw.X, (int)outsideRaw.Y);
            if (outsideZone != zone) return false;
            Vector3? outside = nav.GetClosestPoint(zone, outsideRaw, 96, 96, 512, nav.DefaultFilters);
            if (outside == null ||
                !AutonomousKeepPocketEscape.TryEscape(nav, zone, current, outside.Value, _keepTravelFailures, out Vector3 floor))
                return false;
            // #532 step 1a: not in sight of a player; the ordinary retry runs meanwhile and asks again at its next failure.
            if (AutonomousRvrUnseenMove.Holds(bot, floor, "keep_pocket_restart"))
                return false;
            if (!bot.MoveInRegion(bot.CurrentRegionID, (int)Math.Round(floor.X), (int)Math.Round(floor.Y), (int)Math.Round(floor.Z),
                    bot.Heading, true))
                return false;
            Log.Warn($"RVR_KEEP_ROUTE_RESTART bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                     $"target=\"{destination.Id}\" region={bot.CurrentRegionID} from={(int)current.X},{(int)current.Y},{(int)current.Z} " +
                     $"to={(int)floor.X},{(int)floor.Y},{(int)floor.Z} failures={_keepTravelFailures} queries={queries} " +
                     $"how=keep_pocket keep={keep.KeepID}");
            _keepTravelKey = null; _keepTravelPoints = null; _keepPlanning = null;
            _keepTravelRetry = 0; _keepTravelFailures = 0; _keepHop = null;
            ResetRouteOrderState();
            bot.MarkAutonomousStateDirty();
            AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Recovery);
            SetRvrStatus(bot, "Keep route restart", destination.MonsterName,
                "No route off that floor of the keep; starting the keep route again from the floor above");
            return true;
        }
        return false;
    }

    /// <summary>
    /// #1130: a keep route that keeps failing "No connected exterior route" from a cut-off patch of mesh that no recovery above
    /// covers (rc.6 overnight: an Albion bot on a mountain shelf at 518758,368000 z 9800 in Snowdonia, no floor above it, in
    /// no keep's walls, far from the arrival point) starts again from the nearest floor, within
    /// <see cref="AutonomousKeepPocketEscape.StrandedReach"/>, that has a way out as the keep planner asks it (a complete
    /// corridor to the target keep's exterior anchor, the point beyond its outer gate, and a same-zone approach to the keep), under the unseen-move rule. A bot whose own floor has such a
    /// corridor is not moved. Logs RVR_KEEP_ROUTE_RESTART with how=keep_stranded. Autonomous gamebots only.
    /// </summary>
    private bool TryEscapeStrandedFloor(GameBot bot, CampDestination destination, Vector3 current, int queries)
    {
        if (_keepTravelFailures < AutonomousKeepPocketEscape.FailuresBeforeEscape || !bot.IsAutonomousWorldBot ||
            bot.IsHiredCompanion) return false;
        Region region = bot.CurrentRegion;
        Zone zone = region?.GetZone((int)current.X, (int)current.Y);
        var raw = PathfindingProvider.Instance;
        if (zone == null || raw == null || !raw.IsAvailable || !raw.HasNavmesh(zone)) return false;
        var target = GameServer.KeepManager?.GetKeepsOfRegion(bot.CurrentRegionID)?.OfType<DOL.GS.Keeps.GameKeep>()
            .FirstOrDefault(k => $"rvr-keep-{k.KeepID}" == destination.Id);
        if (target == null) return false;
        if (!AutonomousKeepPocketEscape.TryOutsidePoint(new Vector3(target.X, target.Y, target.Z),
                target.Doors.Values.Select(d => (new Vector3(d.X, d.Y, d.Z), d.Heading, d.IsPostern)), out Vector3 outsideRaw, out _) ||
            region.GetZone((int)outsideRaw.X, (int)outsideRaw.Y) != zone) return false;
        var nav = AutonomousKeepApproachNavigation.ForRealm(raw, region, bot.Realm);
        Vector3? outside = nav.GetClosestPoint(zone, outsideRaw, 96, 96, 512, nav.DefaultFilters);
        if (outside == null ||
            !AutonomousKeepPocketEscape.TryStrandedEscape(nav, zone, current, new Vector3(target.X, target.Y, target.Z), outside.Value,
                _keepTravelFailures, out Vector3 floor))
            return false;
        // #532 step 1a: not in sight of a player; the ordinary retry runs meanwhile and asks again at its next failure.
        if (AutonomousRvrUnseenMove.Holds(bot, floor, "keep_stranded_restart"))
            return false;
        if (!bot.MoveInRegion(bot.CurrentRegionID, (int)Math.Round(floor.X), (int)Math.Round(floor.Y), (int)Math.Round(floor.Z),
                bot.Heading, true))
            return false;
        Log.Warn($"RVR_KEEP_ROUTE_RESTART bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} " +
                 $"target=\"{destination.Id}\" region={bot.CurrentRegionID} from={(int)current.X},{(int)current.Y},{(int)current.Z} " +
                 $"to={(int)floor.X},{(int)floor.Y},{(int)floor.Z} failures={_keepTravelFailures} queries={queries} " +
                 $"how=keep_stranded keep={target.KeepID}");
        _keepTravelKey = null; _keepTravelPoints = null; _keepPlanning = null;
        _keepTravelRetry = 0; _keepTravelFailures = 0; _keepHop = null;
        ResetRouteOrderState();
        bot.MarkAutonomousStateDirty();
        AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Recovery);
        SetRvrStatus(bot, "Keep route restart", destination.MonsterName,
            "No route off that cut-off ground; starting the keep route again from the nearest floor that leads on");
        return true;
    }

    /// <summary>Very long same-zone legs are walked in navmesh-proven chunks.</summary>
    private Vector3 KeepTravelLeg(GameBot bot, Vector3 current, Vector3 next)
    {
        if (_keepHop.HasValue && (_keepHopFor != next || Vector3.DistanceSquared(current, _keepHop.Value) <= 300 * 300))
            _keepHop = null;
        if (_keepHop.HasValue)
            return _keepHop.Value;
        Zone zone = bot.CurrentZone;
        if (!KeepTravelStallPolicy.NeedsShorterLeg(current, next) || zone == null ||
            bot.CurrentRegion.GetZone((int)next.X, (int)next.Y) != zone ||
            !KeepTravelStallPolicy.TryShorterLeg(PathfindingProvider.Instance, zone, current, next, out Vector3 hop))
            return next;
        _keepHop = hop;
        _keepHopFor = next;
        return hop;
    }

    /// <summary>
    /// A keep traveller with no progress for a minute replans from where it stands
    /// in a shorter leg; three stalls at one spot release the siege job and back off
    /// instead of idling until the 15-minute watchdog sends the bot home.
    /// </summary>
    private bool HandleKeepTravelStall(GameBot bot, CampDestination destination, Vector3 current, Vector3 next, long now)
    {
        if (_keepStallSince == 0 || Vector3.DistanceSquared(current, _keepStallPosition) >
                KeepTravelStallPolicy.StallRadius * KeepTravelStallPolicy.StallRadius)
        {
            _keepStallPosition = current;
            _keepStallSince = now;
            return false;
        }
        if (!KeepTravelStallPolicy.IsStalled(now - _keepStallSince, bot.InCombat || bot.IsAttacking || bot.IsCasting,
                bot.IsOnStableMasterRoute))
            return false;

        _keepTravelStalls = _keepTravelStalls > 0 && KeepTravelStallPolicy.SameSpot(_keepStallAnchor, current)
            ? _keepTravelStalls + 1 : 1;
        if (_keepTravelStalls == 1)
            _keepStallAnchor = current;
        _keepStallSince = now;
        _keepHop = null;
        Log.Warn($"RVR_KEEP_TRAVEL_STALL bot=\"{bot.Name}\" id={bot.DatabaseID} realm={GlobalConstants.RealmToName(bot.Realm)} target=\"{destination.Id}\" " +
                 $"region={bot.CurrentRegionID} from={(int)current.X},{(int)current.Y},{(int)current.Z} " +
                 $"next={(int)next.X},{(int)next.Y},{(int)next.Z} segment={_keepTravelIndex + 1}/{_keepTravelPoints?.Length ?? 0} " +
                 $"moving={bot.IsMoving} stalls={_keepTravelStalls}");
        bot.StopMovingOnPath();
        bot.StopMoving();
        bot.ForcePathReplot();
        ResetRouteOrderState();
        if (_keepTravelStalls >= KeepTravelStallPolicy.StallsBeforeBackoff)
        {
            _keepTravelStalls = 0;
            _keepTravelPoints = null;
            _keepPlanning = null;
            _keepTravelRetry = now + KeepTravelStallPolicy.BackoffMilliseconds;
            if (_siegeJobKeep != null)
                ReleaseSiegeJob(bot);
            SetRvrStatus(bot, "Keep route stalled", destination.MonsterName,
                "No progress at the same spot three times; replanning after a short back-off");
            return true;
        }
        Zone zone = bot.CurrentZone;
        if (zone != null && bot.CurrentRegion.GetZone((int)next.X, (int)next.Y) == zone &&
            KeepTravelStallPolicy.TryShorterLeg(PathfindingProvider.Instance, zone, current, next, out Vector3 hop))
        {
            _keepHop = hop;
            _keepHopFor = next;
        }
        return false;
    }
}

/// <summary>
/// #766: the floor a keep traveller off the mesh steps to before it plans. rc.3 (1226c04e6f56): 525 of region 200's 608
/// RVR_KEEP_ROUTE_FAILED rows planned from a spot with no polygon in the server's pick box (a keep wall or tower top, or
/// above or below the floor: Dun Bolg's defender at z 4,726 over a floor at 3,656 retried 85 times in three hours), and 401
/// of all 1,415 had queries=1-2 (the start could not be picked). Pure.
/// </summary>
public static class KeepRouteFloorStep
{
    /// <summary>The ordinary floor step's reach (TryFloorStep).</summary>
    public const float Lateral = 300f;
    /// <summary>The wider box: AutonomousGoalSnap's widest, never larger (512/512/2048 crashed the Detour host in a probe).</summary>
    public const float WideHorizontal = 256f;
    public const float WideVertical = 1_024f;

    /// <summary>The floor that leads on near the bot, else the wider box's floor when it leads on; null: no step.</summary>
    public static Vector3? Choose(Vector3? walkable, Vector3? wide, Func<Vector3, bool> leadsOn) =>
        walkable ?? (wide is Vector3 floor && float.IsFinite(floor.X) && float.IsFinite(floor.Y) && float.IsFinite(floor.Z) &&
                     leadsOn(floor) ? floor : null);
}
