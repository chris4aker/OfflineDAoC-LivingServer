using System.Linq;
using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 2c: the PBAoE order (owner answer 121A), the pure rules: the words, its target and end, the bomber's step
/// (walk in, hold for the other bombers on the first bomb only, bomb), the mez veto lifted for the first bomb only, and the
/// rest of the group attacking as under attack. The world wiring is UT_GroupOrdersPbaoe667Harness. Tests only.
/// </summary>
[TestFixture]
public class UT_GroupOrdersPbaoe667
{
    [TestCase("pbaoe")]
    [TestCase("PBAE!")]
    [TestCase("bomb them")]
    [TestCase("pbae them")]
    [TestCase("bomb")]
    public void TheWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Bomb));

    [TestCase("their pbae group wiped us")]
    [TestCase("that was the bomb")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Bomb), Is.EqualTo("pbaoe"));
            Assert.That(O.Help.Any(row => row.Word == "pbaoe"), Is.True);
            Assert.That(O.Line(GroupOrder.Bomb, "Thane", false), Does.Contain("Thane"));
            Assert.That(O.Line(GroupOrder.Bomb, "Thane", true), Does.Contain("anyway"));
            Assert.That(O.WorksHere(GroupOrder.Bomb, warZone: false), Is.True, "not one of 120A's formation orders");
            Assert.That(O.Formation(GroupOrder.Bomb), Is.Null, "the formation keeps its own rule");
        });
    }

    [Test]
    public void ItIsGivenOnATargetAndEndsWhenTheTargetFalls()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.OnTarget(GroupOrder.Bomb), Is.True);
            Assert.That(O.Ends(GroupOrder.Bomb, new GroupOrderFacts(true, true, 0, 5_000, true, false)), Is.EqualTo("target"));
            Assert.That(O.Ends(GroupOrder.Bomb, new GroupOrderFacts(true, false, O.FightOverQuietMilliseconds, 9_000, false, false)),
                Is.EqualTo("fight"));
            Assert.That(O.Ends(GroupOrder.Bomb, new GroupOrderFacts(true, true, 0, 5_000, false, false)), Is.Null);
        });
    }

    [Test]
    public void TheRestOfTheGroupAttacksTheTarget()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.LetsThrough(GroupOrder.Bomb, orderedTarget: true, playersFight: false), Is.True);
            Assert.That(O.LetsThrough(GroupOrder.Bomb, orderedTarget: false, playersFight: true), Is.False);
            Assert.That(O.Focuses(GroupOrder.Bomb, support: false), Is.True);
            Assert.That(O.Focuses(GroupOrder.Bomb, support: true), Is.False, "healers heal");
            Assert.That(O.Warns(GroupOrder.Bomb, warZone: true, RvrSightCall.BackOff), Is.True, "owner answer 5: obey, but warn");
        });
    }

    [Test]
    public void ABomberWalksInHoldsForTheOthersOnTheFirstBombOnlyThenBombs()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.BombStep(800, arrived: false, walkTimedOut: false, 0, 0, false), Is.EqualTo(OrderBombStep.Walk));
            Assert.That(O.BombStep(RvrBombPlan.WalkLimit + 1, false, false, 0, 0, false), Is.EqualTo(OrderBombStep.None), "too far");
            Assert.That(O.BombStep(800, false, walkTimedOut: true, 0, 0, false), Is.EqualTo(OrderBombStep.None), "the walk timed out");
            Assert.That(O.BombStep(40, true, false, matesComing: 1, heldMs: 500, false), Is.EqualTo(OrderBombStep.Hold));
            Assert.That(O.BombStep(40, true, false, 1, RvrBombPlan.SyncHoldMilliseconds, false), Is.EqualTo(OrderBombStep.Bomb),
                "it holds 3 s at most");
            Assert.That(O.BombStep(40, true, false, 0, 0, false), Is.EqualTo(OrderBombStep.Bomb), "everyone is there");
            Assert.That(O.BombStep(40, true, false, 1, 0, bombedOnce: true), Is.EqualTo(OrderBombStep.Bomb), "after the first: burn");
        });
    }

    [Test]
    public void TheMezVetoIsLiftedForTheFirstBombOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.BombLiftsMez(bombedOnce: false), Is.True, "121A: bomb the pile together");
            Assert.That(O.BombLiftsMez(bombedOnce: true), Is.False, "for that bomb only");
            Assert.That(O.BombWorth(1, vetoed: false), Is.True, "the player called it: one enemy is enough");
            Assert.That(O.BombWorth(3, vetoed: true), Is.False);
            Assert.That(O.BombWorth(0, vetoed: false), Is.False);
        });
    }
}
