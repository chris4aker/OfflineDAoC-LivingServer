using System.Linq;
using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>#667 step 4 (owner answer 124A): the order menu's text and the words its links give. Pure. Tests only.</summary>
[TestFixture]
public class UT_GroupOrdersMenu667
{
    [Test]
    public void TheMenuLinksEveryOrderThatNeedsNoSelectedEnemyAndEveryCall()
    {
        string text = O.MenuText("Companion");
        Assert.Multiple(() =>
        {
            foreach ((string word, _) in O.Help)
            {
                GroupOrder order = O.Parse(word);
                if (O.TargetOrders.Contains(order))
                    Assert.That(text, Does.Not.Contain($"[{word}]"), $"{word} works on the selected enemy: no link");
                else
                    Assert.That(text, Does.Contain($"[{word}]"), $"{word} has a link");
            }
            foreach ((string word, _) in O.CallHelp)
                Assert.That(text, Does.Contain($"[{word}]"), $"the call {word} has a link");
            Assert.That(text, Does.Contain("/macro Atk /order attack"), "124A: use macros in a fight");
            Assert.That(text, Does.StartWith("Companion"));
        });
    }

    [Test]
    public void EveryLinkGivesItsOrderOrCall()
    {
        Assert.Multiple(() =>
        {
            foreach ((string word, _) in O.Help)
                Assert.That(O.MenuWord(word).Order, Is.EqualTo(O.Parse(word)).And.Not.EqualTo(GroupOrder.None), word);
            Assert.That(O.MenuWord("camp").Call, Is.EqualTo(PartyCall.Camp));
            Assert.That(O.MenuWord("rally").Call, Is.EqualTo(PartyCall.Rally));
            Assert.That(O.MenuWord("follow").Call, Is.EqualTo(PartyCall.Follow));
            Assert.That(O.MenuWord("hello there"), Is.EqualTo((GroupOrder.None, PartyCall.None)), "ordinary talk");
            Assert.That(O.MenuLink, Is.EqualTo("orders"));
            Assert.That(O.Parse(O.MenuLink), Is.EqualTo(GroupOrder.None), "the menu link is no order");
        });
    }
}
