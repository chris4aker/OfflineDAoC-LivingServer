using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DOL.GS;

/// <summary>
/// Issue #854, owner decision Q 854-D1 = A (2026-12-02): an autonomous gamebot whose keep route has failed
/// "No connected exterior route" <see cref="FailuresBeforeEscape"/> times from a navmesh pocket inside a keep its realm
/// holds is moved straight up to the connected floor above it, within <see cref="AboveReach"/>, as
/// <c>AutonomousRvrMusterPost.TryRestartPoint</c> restarts bots by the arrival point. rc.3 (build 1226c04e6f56): Caer
/// Erasleigh's courtyard pocket (floor 6137.6, 15 polygons, 61 rows from 8 bots) and Caer Sursbrooke's two under the keep
/// building (5849.6), each with the keep's connected floor 192-208 straight above and no door in reach
/// (<c>UT_KeepPocket854</c>). Per keep, at runtime; no navmesh file changes. Gamebots only: the caller is keep travel.
/// </summary>
public static class AutonomousKeepPocketEscape
{
    /// <summary>"No connected exterior route" failures from the pocket before the bot is moved (as TryRestartPoint).</summary>
    public const int FailuresBeforeEscape = 2;
    /// <summary>How far above the pocket floor the connected floor may lie (the rc.3 pockets: +192, +208).</summary>
    public const float AboveReach = 260;
    /// <summary>A floor less than this above the pocket is the pocket itself (Detour's height detail).</summary>
    public const float MinimumRise = 24;
    /// <summary>A floor found by the scan counts as straight above only this near the pocket, flat.</summary>
    public const float FlatReach = 24;
    /// <summary>The outside anchor: this far beyond the keep's outer gate, on the side away from the keep.</summary>
    public const float OutsideDistance = 300;

    /// <summary>
    /// The decision, pure apart from the delegates: after <see cref="FailuresBeforeEscape"/> failures, when
    /// <paramref name="pocket"/> has no way out and a floor of <paramref name="floorsAbove"/> lies straight above it,
    /// higher by more than <see cref="MinimumRise"/> and at most <see cref="AboveReach"/>, and has a way out, the lowest
    /// such floor.
    /// </summary>
    public static bool TryFloorAbove(int failures, Vector3 pocket, IEnumerable<Vector3> floorsAbove, Func<Vector3, bool> hasWayOut,
        out Vector3 floor)
    {
        floor = default;
        if (failures < FailuresBeforeEscape || floorsAbove == null || hasWayOut == null) return false;
        var candidates = floorsAbove.Where(f => IsStraightAbove(pocket, f)).OrderBy(f => f.Z).ToList();
        if (candidates.Count == 0 || hasWayOut(pocket)) return false;
        foreach (var f in candidates)
        {
            if (!hasWayOut(f)) continue;
            floor = f;
            return true;
        }
        return false;
    }

    /// <summary>True when <paramref name="floor"/> is straight above <paramref name="pocket"/> within the reach.</summary>
    public static bool IsStraightAbove(Vector3 pocket, Vector3 floor)
    {
        float rise = floor.Z - pocket.Z;
        return rise > MinimumRise && rise <= AboveReach &&
               Vector2.Distance(new(floor.X, floor.Y), new(pocket.X, pocket.Y)) <= FlatReach;
    }

    /// <summary>Every navmesh floor straight above <paramref name="pocket"/> within the reach (a 64-step scan).</summary>
    public static List<Vector3> FloorsAbove(IPathfindingMgr nav, Zone zone, Vector3 pocket)
    {
        var found = new List<Vector3>();
        if (nav == null || zone == null) return found;
        for (float z = pocket.Z + MinimumRise + 16; ; z += 64)
        {
            float at = Math.Min(z, pocket.Z + AboveReach);
            Vector3? f = nav.GetClosestPoint(zone, new(pocket.X, pocket.Y, at), 16, 16, 40, nav.DefaultFilters);
            if (f.HasValue && IsStraightAbove(pocket, f.Value) && found.All(o => Math.Abs(o.Z - f.Value.Z) >= MinimumRise))
                found.Add(f.Value);
            if (at >= pocket.Z + AboveReach) break;
        }
        return found;
    }

    /// <summary>
    /// The whole step on a loaded navmesh: the floor under <paramref name="current"/>, then <see cref="TryFloorAbove"/> with
    /// "a way out" as a complete corridor (the keep planner's check) to <paramref name="outside"/>.
    /// </summary>
    public static bool TryEscape(IPathfindingMgr nav, Zone zone, Vector3 current, Vector3 outside, int failures, out Vector3 floor)
    {
        floor = default;
        if (failures < FailuresBeforeEscape || nav == null || zone == null) return false;
        Vector3? pocket = nav.GetClosestPoint(zone, current, 64, 64, 64, nav.DefaultFilters);
        if (pocket == null) return false;
        return TryFloorAbove(failures, pocket.Value, FloorsAbove(nav, zone, pocket.Value),
            p => AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, p, outside), out floor);
    }

    /// <summary>
    /// The keep's outer gate (its door farthest from the centre that is not a postern), the radius of the walls it gives
    /// (the gate's flat distance from the centre) and the raw point <see cref="OutsideDistance"/> beyond it, away from the
    /// keep. Pure; the caller snaps the point to the mesh.
    /// </summary>
    public static bool TryOutsidePoint(Vector3 center, IEnumerable<(Vector3 At, ushort Heading, bool Postern)> doors,
        out Vector3 outside, out float ring)
    {
        outside = default; ring = 0;
        var c = new Vector2(center.X, center.Y);
        var gates = doors?.Where(d => !d.Postern).ToList();
        if (gates == null || gates.Count == 0) return false;
        var gate = gates.OrderByDescending(d => Vector2.Distance(new(d.At.X, d.At.Y), c)).First();
        ring = Vector2.Distance(new(gate.At.X, gate.At.Y), c);
        double angle = gate.Heading * (2 * Math.PI / 4096);
        var a = new Vector3((float)(gate.At.X - Math.Sin(angle) * OutsideDistance), (float)(gate.At.Y + Math.Cos(angle) * OutsideDistance), gate.At.Z);
        var b = new Vector3((float)(gate.At.X + Math.Sin(angle) * OutsideDistance), (float)(gate.At.Y - Math.Cos(angle) * OutsideDistance), gate.At.Z);
        outside = Vector2.Distance(new(a.X, a.Y), c) > Vector2.Distance(new(b.X, b.Y), c) ? a : b;
        return true;
    }

    /// <summary>True when <paramref name="at"/> lies inside the keep's walls (flat, within the outer gate's ring).</summary>
    public static bool InsideWalls(Vector3 center, float ring, Vector3 at) =>
        ring > 0 && Vector2.Distance(new(at.X, at.Y), new(center.X, center.Y)) <= ring;
}
