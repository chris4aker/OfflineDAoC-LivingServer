using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using L = DOL.GS.AutonomousRvrEventLayer;

namespace DOL.GS.Tests;

/// <summary>
/// #854: a second siege on a realm still draws defenders. rc.3 PC log (build 1226c04e6f56): Dun Crauchon fell at 22:50 with
/// 2 of 96 defenders while 89-121 Hibernians held Dun Bolg; Caer Berkstead (Midgard) fell with 0 of 87 while Midgard held
/// Fensalir Faste with 111 against 52. Tests only.
/// </summary>
[TestFixture, NonParallelizable]
public class UT_DefenseSplit854
{
    private object _mountedRelicsAt;

    [SetUp]
    public void SetUp()
    {
        _mountedRelicsAt ??= MountedRelicsField.GetValue(null);
        RelicsMountedAt(); // no relics unless a test mounts one
        RvrEventTestState.Clear();
        L.StagedAssault = true;
        L.SiegeScheduling = true;
    }

    [TearDown]
    public void TearDown()
    {
        MountedRelicsField.SetValue(null, _mountedRelicsAt);
        RvrEventTestState.Clear();
        L.StagedAssault = true;
        L.SiegeScheduling = true;
    }

    // The home-defense-first thresholds (owner, 2026-10-20), applied to a defending warband.
    [TestCase(0, 96, 104, 96, 8, true, TestName = "An empty defense draws a warband from a full one")]
    [TestCase(47, 96, 104, 96, 8, true, TestName = "A defense under half its cap still draws")]
    [TestCase(48, 96, 104, 96, 8, false, TestName = "A defense at half its cap draws no one")]
    [TestCase(0, 96, 56, 96, 8, true, TestName = "The source keeps exactly half its cap")]
    [TestCase(0, 96, 55, 96, 8, false, TestName = "The source would drop under half its cap: stays")]
    [TestCase(0, 96, 16, 96, 8, false, TestName = "A thin defense never strips itself")]
    public void TheDefenderBreakOffRule(int homeDefenders, int homeCap, int sourceDefenders, int sourceCap, int size, bool moves) =>
        Assert.That(RealmEventPolicy.DefenderBreaksOffToDefend(homeDefenders, homeCap, sourceDefenders, sourceCap, size), Is.EqualTo(moves));

    [Test]
    public void TheFillRule() => Assert.Multiple(() =>
    {
        Assert.That(RealmEventPolicy.DefenseFill(0, 96), Is.EqualTo(0d));
        Assert.That(RealmEventPolicy.DefenseFill(48, 96), Is.EqualTo(0.5d));
        Assert.That(RealmEventPolicy.DefenseFill(5, 0), Is.EqualTo(5d), "a zero cap never divides by zero");
    });

    private static L.LiveObjective Keep(string id, string name, int x) =>
        new(id, name, L.Intent.AssaultKeep, eRealm.Hibernia, 200, x, 100, 0, false, 0, 0, 5, 2);

    private static object Event(string id) =>
        ((IDictionary)typeof(L).GetField("Events", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null))[id];

    private static Dictionary<string, int> Defenders(object active) =>
        (Dictionary<string, int>)active.GetType().GetField("Defenders").GetValue(active);

    private static void BattleOn(object active, long now)
    {
        active.GetType().GetField("BattleStarted").SetValue(active, true);
        active.GetType().GetField("BattleStartedTick").SetValue(active, now);
    }

    /// <summary>Two Hibernian keeps under siege at once (Albion at Dun Bolg, Midgard at Dun Crauchon), both battles on.</summary>
    private (L.LiveObjective Bolg, L.LiveObjective Crauchon, L.LiveObjective[] All, long Now) TwoSieges()
    {
        string id = Guid.NewGuid().ToString("N");
        long now = GameLoop.GameLoopTime;
        var bolg = Keep(id + "-bolg", "Dun Bolg", 100);
        var crauchon = Keep(id + "-crauchon", "Dun Crauchon", 60_000);
        Assert.That(L.ForceStart(bolg, eRealm.Albion, now, out string why1), Is.True, why1);
        Assert.That(L.ForceStart(crauchon, eRealm.Midgard, now, out string why2), Is.True, why2);
        BattleOn(Event(bolg.Id), now);
        BattleOn(Event(crauchon.Id), now);
        return (bolg, crauchon, [bolg, crauchon], now);
    }

    [Test]
    public void AWarbandAtAWellHeldDefenseAnswersTheEmptyOne()
    {
        var (bolg, crauchon, all, now) = TwoSieges();
        var mover = new L.Force("hib-mover", eRealm.Hibernia, 8, 50, 1);
        var held = Defenders(Event(bolg.Id));
        for (int i = 0; i < 12; i++) held[$"hib-{i}"] = 8;
        held[mover.GroupId] = 8; // 104 at Dun Bolg, 0 at Dun Crauchon

        Assert.That(L.HomeDefenseCalls(mover.GroupId, eRealm.Hibernia, 8), Is.True, "the realm's other keep calls the warband");
        var plan = L.ChooseOrJoin(mover, all, now + 1, 0);
        Assert.Multiple(() =>
        {
            Assert.That(plan?.TargetId, Is.EqualTo(crauchon.Id), "the second siege draws defenders");
            Assert.That(plan?.Intent, Is.EqualTo(L.Intent.DefendEvent));
            Assert.That(Defenders(Event(crauchon.Id)).ContainsKey(mover.GroupId), Is.True);
            Assert.That(Defenders(Event(bolg.Id)).ContainsKey(mover.GroupId), Is.False);
            Assert.That(Defenders(Event(bolg.Id)).Values, Has.Count.EqualTo(12), "Dun Bolg keeps the rest");
        });
    }

    [Test]
    public void AThinDefenseKeepsItsWarbands()
    {
        var (bolg, crauchon, all, now) = TwoSieges();
        var stayer = new L.Force("hib-stayer", eRealm.Hibernia, 8, 50, 1);
        var held = Defenders(Event(bolg.Id));
        held["hib-0"] = 8;
        held[stayer.GroupId] = 8; // 16 of 96: leaving would strip it

        Assert.That(L.HomeDefenseCalls(stayer.GroupId, eRealm.Hibernia, 8), Is.False);
        var plan = L.ChooseOrJoin(stayer, all, now + 1, 0);
        Assert.Multiple(() =>
        {
            Assert.That(plan?.TargetId, Is.EqualTo(bolg.Id), "stays committed");
            Assert.That(Defenders(Event(crauchon.Id)).ContainsKey(stayer.GroupId), Is.False);
        });
    }

    [Test]
    public void AFreeDefenderAnswersTheEmptierDefense()
    {
        var (bolg, crauchon, all, now) = TwoSieges();
        var held = Defenders(Event(bolg.Id));
        for (int i = 0; i < 11; i++) held[$"hib-{i}"] = 8; // 88 of 96 at Dun Bolg
        var free = new L.Force("hib-free", eRealm.Hibernia, 8, 50, 1);

        var plan = L.ChooseOrJoin(free, all, now + 1, 0);
        Assert.That(plan?.TargetId, Is.EqualTo(crauchon.Id),
            "before #854 the best-attended rally came first, so a free defender topped up Dun Bolg");
    }

    [Test]
    public void TwoSimultaneousSiegesBothGetDefenders()
    {
        var (bolg, crauchon, all, now) = TwoSieges();
        // Free Hibernian warbands answer one after another, as their AI turns come round.
        for (int i = 0; i < 8; i++)
            L.ChooseOrJoin(new L.Force($"hib-free-{i}", eRealm.Hibernia, 8, 50, 1), all, now + 1 + i, 0);
        Assert.Multiple(() =>
        {
            Assert.That(Defenders(Event(bolg.Id)).Count, Is.GreaterThan(0), "Dun Bolg has defenders");
            Assert.That(Defenders(Event(crauchon.Id)).Count, Is.GreaterThan(0), "Dun Crauchon has defenders");
            Assert.That(Math.Abs(Defenders(Event(bolg.Id)).Count - Defenders(Event(crauchon.Id)).Count), Is.LessThanOrEqualTo(1),
                "split evenly");
        });
    }

    // Owner, 2026-12-01 (89A): a keep that holds a relic keeps its full defence and never sends help; it can still receive it.
    [TestCase(0, true, TestName = "A keep with no relic mounted may send help")]
    [TestCase(1, false, TestName = "A keep holding a relic never sends help")]
    [TestCase(2, false, TestName = "A keep holding two relics never sends help")]
    public void TheRelicHolderSendsNoHelpRule(int mountedRelics, bool sends) =>
        Assert.That(RealmEventPolicy.DefenseSendsHelp(mountedRelics), Is.EqualTo(sends));

    private static FieldInfo MountedRelicsField =>
        typeof(L).GetField("MountedRelicsAt", BindingFlags.Static | BindingFlags.NonPublic);

    /// <summary>Fixes the live relic count: these keep ids hold one mounted relic each, every other keep none.</summary>
    private static void RelicsMountedAt(params string[] keepIds) =>
        MountedRelicsField.SetValue(null, new Func<L.LiveObjective, int>(keep => keep != null && keepIds.Contains(keep.Id) ? 1 : 0));

    private static void MakeRelicKeep(object active) => active.GetType().GetField("RelicKeep").SetValue(active, true);

    /// <summary>Dun Bolg as a relic keep held by 168 defenders, the mover among them: well over half the relic cap (180), so
    /// #901's rule alone moves the mover to the empty Dun Crauchon.</summary>
    private (L.LiveObjective Bolg, L.LiveObjective Crauchon, L.LiveObjective[] All, long Now, L.Force Mover) WellHeldRelicKeep()
    {
        var (bolg, crauchon, all, now) = TwoSieges();
        MakeRelicKeep(Event(bolg.Id));
        var mover = new L.Force("hib-relic-mover", eRealm.Hibernia, 8, 50, 1);
        var held = Defenders(Event(bolg.Id));
        for (int i = 0; i < 20; i++) held[$"hib-{i}"] = 8;
        held[mover.GroupId] = 8;
        return (bolg, crauchon, all, now, mover);
    }

    [Test]
    public void AKeepHoldingARelicNeverSendsHelp()
    {
        var (bolg, crauchon, all, now, stayer) = WellHeldRelicKeep();
        RelicsMountedAt(bolg.Id);

        Assert.That(L.HomeDefenseCalls(stayer.GroupId, eRealm.Hibernia, 8), Is.False, "a relic holder's defense is never called away");
        var plan = L.ChooseOrJoin(stayer, all, now + 1, 0);
        Assert.Multiple(() =>
        {
            Assert.That(plan?.TargetId, Is.EqualTo(bolg.Id), "stays at the keep holding the relic");
            Assert.That(Defenders(Event(bolg.Id)).ContainsKey(stayer.GroupId), Is.True);
            Assert.That(Defenders(Event(crauchon.Id)).ContainsKey(stayer.GroupId), Is.False);
            Assert.That(Defenders(Event(bolg.Id)).Count, Is.EqualTo(21), "the keep keeps its full defence");
        });
    }

    [Test]
    public void ARelicKeepWithNoRelicStillSendsHelp()
    {
        // The keep is a relic keep (its fixed type), but its relic has been taken: 89A is about the relic, not the type.
        var (bolg, crauchon, all, now, mover) = WellHeldRelicKeep();
        RelicsMountedAt();

        Assert.That(L.HomeDefenseCalls(mover.GroupId, eRealm.Hibernia, 8), Is.True);
        var plan = L.ChooseOrJoin(mover, all, now + 1, 0);
        Assert.Multiple(() =>
        {
            Assert.That(plan?.TargetId, Is.EqualTo(crauchon.Id), "sends help under #901's rule");
            Assert.That(Defenders(Event(crauchon.Id)).ContainsKey(mover.GroupId), Is.True);
            Assert.That(Defenders(Event(bolg.Id)).ContainsKey(mover.GroupId), Is.False);
        });
    }

    [Test]
    public void TheRelicCheckFollowsTheRelic()
    {
        // Read live on every call: while the relic is mounted the warband stays; once it is carried off, it may go.
        var (bolg, crauchon, all, now, mover) = WellHeldRelicKeep();
        RelicsMountedAt(bolg.Id);
        Assert.That(L.HomeDefenseCalls(mover.GroupId, eRealm.Hibernia, 8), Is.False, "relic mounted");
        RelicsMountedAt();
        Assert.That(L.HomeDefenseCalls(mover.GroupId, eRealm.Hibernia, 8), Is.True, "relic taken");
        Assert.That(L.ChooseOrJoin(mover, all, now + 1, 0)?.TargetId, Is.EqualTo(crauchon.Id));
    }

    [Test]
    public void AKeepHoldingARelicCanStillReceiveHelp()
    {
        // The rule limits sources only: a keep holding a relic is still a target. A change that also dropped relic holders
        // as targets fails here.
        var (bolg, crauchon, all, now) = TwoSieges();
        MakeRelicKeep(Event(crauchon.Id));
        RelicsMountedAt(crauchon.Id);
        var mover = new L.Force("hib-relic-helper", eRealm.Hibernia, 8, 50, 1);
        var held = Defenders(Event(bolg.Id));
        for (int i = 0; i < 12; i++) held[$"hib-{i}"] = 8;
        held[mover.GroupId] = 8; // 104 at the ordinary keep, 0 at the keep holding the relic

        Assert.That(L.HomeDefenseCalls(mover.GroupId, eRealm.Hibernia, 8), Is.True, "the relic holder calls the warband");
        var plan = L.ChooseOrJoin(mover, all, now + 1, 0);
        Assert.Multiple(() =>
        {
            Assert.That(plan?.TargetId, Is.EqualTo(crauchon.Id), "an ordinary keep sends help to the keep holding a relic");
            Assert.That(Defenders(Event(crauchon.Id)).ContainsKey(mover.GroupId), Is.True);
            Assert.That(Defenders(Event(bolg.Id)).ContainsKey(mover.GroupId), Is.False);
        });
    }

    [Test]
    public void ThePulseRecruitsTheEmptiestDefenseFirst()
    {
        // PulseDefense needs live gamebots; its order is pinned in the source text.
        string root = TestContext.CurrentContext.TestDirectory;
        const string relative = "source/server/GameServer/bots/autonomous/AutonomousRvrEventLayer.Defense.cs";
        for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
            root = Path.GetDirectoryName(root);
        if (root == null || !File.Exists(Path.Combine(root, relative)))
            Assert.Fail($"{relative} not found above the test folder.");
        string source = Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        Assert.That(source, Does.Contain(
            ".OrderByDescending(e => e.LastPressureTick) .ThenBy(e => e.DefenseReaction ? 0d : RealmEventPolicy.DefenseFill(e.Defenders.Values.Sum(), DefenderCapFor(e)))"));
    }
}
