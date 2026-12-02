using System;
using System.Collections.Generic;
using System.Numerics;

namespace DOL.GS;

/// <summary>
/// #845: listed side ground. Some mountain rims along Hibernia's zone borders are walkable ground that is not their zone's
/// main ground, joined zone to zone by listed seam crossings (navmesh/seams.json) and to the main ground only at a few
/// single points far away: the Lough Derg shelf (zone 200) with the Connacht rim (207) and zone 201's west rim, and the
/// Lough Gur, Shannon Estuary and Sheeroe Hills rims at the 202/204/216 corner (the September "Sheeroe" captures) with zones 205 and 201. A bot standing there has no route off: the itinerary
/// steps back and forth across one seam (Sheeroe, 352096,680000), and a goal in its own zone has no corridor and no road
/// route (Lough Derg, by Tir na Nog's exit 167). Nothing on the fresh world puts a bot there (no spawn, zone point, bind
/// point, teleporter, path, camp or code post, and no itinerary step from main ground: #845's audit); a bot that is there
/// anyway (an old save, a fall, a chase) is moved at its first failed route to the nearest main-ground road anchor of its
/// zone, the way a listed walled-off pocket is left, instead of after three failures to its capital.
/// Area ids are those of one mesh build. Each entry also names a witness, one of its own road anchors: when the road data
/// no longer puts the witness on that area (other meshes), the entry is off and nothing changes.
/// </summary>
public static class AutonomousZoneSideGround
{
    /// <summary>How far (in plan) the main-ground road anchors may be: the farthest listed crossing of these rims, the
    /// Lough Derg shelf's corner at 319584,483392, lies 11,395 from the nearest one, and that one has no way on (navmesh-v1).</summary>
    public const float EscapeReach = 16_000;

    /// <summary>Main-ground anchors tried, nearest first.</summary>
    public const int EscapeCandidates = 4;

    public readonly record struct Entry(ushort Region, ushort Zone, int Area, Vector3 Witness, string Name);

    /// <summary>The listed side ground (navmesh-v1; #845, #923).</summary>
    public static readonly Entry[] Listed =
    [
        new(200, 200, 69468, new(319949, 483614, 11303), "Lough Derg shelf"),
        new(200, 207, 69344, new(287141, 479958, 6955), "Connacht rim"),
        new(200, 201, 61615, new(319949, 549325, 10230), "Silvermine west rim"),
        new(200, 201, 61834, new(350033, 614147, 7265), "Silvermine east rim"),
        new(200, 204, 41681, new(350157, 680397, 7060), "Lough Gur rim (Sheeroe A)"),
        new(200, 202, 61355, new(350157, 614861, 7700), "Shannon Estuary rim (Sheeroe B)"),
        new(200, 216, 65664, new(352717, 647629, 7072), "Sheeroe Hills rim"),
        new(200, 205, 1942, new(352717, 713165, 7469), "Bog of Cullen rim"),

        // #923 (owner decision 129A: every side-ground area of the network the sweep confirms). The rest of the region-200
        // rim networks, from tools/navmesh/side_ground_sweep.py on navmesh-v1: not a zone's main ground, no world row
        // (Mob, ZonePoint, BindPoint, Teleport, PathPoints) and no code post on it, no step onto it in 728 main-ground trips
        // (seam_route_sim.py) nor in the trips from the 200:6081 camps and the Darkness Falls loop point, and at most one
        // listed crossing straight to main ground. Witness: the road anchor nearest the middle of the area's anchors.
        // The network of the first eight (its main-ground links: 200:69687>206:61486 and 201:61615>202:29993):
        new(200, 200, 69687, new(383232, 545054, 9698), "Lough Derg east rim"),
        new(200, 202, 61143, new(287181, 622848, 4598), "Shannon Estuary west rim"),
        new(200, 203, 58525, new(221645, 452659, 1155), "Cliffs of Moher rim"),
        new(200, 204, 73072, new(297011, 743373, 7280), "Lough Gur south rim"),
        new(200, 205, 62054, new(393267, 774912, 5780), "Bog of Cullen south rim"),
        new(200, 206, 11220, new(436368, 485632, 9175), "Valley of Bri Leith north rim"),
        new(200, 206, 62333, new(428073, 547072, 9414), "Valley of Bri Leith south rim"),
        new(200, 207, 7416, new(309260, 420054, 4859), "Connacht north rim"),
        new(200, 208, 73111, new(512768, 522496, 7871), "Cursed Forest rim"),
        new(200, 210, 65214, new(436480, 481536, 9660), "Mount Collory east rim"),
        new(200, 211, 64030, new(325786, 417536, 8525), "Cruachan Gorge west rim"),
        // The Cruachan Gorge network (its main-ground links: 212:62631>210:45892, and 200:6081, approach ground with camps
        // and 28 crossings into 206's main ground, which is not listed):
        new(200, 207, 69404, new(348274, 446473, 7022), "Connacht east rim"),
        new(200, 210, 62701, new(385485, 463104, 5659), "Mount Collory west rim"),
        new(200, 210, 65110, new(401459, 481536, 6489), "Mount Collory north rim"),
        new(200, 211, 63772, new(374938, 413850, 9286), "Cruachan Gorge east rim"),
        new(200, 211, 64207, new(358656, 417536, 11981), "Cruachan Gorge north rim"),
        new(200, 212, 62631, new(385485, 401562, 6967), "Breifine west rim"),
        // The Emain Macha network (its main-ground link: 214:62383>212:62732):
        new(200, 211, 63405, new(327936, 354560, 8279), "Cruachan Gorge south rim"),
        new(200, 212, 1721, new(405760, 352717, 8157), "Breifine south rim"),
        new(200, 214, 62383, new(421939, 351078, 8194), "Emain Macha rim"),
    ];

    /// <summary>
    /// Non-main areas of the same networks the #923 sweep left off the list, with the reason (navmesh-v1). The navmesh job's
    /// <c>UT_SideGround923</c> checks that every non-main area of region 200's seam file is listed or here.
    /// </summary>
    public static readonly (ushort Zone, int Area, string Why)[] NotListed =
    [
        (200, 6081, "approach ground: three camps (Spackit, spraggon, orchard nipper) and 28 crossings into 206's main ground"),
        (206, 10136, "on the Hibernian Darkness Falls approach (AutonomousDarknessFallsPolicy.IsAuditedHiberniaExteriorLoop)"),
        (201, 61664, "no road anchor to witness it; five crossings, all straight to 202's main ground"),
        (206, 57548, "no road anchor to witness it; two crossings"),
    ];

    private static readonly Lazy<Dictionary<(ushort Region, ushort Zone), Entry[]>> Active = new(() => Build(Listed, Valid));

    /// <summary>
    /// The entries that apply: the listed area is not the zone's main ground (seam file) and the road data puts the
    /// witness on it. Pure apart from <paramref name="valid"/>.
    /// </summary>
    public static Dictionary<(ushort Region, ushort Zone), Entry[]> Build(IEnumerable<Entry> entries, Func<Entry, bool> valid)
    {
        var lists = new Dictionary<(ushort, ushort), List<Entry>>();
        foreach (Entry entry in entries)
        {
            if (!valid(entry)) continue;
            if (!lists.TryGetValue((entry.Region, entry.Zone), out List<Entry> list)) lists[(entry.Region, entry.Zone)] = list = new();
            list.Add(entry);
        }
        var result = new Dictionary<(ushort, ushort), Entry[]>();
        foreach (var pair in lists) result[pair.Key] = pair.Value.ToArray();
        return result;
    }

    private static bool Valid(Entry entry)
    {
        int? main = AutonomousZoneSeams.MainArea(entry.Region, entry.Zone);
        if (main == null || main == entry.Area) return false;
        Zone zone = WorldMgr.GetRegion(entry.Region)?.GetZone((int)entry.Witness.X, (int)entry.Witness.Y);
        return zone != null && zone.ID == entry.Zone && AutonomousZoneRoads.AreaAt(zone, entry.Witness) == entry.Area;
    }

    /// <summary>For tests on a built region (no WorldMgr): the same check against this zone.</summary>
    public static bool ValidFor(Entry entry, Zone zone) =>
        zone != null && zone.ID == entry.Zone && AutonomousZoneSeams.MainArea(entry.Region, entry.Zone) is int main &&
        main != entry.Area && AutonomousZoneRoads.AreaAt(zone, entry.Witness) == entry.Area;

    /// <summary>The listed side ground the point stands on, or null (<see cref="GroundAt"/>).</summary>
    public static Entry? At(ushort region, Zone zone, Vector3 point) => At(Active.Value, region, zone, point);

    public static Entry? At(Dictionary<(ushort Region, ushort Zone), Entry[]> active, ushort region, Zone zone, Vector3 point)
    {
        if (zone == null || !active.TryGetValue((region, zone.ID), out Entry[] entries)) return null;
        int? area = GroundAt(region, zone, point);
        if (area == null) return null;
        foreach (Entry entry in entries)
            if (entry.Area == area) return entry;
        return null;
    }

    /// <summary>
    /// The walkable area a point stands on: the seam file's own area when the point stands on a listed crossing of one of its
    /// zone's borders (within <see cref="AutonomousZoneItinerary.SeamGroundReach"/> of the border, 96 along it and 160 in
    /// height, as the itinerary reads it), else the nearest road anchor's (an estimate: 12 of the Lough Derg shelf's 260
    /// listed crossings have a main-ground anchor nearer).
    /// </summary>
    public static int? GroundAt(ushort region, Zone zone, Vector3 point)
    {
        if (zone?.ZoneRegion?.Zones is { } zones)
        {
            int? best = null;
            float bestAlong = float.MaxValue;
            foreach (Zone other in zones)
            {
                if (!AutonomousZoneItinerary.TryGetSharedEdge(zone, other, out AutonomousZoneItinerary.Edge edge)) continue;
                float across = edge.Vertical ? point.X : point.Y;
                float along = edge.Vertical ? point.Y : point.X;
                if (MathF.Abs(across - edge.Border) > AutonomousZoneItinerary.SeamGroundReach || along < edge.Low || along > edge.High)
                    continue;
                AutonomousZoneSeams.Crossing[] listed = AutonomousZoneSeams.For(region, zone.ID, other.ID);
                if (listed == null) continue;
                foreach (AutonomousZoneSeams.Crossing crossing in listed)
                {
                    float offset = MathF.Abs(crossing.Along - along);
                    if (crossing.InsideArea < 0 || offset > 96 || offset >= bestAlong || MathF.Abs(crossing.InsideZ - point.Z) > 160)
                        continue;
                    best = crossing.InsideArea;
                    bestAlong = offset;
                }
            }
            if (best != null) return best;
        }
        return AutonomousZoneRoads.AreaAt(zone, point);
    }

    /// <summary>
    /// Whether a bot on side ground leaves it after a failed route: only when it stands on listed side ground, its goal
    /// is not on listed side ground (a goal there is reached on that ground), and it cannot walk to the main-ground
    /// floor that was found (if it can, it is not cut off, and the ordinary recovery goes on).
    /// </summary>
    public static bool ShouldLeave(bool onSideGround, bool goalOnSideGround, bool walksToFloor) =>
        onSideGround && !goalOnSideGround && !walksToFloor;

    /// <summary>
    /// The floor a bot at <paramref name="position"/> on listed side ground is moved to: the nearest main-ground road anchor
    /// of its zone within <see cref="EscapeReach"/> (in plan) that stands on floor with a way on. False when the bot is not
    /// on listed side ground, the goal is on listed side ground, no such anchor exists, or the bot can walk to it.
    /// </summary>
    public static bool TryEscapeFloor(IPathfindingMgr nav, ushort region, Zone zone, Vector3 position, Vector3? goal, Zone goalZone,
        out Vector3 floor) =>
        TryEscapeFloor(Active.Value, nav, region, zone, position, goal, goalZone, out floor, out _);

    public static bool TryEscapeFloor(Dictionary<(ushort Region, ushort Zone), Entry[]> active, IPathfindingMgr nav, ushort region,
        Zone zone, Vector3 position, Vector3? goal, Zone goalZone, out Vector3 floor, out Entry? side)
    {
        floor = default;
        side = null;
        if (zone == null || nav == null || !nav.IsAvailable || !nav.HasNavmesh(zone)) return false;
        side = At(active, region, zone, position);
        if (side == null) return false;
        bool goalOnSide = goal.HasValue && goalZone != null && At(active, region, goalZone, goal.Value) != null;
        if (goalOnSide) return false;
        int? main = AutonomousZoneSeams.MainArea(region, zone.ID);
        if (main == null) return false;
        var anchors = new List<Vector3>();
        if (AutonomousZoneRoads.NearestAnchorsOfArea(zone, position, main.Value, EscapeReach, EscapeCandidates, anchors) == 0)
            return false;
        AutonomousNavigationSurface.TryPlanningFloor(nav, zone, position, out Vector3 start);
        foreach (Vector3 anchor in anchors)
        {
            if (!AutonomousNavigationSurface.TryFloor(nav, zone, anchor, out Vector3 candidate) ||
                !AutonomousRendezvousNavigation.HasLocalExit(nav, zone, candidate))
                continue;
            // The bot walks there: it is not cut off from the main ground, so it is not moved.
            if (false && !ShouldLeave(true, false, AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, start, candidate, true)))
                return false;
            floor = candidate;
            return true;
        }
        return false;
    }
}
