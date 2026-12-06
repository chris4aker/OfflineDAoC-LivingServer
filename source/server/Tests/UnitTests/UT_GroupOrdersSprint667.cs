using System.Linq;
using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>#667 step 3d: the sprint order, the pure rules (words, on/off, the endurance floor, the end). Tests only.</summary>
[TestFixture]
public class UT_GroupOrdersSprint667
{
    [TestCase("sprint")]
    [TestCase("Sprint!")]
    [TestCase("speed")]
    public void TheWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Sprint));

    [TestCase("I need more sprint")]
    [TestCase("speed buff please")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Sprint), Is.EqualTo("sprint"));
            Assert.That(O.Help.Any(row => row.Word == "sprint"), Is.True);
            Assert.That(O.Line(GroupOrder.Sprint, null, false), Is.Not.Empty);
            Assert.That(O.WorksHere(GroupOrder.Sprint, warZone: false), Is.True);
        });
    }

    [Test]
    public void OnWhileMovingAboveTheFloor()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.SprintsNow(ordered: true, moving: true, endurancePercent: 100), Is.True);
            Assert.That(O.SprintsNow(true, moving: false, 100), Is.False, "standing: off");
            Assert.That(O.SprintsNow(true, true, O.SprintFloorPercent - 1), Is.False, "below 10%: off");
            Assert.That(O.SprintsNow(true, true, O.SprintFloorPercent), Is.True);
            Assert.That(O.SprintsNow(ordered: false, true, 100), Is.False);
        });
    }

    [Test]
    public void ItEndsWithTheFightOrAfterTwoMinutesWithout()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(GroupOrder.Sprint, new GroupOrderFacts(true, true, 0, 30_000, true, false)), Is.Null, "no target to lose");
            Assert.That(O.Ends(GroupOrder.Sprint, new GroupOrderFacts(true, false, O.FightOverQuietMilliseconds, 30_000, true, false)),
                Is.EqualTo("fight"));
            Assert.That(O.Ends(GroupOrder.Sprint, new GroupOrderFacts(false, false, 0, O.NoFightMilliseconds, true, false)),
                Is.EqualTo("timeout"));
        });
    }
}
