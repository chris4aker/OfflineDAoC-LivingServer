using System;
using System.Collections.Generic;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// Issue #854, owner decision Q 854-D1 = A: <see cref="AutonomousKeepPocketEscape.TryFloorAbove"/> moves a gamebot off a
/// keep pocket only after two "No connected exterior route" failures, only to a floor with a way out straight above it,
/// and only within 260. The installed case (Caer Erasleigh's pocket) is
/// <c>UT_KeepPocket854.StrandedBotAtTheErasleighPocketLandsOnTheConnectedFloorAndRoutesOut</c> on the navmesh job.
/// </summary>
[TestFixture]
public class UT_KeepPocketEscape854
{
    // Caer Erasleigh's rc.3 pocket floor and the connected floor 192 above it.
    private static readonly Vector3 Pocket = new(621152, 370592, 6137.6f);
    private static readonly Vector3 Connected = Pocket + new Vector3(0, 0, 192);

    private static Func<Vector3, bool> WayOutAbove(float z) => p => p.Z >= z;

    [Test]
    public void TwoFailuresMoveTheBotToTheConnectedFloorAbove()
    {
        Assert.That(AutonomousKeepPocketEscape.FailuresBeforeEscape, Is.EqualTo(2));
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(0, Pocket, [Connected], WayOutAbove(Connected.Z), out _), Is.False);
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(1, Pocket, [Connected], WayOutAbove(Connected.Z), out _), Is.False,
            "one failure: not yet");
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [Connected], WayOutAbove(Connected.Z), out Vector3 floor),
            Is.True, "two failures");
        Assert.That(floor, Is.EqualTo(Connected));
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(4, Pocket, [Connected], WayOutAbove(Connected.Z), out _), Is.True,
            "the counter's cap (4) still moves");
    }

    [Test]
    public void TheConnectedFloorMustLieWithin260Above()
    {
        Assert.That(AutonomousKeepPocketEscape.AboveReach, Is.EqualTo(260));
        var at260 = Pocket + new Vector3(0, 0, 260);
        var past260 = Pocket + new Vector3(0, 0, 261);
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [at260], WayOutAbove(at260.Z), out Vector3 floor), Is.True);
        Assert.That(floor, Is.EqualTo(at260));
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [past260], WayOutAbove(past260.Z), out _), Is.False,
            "261 above: out of reach");
        Assert.That(AutonomousKeepPocketEscape.IsStraightAbove(Pocket, past260), Is.False);
        Assert.That(AutonomousKeepPocketEscape.IsStraightAbove(Pocket, Pocket + new Vector3(0, 0, 10)), Is.False, "the pocket itself");
        Assert.That(AutonomousKeepPocketEscape.IsStraightAbove(Pocket, Connected + new Vector3(40, 0, 0)), Is.False, "not straight above");
        Assert.That(AutonomousKeepPocketEscape.IsStraightAbove(Pocket, Pocket - new Vector3(0, 0, 192)), Is.False, "below");
    }

    [Test]
    public void OnlyAPocketMovesAndOnlyToAFloorWithAWayOut()
    {
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [Connected], _ => true, out _), Is.False,
            "the bot's own floor has a way out: not a pocket");
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [Connected], _ => false, out _), Is.False,
            "the floor above has no way out either");
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, [], WayOutAbove(Connected.Z), out _), Is.False,
            "no floor above");
        // Two floors above: the lower is another pocket, the higher one is connected.
        var lower = Pocket + new Vector3(0, 0, 96);
        Assert.That(AutonomousKeepPocketEscape.TryFloorAbove(2, Pocket, new List<Vector3> { Connected, lower },
            WayOutAbove(Connected.Z), out Vector3 floor), Is.True);
        Assert.That(floor, Is.EqualTo(Connected));
    }

    [Test]
    public void TheOuterGateGivesTheWallsAndThePointOutside()
    {
        var center = new Vector3(1000, 1000, 0);
        // The outside point lies on the side of the gate away from the keep, whichever way the gate faces.
        var doors = new (Vector3 At, ushort Heading, bool Postern)[]
        {
            (new(1000, 1500, 0), 0, false),   // outer gate, 500 north
            (new(1000, 1200, 0), 0, false),   // inner gate
            (new(1000, 400, 0), 0, true),     // postern, farther, ignored
        };
        Assert.That(AutonomousKeepPocketEscape.TryOutsidePoint(center, doors, out Vector3 outside, out float ring), Is.True);
        Assert.That(ring, Is.EqualTo(500).Within(0.01));
        Assert.That(outside.X, Is.EqualTo(1000).Within(0.5));
        Assert.That(outside.Y, Is.EqualTo(1800).Within(0.5));
        Assert.That(AutonomousKeepPocketEscape.InsideWalls(center, ring, new(1000, 1400, 0)), Is.True);
        Assert.That(AutonomousKeepPocketEscape.InsideWalls(center, ring, new(1000, 1600, 0)), Is.False);
        Assert.That(AutonomousKeepPocketEscape.TryOutsidePoint(center, [(new(1000, 400, 0), 0, true)], out _, out _), Is.False,
            "a keep with only a postern has no outer gate");
    }
}
