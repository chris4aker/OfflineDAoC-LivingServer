using System.Linq;
using NUnit.Framework;
using C = DOL.GS.PlayerGroupOrders.RezCorpse;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 3c: the rez order (owner answer 122A), the pure rules: the words, healers first, one rezzer per corpse, the
/// warning within 1,500, and the end. The world wiring is UT_GroupOrdersRez667Harness. Tests only.
/// </summary>
[TestFixture]
public class UT_GroupOrdersRez667
{
    [TestCase("rez")]
    [TestCase("Rez them!")]
    [TestCase("res")]
    [TestCase("rez the dead")]
    public void TheWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Rez));

    [TestCase("can someone rez me later")]
    [TestCase("rez sickness is awful")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Rez), Is.EqualTo("rez"));
            Assert.That(O.Help.Any(row => row.Word == "rez"), Is.True);
            Assert.That(O.Line(GroupOrder.Rez, null, false), Is.Not.Empty);
            Assert.That(O.Line(GroupOrder.Rez, null, true), Does.Contain("close"), "122A: the warning");
            Assert.That(O.WorksHere(GroupOrder.Rez, warZone: false), Is.True);
        });
    }

    [Test]
    public void HealersFirstThenTheNearest()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.RezPick([new C(false, 100, false, false), new C(true, 900, false, false)]), Is.EqualTo(1), "122A: healers first");
            Assert.That(O.RezPick([new C(false, 700, false, false), new C(false, 300, false, false)]), Is.EqualTo(1), "then the nearest");
            Assert.That(O.RezPick([new C(true, 100, true, false), new C(false, 900, false, false)]), Is.EqualTo(1),
                "a corpse another rezzer holds is skipped");
            Assert.That(O.RezPick([new C(true, 100, false, true)]), Is.EqualTo(-1), "a raise already offered is skipped");
            Assert.That(O.RezPick([]), Is.EqualTo(-1));
        });
    }

    [Test]
    public void ItWarnsWhenTheEnemyIsNear()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.RezWarns(0), Is.False);
            Assert.That(O.RezWarns(1), Is.True);
            Assert.That(O.RezWarnRadius, Is.EqualTo(1_500), "122A");
        });
    }

    [Test]
    public void ItEndsWhenNobodyIsLeftOrAfterAMinuteNotAtTheFightsEnd()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(GroupOrder.Rez, new GroupOrderFacts(true, false, 60_000, 10_000, true, false)), Is.Null,
                "the fight's end and no target don't end it");
            Assert.That(O.Ends(GroupOrder.Rez, new GroupOrderFacts(true, true, 0, 10_000, true, false, NoneLeft: true)), Is.EqualTo("done"));
            Assert.That(O.Ends(GroupOrder.Rez, new GroupOrderFacts(false, false, 0, O.RezMilliseconds, true, false)), Is.EqualTo("timeout"));
        });
    }
}
