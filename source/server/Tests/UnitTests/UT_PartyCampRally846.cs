using NUnit.Framework;
using C = DOL.GS.PartyCamp;
using R = DOL.GS.PartyRally;

namespace DOL.GS.Tests;

/// <summary>
/// #846 /camp and /follow, #898 the rally: the pure rules (the camp's gate and ends, the rally's refusals, its plan per bot
/// and its stuck rule, the words). The world wiring is UT_PartyCampRally846Harness. Tests only until seen in a PC log.
/// </summary>
[TestFixture]
public class UT_PartyCampRally846
{
    [Test]
    public void NotCampedTheCampHasNoSay() =>
        Assert.That(C.MayFight(false, false, 10_000, false, false, false), Is.True);

    [Test]
    public void CampedTheyFightWhatIsAtTheCamp()
    {
        Assert.Multiple(() =>
        {
            Assert.That(C.MayFight(true, false, C.CampRadius, false, false, false), Is.True, "at the camp's edge");
            Assert.That(C.MayFight(true, false, C.CampRadius + 1, false, false, false), Is.False, "out there: the player's pull, not yet back");
            Assert.That(C.MayFight(true, false, 3_000, true, false, false), Is.True, "it hits me: self-defence");
            Assert.That(C.MayFight(true, false, 3_000, false, true, false), Is.True, "it hits a groupmate at the camp");
            Assert.That(C.MayFight(true, false, 3_000, false, false, true), Is.True, "an explicit attack or assist order lets it through");
            Assert.That(C.MayFight(true, true, 3_000, false, false, false), Is.True, "a friend (a heal target) is never refused");
        });
    }

    [Test]
    public void TheCampEndsWhenThePlayerLeavesItsRegionOrGroup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(C.Ends(true, true, true, false), Is.Null, "holds");
            Assert.That(C.Ends(false, true, true, false), Is.EqualTo("left"));
            Assert.That(C.Ends(true, false, true, false), Is.EqualTo("group"));
            Assert.That(C.Ends(true, true, false, false), Is.EqualTo("region"));
            Assert.That(C.Ends(true, true, true, true), Is.EqualTo("ride"));
        });
    }

    [Test]
    public void ACampedHealerDoesNotWalkOutOfTheCamp()
    {
        Assert.That(C.LeavesCamp(true, C.CampRadius + 1), Is.True);
        Assert.That(C.LeavesCamp(true, C.CampRadius - 1), Is.False);
        Assert.That(C.LeavesCamp(false, 10_000), Is.False, "not camped: the usual walk");
    }

    [Test]
    public void TheRallyIsRefusedInCombatAndDuringItsCooldown()
    {
        const long now = 1_000_000;
        Assert.Multiple(() =>
        {
            Assert.That(R.Refusal(false, now, 0), Is.Null, "first rally");
            Assert.That(R.Refusal(true, now, 0), Is.EqualTo("combat"), "never a teleport mid-fight (84A)");
            Assert.That(R.Refusal(false, now, now - R.CooldownMilliseconds + 1), Is.EqualTo("cooldown"));
            Assert.That(R.Refusal(false, now, now - R.CooldownMilliseconds), Is.Null, "the cooldown is over");
            Assert.That(R.Refusal(true, now, now - 1), Is.EqualTo("combat"), "combat is said first");
        });
    }

    [Test]
    public void WhatTheRallyDoesWithEachBot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(R.Plan(false, false, true, 800), Is.EqualTo(R.Step.Walk), "near: walks");
            Assert.That(R.Plan(false, false, true, R.WalkDistance), Is.EqualTo(R.Step.Walk));
            Assert.That(R.Plan(false, false, true, R.WalkDistance + 1), Is.EqualTo(R.Step.Move), "too far: moved");
            Assert.That(R.Plan(false, false, false, 0), Is.EqualTo(R.Step.Move), "another region: moved");
            Assert.That(R.Plan(true, false, false, 0), Is.EqualTo(R.Step.Ride), "a stablemaster ride finishes");
            Assert.That(R.Plan(false, true, false, 0), Is.EqualTo(R.Step.Fighting), "never moved out of its own fight (84A)");
            Assert.That(R.Plan(false, true, true, R.WalkDistance + 1), Is.EqualTo(R.Step.Fighting));
            Assert.That(R.Plan(false, true, true, 800), Is.EqualTo(R.Step.Fighting), "not a walker the stuck check could move");
        });
    }

    [Test]
    public void AWalkerWithNoHeadwayIsStuck()
    {
        Assert.Multiple(() =>
        {
            Assert.That(R.Stuck(true, 1_200, 1_150), Is.True, "50 closer in 10 s: stuck");
            Assert.That(R.Stuck(true, 1_200, 1_000), Is.False, "200 closer: still walking");
            Assert.That(R.Stuck(true, 600, 500), Is.False, "arrived");
            Assert.That(R.Stuck(true, 600, R.ArrivedRadius - 1), Is.False);
            Assert.That(R.Stuck(false, 600, int.MaxValue), Is.True, "left the region");
        });
    }

    [TestCase("camp", PartyCall.Camp)]
    [TestCase("Camp here!", PartyCall.Camp)]
    [TestCase("follow", PartyCall.Follow)]
    [TestCase("follow me", PartyCall.Follow)]
    [TestCase("rally", PartyCall.Rally)]
    [TestCase("rally on me", PartyCall.Rally)]
    [TestCase("we should camp near the bridge", PartyCall.None)]
    [TestCase("attack", PartyCall.None)]
    public void TheWordsAreWholeLines(string line, PartyCall call)
    {
        Assert.That(PlayerGroupOrders.ParseCall(line), Is.EqualTo(call));
        if (call != PartyCall.None)
            Assert.That(PlayerGroupOrders.Parse(line), Is.EqualTo(GroupOrder.None), "not also a fight order");
    }

    [Test]
    public void EveryCallHasAWord()
    {
        foreach ((string word, string does) in PlayerGroupOrders.CallHelp)
        {
            Assert.That(PlayerGroupOrders.ParseCall(word), Is.Not.EqualTo(PartyCall.None), word);
            Assert.That(does, Is.Not.Empty);
        }
    }
}
