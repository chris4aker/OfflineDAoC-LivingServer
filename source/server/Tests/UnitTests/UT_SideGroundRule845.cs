using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>#845, #923: the side-ground escape's pure rules (no meshes). The installed checks are UT_SideGround845 (navmesh job).</summary>
[TestFixture]
public class UT_SideGroundRule845
{
    [TestCase(true, false, false, true, TestName = "on side ground, goal elsewhere, cannot walk off: leaves")]
    [TestCase(false, false, false, false, TestName = "not on side ground: stays")]
    [TestCase(true, true, false, false, TestName = "goal on side ground: stays (reached on that ground)")]
    [TestCase(true, false, true, false, TestName = "walks to the main-ground floor: not cut off, stays")]
    public void ShouldLeave(bool onSide, bool goalOnSide, bool walks, bool leaves) =>
        Assert.That(AutonomousZoneSideGround.ShouldLeave(onSide, goalOnSide, walks), Is.EqualTo(leaves));

    [Test]
    public void BuildKeepsOnlyValidEntriesPerZone()
    {
        var a = new AutonomousZoneSideGround.Entry(200, 204, 1, Vector3.Zero, "a");
        var b = new AutonomousZoneSideGround.Entry(200, 204, 2, Vector3.Zero, "b");
        var c = new AutonomousZoneSideGround.Entry(200, 202, 3, Vector3.Zero, "c");
        var built = AutonomousZoneSideGround.Build([a, b, c], entry => entry.Area != 2);
        Assert.That(built.Keys, Is.EquivalentTo(new[] { ((ushort)200, (ushort)204), ((ushort)200, (ushort)202) }));
        Assert.That(built[(200, 204)].Select(e => e.Name), Is.EqualTo(new[] { "a" }));
        Assert.That(AutonomousZoneSideGround.At(built, 200, null, Vector3.Zero), Is.Null, "no zone, no side ground");
    }

    [Test]
    public void TheListIsTheIssuesAreasInRegion200()
    {
        Assert.That(AutonomousZoneSideGround.Listed.Select(e => (e.Zone, e.Area)), Is.EquivalentTo(new (ushort, int)[]
        {
            // #845
            (200, 69468), (207, 69344), (201, 61615), (201, 61834), (204, 41681), (202, 61355), (216, 65664), (205, 1942),
            // #923 (129A): every side-ground area of the rim networks the sweep confirms
            (200, 69687), (202, 61143), (203, 58525), (204, 73072), (205, 62054), (206, 11220), (206, 62333), (207, 7416),
            (208, 73111), (210, 65214), (211, 64030), (207, 69404), (210, 62701), (210, 65110), (211, 63772), (211, 64207),
            (212, 62631), (211, 63405), (212, 1721), (214, 62383),
        }));
        Assert.That(AutonomousZoneSideGround.Listed.Select(e => (e.Zone, e.Area)).Distinct().Count(),
            Is.EqualTo(AutonomousZoneSideGround.Listed.Length), "no area twice");
        Assert.That(AutonomousZoneSideGround.NotListed.Select(e => (e.Zone, e.Area))
            .Intersect(AutonomousZoneSideGround.Listed.Select(e => (e.Zone, e.Area))), Is.Empty, "not listed and listed at once");
        Assert.That(AutonomousZoneSideGround.Listed.All(e => e.Region == 200), Is.True);
        Assert.That(AutonomousZoneSideGround.EscapeReach, Is.LessThanOrEqualTo(16_000), "a bounded search");
    }
}
