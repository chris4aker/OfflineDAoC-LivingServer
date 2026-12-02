using System.Linq;
using System.Numerics;
using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 2a: spread out / stack up (owner answer 120A), the pure rules: the words, where they work, the formation each
/// one sets, stack's ring and gate, and spread's front before contact. The world wiring is
/// UT_GroupOrdersSpreadStack667Harness. Tests only until seen in a PC log.
/// </summary>
[TestFixture]
public class UT_GroupOrdersSpreadStack667
{
    [TestCase("spread", GroupOrder.Spread)]
    [TestCase("Spread out!", GroupOrder.Spread)]
    [TestCase("scatter", GroupOrder.Spread)]
    [TestCase("stack", GroupOrder.Stack)]
    [TestCase("stack up", GroupOrder.Stack)]
    [TestCase("Stack on me.", GroupOrder.Stack)]
    public void TheWordsAsTheWholeLine(string line, GroupOrder order) => Assert.That(O.Parse(line), Is.EqualTo(order));

    [TestCase("we should spread out more next time")]
    [TestCase("those potions stack up nicely")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void BothAreListedWithAWordAndALine()
    {
        foreach (GroupOrder order in new[] { GroupOrder.Spread, GroupOrder.Stack })
        {
            string word = O.Word(order);
            Assert.That(O.Help.Any(row => row.Word == word), Is.True, $"/order lists {word}");
            Assert.That(O.Parse(word), Is.EqualTo(order));
            Assert.That(O.Line(order, null, false), Is.Not.Empty);
        }
    }

    [Test]
    public void OnlyInTheWarZones()
    {
        // 120A: the frontier, battlegrounds, Darkness Falls and the neutral battle dungeons.
        Assert.Multiple(() =>
        {
            Assert.That(O.WorksHere(GroupOrder.Spread, warZone: true), Is.True);
            Assert.That(O.WorksHere(GroupOrder.Stack, warZone: true), Is.True);
            Assert.That(O.WorksHere(GroupOrder.Spread, warZone: false), Is.False);
            Assert.That(O.WorksHere(GroupOrder.Stack, warZone: false), Is.False);
            foreach (GroupOrder other in new[] { GroupOrder.Attack, GroupOrder.Assist, GroupOrder.Hold, GroupOrder.Regroup })
                Assert.That(O.WorksHere(other, warZone: false), Is.True, $"{other} works anywhere");
            Assert.That(O.OnlyThere, Does.Contain("frontier").And.Contain("battlegrounds").And.Contain("Darkness Falls"));
        });
    }

    [Test]
    public void SpreadTurnsTheFormationOnStackOffTheRestLeaveIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Formation(GroupOrder.Spread), Is.True);
            Assert.That(O.Formation(GroupOrder.Stack), Is.False);
            Assert.That(O.Formation(GroupOrder.None), Is.Null, "no order: the formation's own rule");
            Assert.That(O.Formation(GroupOrder.Assist), Is.Null);
            Assert.That(O.FormationOrder(GroupOrder.Spread) && O.FormationOrder(GroupOrder.Stack), Is.True);
            Assert.That(O.FormationOrder(GroupOrder.Attack), Is.False);
        });
    }

    private static GroupOrderFacts F(bool saw = false, bool inFight = false, long quiet = 0, long since = 0) =>
        new(saw, inFight, quiet, since, false, false);

    [TestCase(GroupOrder.Spread)]
    [TestCase(GroupOrder.Stack)]
    public void EndsWithTheFightOrTheNoFightTimeout(GroupOrder order)
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(order, F(saw: true, inFight: true)), Is.Null, "in the fight");
            Assert.That(O.Ends(order, F(saw: true, quiet: O.FightOverQuietMilliseconds - 1)), Is.Null);
            Assert.That(O.Ends(order, F(saw: true, quiet: O.FightOverQuietMilliseconds)), Is.EqualTo("fight"));
            Assert.That(O.Ends(order, F(since: O.NoFightMilliseconds - 1)), Is.Null, "given before contact: waits for it");
            Assert.That(O.Ends(order, F(since: O.NoFightMilliseconds)), Is.EqualTo("timeout"));
        });
    }

    [Test]
    public void TheStackRingIsInsideTheStack()
    {
        var player = new Vector2(10_000, 20_000);
        for (int count = 1; count <= 8; count++)
            for (int index = 0; index < count; index++)
            {
                Vector2 spot = O.StackSpot(player, index, count);
                Assert.That(Vector2.Distance(spot, player) + O.StackArrival, Is.LessThanOrEqualTo(O.StackRadius),
                    $"slot {index} of {count}");
            }
        Assert.That(Vector2.Distance(O.StackSpot(player, 0, 4), O.StackSpot(player, 2, 4)), Is.GreaterThan(100),
            "the bots don't stand on one point");
    }

    [Test]
    public void StacksGateFightersAtMeleeReachCastersAtCastReach()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.StackMayFight(backStand: false, O.StackRadius + O.StackMeleeReach, hitsMe: false), Is.True);
            Assert.That(O.StackMayFight(false, O.StackRadius + O.StackMeleeReach + 1, false), Is.False, "a fighter doesn't run out");
            Assert.That(O.StackMayFight(true, 1_200, false), Is.True, "a caster casts from the stack");
            Assert.That(O.StackMayFight(true, O.StackRadius + O.StackCastReach + 1, false), Is.False);
            Assert.That(O.StackMayFight(false, 3_000, hitsMe: true), Is.True, "what hits it, it fights back");
        });
    }

    [Test]
    public void SpreadBeforeContactFacesThePlayersTargetElseHisHeading()
    {
        var player = new Vector2(1_000, 1_000);
        Assert.Multiple(() =>
        {
            Assert.That(O.SpreadFront(player, 0, new Vector2(1_000, 2_500)), Is.EqualTo(new Vector2(1_000, 2_500)), "his target");
            Vector2 north = O.SpreadFront(player, 0, null);
            Assert.That(north.X, Is.EqualTo(1_000).Within(0.5f), "heading 0 is +Y");
            Assert.That(north.Y, Is.EqualTo(1_000 + O.SpreadAhead).Within(0.5f));
            Vector2 quarter = O.SpreadFront(player, 1024, null);
            Assert.That(quarter.X, Is.EqualTo(1_000 - O.SpreadAhead).Within(0.5f), "a quarter turn, as Point2D.GetPointFromHeading");
            Assert.That(quarter.Y, Is.EqualTo(1_000).Within(0.5f));
        });
    }
}
