using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 3a, <c>/order focus</c>: the words and the healer pick (the nearest noticed enemy of rank 0 within the bound).
/// The pure rules; the world wiring is UT_GroupOrders667FocusHarness. Tests only until seen in a PC log.
/// </summary>
[TestFixture]
public class UT_GroupOrders667Focus
{
    [TestCase("focus")]
    [TestCase("Focus their healer!")]
    [TestCase("focus healer")]
    [TestCase("kill the healer")]
    public void TheFocusWordsAsTheWholeLine(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.Focus));

    [TestCase("focus on the fight")]
    [TestCase("their healer is over there")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void FocusIsListedAndAnswered()
    {
        Assert.That(O.Help, Has.Some.Matches<(string Word, string Does)>(h => h.Word == "focus"));
        Assert.That(O.Word(GroupOrder.Focus), Is.EqualTo("focus"));
        Assert.That(O.Line(GroupOrder.Focus, "Enemy", false), Does.Contain("Enemy"));
        Assert.That(O.Line(GroupOrder.Focus, "Enemy", true), Does.Contain("Going in anyway"));
    }

    private static CompanionRvrCandidate C(int rank, int from, bool noticed = true, bool held = false, int health = 100) =>
        new(rank, noticed, held, health, from);

    [Test]
    public void ThePickIsTheNearestNoticedHealerWithinTheBound()
    {
        const int bound = 2_000;
        Assert.Multiple(() =>
        {
            Assert.That(O.PickHealer([C(2, 300), C(1, 400), C(0, 900)], bound), Is.EqualTo(2), "a healer over nearer others");
            Assert.That(O.PickHealer([C(0, 1_200), C(0, 700)], bound), Is.EqualTo(1), "the nearest healer");
            Assert.That(O.PickHealer([C(0, 700, health: 100), C(0, 900, health: 10)], bound), Is.EqualTo(0),
                "nearest, not weakest: the player calls the one in reach");
            Assert.That(O.PickHealer([C(0, 500, noticed: false), C(0, 800)], bound), Is.EqualTo(1), "only a noticed one");
            Assert.That(O.PickHealer([C(0, bound + 1)], bound), Is.EqualTo(-1), "outside the bound");
            Assert.That(O.PickHealer([C(0, 600, held: true)], bound), Is.EqualTo(0), "a held healer is the player's call");
            Assert.That(O.PickHealer([C(3, 200), C(2, 300)], bound), Is.EqualTo(-1), "no healer: none");
            Assert.That(O.PickHealer([], bound), Is.EqualTo(-1));
        });
    }
}
