using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using L = DOL.GS.AutonomousRvrEventLayer;
using P = DOL.GS.RealmEventPolicy;

namespace DOL.GS.Tests;

/// <summary>
/// #530 step 5c, the small strike: a keep-strike of up to three eights on a thinly held keep, a four-minute muster with no
/// extension, no reinforcement draw once the battle is on, its own log kind and ledger kind, and no say in the siege balance
/// (question 139). The live share is 0 until the owner answers question 138, so these tests set it through the seam.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class UT_KeepStrike530
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    private object _roll, _share, _near;
    private int _nearCalls;

    private static FieldInfo Field(string name) => typeof(L).GetField(name, Hidden);

    [SetUp]
    public void SetUp()
    {
        RvrEventTestState.Clear();
        L.StagedAssault = true;
        _roll = Field("StrikeRoll").GetValue(null);
        _share = Field("StrikeShareNow").GetValue(null);
        _near = Field("DefendersNearKeep").GetValue(null);
        _nearCalls = 0;
    }

    [TearDown]
    public void TearDown()
    {
        Field("StrikeRoll").SetValue(null, _roll);
        Field("StrikeShareNow").SetValue(null, _share);
        Field("DefendersNearKeep").SetValue(null, _near);
        RvrEventTestState.Clear();
    }

    private void Seams(double share, int near, double roll = 0)
    {
        Field("StrikeShareNow").SetValue(null, share);
        Field("StrikeRoll").SetValue(null, (Func<double>)(() => roll));
        Field("DefendersNearKeep").SetValue(null, (Func<L.LiveObjective, int>)(_ => { _nearCalls++; return near; }));
    }

    private static L.LiveObjective HibKeep() =>
        new("rvr-keep-120", "Dun Crauchon", L.Intent.AssaultKeep, eRealm.Hibernia, 200, 420000, 470000, 3000, false, 0, 0, 2, 2);

    private static L.LiveObjective Roam() =>
        new("roam-1", "Patrol", L.Intent.Roam, eRealm.Midgard, 200, 410000, 460000, 3000, false, 0, 0, 0, 0);

    private static L.Force Mids(string id) => new(id, eRealm.Midgard, 8, 50, 2);

    private static object Event(string id) => ((IDictionary)Field("Events").GetValue(null))[id];

    private static T Get<T>(object active, string name) => (T)active.GetType().GetField(name).GetValue(active);

    private static void Set(object active, string name, object value) => active.GetType().GetField(name).SetValue(active, value);

    private static L.Plan Open(string force = "mid-a", long now = 1_000) => L.ChooseOrJoin(Mids(force), new[] { HibKeep(), Roam() }, now, 0);

    [TestCase(false, 0, 0.0, 0.34, true)]
    [TestCase(false, 8, 0.33, 0.34, true)]
    [TestCase(false, 9, 0.0, 0.34, false)]
    [TestCase(false, 3, 0.34, 0.34, false)]
    [TestCase(true, 0, 0.0, 1.0, false)]
    [TestCase(false, 0, 0.0, 0.0, false)]
    [TestCase(false, -1, 0.0, 1.0, false)]
    public void OpensStrike_ThinKeepPassingRollNeverRelic(bool relic, int near, double roll, double share, bool expected) =>
        Assert.That(P.OpensStrike(relic, near, roll, share), Is.EqualTo(expected));

    [Test]
    public void TheKindsAndTheThinRule()
    {
        Assert.Multiple(() =>
        {
            Assert.That(L.SiegeKind(false, strike: true), Is.EqualTo("keep-strike"));
            Assert.That(L.SiegeKind(false), Is.EqualTo("keep-siege"));
            Assert.That(L.SiegeKind(true, strike: true), Is.EqualTo("relic-siege"), "a relic keep is never a strike");
            Assert.That(L.MarchedThin("keep-strike", 8, 24), Is.False, "a strike is never a thin siege");
            Assert.That(L.StrikeLedgerKind, Is.Not.EqualTo("Keep"), "the balance replay reads only Keep and Relic keep rows");
            Assert.That(P.StrikeAttackers, Is.EqualTo(24));
            Assert.That(P.StrikeMusterMilliseconds, Is.EqualTo(4 * 60_000));
        });
    }

    [Test]
    public void TheLiveShareIsZeroUntilQuestion138()
    {
        Assert.That(P.StrikeShare, Is.Zero);
        Assert.That(_share, Is.EqualTo(0d));
    }

    [Test]
    public void WithTheLiveShareAThinKeepStillDrawsAFullSiege()
    {
        Seams(P.StrikeShare, 0);
        L.Plan plan = Open();
        Assert.That(plan?.IsSharedEvent, Is.True, plan?.Reason);
        object active = Event(HibKeep().Id);
        Assert.That(Get<bool>(active, "Strike"), Is.False);
        Assert.That(Get<long>(active, "MusterDeadlineTick"), Is.EqualTo(1_000 + L.HomeMusterMilliseconds));
        Assert.That(_nearCalls, Is.Zero, "the near count is not read when no strike can open");
    }

    [Test]
    public void AThinKeepOnAPassingRollOpensAStrikeWithAShortMuster()
    {
        Seams(1, 3);
        L.Plan plan = Open();
        Assert.That(plan?.IsSharedEvent, Is.True, plan?.Reason);
        object active = Event(HibKeep().Id);
        Assert.Multiple(() =>
        {
            Assert.That(Get<bool>(active, "Strike"), Is.True);
            Assert.That(Get<long>(active, "MusterDeadlineTick"), Is.EqualTo(1_000 + P.StrikeMusterMilliseconds));
            Assert.That(_nearCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public void AWellHeldKeepDrawsAFullSiege()
    {
        Seams(1, P.StrikeThinDefenders + 1);
        Open();
        Assert.That(Get<bool>(Event(HibKeep().Id), "Strike"), Is.False);
    }

    [Test]
    public void AStrikeTakesAtMostThreeEights()
    {
        Seams(1, 0);
        Open("mid-a");
        Assert.That(Open("mid-b", 2_000)?.TargetId, Is.EqualTo(HibKeep().Id));
        Assert.That(Open("mid-c", 3_000)?.TargetId, Is.EqualTo(HibKeep().Id));
        L.Plan fourth = Open("mid-d", 4_000);
        var attackers = Get<System.Collections.Generic.Dictionary<string, int>>(Event(HibKeep().Id), "Attackers");
        Assert.Multiple(() =>
        {
            Assert.That(attackers.Values.Sum(), Is.EqualTo(24));
            Assert.That(attackers.ContainsKey("mid-d"), Is.False, "a fourth eight is not taken");
            Assert.That(fourth?.TargetId == HibKeep().Id && fourth.IsSharedEvent, Is.False);
        });
    }

    [Test]
    public void AStrikeMusterIsNotExtended()
    {
        Seams(1, 0);
        Open();
        object active = Event(HibKeep().Id);
        long deadline = Get<long>(active, "MusterDeadlineTick");
        typeof(L).GetMethod("Expire", Hidden).Invoke(null, new object[] { deadline + 1 });
        Assert.Multiple(() =>
        {
            Assert.That(Get<bool>(active, "MusterExtended"), Is.False, "no extension for a strike");
            Assert.That(Get<bool>(active, "Marching"), Is.True, "it marches with what gathered");
        });
    }

    [Test]
    public void AFullSiegeMusterIsStillExtended()
    {
        Seams(0, 0);
        Open();
        object active = Event(HibKeep().Id);
        typeof(L).GetMethod("Expire", Hidden).Invoke(null, new object[] { Get<long>(active, "MusterDeadlineTick") + 1 });
        Assert.That(Get<bool>(active, "MusterExtended"), Is.True);
    }

    [Test]
    public void OnceItsBattleIsOnAStrikeTakesNoReinforcements()
    {
        Seams(1, 0);
        Open("mid-a");
        object active = Event(HibKeep().Id);
        Set(active, "BattleStarted", true);
        Set(active, "BattleStartedTick", 2_000L);
        L.Plan late = L.ChooseOrJoin(Mids("mid-late"), new[] { HibKeep(), Roam() }, 3_000, 0);
        var attackers = Get<System.Collections.Generic.Dictionary<string, int>>(active, "Attackers");
        Assert.Multiple(() =>
        {
            Assert.That(attackers.ContainsKey("mid-late"), Is.False);
            Assert.That(late?.TargetId == HibKeep().Id && late.IsSharedEvent, Is.False);
            Assert.That(L.ChooseOrJoin(Mids("mid-a"), new[] { HibKeep(), Roam() }, 3_000, 0)?.TargetId, Is.EqualTo(HibKeep().Id),
                "its own warband stays committed");
        });
    }

    [Test]
    public void AStrikeLeavesTheSiegeBalanceAlone()
    {
        Seams(1, 0);
        Open();
        object active = Event(HibKeep().Id);
        int before = SiegeDefenseBalance.RealmWindow(eRealm.Hibernia).Length;
        typeof(L).GetMethod("EndEvent", Hidden).Invoke(null, new object[] { active, 5_000L, "Keep captured by Midgard", eRealm.Midgard });
        Assert.That(SiegeDefenseBalance.RealmWindow(eRealm.Hibernia).Length, Is.EqualTo(before));

        Seams(0, 0);
        foreach (string name in new[] { "Cooldowns", "SelectedKeeps", "ReleasedForces" })
            Field(name).GetValue(null).GetType().GetMethod("Clear").Invoke(Field(name).GetValue(null), null);
        Open("mid-b", 6_000);
        typeof(L).GetMethod("EndEvent", Hidden).Invoke(null, new object[] { Event(HibKeep().Id), 7_000L, "Keep captured by Midgard", eRealm.Midgard });
        Assert.That(SiegeDefenseBalance.RealmWindow(eRealm.Hibernia).Length, Is.EqualTo(before + 1), "a full siege still counts");
    }
}
