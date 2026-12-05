using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// Issue #1130: <see cref="AutonomousKeepPocketEscape.TryStrandedLanding"/> moves a gamebot off cut-off ground (the rc.6
/// Snowdonia shelf and plateau around 518758,368000) only after two "No connected exterior route" failures, only when its own
/// floor has no way out, only to the nearest floor that has one, within 2048 flat, asking about at most 24 floors. The installed
/// case is <c>UT_KeepPocket1130</c> on the navmesh job.
/// </summary>
[TestFixture]
public class UT_KeepStrandedEscape1130
{
    private static readonly Vector3 Shelf = new(518758, 368000, 9800);
    private static readonly Vector3 Ground = new(518900, 367200, 9000);

    private static bool Land(int failures, Vector3 pocket, IEnumerable<Vector3> floors, Func<Vector3, bool> wayOut, out Vector3 floor) =>
        AutonomousKeepPocketEscape.TryStrandedLanding(failures, pocket, floors, wayOut, out floor);

    [Test]
    public void TwoFailuresMoveTheBotToTheNearestFloorWithAWayOut()
    {
        Func<Vector3, bool> wayOut = p => p.Z < 9500;
        var farther = Ground + new Vector3(600, 0, 0);
        Assert.That(Land(0, Shelf, [Ground], wayOut, out _), Is.False);
        Assert.That(Land(1, Shelf, [Ground], wayOut, out _), Is.False, "one failure: not yet");
        Assert.That(Land(2, Shelf, [farther, Ground], wayOut, out Vector3 floor), Is.True, "two failures");
        Assert.That(floor, Is.EqualTo(Ground), "the nearest one");
        Assert.That(Land(4, Shelf, [Ground], wayOut, out _), Is.True, "the counter's cap (4) still moves");
    }

    [Test]
    public void AFloorWithAWayOutIsNotMoved()
    {
        Assert.That(Land(2, Shelf, [Ground], _ => true, out _), Is.False, "the bot's floor leads on: not stranded");
        Assert.That(Land(2, Shelf, [], p => p.Z < 9500, out _), Is.False, "no floor near");
        Assert.That(Land(2, Shelf, [Ground], _ => false, out _), Is.False, "no floor nearby leads on either");
    }

    [Test]
    public void OnlyFloorsWithin2048FlatAreConsidered()
    {
        Assert.That(AutonomousKeepPocketEscape.StrandedReach, Is.EqualTo(2048));
        var at = Shelf + new Vector3(2048, 0, -800);
        var past = Shelf + new Vector3(2049, 0, -800);
        Assert.That(Land(2, Shelf, [at], p => p.Z < 9500, out _), Is.True);
        Assert.That(Land(2, Shelf, [past], p => p.Z < 9500, out _), Is.False);
    }

    [Test]
    public void ARefusedFloorDoesNotRuleOutItsNeighbours()
    {
        // The planner refuses the floors nearest the bot and accepts one 128 away on the same ground (rc.6 plateau): rank 2.
        var near = new[] { Shelf + new Vector3(0, 64, -100), Shelf + new Vector3(0, -64, -150), Shelf + new Vector3(128, 0, -224) };
        int asked = 0;
        Func<Vector3, bool> wayOut = p => { asked++; return p == near[2]; };
        Assert.That(Land(2, Shelf, near, wayOut, out Vector3 floor), Is.True);
        Assert.That(floor, Is.EqualTo(near[2]));
        Assert.That(asked, Is.EqualTo(4), "the bot's floor, then three candidates nearest first");
    }

    [Test]
    public void TheBotsOwnFloorIsNotALanding()
    {
        Assert.That(Land(2, Shelf, [Shelf + new Vector3(10, 0, 0)], p => p != Shelf, out _), Is.False, "under 32 away is the same spot");
    }

    [Test]
    public void AtMostTwentyFourFloorsAreAskedAbout()
    {
        Assert.That(AutonomousKeepPocketEscape.StrandedChecks, Is.EqualTo(24));
        var floors = Enumerable.Range(1, 40).Select(i => Shelf + new Vector3(i * 40, 0, -600)).ToList();
        int asked = 0;
        Func<Vector3, bool> wayOut = p => { asked++; return false; };
        Assert.That(Land(2, Shelf, floors, wayOut, out _), Is.False);
        Assert.That(asked, Is.EqualTo(1 + 24), "the bot's floor, then twenty-four candidates");
        // A way out beyond the twenty-fourth nearest is not found.
        Assert.That(Land(2, Shelf, floors, p => p == floors[30], out _), Is.False);
        Assert.That(Land(2, Shelf, floors, p => p == floors[10], out Vector3 floor), Is.True);
        Assert.That(floor, Is.EqualTo(floors[10]));
    }
}
