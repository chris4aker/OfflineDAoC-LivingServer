using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using DOL.GS.Movement;
using DOL.GS.Keeps;
using DOL.Logging;
using static DOL.GS.GameNPC;

namespace DOL.GS
{
    public sealed class Pathfinder
    {
        private static readonly Logger log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        public const int MIN_TARGET_DIFF_REPLOT_DISTANCE = 64;
        public const int NODE_REACHED_DISTANCE = 16;
        public const int NODE_REACHED_DISTANCE_STRICT = 2;
        public const int NODE_MAX_SKIP_DISTANCE = 80;
        public const int DOOR_SEARCH_DISTANCE = 128;

        public GameNPC Owner { get; }
        public bool ForceReplot { get; set; }
        public PathfindingStatus PathfindingStatus { get; private set; }

        private PathBuffer _activePath = new();
        private PathBuffer _calculationBuffer = new();

        private Vector3 _lastTarget = Vector3.Zero;
        // A closed door with no way around it is remembered (2026-10-17: followers and pets behind a sieged keep's
        // doors re-planned the detour on every follow check, ~1 CPU core).
        private Vector3 _doorDetourFailedTarget;
        private long _doorDetourFailedUntil;
        private long _lastNoPathTick;
        public const int DoorDetourRetryMilliseconds = 5_000;
        public const int RecentFailureMilliseconds = 2_000;
        private static long _nextDoorHoldReportTick;
        private static int _doorHoldsSinceReport;
        private PathVisualization _pathVisualization;

        // Off-mesh links (ladders, jumps; ports of OpenDAoC-Core 9071ad689, c2ab4a2e6 and b693fee89). Monsters, guards and pets
        // only: gamebots and companions have their own link handling (NavLinkLeg, IsVerticalLink, the Darkness Falls climbs).
        public const int OffMeshCommitTimeoutMilliseconds = 10_000;
        private Vector3? _offMeshCommitEnd;
        private long _offMeshCommitUntil;
        private bool _replotDeferred;

        // Cross-zone bridging (ports of OpenDAoC-Core 799b4f507 and 152b87aec), for the same NPCs. Gamebots keep the zone
        // itinerary and its seam crossings (#421, #538, #550).
        public const int CrossZoneRetargetDistance = 1_000;
        private Zone _lastZone;
        private Vector3 _lastGoal;
        private Vector3? _crossZoneEntryPoint;
        private CrossZonePlan _crossZone;

        private sealed record CrossZonePlan(Zone Zone, Vector3 Target, bool Found, Vector3 Exit, Vector3 Entry, long Until);

        /// <summary>Whether this NPC uses the upstream off-mesh link commit and the cross-zone bridge (not a gamebot).</summary>
        public static bool UsesUpstreamLinkAndZoneRules(GameNPC owner) => owner is not GameBot;

        /// <summary>True while the NPC is crossing an off-mesh link (it is off the walkable mesh; replots wait).</summary>
        public bool IsJumping => _offMeshCommitEnd.HasValue;

        public static EDtPolyFlags[] DefaultFilters => PathfindingProvider.Instance.DefaultFilters;
        public static EDtPolyFlags[] BlockingDoorAvoidanceFilters => PathfindingProvider.Instance.BlockingDoorAvoidanceFilters;

        public Pathfinder(GameNPC owner)
        {
            ForceReplot = true;
            Owner = owner;
        }

        public void Clear()
        {
            _activePath.Clear();
            _calculationBuffer.Clear();
            _lastTarget = Vector3.Zero;
            _offMeshCommitEnd = null;
            _replotDeferred = false;
            _lastZone = null;
            _lastGoal = Vector3.Zero;
            _crossZoneEntryPoint = null;
            _crossZone = null;
            PathfindingStatus = PathfindingStatus.NotSet;
            ForceReplot = true;
        }

        /// <summary>Read-only lookahead for dungeon safety. Does not replot,
        /// advance nodes, alter movement, or allocate a second route.</summary>
        public int CopyUpcomingPath(Vector3 target, Span<Vector3> destination)
        {
            if (ForceReplot || !_lastTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE))
                return 0;
            int count = Math.Min(destination.Length, _activePath.Nodes.Count);
            for (int i = 0; i < count; i++)
                destination[i] = _activePath.Nodes.Peek(i).Position;
            return count;
        }

        public bool ShouldPath(Zone zone, Vector3 target, Vector3? position = null)
        {
            if (zone == null || !zone.IsPathfindingEnabled)
                return false;

            if ((Owner.Flags & (eFlags.FLYING | eFlags.SWIMMING)) != 0 || Owner is GameTaxi || Owner is GameTaxiBoat)
                return false;

            // Target is in a different zone. Monsters, guards and pets path to the border and over it (799b4f507) when a
            // crossing is found; otherwise, and for gamebots (their zone itinerary plans crossings), they walk straight as before.
            if (!zone.IsPointInZone(target))
                return UsesUpstreamLinkAndZoneRules(Owner) && PrepareCrossZone(zone, position ?? new(Owner.X, Owner.Y, Owner.Z), target);

            return true;
        }

        private bool PrepareCrossZone(Zone zone, Vector3 position, Vector3 target)
        {
            long now = GameLoop.GameLoopTime;
            CrossZonePlan plan = _crossZone;

            // 152b87aec: while walking to the border, keep the crossing found for a target still outside the zone, so the exit
            // point doesn't shift with every step the target takes (NPCs stuttered and spun at the border). A failed search
            // is retried after a while; a target that moved far is planned again.
            if (plan != null && plan.Zone == zone && plan.Target.IsInRange(target, CrossZoneRetargetDistance) &&
                (plan.Found || now < plan.Until))
                return plan.Found;

            bool found = TryGetZoneExitPoint(zone, position, target, out Vector3 exit, out Vector3 entry);
            _crossZone = new(zone, target, found, exit, entry, now + RecentFailureMilliseconds);
            return found;
        }

        /// <summary>
        /// The crossing on the straight line to an out-of-zone target (799b4f507): a binary search for the border, then a
        /// point on each side snapped to its zone's navmesh.
        /// </summary>
        private bool TryGetZoneExitPoint(Zone zone, Vector3 position, Vector3 target, out Vector3 inZonePoint, out Vector3 neighborZonePoint)
        {
            const float SNAP_EXTENT = 128f;
            const float ZONE_BORDER_HEIGHT_RANGE = 4000f;

            FindBorderCrossing(zone, position, target, out inZonePoint, out neighborZonePoint);

            Vector3? snapped = PathfindingProvider.Instance.GetClosestPoint(zone, inZonePoint, SNAP_EXTENT, SNAP_EXTENT, ZONE_BORDER_HEIGHT_RANGE, DefaultFilters);

            if (!snapped.HasValue)
                return false;

            inZonePoint = snapped.Value;
            Zone neighborZone = Owner.CurrentRegion?.GetZone((int) neighborZonePoint.X, (int) neighborZonePoint.Y);

            if (neighborZone == null || neighborZone == zone || !neighborZone.IsPathfindingEnabled)
                return false;

            snapped = PathfindingProvider.Instance.GetClosestPoint(neighborZone, neighborZonePoint, SNAP_EXTENT, SNAP_EXTENT, ZONE_BORDER_HEIGHT_RANGE, DefaultFilters);

            if (!snapped.HasValue)
                return false;

            neighborZonePoint = snapped.Value;
            return true;
        }

        /// <summary>
        /// The border between <paramref name="position"/> (in the zone) and <paramref name="target"/> (outside it) on the
        /// straight line, and a point 8 units inside and outside it (pure apart from the zone's bounds).
        /// </summary>
        public static void FindBorderCrossing(Zone zone, Vector3 position, Vector3 target, out Vector3 inZonePoint, out Vector3 neighborZonePoint)
        {
            const float BORDER_PRECISION = 0.5f;
            const float ZONE_BORDER_MARGIN = 8f;

            Vector3 inside = position;
            Vector3 outside = target;

            while ((outside - inside).LengthSquared() > BORDER_PRECISION * BORDER_PRECISION)
            {
                Vector3 mid = (inside + outside) * 0.5f;

                if (zone.IsPointInZone(mid))
                    inside = mid;
                else
                    outside = mid;
            }

            Vector3 crossing = outside - inside;
            float distance = crossing.Length();

            if (distance <= 0)
            {
                inZonePoint = inside;
                neighborZonePoint = outside;
                return;
            }

            Vector3 direction = crossing / distance;
            inZonePoint = inside - direction * ZONE_BORDER_MARGIN;
            neighborZonePoint = outside + direction * ZONE_BORDER_MARGIN;
        }

        private PathfindingStatus CalculatePath(PathBuffer pathBuffer, Zone zone, Vector3 position, Vector3 target, EDtPolyFlags[] filters,
            bool useRoads = false)
        {
            const int MAX_PATH_NODES = 512;
            WrappedPathfindingNode[] rentedNodeBuffer = ArrayPool<WrappedPathfindingNode>.Shared.Rent(MAX_PATH_NODES);

            try
            {
                PathfindingResult pathfindingResult = PathfindingProvider.Instance.GetPathStraight(zone, position, target, filters, rentedNodeBuffer);
                if (useRoads && Owner is GameBot roadWalker &&
                    TryRoadPath(PathfindingProvider.Instance, zone, position, target, filters, pathfindingResult, rentedNodeBuffer, MAX_PATH_NODES,
                        out PathfindingResult road, nearMissMemory: roadWalker.IsAutonomousWorldBot && !roadWalker.IsHiredCompanion))
                    pathfindingResult = road;

                pathBuffer.Clear();
                pathBuffer.Origin = position;

                // #571 step 3: the certified-corridor gate is for gamebots no player leads. A hired
                // companion or a gamebot in a player's group follows on the ordinary Detour path, as /spawn companions do.
                if (Owner is GameBot ledBot && ledBot.IsAutonomousWorldBot &&
                    zone.ZoneRegion?.ID == AutonomousDarknessFallsPolicy.RegionId &&
                    !CompanionDarknessFallsPaths.UsesGamebotRules(ledBot) &&
                    CompanionDarknessFallsPaths.ShouldCheckOldGate(ledBot) &&
                    !AutonomousDarknessFallsNavigation.MayQueueRuntimePath(pathfindingResult, rentedNodeBuffer, position, target) &&
                    !AutonomousDarknessFallsNavigation.MayQueueOwnExitGroundPath(Owner.Realm, pathfindingResult,
                        rentedNodeBuffer, position, target))
                    CompanionDarknessFallsPaths.NoteUngatedPath(ledBot, pathfindingResult.Status, pathfindingResult.NodeCount,
                        position, target);

                if (Owner is GameBot dfBot && CompanionDarknessFallsPaths.UsesGamebotRules(dfBot) &&
                    zone.ZoneRegion?.ID == AutonomousDarknessFallsPolicy.RegionId &&
                    !AutonomousDarknessFallsNavigation.MayQueueRuntimePath(pathfindingResult,
                        rentedNodeBuffer, position, target) &&
                    !AutonomousDarknessFallsNavigation.MayQueueOwnExitGroundPath(Owner.Realm,
                        pathfindingResult, rentedNodeBuffer, position, target) &&
                    !TryStrictDarknessFallsPrefix(zone, position, target, filters, rentedNodeBuffer, ref pathfindingResult))
                {
                    // DF navigation is only safe as a complete certified 3D
                    // corridor. Do not advance along a partial route or an
                    // uncertified Jump/fall while looking for a better path.
                    return PathfindingStatus.NoPathFound;
                }

                if (pathfindingResult.Status is PathfindingStatus.BufferTooSmall)
                {
                    if (log.IsWarnEnabled)
                        log.Warn($"Path buffer for {Owner} was too small. Needed {pathfindingResult.NodeCount}, had {MAX_PATH_NODES}.");
                }

                int nodeCount = Math.Min(pathfindingResult.NodeCount, MAX_PATH_NODES);

                if (nodeCount > 0)
                {
                    // Keep track of doors on the path.
                    // Skip the first node if it isn't a door.
                    for (int i = 0; i < nodeCount; i++)
                    {
                        WrappedPathfindingNode node = rentedNodeBuffer[i];
                        bool isDoor = (node.Flags & EDtPolyFlags.AnyDoor) != 0;

                        if (i == 0 && !isDoor)
                            continue;

                        pathBuffer.Nodes.Enqueue(node);

                        if (!isDoor)
                            continue;

                        Point3D point = new(node.Position.X, node.Position.Y, node.Position.Z);
                        pathBuffer.Doors[node] = new(1);
                        Owner.CurrentRegion.GetInRadius(point, eGameObjectType.DOOR, DOOR_SEARCH_DISTANCE, pathBuffer.Doors[node]);
                    }

                    NoteCrossingRuleDoors(pathBuffer, position, rentedNodeBuffer, nodeCount);
                }

                return pathfindingResult.Status;
            }
            finally
            {
                ArrayPool<WrappedPathfindingNode>.Shared.Return(rentedNodeBuffer);
            }
        }

        /// <summary>
        /// Issue #924 (owner decision 130A, and Q131 A): a door the navmesh has no Door polygon for (DoorMgr.UnregisteredInNavmesh)
        /// is not on any path node's door list, so a shut one never stopped the mover (the probe's walks through Castle
        /// Myrddin's relic gate); nor did the two gates Q131 lists, whose opening is walkable beside their polygons. Each such
        /// door the path crosses (KeepGateSeal.CrossingDoors) is listed on the first queued node past it, as the path's Door
        /// polygons would list it: TryFindClosedUnopenableDoor then holds or detours at it while it is shut, and a bot of its
        /// realm passes it by interaction (TryUsePathDoor), as at any keep door. Per path: one lookup by region (most regions
        /// have none), a bounding-box test per door, no allocation unless a door is crossed.
        /// </summary>
        private void NoteCrossingRuleDoors(PathBuffer pathBuffer, Vector3 position, WrappedPathfindingNode[] nodes, int nodeCount)
        {
            GameDoorBase[] doors = KeepGateSeal.CrossingDoors(Owner.CurrentRegionID);
            if (doors.Length == 0 || pathBuffer.Nodes.Count == 0 || nodeCount <= 0)
                return;
            Vector3 min = position, max = position;
            for (int i = 0; i < nodeCount; i++)
            {
                min = Vector3.Min(min, nodes[i].Position);
                max = Vector3.Max(max, nodes[i].Position);
            }
            foreach (GameDoorBase door in doors)
            {
                float margin = KeepGateSeal.Reach(door.DoorId);
                if (door.X < min.X - margin || door.X > max.X + margin || door.Y < min.Y - margin || door.Y > max.Y + margin ||
                    door.Z < min.Z - KeepGateSeal.CrossingHeight || door.Z > max.Z + KeepGateSeal.CrossingHeight)
                    continue;
                Vector3 previous = position;
                float farthestOut = 0;
                for (int i = 0; i < nodeCount; i++)
                {
                    Vector3 next = nodes[i].Position;
                    if (!KeepGateSeal.StepBlockedBy(door, previous, next, ref farthestOut))
                    {
                        previous = next;
                        continue;
                    }
                    // The step ends at nodes[i]; the first node is queued only when it is a door, so take the first queued
                    // node at or after it.
                    WrappedPathfindingNode key = pathBuffer.Nodes.Peek(0);
                    for (int n = 0; n < pathBuffer.Nodes.Count; n++)
                    {
                        WrappedPathfindingNode queued = pathBuffer.Nodes.Peek(n);
                        if (queued.Position == next)
                        {
                            key = queued;
                            break;
                        }
                    }
                    if (!pathBuffer.Doors.TryGetValue(key, out List<GameDoorBase> list))
                        pathBuffer.Doors[key] = list = new(1);
                    if (!list.Contains(door))
                        list.Add(door);
                    // #955 re-review: a step the rule blocks without crossing the door's own line (Caer Caledon's gate,
                    // judged by the entry test) holds or detours, but is never offered to TryUsePathDoor.
                    if (!KeepGateSeal.StepCrossesOwnLine(door, previous, next))
                        pathBuffer.HoldOnly.Add(door);
                    break;
                }
            }
        }

        /// <summary>Whether a path still crosses a shut door of the crossing rule that this NPC cannot pass (#924): such a path
        /// is no detour.</summary>
        private bool CrossesShutSealedDoor(PathBuffer pathBuffer)
        {
            foreach (List<GameDoorBase> doors in pathBuffer.Doors.Values)
                foreach (GameDoorBase door in doors)
                    if ((door.State is eDoorState.Closed || door.DoorId == KeepGateSeal.CaledonOuterGate) && !door.CanBeOpenedViaInteraction && KeepGateSeal.IsCrossingDoor(door) &&
                        !(door is GameKeepDoor keepDoor && CanUseFriendlyKeepDoor(Owner, keepDoor)))
                        return true;
            return false;
        }

        /// <summary>
        /// A long Darkness Falls walk whose corridor Detour cut at its 256-polygon search limit (a partial path) walks
        /// the cut corridor's own end first, when that end is itself a complete strict DF segment (re-queried and
        /// re-validated; partial again from there, and the usual continuation replots). 1.1.2 test, 2026-11-07: after
        /// Prince Ba'alorien the Hibernian raid's path to Princess Nahemah's muster was cut at 25380,25567,18128; every
        /// raider got NoPathFound, 37 gave up their goal and the event camp was quarantined. Both halves are strict.
        /// </summary>
        private static bool TryStrictDarknessFallsPrefix(Zone zone, Vector3 position, Vector3 target, EDtPolyFlags[] filters,
            WrappedPathfindingNode[] nodes, ref PathfindingResult result)
        {
            if (!AutonomousDarknessFallsNavigation.IsTruncatedCorridor(result, nodes, position, target))
                return false;
            Vector3 end = nodes[result.NodeCount - 1].Position;
            PathfindingResult prefix = PathfindingProvider.Instance.GetPathStraight(zone, position, end, filters, nodes);
            if (!AutonomousDarknessFallsNavigation.MayQueueRuntimePath(prefix, nodes, position, end))
                return false;
            result = new(PathfindingStatus.PartialPathFound, prefix.NodeCount);
            return true;
        }

        /// <summary>
        /// A bot's partial path that stops far short of its goal (Detour's search reached a dead end on
        /// a long walk that first leads away from the goal) is replaced by the zone road route: the
        /// Detour paths of its proven legs, joined, as far as the node buffer holds (then partial, and
        /// the usual continuation replots from there). Short walks, DF and zones without roads are unchanged.
        /// A partial path ending within 256 of its target is kept, unless <paramref name="nearMissMemory"/> (autonomous
        /// gamebots) and a gamebot already stalled there (<see cref="AutonomousNearMissDeadEnds"/>, #570: a cliff edge
        /// above the target); then the zone roads are asked with no minimum distance.
        /// </summary>
        public static bool TryRoadPath(IPathfindingMgr nav, Zone zone, Vector3 position, Vector3 target, EDtPolyFlags[] filters,
            PathfindingResult direct, WrappedPathfindingNode[] nodes, int capacity, out PathfindingResult result,
            bool nearMissMemory = false)
        {
            result = direct;
            if (direct.Status != PathfindingStatus.PartialPathFound || direct.NodeCount < 1 || direct.NodeCount > capacity ||
                zone.ZoneRegion?.ID == AutonomousDarknessFallsPolicy.RegionId)
                return false;
            bool nearMiss = Vector3.DistanceSquared(nodes[direct.NodeCount - 1].Position, target) <=
                AutonomousNearMissDeadEnds.NearMissDistance * AutonomousNearMissDeadEnds.NearMissDistance;
            if (AutonomousNearMissDeadEnds.KeepsNearMiss(nearMiss, nearMissMemory, zone.ID, target, GameLoop.GameLoopTime))
                return false;
            if (!AutonomousZoneRoads.TryRoute(nav, zone, position, target, out Vector3[] via,
                    nearMiss ? 0f : AutonomousZoneRoads.MinimumDistance))
                return false;
            WrappedPathfindingNode[] leg = ArrayPool<WrappedPathfindingNode>.Shared.Rent(capacity);
            try
            {
                int count = 0;
                Vector3 from = position;
                for (int i = 0; i <= via.Length; i++)
                {
                    Vector3 to = i < via.Length ? via[i] : target;
                    PathfindingResult part = nav.GetPathStraight(zone, from, to, filters, leg);
                    if (part.NodeCount < 1 || part.NodeCount > capacity) break;
                    // Each leg starts where the previous one ended; keep that node once.
                    int skip = count == 0 ? 0 : 1;
                    if (count + part.NodeCount - skip > capacity) break;
                    for (int n = skip; n < part.NodeCount; n++) nodes[count++] = leg[n];
                    bool complete = part.Status == PathfindingStatus.PathFound ||
                        Vector3.DistanceSquared(leg[part.NodeCount - 1].Position, to) <= 48 * 48;
                    if (!complete) break;
                    if (i == via.Length)
                    {
                        result = new(PathfindingStatus.PathFound, count);
                        return true;
                    }
                    from = to;
                    // Enough for this order; the partial continuation replots from the last node.
                    if (count >= capacity / 2) break;
                }
                if (count <= 1) return false;
                result = new(PathfindingStatus.PartialPathFound, count);
                return true;
            }
            finally { ArrayPool<WrappedPathfindingNode>.Shared.Return(leg); }
        }

        public bool TryGetNextNode(Zone zone, Vector3 position, Vector3 target, out Vector3? nextNode,
            bool allowPartialContinuation = true)
        {
            bool upstreamRules = UsesUpstreamLinkAndZoneRules(Owner);
            Vector3 goal = target;
            Vector3? entry = null;

            if (upstreamRules && _crossZone is { Found: true } crossing && crossing.Zone == zone && !zone.IsPointInZone(target))
            {
                goal = crossing.Exit;
                entry = crossing.Entry;
            }

            // Check if we can reuse our path. We assume that we ourselves never "suddenly" warp to a completely different pos.
            // Gamebots: unchanged (the target moved). Others: the path's goal moved (the target, or the border crossing toward
            // it) or the NPC entered another zone.
            bool replot = ForceReplot || (upstreamRules
                ? !_lastGoal.IsInRange(goal, MIN_TARGET_DIFF_REPLOT_DISTANCE) || zone != _lastZone
                : !_lastTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE));

            // 9071ad689: no replot while crossing an off-mesh link; the NPC is off the walkable mesh, a path from there finds
            // nothing and it stood on the ladder. The order is honoured once it is across.
            if (upstreamRules && UpdateOffMeshLinkState(position))
            {
                if (replot)
                    _replotDeferred = true;

                replot = false;
                ForceReplot = false;
            }
            else if (_replotDeferred)
            {
                _replotDeferred = false;
                replot = true;
            }

            if (replot)
            {
                _offMeshCommitEnd = null;
                PathfindingStatus status = CalculatePath(_activePath, zone, position, goal, DefaultFilters, true);
                _lastGoal = goal;
                _lastZone = zone;
                _crossZoneEntryPoint = entry;
                UpdatePathState(status, target);
            }

            // Check if any doors on the path have become closed and can't be opened via interaction.
            // If so, replot with door avoidance filters. A detour that just failed is not searched again until
            // the target moves or a few seconds pass; the NPC holds as it did after the failure.
            if (!IsJumping && TryFindClosedUnopenableDoor(_activePath.Doors, out GameDoorBase closedDoor))
            {
                long now = GameLoop.GameLoopTime;
                if (ShouldRetryDoorDetour(now, _doorDetourFailedUntil, _doorDetourFailedTarget, target) &&
                    TryApplyAlternativePath(zone, position, target))
                    _doorDetourFailedUntil = 0;
                else
                {
                    if (now >= _doorDetourFailedUntil || !_doorDetourFailedTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE))
                    {
                        _doorDetourFailedTarget = target;
                        _doorDetourFailedUntil = now + DoorDetourRetryMilliseconds;
                        ReportDoorHold(closedDoor, position, target, now);
                    }
                    PathfindingStatus = PathfindingStatus.NoPathFound;
                    _lastNoPathTick = now;
                    nextNode = null;
                    return false;
                }
            }

            // Friendly keep doors are traversed by interaction, not opened to
            // enemies. Let the original corridor reach the door, then perform
            // exactly that native interaction before advancing beyond it.
            if (TryUsePathDoor())
            {
                position = new(Owner.X, Owner.Y, Owner.Z);
                UpdatePathState(CalculatePath(_activePath, zone, position, target, DefaultFilters, true), target);
            }

            // Dequeue the next node if we're close to it, and any subsequent node that might be close.
            // Prevent corner-cutting by raycasting to the next node before removing the current one.
            // Open any doors associated with the node as we reach it.
            ManagePathProgress(zone, position);

            if (_activePath.Nodes.Count == 0)
            {
                // 799b4f507: the path to the zone border is walked; the last step crosses it, and the next call plans on in
                // the new zone.
                if (_crossZoneEntryPoint.HasValue && PathfindingStatus is PathfindingStatus.PathFound)
                {
                    nextNode = _crossZoneEntryPoint;
                    return true;
                }

                // A buffer-limited corridor is still the SAME movement order.
                // Extend it here, before the mover emits a stop. Do not wake the
                // entire brain (pet buffs, training, camp/group planning, etc.).
                // A stalled/disconnected endpoint gets no recursive retry.
                if (allowPartialContinuation && Owner is GameBot { IsAutonomousWorldBot: true } &&
                    BotTravelHandoff.CanContinuePartial(PathfindingStatus, _activePath.Origin, position, target))
                {
                    ForceReplot = true;
                    return TryGetNextNode(zone, position, target, out nextNode, false);
                }
                nextNode = null;
                return false;
            }

            nextNode = _activePath.Nodes.Peek(0).Position;
            return true;
        }

        // Battleground bots pass their own realm's keep doors too, as players do: the Midgard and Hibernia portal keeps
        // have a door on the way to the exit, and run 21 (2026-10-17) counted ~190 bots that could not leave a
        // battleground to train (Albion's exit has no door, so only Albion got out).
        // A realm's portal keep is where its bots arrive in the frontier: every bot of that realm leaves through its door.
        // Run 22 (2026-10-18): 136 Hibernian bots without an RvR objective could not leave Hibernia's portal keep in
        // Odin's Gate (120 route give-ups, door 115000902 held 35 times).
        // A bot inside its realm's keep leaves through the doors like anyone else: when a keep falls the army's objective
        // turns back to PvE with the army still inside. On 2026-10-30 four captured keeps held their armies
        // (661 route give-ups, each starting right after the capture), and 213 bots were then teleported home.
        public static bool CanUseFriendlyKeepDoor(GameNPC owner, GameKeepDoor door) =>
            owner is GameBot { IsAutonomousWorldBot: true, IsAlive: true } bot &&
            (AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.RvR) ||
             BattlegroundBrackets.IsBattlegroundRegion(bot.CurrentRegionID) ||
             door?.Component?.Keep?.IsPortalKeep == true ||
             bot.TempProperties?.GetProperty<AutonomousFrontierTransport.Request>(AutonomousFrontierTransport.RequestKey)
                 ?.Passage?.Medallion == "home_necklace" ||
             door?.Component?.Keep is { } keep && AutonomousKeepGateGoals.IsWithinWalls(keep, bot.X, bot.Y)) &&
            door?.Component?.Keep != null && bot.Realm != eRealm.None && door.Realm == bot.Realm;

        /// <summary>Whether a door on the active path may be passed by interaction (TryUsePathDoor): every door on it except
        /// those the #924 crossing rule meets only beside their own line (PathBuffer.HoldOnly).</summary>
        private bool OffersForPassing(GameDoorBase door) => !_activePath.HoldOnly.Contains(door);

        /// <summary>The doors on the active path that may be passed by interaction (#955 re-review; read by tests).</summary>
        public List<GameDoorBase> DoorsOfferedForPassing()
        {
            var offered = new List<GameDoorBase>();
            foreach (List<GameDoorBase> doors in _activePath.Doors.Values)
                foreach (GameDoorBase door in doors)
                    if (OffersForPassing(door) && !offered.Contains(door))
                        offered.Add(door);
            return offered;
        }

        private bool TryUsePathDoor()
        {
            if (Owner is not GameBot bot || bot.TempProperties.GetProperty<long>("RvrDoorPassUntil") > GameLoop.GameLoopTime)
                return false;
            for (int i = 0; i < _activePath.Nodes.Count; i++)
            {
                if (!_activePath.Doors.TryGetValue(_activePath.Nodes.Peek(i), out var doors)) continue;
                foreach (var candidate in doors)
                {
                    if (candidate is not GameKeepDoor door || !OffersForPassing(candidate) || !CanUseFriendlyKeepDoor(bot, door)) continue;
                    if (!bot.IsWithinRadius(door, Math.Min(200, WorldMgr.INTERACT_DISTANCE)) || Math.Abs(bot.Z-door.Z)>160)
                        return false;
                    if (!door.TryTraverse(bot)) return false;
                    bot.TempProperties.SetProperty("RvrDoorPassUntil", GameLoop.GameLoopTime + 2000);
                    return true;
                }
            }
            return false;
        }

        private bool TryFindClosedUnopenableDoor(Dictionary<WrappedPathfindingNode, List<GameDoorBase>> doorsOnPath, out GameDoorBase closed)
        {
            foreach (List<GameDoorBase> doorsAroundNode in doorsOnPath.Values)
            {
                foreach (GameDoorBase door in doorsAroundNode)
                {
                    if ((door.State is eDoorState.Closed || door.DoorId == KeepGateSeal.CaledonOuterGate) && !door.CanBeOpenedViaInteraction &&
                        !(door is GameKeepDoor keepDoor && CanUseFriendlyKeepDoor(Owner, keepDoor)))
                    {
                        closed = door;
                        return true;
                    }
                }
            }

            closed = null;
            return false;
        }

        /// <summary>A failed door detour is searched again once its wait is over or the target has moved.</summary>
        public static bool ShouldRetryDoorDetour(long now, long failedUntil, Vector3 failedTarget, Vector3 target) =>
            now >= failedUntil || !failedTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE);

        /// <summary>No path was found to about this target in the last <see cref="RecentFailureMilliseconds"/>.</summary>
        public bool HasRecentFailure(Vector3 target) =>
            PathfindingStatus == PathfindingStatus.NoPathFound && GameLoop.GameLoopTime - _lastNoPathTick < RecentFailureMilliseconds &&
            _lastTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE);

        private void ReportDoorHold(GameDoorBase door, Vector3 position, Vector3 target, long now)
        {
            System.Threading.Interlocked.Increment(ref _doorHoldsSinceReport);
            long next = System.Threading.Interlocked.Read(ref _nextDoorHoldReportTick);
            if (now < next || System.Threading.Interlocked.CompareExchange(ref _nextDoorHoldReportTick, now + 60_000, next) != next)
                return;
            int holds = System.Threading.Interlocked.Exchange(ref _doorHoldsSinceReport, 0);
            if (log.IsInfoEnabled)
                log.Info($"PATH_CLOSED_DOOR_HOLD holdsLastMinute={holds} npc={Owner?.Name} id={Owner?.ObjectID} region={Owner?.CurrentRegionID} " +
                         $"at={position.X:0},{position.Y:0},{position.Z:0} target={target.X:0},{target.Y:0},{target.Z:0} " +
                         $"door={door?.Name} doorId={door?.DoorId} doorAt={door?.X},{door?.Y},{door?.Z}");
        }

        /// <summary>
        /// Updates the off-mesh link commit and returns whether the NPC is crossing a link. It commits when it stands at a
        /// link's start (c2ab4a2e6: not earlier, when the link is merely the next node) and is released at the link's far
        /// end, or after <see cref="OffMeshCommitTimeoutMilliseconds"/> (a Living Server guard: a mob knocked off a ladder
        /// would otherwise never replot again).
        /// </summary>
        private bool UpdateOffMeshLinkState(Vector3 position)
        {
            if (_offMeshCommitEnd.HasValue)
            {
                if ((_offMeshCommitEnd.Value - position).LengthSquared() <= NODE_REACHED_DISTANCE * NODE_REACHED_DISTANCE ||
                    GameLoop.GameLoopTime >= _offMeshCommitUntil)
                    _offMeshCommitEnd = null;

                return _offMeshCommitEnd.HasValue;
            }

            if (!_activePath.Nodes.TryPeek(0, out WrappedPathfindingNode next) || !IsJumpNode(next))
                return false;

            if ((next.Position - position).LengthSquared() > NODE_REACHED_DISTANCE * NODE_REACHED_DISTANCE)
                return false;

            _offMeshCommitEnd = _activePath.Nodes.Peek(ResolveOffMeshLinkEndIndex()).Position;
            _offMeshCommitUntil = GameLoop.GameLoopTime + OffMeshCommitTimeoutMilliseconds;
            return true;
        }

        private int ResolveOffMeshLinkEndIndex()
        {
            int count = _activePath.Nodes.Count;

            if (count <= 0)
                return 0;

            int firstNonJump = 0;

            while (firstNonJump < count && IsJumpNode(_activePath.Nodes.Peek(firstNonJump)))
                firstNonJump++;

            return firstNonJump < count ? firstNonJump : count - 1;
        }

        private static bool IsJumpNode(WrappedPathfindingNode node) => (node.Flags & EDtPolyFlags.Jump) != 0;

        private bool TryApplyAlternativePath(Zone zone, Vector3 position, Vector3 target)
        {
            Vector3 goal = _crossZoneEntryPoint.HasValue ? _lastGoal : target;
            PathfindingStatus altStatus = CalculatePath(_calculationBuffer, zone, position, goal, BlockingDoorAvoidanceFilters);

            // Stop here if the alternative path isn't complete.
            // This prevents NPCs from trying to get closer to their target by walking to the other side of a keep.
            // Basically, if the primary path contains an impassable doors, take the alternative path unless it isn't complete.
            if (altStatus is PathfindingStatus.PathFound && !CrossesShutSealedDoor(_calculationBuffer))
            {
                (_activePath, _calculationBuffer) = (_calculationBuffer, _activePath);
                UpdatePathState(altStatus, target);
                return true;
            }

            PathfindingStatus = PathfindingStatus.NoPathFound;
            _lastNoPathTick = GameLoop.GameLoopTime;
            return false;
        }

        private void UpdatePathState(PathfindingStatus status, Vector3 target)
        {
            PathfindingStatus = status;
            if (status == PathfindingStatus.NoPathFound)
                _lastNoPathTick = GameLoop.GameLoopTime;
            _lastTarget = target;
            ForceReplot = false;
            _pathVisualization?.Visualize(_activePath.Nodes, Owner.CurrentRegion);
        }

        private void ManagePathProgress(Zone zone, Vector3 position)
        {
            if (!_activePath.Nodes.TryPeek(0, out WrappedPathfindingNode current) || !Owner.IsWithinRadius(current.Position, NODE_REACHED_DISTANCE))
                return;

            // Raid dungeon climb links (Glacier, Darkness Falls, Caer Sidi, Galladoria) follow the original
            // surfaces in 3D.
            // A floor-only LOS shortcut must not skip their intermediate nodes.
            // All ordinary walking, other zones, horses and players retain their
            // existing movement smoothing and cadence.
            // Run 13 (2026-10-16): bots walking Caer Sidi's lift link (964 up over 45) still stalled half way up and
            // dropped off the mesh, even node by node, and the raid lost Bane of Hope at 3% while they hung there. A bot
            // at the foot of a near-vertical link rides it: it is placed on the link's far end, as a lift would carry it.
            if (Owner is GameBot && _activePath.Nodes.Count > 1 &&
                _activePath.Nodes.Peek(1) is var far && IsVerticalLink(current.Flags | far.Flags, current.Position, far.Position))
            {
                _activePath.Doors.Remove(_activePath.Nodes.Dequeue(), out _);
                _activePath.Doors.Remove(_activePath.Nodes.Dequeue(), out _);
                Owner.MoveInRegion(Owner.CurrentRegionID, (int)far.Position.X, (int)far.Position.Y, (int)far.Position.Z, Owner.Heading, true);
                return;
            }

            bool exactClimb = RequiresExactClimbNode(Owner is GameBot, zone.ID, current.Flags,
                _activePath.Nodes.Count > 1 ? _activePath.Nodes.Peek(1).Flags : 0);

            int nodesToRemove = 0;
            int count = _activePath.Nodes.Count;

            for (int i = 1; i < count; i++)
            {
                if (exactClimb) break;
                Vector3 candidatePosition = _activePath.Nodes.Peek(i).Position;

                if (!Owner.IsWithinRadius(candidatePosition, NODE_MAX_SKIP_DISTANCE))
                    break;

                if (!PathfindingProvider.Instance.HasLineOfSight(zone, position, candidatePosition, DefaultFilters))
                    break;

                nodesToRemove = i;
            }

            // If we don't have LoS to any subsequent node, only remove the current one if we're really close, or if we're moving away from it.
            if (nodesToRemove == 0)
            {
                if (Owner.IsWithinRadius(current.Position, NODE_REACHED_DISTANCE_STRICT))
                    nodesToRemove = 1;
                else if (!exactClimb && Owner.movementComponent.IsMoving)
                {
                    float dot = Vector3.Dot(current.Position - position, Vector3.Normalize(Owner.movementComponent.Velocity));

                    if (dot < 0f)
                        nodesToRemove = 1;
                }
            }

            for (int i = 0; i < nodesToRemove; i++)
            {
                WrappedPathfindingNode node = _activePath.Nodes.Dequeue();

                if (_activePath.Doors.Remove(node, out List<GameDoorBase> doors))
                {
                    // Owner 2026-10-07: bots kept working the border keep door levers, so the player could not use
                    // them. Bots walk through openable doors anyway; only other NPCs open them on the way.
                    if (Owner is GameBot) continue;
                    // Port of OpenDAoC-Core 15e7e3196: an NPC passing an open door keeps it open (GameDoor.Open extends its
                    // timer), so it doesn't close on the NPC's back while it walks through.
                    foreach (GameDoorBase door in doors)
                    {
                        if (door.CanBeOpenedViaInteraction)
                            door.Open();
                    }
                }
            }
        }

        // Run 12 (2026-10-15): Caer Sidi's lift link (39026,31690 up 964 to the floor above) left 30+ raiders and their
        // pets hanging between the two floors, cut off from the mesh, until they were regrouped; Galladoria too.
        /// <summary>An off-mesh (jump) link that rises or drops at least 300 units and at least twice as far as it runs.</summary>
        public static bool IsVerticalLink(EDtPolyFlags flags, Vector3 from, Vector3 to)
        {
            float rise = Math.Abs(to.Z - from.Z);
            float run = Vector2.Distance(new(from.X, from.Y), new(to.X, to.Y));
            return (flags & EDtPolyFlags.Jump) != 0 && rise >= 300 && rise >= 2 * run;
        }

        public static bool RequiresExactClimbNode(bool bot, ushort zone, EDtPolyFlags current, EDtPolyFlags next) =>
            bot && (zone is 160 or 249 or 60 or 191) && ((current | next) & EDtPolyFlags.Jump) != 0;

        public bool TryGetClosestReachableNode(Zone zone, Vector3 position, Vector3 target, out Vector3? node)
        {
            // b693fee89: never touch the active path while crossing an off-mesh link (it corrupted the link state and left
            // NPCs stuck on ladders).
            if (IsJumping)
            {
                node = null;
                return false;
            }

            if (ForceReplot || !_lastTarget.IsInRange(target, MIN_TARGET_DIFF_REPLOT_DISTANCE))
            {
                CalculatePath(_activePath, zone, position, target, DefaultFilters);
                _lastTarget = target;
                ForceReplot = false;
            }

            if (_activePath.Nodes.Count <= 0)
            {
                node = null;
                return false;
            }

            node = _activePath.Nodes.Peek(_activePath.Nodes.Count - 1).Position;
            return true;
        }

        public void ToggleVisualization()
        {
            if (_pathVisualization != null)
            {
                _pathVisualization.CleanUp();
                _pathVisualization = null;
                return;
            }

            _pathVisualization = new();
        }

        /// <summary>Route state for a stall trace: status, nodes left, next node and each door on the path.</summary>
        public string DescribeRoute()
        {
            var text = new System.Text.StringBuilder();
            text.Append($"path={PathfindingStatus} nodes={_activePath.Nodes.Count}");
            if (_activePath.Nodes.Count > 0)
            {
                Vector3 next = _activePath.Nodes.Peek(0).Position;
                text.Append($" next={next.X:0},{next.Y:0},{next.Z:0}");
            }
            text.Append($" target={_lastTarget.X:0},{_lastTarget.Y:0},{_lastTarget.Z:0} doors=");
            int listed = 0;
            foreach (List<GameDoorBase> doors in _activePath.Doors.Values)
            {
                foreach (GameDoorBase door in doors)
                {
                    if (listed++ >= 4) break;
                    GameKeepDoor keepDoor = door as GameKeepDoor;
                    text.Append($"[{door.DoorId} {door.GetType().Name} {door.State} realm={GlobalConstants.RealmToName(door.Realm)} " +
                                $"keep={keepDoor?.Component?.Keep?.KeepID.ToString() ?? "-"} portal={keepDoor?.Component?.Keep?.IsPortalKeep} " +
                                $"usable={(keepDoor != null && CanUseFriendlyKeepDoor(Owner, keepDoor))} interact={door.CanBeOpenedViaInteraction} " +
                                $"dist={Owner.GetDistanceTo(door)}]");
                }
            }
            if (Owner is GameBot bot)
                text.Append($" doorPassIn={bot.TempProperties.GetProperty<long>("RvrDoorPassUntil") - GameLoop.GameLoopTime}");
            return text.ToString();
        }

        public override string ToString()
        {
            return $"{nameof(Pathfinder)}[Target={_lastTarget}, " +
                $"Nodes={_activePath.Nodes.Count}, " +
                $"NextNode={(_activePath.Nodes.Count > 0 ? _activePath.Nodes.Peek(0).ToString() : null)}]";
        }

        private class PathBuffer
        {
            public Vector3 Origin;
            public RingQueue<WrappedPathfindingNode> Nodes { get; } = new();
            public Dictionary<WrappedPathfindingNode, List<GameDoorBase>> Doors { get; } = new();
            /// <summary>Doors of the #924 crossing rule this path meets only beside their own line: hold, never pass through.</summary>
            public HashSet<GameDoorBase> HoldOnly { get; } = new();

            public void Clear()
            {
                Nodes.Clear();
                Doors.Clear();
                HoldOnly.Clear();
            }
        }
    }
}
