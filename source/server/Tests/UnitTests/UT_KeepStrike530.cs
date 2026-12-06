using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;
using L = DOL.GS.AutonomousRvrEventLayer;
using P = DOL.GS.RealmEventPolicy;

namespace DOL.GS.Tests;

/// <summary>
/// #530 step 5c, the small strike: a keep-strike of up to three eights on a thinly held keep, a four-minute muster with no
/// extension, no reinforcement draw once the battle is on, its own log kind and ledger kind, and no say in the siege balance
/// (139A). The live share is the owner's 1-in-3 (138A); most tests set it through the seam.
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
    public void TheLiveShareIsTheOwnersOneInThree()
    {
        // Owner 138A (2026-12-04): a 1-in-3 roll when at most eight of the keep realm's gamebots are inside the ring.
        Assert.That(P.StrikeShare, Is.EqualTo(1.0 / 3.0));
        Assert.That(System.IO.File.ReadAllText(SourceFile("AutonomousRvrEventLayer.cs")),
            Does.Contain("private static double StrikeShareNow = RealmEventPolicy.StrikeShare;"), "the live field reads the policy");
        Assert.That(P.StrikeThinDefenders, Is.EqualTo(8));
        Assert.That(P.OpensStrike(false, 8, 0.33, P.StrikeShare), Is.True, "eight inside, the roll passes");
        Assert.That(P.OpensStrike(false, 8, 0.34, P.StrikeShare), Is.False, "the roll fails: a full siege");
        Assert.That(P.OpensStrike(false, 9, 0.0, P.StrikeShare), Is.False, "nine inside: a full siege");
        Assert.That(P.OpensStrike(true, 0, 0.0, P.StrikeShare), Is.False, "never a relic keep");
    }

    [Test]
    public void WithTheLiveShareAThinKeepOnAFailedRollDrawsAFullSiege()
    {
        Seams(P.StrikeShare, 0, roll: 0.5);
        L.Plan plan = Open();
        Assert.That(plan?.IsSharedEvent, Is.True, plan?.Reason);
        object active = Event(HibKeep().Id);
        Assert.That(Get<bool>(active, "Strike"), Is.False);
        Assert.That(Get<long>(active, "MusterDeadlineTick"), Is.EqualTo(1_000 + L.HomeMusterMilliseconds));
        Assert.That(_nearCalls, Is.EqualTo(1), "the near count is read once a strike can open");
    }

    // ---- the pins owed from the #989 re-review before the share went above 0 ----------------------------------------

    [Test]
    public void AStrikeIsNeverRecordedAsAKeepOrRelicKeepSiege()
    {
        Assert.Multiple(() =>
        {
            Assert.That(L.LedgerKind(strike: true, relic: false), Is.EqualTo("Keep strike"));
            Assert.That(L.LedgerKind(strike: true, relic: true), Is.EqualTo("Keep strike"));
            Assert.That(L.LedgerKind(false, false), Is.EqualTo("Keep"));
            Assert.That(L.LedgerKind(false, true), Is.EqualTo("Relic keep"));
        });
        // The start-up balance replay reads the ledger: a strike row stays out of it, a full siege's row is in it.
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "strike-ledger-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            RealmEventRecord Row(string id, string kind, string outcome) => new(id, id, "Dun Crauchon", kind, "Midgard",
                "2026-12-04T10:00:00Z", "2026-12-04T10:20:00Z", "Ended", outcome, "Automatic continuous siege; defender: Hibernia", 20, 20);
            RealmEventRecordStore.Save(path, [Row("s1", L.LedgerKind(true, false), "Captured"), Row("k1", L.LedgerKind(false, false), "Defended")]);
            var replay = RealmEventRecordStore.SiegeResultsWithDetails(path, 50);
            Assert.That(replay, Has.Count.EqualTo(1), "only the full siege counts in the balance (139A)");
            Assert.That(replay[0].Captured, Is.False);
        }
        finally
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
        string source = System.IO.File.ReadAllText(SourceFile("AutonomousRvrEventLayer.cs"));
        Assert.That(source, Does.Contain("RealmEventRecords.Begin(selected.Id, selected.Name, LedgerKind(strike, selected.IsRelicKeep),"),
            "the automatic siege records its ledger kind through LedgerKind");
    }

    [Test]
    public void OnlyTheKeepRealmsOwnGamebotsInsideTheRingCountAsDefenders()
    {
        Assert.Multiple(() =>
        {
            Assert.That(L.CountsAsDefender(true, eRealm.Hibernia, eRealm.Hibernia, insideRing: true), Is.True);
            Assert.That(L.CountsAsDefender(true, eRealm.Midgard, eRealm.Hibernia, insideRing: true), Is.False, "the attacker's own bots at the keep");
            Assert.That(L.CountsAsDefender(true, eRealm.Albion, eRealm.Hibernia, insideRing: true), Is.False, "a third realm's");
            Assert.That(L.CountsAsDefender(false, eRealm.Hibernia, eRealm.Hibernia, insideRing: true), Is.False, "a companion");
            Assert.That(L.CountsAsDefender(true, eRealm.Hibernia, eRealm.Hibernia, insideRing: false), Is.False, "outside the ring");
        });
        string source = System.IO.File.ReadAllText(SourceFile("AutonomousRvrEventLayer.cs"));
        int count = source.IndexOf("private static int CountDefendersNearKeep(", StringComparison.Ordinal);
        Assert.That(source.Substring(count, 700), Does.Contain("CountsAsDefender(bot.IsAutonomousWorldBot, bot.Realm, keep.OwningRealm,"),
            "the real count asks it, not only the test seam");
    }

    private static string SourceFile(string name)
    {
        string dir = NUnit.Framework.TestContext.CurrentContext.TestDirectory;
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "GameServer", "bots", "autonomous", name)))
            dir = System.IO.Path.GetDirectoryName(dir);
        Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
        return System.IO.Path.Combine(dir!, "GameServer", "bots", "autonomous", name);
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

    // ---- review of #989: the battle-start rule and the strike roll ---------------------------------------------------

    private static bool Ready(object active, bool deadline, long now) =>
        (bool)typeof(L).GetMethod("Ready", Hidden).Invoke(null, new[] { active, deadline, (object)now });

    /// <summary>Puts <paramref name="count"/> of the event's attackers at the keep (an attendance report with no bot behind it).</summary>
    private static void AtTheKeep(object active, int count, long now)
    {
        var present = Get<Dictionary<long, (string Force, eRealm Realm, long Tick, GameBot Bot, Vector3 Position, ushort Region)>>(active, "Present");
        present.Clear();
        string[] forces = Get<Dictionary<string, int>>(active, "Attackers").Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < count; i++)
            present[10_000 + i] = (forces[i / 8], eRealm.Midgard, now, null, default, 0);
    }

    /// <summary>A strike of three eights (24) whose muster is on, opened at 1,000.</summary>
    private object MusteringStrike()
    {
        Seams(1, 0);
        Open("mid-a");
        Open("mid-b", 2_000);
        Open("mid-c", 3_000);
        object active = Event(HibKeep().Id);
        Assert.Multiple(() =>
        {
            Assert.That(Get<bool>(active, "Strike"), Is.True, "precondition: a strike");
            Assert.That(Get<bool>(active, "Marching"), Is.False, "precondition: still mustering");
            Assert.That(Get<Dictionary<string, int>>(active, "Attackers").Values.Sum(), Is.EqualTo(24));
        });
        return active;
    }

    private static void Marched(object active, int marched)
    {
        Set(active, "Marching", true);
        Set(active, "MarchedAttackers", marched);
    }

    [Test]
    public void AStrikeThatMarched24StartsAt14PresentAndAFullSiegeDoesNot()
    {
        object active = MusteringStrike();
        Marched(active, 24);
        long now = 10_000;
        Assert.That(L.ArrivalQuorum(24), Is.EqualTo(14));
        Assert.Multiple(() =>
        {
            AtTheKeep(active, 13, now);
            Assert.That(Ready(active, false, now), Is.False, "13 of the 24 that marched: not yet");
            Assert.That(Ready(active, true, now), Is.False);
            AtTheKeep(active, 14, now);
            Assert.That(Ready(active, false, now), Is.True, "14 of the 24 that marched (ArrivalQuorum) start a strike");
            Assert.That(Ready(active, true, now), Is.True);

            // the same 14 at a full siege that marched 24: the full siege's start rule, not the strike's
            Set(active, "Strike", false);
            Assert.That(Ready(active, false, now), Is.False, "a full siege does not start at the strike's quorum");
            Assert.That(Ready(active, true, now), Is.False, "nor at its deadline");
            Set(active, "Strike", true);
        });
    }

    [Test]
    public void AStrikeStillMusteringDoesNotStartItsBattle()
    {
        object active = MusteringStrike();
        long now = 1_000 + P.EarliestAssaultMilliseconds + 1; // past the earliest assault, before the 4-minute muster ends
        Assert.That(now, Is.LessThan(Get<long>(active, "MusterDeadlineTick")), "precondition: the muster is still on");
        Assert.That(L.ArrivalQuorum(0), Is.EqualTo(8), "before the march nothing has marched: the quorum falls to one eight");

        AtTheKeep(active, 8, now);
        Assert.That(Ready(active, false, now), Is.False, "the start rule: no strike starts before its march order");
        Assert.That(Ready(active, true, now), Is.False);

        // the early-assault path of the attendance report (ReportAttendance), with eight of the strike at the keep
        for (int i = 0; i < 8; i++)
            L.ReportAttendance(HibKeep().Id, "mid-a", eRealm.Midgard, 20_000 + i, true, now);
        Assert.Multiple(() =>
        {
            Assert.That(Get<bool>(active, "BattleStarted"), Is.False, "eight at the keep do not open a strike that still musters");
            Assert.That(Get<bool>(active, "Marching"), Is.False);
        });

        // once it marched, most of what marched at the keep opens it
        Marched(active, 24);
        long later = now + 1_000;
        for (int i = 0; i < 14; i++)
            L.ReportAttendance(HibKeep().Id, new[] { "mid-a", "mid-b" }[i / 8], eRealm.Midgard, 30_000 + i, true, later);
        Assert.That(Get<bool>(active, "BattleStarted"), Is.True, "14 of the 24 that marched open the strike");
    }

    [Test]
    public void TheStrikeRollIsTheBotsSeededDraw()
    {
        Field("StrikeRoll").SetValue(null, _roll); // the production roll, not the seam
        var roll = (Func<double>)_roll;
        double expected;
        using (Util.SeededScope(530))
            expected = BotRandom.NextDouble();
        using (Util.SeededScope(530))
            Assert.That(roll(), Is.EqualTo(expected), "a seeded rehearsal reproduces the strike roll (BotRandom)");
    }
}

/// <summary>
/// Review of #989: PulseDefense, the coordinator's defence pulse, on real gamebots in the fight harness (RvrFightWorld).
/// Once a strike's battle is on, the pulse draws no attacker-realm warband into it (#530 step 5c); a full siege's battle
/// still draws them. Tests only.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class UT_KeepStrike530Harness
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    private object _roll, _share, _near;

    private static FieldInfo Field(string name) => typeof(L).GetField(name, Hidden);

    [OneTimeSetUp]
    public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

    [SetUp]
    public void SetUp()
    {
        _roll = Field("StrikeRoll").GetValue(null);
        _share = Field("StrikeShareNow").GetValue(null);
        _near = Field("DefendersNearKeep").GetValue(null);
    }

    [TearDown]
    public void TearDown()
    {
        Field("StrikeRoll").SetValue(null, _roll);
        Field("StrikeShareNow").SetValue(null, _share);
        Field("DefendersNearKeep").SetValue(null, _near);
        RvrEventTestState.Clear();
    }

    private static L.LiveObjective Keep() =>
        new("rvr-keep-989", "Dun Crauchon", L.Intent.AssaultKeep, eRealm.Hibernia, RvrFightRehearsal.FrontierRegion, 30_000, 30_000, 0,
            false, 0, 0, 2, 2);

    private static object Event(string id) => ((IDictionary)Field("Events").GetValue(null))[id];

    private static Dictionary<string, int> Attackers(object active) =>
        (Dictionary<string, int>)active.GetType().GetField("Attackers").GetValue(active);

    /// <summary>
    /// Midgard's warband opens a siege (a strike when <paramref name="strike"/>) on a Hibernian keep and its battle is on;
    /// eight free level-50 Midgard RvR gamebots stand in the keep's region. Runs one defence pulse; returns the forces that
    /// joined the attack.
    /// </summary>
    private static string[] PulseJoins(bool strike)
    {
        var world = new RvrFightWorld(989);
        try
        {
            Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone, "#989 keep field (rehearsal)");
            RvrEventTestState.Clear();
            L.StagedAssault = true;
            Field("StrikeShareNow").SetValue(null, strike ? 1d : 0d);
            Field("StrikeRoll").SetValue(null, (Func<double>)(() => 0));
            Field("DefendersNearKeep").SetValue(null, (Func<L.LiveObjective, int>)(_ => 0));
            long now = GameLoop.GameLoopTime + 1_000;
            L.Plan plan = L.ChooseOrJoin(new L.Force("mid-open", eRealm.Midgard, 8, 50, 2), new[] { Keep() }, now, 0);
            Assert.That(plan?.TargetId, Is.EqualTo(Keep().Id), plan?.Reason);
            object active = Event(Keep().Id);
            Assert.That((bool)active.GetType().GetField("Strike").GetValue(active), Is.EqualTo(strike), "precondition: the kind");
            active.GetType().GetField("Marching").SetValue(active, true);
            active.GetType().GetField("BattleStarted").SetValue(active, true);
            active.GetType().GetField("BattleStartedTick").SetValue(active, now);

            var free = new List<GameBot>();
            for (int i = 0; i < 8; i++)
            {
                GameBot bot = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, $"Free{i}", "RvR");
                Assert.That(world.Place(bot, region, 31_000 + 60 * i, 30_000), Is.True, "placed");
                free.Add(bot);
            }
            Assert.That(free.All(b => AutonomousBotRegistry.Snapshot().Contains(b)), Is.True, "precondition: live gamebots");
            string[] before = Attackers(active).Keys.ToArray();
            L.PulseDefense(now + 1);
            return Attackers(active).Keys.Except(before).ToArray();
        }
        finally
        {
            world.Dispose();
        }
    }

    [Test]
    public void AFullSiegesBattleDrawsFreeAttackerWarbands() =>
        Assert.That(PulseJoins(strike: false), Is.Not.Empty, "the pulse reaches the join: a full siege takes attackers once its battle is on");

    [Test]
    public void OnceItsBattleIsOnTheDefencePulseDrawsNoAttackerIntoAStrike() =>
        Assert.That(PulseJoins(strike: true), Is.Empty, "a strike fights with the warbands that mustered");
}
