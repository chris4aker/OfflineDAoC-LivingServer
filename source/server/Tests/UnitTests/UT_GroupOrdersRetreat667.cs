using System.Linq;
using System.Numerics;
using NUnit.Framework;
using K = DOL.GS.PlayerGroupOrders.RetreatKeep;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 3e: retreat to the keep (owner answer 123A), the pure rules: the words, the keep picked, fighting back on the
/// way, and the end. The world wiring is UT_GroupOrdersRetreat667Harness. Tests only.
/// </summary>
[TestFixture]
public class UT_GroupOrdersRetreat667
{
    private static K Keep(string name, bool ours, bool portal, int distance, bool routed) =>
        new(name, Vector3.Zero, ours, portal, distance, routed);

    [TestCase("retreat")]
    [TestCase("Fall back!")]
    [TestCase("back to the keep")]
    [TestCase("run")]
    public void TheWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Retreat));

    [TestCase("we should retreat next time")]
    [TestCase("run to the merchant for me")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Retreat), Is.EqualTo("retreat"));
            Assert.That(O.Help.Any(row => row.Word == "retreat"), Is.True);
            Assert.That(O.Line(GroupOrder.Retreat, "Caer Benowyc", false), Does.Contain("Caer Benowyc"));
        });
    }

    [Test]
    public void TheNearestOfOursWithARouteElseThePortalKeep()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.PickRetreatKeep([Keep("far", true, false, 9_000, true), Keep("near", true, false, 4_000, true)]),
                Is.EqualTo(1), "123A: the nearest");
            Assert.That(O.PickRetreatKeep([Keep("theirs", false, false, 1_000, true), Keep("ours", true, false, 6_000, true)]),
                Is.EqualTo(1), "only ours");
            Assert.That(O.PickRetreatKeep([Keep("cut off", true, false, 1_000, false), Keep("routed", true, false, 6_000, true)]),
                Is.EqualTo(1), "only with a route");
            Assert.That(O.PickRetreatKeep([Keep("cut off", true, false, 1_000, false), Keep("portal", true, true, 20_000, false)]),
                Is.EqualTo(1), "otherwise the portal keep");
            Assert.That(O.PickRetreatKeep([Keep("portal", true, true, 500, true), Keep("tower", true, false, 3_000, true)]),
                Is.EqualTo(1), "a tower before the portal keep, even farther");
            Assert.That(O.PickRetreatKeep([Keep("theirs", false, true, 100, true)]), Is.EqualTo(-1), "none of ours");
        });
    }

    [Test]
    public void OnTheWayItFightsBackOnlyWhenItCannotGetAway()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.RetreatFightsBack(hitsMe: true, cannotMove: false, healthPercent: 90), Is.False, "it runs");
            Assert.That(O.RetreatFightsBack(true, cannotMove: true, 90), Is.True, "rooted");
            Assert.That(O.RetreatFightsBack(true, false, O.RegroupFightBackHealthPercent - 1), Is.True, "low");
            Assert.That(O.RetreatFightsBack(hitsMe: false, true, 10), Is.False, "nothing hits it");
        });
    }

    [Test]
    public void ItEndsOnArrivalOrAfterAMinuteNotAtTheFightsEnd()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(GroupOrder.Retreat, new GroupOrderFacts(true, false, 60_000, 10_000, true, false)), Is.Null);
            Assert.That(O.Ends(GroupOrder.Retreat, new GroupOrderFacts(true, true, 0, 10_000, true, false, Arrived: true)),
                Is.EqualTo("arrived"));
            Assert.That(O.Ends(GroupOrder.Retreat, new GroupOrderFacts(true, true, 0, O.RetreatMilliseconds, true, false)),
                Is.EqualTo("timeout"));
        });
    }
}
