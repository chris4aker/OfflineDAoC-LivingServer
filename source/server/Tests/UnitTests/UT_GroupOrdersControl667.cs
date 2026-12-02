using System.Linq;
using NUnit.Framework;
using K = DOL.GS.BotControlSpells.ControlKind;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 3b: "CC that target", the pure rules: the words, the hold's rank, the caster's pick, the tries, the spare rule
/// and the end. The world wiring is UT_GroupOrdersControl667Harness. Tests only.
/// </summary>
[TestFixture]
public class UT_GroupOrdersControl667
{
    [TestCase("cc")]
    [TestCase("CC that!")]
    [TestCase("mez my target")]
    [TestCase("mez it")]
    public void TheWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Control));

    [TestCase("they mez us every time")]
    [TestCase("cc is broken on that one")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Control), Is.EqualTo("cc"));
            Assert.That(O.Help.Any(row => row.Word == "cc"), Is.True);
            Assert.That(O.Line(GroupOrder.Control, "Thane", false), Does.Contain("Thane"));
            Assert.That(O.WorksHere(GroupOrder.Control, warZone: false), Is.True);
        });
    }

    [Test]
    public void MezThenStunThenRoot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.ControlRank(K.Mez), Is.LessThan(O.ControlRank(K.Stun)));
            Assert.That(O.ControlRank(K.Stun), Is.LessThan(O.ControlRank(K.Root)));
            Assert.That(O.ControlRank(K.Snare), Is.EqualTo(-1), "a snare doesn't hold");
            Assert.That(O.ControlRank(K.Nearsight), Is.EqualTo(-1));
        });
    }

    [Test]
    public void TheCasterIsTheBestHoldThenTheNearest()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.PickController([(2, 100), (0, 900), (1, 50)]), Is.EqualTo(1), "a mez before a nearer stun");
            Assert.That(O.PickController([(0, 900), (0, 400)]), Is.EqualTo(1), "the nearer of two mezzers");
            Assert.That(O.PickController([(-1, 10), (-1, 20)]), Is.EqualTo(-1), "nobody can");
            Assert.That(O.PickController([]), Is.EqualTo(-1));
        });
    }

    [Test]
    public void TwoTriesThenItGivesUp()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.CastsNow(held: false, tries: 0, sinceLastCast: 0), Is.True);
            Assert.That(O.CastsNow(false, 1, O.ControlRetryMilliseconds - 1), Is.False, "the first cast may still land");
            Assert.That(O.CastsNow(false, 1, O.ControlRetryMilliseconds), Is.True, "a second try");
            Assert.That(O.CastsNow(false, O.ControlTries, 60_000), Is.False);
            Assert.That(O.CastsNow(true, 0, 0), Is.False, "held: nothing to cast");
            Assert.That(O.ControlFailed(false, O.ControlTries, O.ControlRetryMilliseconds), Is.True);
            Assert.That(O.ControlFailed(true, O.ControlTries, 60_000), Is.False);
            Assert.That(O.ControlFailed(false, 1, 60_000), Is.False);
        });
    }

    [Test]
    public void AHeldTargetIsSparedAndOnlyThatOne()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Spares(GroupOrder.Control, orderedTarget: true, held: true), Is.True);
            Assert.That(O.Spares(GroupOrder.Control, true, held: false), Is.False, "not yet held: the caster may reach it");
            Assert.That(O.Spares(GroupOrder.Control, orderedTarget: false, true), Is.False, "another enemy is fair game");
            Assert.That(O.Spares(GroupOrder.Attack, true, true), Is.False);
            Assert.That(O.Held(false, false, true), Is.True, "a root holds");
            Assert.That(O.LetsThrough(GroupOrder.Control, orderedTarget: true, playersFight: false), Is.True, "the caster reaches it");
        });
    }

    [Test]
    public void ItEndsWhenTheHoldEndsTheTargetFallsOrTheCasterGivesUp()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(GroupOrder.Control, new GroupOrderFacts(true, true, 0, 9_000, false, false)), Is.Null);
            Assert.That(O.Ends(GroupOrder.Control, new GroupOrderFacts(true, true, 0, 9_000, false, false, Released: true)),
                Is.EqualTo("released"));
            Assert.That(O.Ends(GroupOrder.Control, new GroupOrderFacts(true, true, 0, 9_000, true, false)), Is.EqualTo("target"));
            Assert.That(O.Ends(GroupOrder.Control, new GroupOrderFacts(true, true, 0, 9_000, false, false, Failed: true)),
                Is.EqualTo("failed"));
            Assert.That(O.Ends(GroupOrder.Control, new GroupOrderFacts(false, false, 0, O.NoFightMilliseconds, false, false)),
                Is.EqualTo("timeout"));
        });
    }
}
