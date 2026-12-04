using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS.Keeps;
using DOL.Logging;

namespace DOL.GS;

/// <summary>What kind of place an RvR retreat runs to (<c>RVR_RETREAT toKind=</c>).</summary>
public enum RvrRetreatKind : byte
{
    /// <summary>A friendly keep or tower: its guards.</summary>
    Keep,
    /// <summary>The realm's own portal keep.</summary>
    Portal,
    /// <summary>One of the realm's own milegates (in its home frontier).</summary>
    Milegate,
    /// <summary>Back the way the group came (its last spot out of combat).</summary>
    Back,
    /// <summary>The realm's bindstone close by.</summary>
    Bind,
    /// <summary>Nothing else: straight away from the enemy (the rule before #533 step 2).</summary>
    Away,
}

/// <summary>A friendly place a losing group may run to, as plain values: what it is, where it stands, who holds it.</summary>
public readonly record struct RvrRetreatPlace(RvrRetreatKind Kind, Vector3 Point, eRealm Owner, string Name);

/// <summary>Where a losing group runs, the walk the planner found to it (empty: path straight to the point), and why.</summary>
public sealed record RvrRetreatChoice(RvrRetreatKind Kind, Vector3 Point, ImmutableArray<Vector3> Route, string Name, int RoutesTried)
{
    public string KindName => RvrRetreatPoint.KindName(Kind);
}

/// <summary>
/// #533 step 2: the RvR retreat point. A beaten open-field gamebot group used to run 3,000 units straight away from the
/// enemy (or to a bindstone within 4,000, which the frontier seldom has), into lakes, rocks and past the winners' keep,
/// with one route request and then a straight walk. Period groups ran to their guards: the border keep is the home door,
/// and an enemy who chases there dies (docs/rvr-audit-1.2.3/reference.md §1.6); a losing group meets at its fallback
/// point (Prima, RvR chapter, p. 323). <see cref="Choose"/> takes, in order: the nearest friendly keep, tower, portal
/// keep or own milegate within <see cref="PlaceReach"/> that the keep planner walks to (<see cref="RvrKeepRoute.TryBuild"/>,
/// at most <see cref="MaxRouteTries"/> tries), else back the way the group came, else the realm's bindstone close by,
/// else straight away. The members path to it again every <see cref="BotGroupRetreat.RepathMilliseconds"/>, waypoint by
/// waypoint along the route. Only the open-field RvR stance (RvrEngagementRuntime) calls it, so it reaches only the
/// autonomous gamebot groups RvrTacticsScope lets through: never companions, a player's group, a realm raid, keep
/// defenders, siege fighters or relic carriers (owner decision 101B: a group losing a siege fights on). #600 step 2: a
/// battleground wave's gatherers and rally holders retreat too; its stormers fight on (RvrBattlegroundProfile). No guard,
/// keep, lord or door changes.
/// </summary>
public static class RvrRetreatPoint
{
    private static readonly Logger Log = LoggerManager.Create(typeof(RvrRetreatPoint));

    /// <summary>A keep, portal keep or milegate further than this (straight line) is not a retreat point [E: design value].</summary>
    public const int PlaceReach = 8_000;
    /// <summary>At most this many walks are planned per retreat (nearest place first) [E: design value].</summary>
    public const int MaxRouteTries = 3;
    /// <summary>A route waypoint this close counts as reached: the member paths on to the next.</summary>
    public const int WaypointReach = 300;
    /// <summary>A keep's point stands this far outside its door nearest the group (in its guards' reach, not in the gate).</summary>
    public const int DoorStandOff = 250;

    /// <summary>The walk check: true with the route (waypoints ending at <paramref name="to"/>) when the planner reaches it.</summary>
    public delegate bool RouteCheck(Vector3 from, Vector3 to, out Vector3[] route);

    public static string KindName(RvrRetreatKind kind) => kind switch
    {
        RvrRetreatKind.Keep => "keep",
        RvrRetreatKind.Portal => "portal",
        RvrRetreatKind.Milegate => "milegate",
        RvrRetreatKind.Back => "back",
        RvrRetreatKind.Bind => "bind",
        _ => "away",
    };

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));

    /// <summary>
    /// Pure: where a losing group at <paramref name="here"/> runs. Places held by another realm (or nobody) are never
    /// taken, nor a place whose way leads toward the enemy (the group would run through the winners); places past
    /// <see cref="PlaceReach"/> are not tried; of the rest the nearest that <paramref name="reaches"/>
    /// walks to wins, with at most <see cref="MaxRouteTries"/> walk checks. Then back toward <paramref name="peace"/>
    /// (the group's last spot out of combat) when it is at least BotGroupRetreat.MinimumRetreatDistance away and away
    /// from the enemy; then the bindstone under BotGroupRetreat's rule (within 4,000 and away from the enemy); then
    /// straight away from <paramref name="enemies"/>.
    /// </summary>
    public static RvrRetreatChoice Choose(Vector3 here, Vector3 enemies, eRealm realm, IEnumerable<RvrRetreatPlace> places,
        RouteCheck reaches, Vector3? peace, Vector3? bind)
    {
        var candidates = new List<RvrRetreatPlace>();
        if (realm != eRealm.None && places != null)
            foreach (RvrRetreatPlace place in places)
                if (place.Owner == realm && place.Kind is RvrRetreatKind.Keep or RvrRetreatKind.Portal or RvrRetreatKind.Milegate &&
                    Flat(here, place.Point) <= PlaceReach && BotGroupRetreat.LeadsAway(here, place.Point, enemies))
                    candidates.Add(place);
        candidates.Sort((a, b) => Flat(here, a.Point).CompareTo(Flat(here, b.Point)));
        int tried = 0;
        if (reaches != null)
            foreach (RvrRetreatPlace place in candidates)
            {
                if (tried >= MaxRouteTries)
                    break;
                tried++;
                if (reaches(here, place.Point, out Vector3[] route) && route is { Length: > 0 })
                    return new(place.Kind, place.Point, [.. route], place.Name ?? string.Empty, tried);
            }
        if (peace is { } back && Flat(here, back) >= BotGroupRetreat.MinimumRetreatDistance &&
            BotGroupRetreat.LeadsAway(here, back, enemies))
            return new(RvrRetreatKind.Back, BotGroupRetreat.RetreatPoint(here, back, enemies), [], string.Empty, tried);
        if (bind is { } stone && BotGroupRetreat.SafeBind(here, stone, enemies))
            return new(RvrRetreatKind.Bind, stone, [], string.Empty, tried);
        return new(RvrRetreatKind.Away, BotGroupRetreat.RetreatPoint(here, null, enemies), [], string.Empty, tried);
    }

    /// <summary>
    /// Pure: the route waypoint a running member heads for now. It moves past every waypoint within
    /// <see cref="WaypointReach"/> of <paramref name="here"/> (never past the last), and never goes back.
    /// </summary>
    public static int NextWaypoint(IReadOnlyList<Vector3> route, int index, Vector3 here)
    {
        if (route == null || route.Count == 0)
            return 0;
        index = Math.Clamp(index, 0, route.Count - 1);
        while (index < route.Count - 1 && Flat(here, route[index]) <= WaypointReach)
            index++;
        return index;
    }

    /// <summary>The frontier a region is the home of (its own milegates stand there), or None.</summary>
    public static eRealm HomeRealmOf(ushort region) => region switch
    {
        1 => eRealm.Albion,
        100 => eRealm.Midgard,
        200 => eRealm.Hibernia,
        _ => eRealm.None,
    };

    /// <summary>Whether a check spot is a milegate (rvr-checkspots.json ids ending -amg, -hmg, -mmg).</summary>
    public static bool IsMilegate(RvrFrontierPoi spot) =>
        spot is { Kind: RvrSpotKind.Chokepoint } && spot.Id.Length > 4 && spot.Id.EndsWith("mg", StringComparison.Ordinal) &&
        spot.Id[^4] == '-' && spot.Id[^3] is 'a' or 'h' or 'm';

    /// <summary>
    /// Pure: where a keep's retreat point stands: <see cref="DoorStandOff"/> outside the door nearest the group, on the
    /// side away from the keep's centre; with no door, the same distance outside the centre toward the group.
    /// </summary>
    public static Vector3 OutsideDoor(Vector3 centre, IEnumerable<Vector3> doors, Vector3 here)
    {
        Vector3? nearest = null;
        if (doors != null)
            foreach (Vector3 door in doors)
                if (nearest == null || Flat(here, door) < Flat(here, nearest.Value))
                    nearest = door;
        Vector3 from = nearest ?? centre;
        Vector2 out2 = nearest.HasValue ? new(from.X - centre.X, from.Y - centre.Y) : new(here.X - centre.X, here.Y - centre.Y);
        if (out2.LengthSquared() < 1)
            out2 = new(1, 0);
        int distance = nearest.HasValue ? DoorStandOff : DoorStandOff * 3;
        Vector2 spot = new Vector2(from.X, from.Y) + Vector2.Normalize(out2) * distance;
        return new(spot.X, spot.Y, from.Z);
    }

    // ---- the world --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The friendly places in a region: every keep and tower the realm holds (portal keeps as such), and in the realm's
    /// home frontier its usable milegates from the check-spot catalog. Reads the game.
    /// </summary>
    public static List<RvrRetreatPlace> PlacesIn(ushort regionId, eRealm realm, Vector3 here)
    {
        var places = new List<RvrRetreatPlace>();
        if (realm == eRealm.None)
            return places;
        if (GameServer.KeepManager?.GetKeepsOfRegion(regionId) is { } keeps)
            foreach (AbstractGameKeep keep in keeps)
            {
                if (keep == null || keep.Realm != realm)
                    continue;
                var doors = new List<Vector3>();
                foreach (GameKeepDoor door in keep.Doors.Values)
                    if (door != null)
                        doors.Add(new(door.X, door.Y, door.Z));
                places.Add(new(keep.IsPortalKeep ? RvrRetreatKind.Portal : RvrRetreatKind.Keep,
                    OutsideDoor(new(keep.X, keep.Y, keep.Z), doors, here), keep.Realm, keep.Name ?? string.Empty));
            }
        if (HomeRealmOf(regionId) == realm && RvrCheckSpots.Catalog is { } catalog && catalog.Frontier(regionId) is { } frontier)
            foreach (RvrFrontierPoi spot in frontier.Spots)
                if (IsMilegate(spot) && catalog.Usable(spot, realm))
                    places.Add(new(RvrRetreatKind.Milegate, spot.Stand, realm, spot.Label));
        return places;
    }

    /// <summary>
    /// The live choice for a group of <paramref name="realm"/> fighting at <paramref name="here"/>: the friendly places of
    /// the region, the keep planner's walk (the realm's doors open, enemy doors shut; points put on the floor first), the
    /// group's last spot out of combat (its leader's, else this bot's) and the realm's bindstone. Any failure of the
    /// world reads falls back to the bind and straight-away rule, so a retreat is never lost to it.
    /// </summary>
    public static RvrRetreatChoice ChooseFor(GameBot bot, ushort regionId, eRealm realm, Vector3 here, Vector3 enemies)
    {
        Vector3? bind = BotGroupRetreat.NearestBind(regionId, (int)here.X, (int)here.Y, realm);
        Vector3? peace = null;
        foreach (GameBot member in new[] { bot?.Group?.LivingLeader as GameBot, bot })
            if (member?.Brain is BotBrain brain && brain.TryLastPeacePosition(regionId, out Vector3 spot))
            {
                peace = spot;
                break;
            }
        List<RvrRetreatPlace> places = [];
        RouteCheck reaches = null;
        try
        {
            Region region = WorldMgr.GetRegion(regionId);
            IPathfindingMgr provider = PathfindingProvider.Instance;
            if (region != null && provider is { IsAvailable: true })
            {
                places = PlacesIn(regionId, realm, here);
                IPathfindingMgr nav = AutonomousKeepApproachNavigation.ForRealm(provider, region, realm);
                reaches = (Vector3 from, Vector3 to, out Vector3[] route) =>
                {
                    route = [];
                    Vector3? start = Floor(nav, region, from);
                    Vector3? goal = Floor(nav, region, to);
                    return start.HasValue && goal.HasValue &&
                           RvrKeepRoute.TryBuild(region, nav, realm, start.Value, goal.Value, out route);
                };
            }
        }
        catch (Exception exception)
        {
            places = [];
            reaches = null;
            Failed(regionId, exception);
        }
        try
        {
            return Choose(here, enemies, realm, places, reaches, peace, bind);
        }
        catch (Exception exception)
        {
            Failed(regionId, exception);
            return Choose(here, enemies, realm, [], null, peace, bind);
        }
    }

    /// <summary>One warning line; a logger that is not set up (a test run) never costs the retreat its point.</summary>
    private static void Failed(ushort regionId, Exception exception)
    {
        try
        {
            if (Log.IsWarnEnabled)
                Log.Warn($"RVR_RETREAT_POINT_FAILED region={regionId} reason=\"{exception.GetType().Name}: {exception.Message}\"");
        }
        catch (NullReferenceException) { }
    }

    private static Vector3? Floor(IPathfindingMgr nav, Region region, Vector3 point)
    {
        Zone zone = region.GetZone((int)point.X, (int)point.Y);
        return zone == null || !nav.HasNavmesh(zone) ? null : nav.GetClosestPoint(zone, point, 256, 256, 512, nav.DefaultFilters);
    }
}
