using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// Issue #1130: <see cref="AutonomousKeepPocketEscape.TryStrandedLanding"/> moves a gamebot off a cut-off patch of mesh (the
/// rc.6 Snowdonia shelf at 518758,368000 z 9800) only after two "No connected exterior route" failures, only when its own floor
/// has no way out, only to the nearest floor of another island that has one, within 2048 flat, asking about at most 16 floors.
/// The installed case is <c>UT_KeepPocket1130</c> on the navmesh job.
/// </summary>
[TestFixture]
public class UT_KeepStrandedEscape1130
{
    private static readonly Vector3 Shelf = new(518758, 368000, 9800);
    private static readonly Vector3 Ground = new(518900, 367200, 9000);

    private static bool Land(int failures, Vector3 pocket, IEnumerable<Vector3> floors, Func<Vector3, bool> wayOut,
        Func<Vector3, bool> island, out Vector3 floor) =>
        AutonomousKeepPocketEscape.TryStrandedLanding(failures, pocket, floors, wayOut, island, out floor);

    [Test]
    public void TwoFailuresMoveTheBotToTheNearestFloorWithAWayOut()
    {
        Func<Vector3, bool> wayOut = p => p.Z < 9500;
        Func<Vector3, bool> island = p => p.Z >= 9500;
        var farther = Ground + new Vector3(600, 0, 0);
        Assert.That(Land(0, Shelf, [Ground], wayOut, island, out _), Is.False);
        Assert.That(Land(1, Shelf, [Ground], wayOut, island, out _), Is.False, "one failure: not yet");
        Assert.That(Land(2, Shelf, [farther, Ground], wayOut, island, out Vector3 floor), Is.True, "two failures");
        Assert.That(floor, Is.EqualTo(Ground), "the nearest one");
        Assert.That(Land(4, Shelf, [Ground], wayOut, island, out _), Is.True, "the counter's cap (4) still moves");
    }

    [Test]
    public void AFloorWithAWayOutIsNotMoved()
    {
        Assert.That(Land(2, Shelf, [Ground], _ => true, _ => false, out _), Is.False, "the bot's floor leads on: not stranded");
        Assert.That(Land(2, Shelf, [], p => p.Z < 9500, _ => false, out _), Is.False, "no floor near");
        Assert.That(Land(2, Shelf, [Ground], _ => false, _ => false, out _), Is.False, "no floor nearby leads on either");
    }

    [Test]
    public void OnlyFloorsWithin2048FlatAreConsidered()
    {
        Assert.That(AutonomousKeepPocketEscape.StrandedReach, Is.EqualTo(2048));
        var at = Shelf + new Vector3(2048, 0, -800);
        var past = Shelf + new Vector3(2049, 0, -800);
        Assert.That(Land(2, Shelf, [at], p => p.Z < 9500, _ => false, out _), Is.True);
        Assert.That(Land(2, Shelf, [past], p => p.Z < 9500, _ => false, out _), Is.False);
    }

    [Test]
    public void FloorsOnThePocketsOwnIslandAreSkippedAndCostNoCheck()
    {
        var island = Enumerable.Range(1, 60).Select(i => Shelf + new Vector3(i * 10, 0, 0)).ToList();
        int asked = 0;
        Func<Vector3, bool> wayOut = p => { asked++; return p.Z < 9500; };
        var floors = island.Append(Ground).ToList();
        Assert.That(Land(2, Shelf, floors, wayOut, p => p.Z >= 9500, out Vector3 floor), Is.True);
        Assert.That(floor, Is.EqualTo(Ground));
        Assert.That(asked, Is.EqualTo(2), "the pocket's own floor and the landing floor, nothing on the island");
    }

    [Test]
    public void AtMostSixteenOtherFloorsAreAskedAbout()
    {
        Assert.That(AutonomousKeepPocketEscape.StrandedChecks, Is.EqualTo(16));
        var deadEnds = Enumerable.Range(1, 40).Select(i => Shelf + new Vector3(i * 40, 0, -600)).ToList();
        int asked = 0;
        Func<Vector3, bool> wayOut = p => { asked++; return false; };
        Assert.That(Land(2, Shelf, deadEnds, wayOut, _ => false, out _), Is.False);
        Assert.That(asked, Is.EqualTo(1 + 16), "the pocket floor, then sixteen candidates");
        // A way out beyond the sixteenth nearest is not found.
        var far = deadEnds.Append(Shelf + new Vector3(1900, 0, -600)).ToList();
        Assert.That(Land(2, Shelf, far, p => p.X > 520000 || p.X == Shelf.X + 1900, _ => false, out _), Is.False);
    }
}
