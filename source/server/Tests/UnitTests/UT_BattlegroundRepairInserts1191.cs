using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS.Keeps;
using DOL.GS.ServerRules;
using DOL.UnitTests;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #1191 (owner, 2026-12-10): the two one-time battleground repairs, BattlegroundPortalGuards (#878) and
/// BattlegroundPortalArchers (#1150), check every insert. The count logged is the count added; a row that fails (returns
/// false or throws) is reported with the keep and the number missing, and the repair is not marked done, so it runs again
/// at the next start; a failure never stops the start. For the archers a re-run adds only the positions still missing;
/// for the guards the repair saves the keeps it started (owner, 2026-12-10, 1B) and a re-run tops those up row by row,
/// while a keep it did not start keeps today's rule. Tests only.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class UT_BattlegroundRepairInserts1191
{
    // The shipped battleground portal keeps (the base world data's keep rows): id, region, realm, x, y, z, heading.
    private static readonly (int Id, ushort Region, eRealm Realm, int X, int Y, int Z, ushort Heading)[] SpawnKeeps =
    [
        (12, 252, eRealm.Hibernia, 18362, 18257, 4320, 3517), (13, 252, eRealm.Midgard, 54053, 24680, 4320, 346),
        (14, 252, eRealm.Albion, 37301, 52362, 3944, 2035),
        (41, 251, eRealm.Hibernia, 18362, 18257, 4320, 3517), (42, 251, eRealm.Midgard, 54053, 24680, 4320, 346),
        (43, 251, eRealm.Albion, 37301, 52362, 3944, 2035),
        (38, 250, eRealm.Hibernia, 18362, 18257, 4320, 3517), (39, 250, eRealm.Midgard, 54053, 24680, 4320, 346),
        (40, 250, eRealm.Albion, 37301, 52362, 3944, 2035),
        (35, 253, eRealm.Hibernia, 18362, 18257, 4320, 3517), (36, 253, eRealm.Midgard, 54053, 24680, 4320, 346),
        (37, 253, eRealm.Albion, 37301, 52362, 3944, 2035),
    ];

    private static DbKeep Keep(int id)
    {
        var k = SpawnKeeps.Single(keep => keep.Id == id);
        return new DbKeep { KeepID = k.Id, Name = k.Realm + " Portal Keep " + k.Id, Region = k.Region, Realm = (byte)k.Realm,
            X = k.X, Y = k.Y, Z = k.Z, Heading = k.Heading, BaseLevel = 255 };
    }

    /// <summary>A store that adds mob rows to a list, can fail or throw on chosen rows, and counts the calls.</summary>
    public class Store : DispatchProxy
    {
        public readonly List<DbKeep> Keeps = [];
        public readonly List<DbMob> Mobs = [];
        public DbServerProperty Property;
        public Func<DbMob, bool> ReturnsFalseFor = _ => false;
        public Func<DbMob, bool> ThrowsFor = _ => false;
        public int AddCalls;
        public bool SaveFails;
        public int SaveCalls;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(IObjectDatabase.SaveObject):
                    SaveCalls++;
                    return !SaveFails;
                case nameof(IObjectDatabase.SelectObjects):
                {
                    Type type = method.GetGenericArguments()[0];
                    int region = Convert.ToInt32(((WhereClause)args[0]).Parameters[0].Value);
                    var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));
                    if (type == typeof(DbKeep))
                        foreach (DbKeep keep in Keeps.Where(k => k.Region == region)) list.Add(keep);
                    else if (type == typeof(DbMob))
                        foreach (DbMob mob in Mobs.Where(m => m.Region == region)) list.Add(mob);
                    return list;
                }
                case nameof(IObjectDatabase.SelectObject):
                    return method.GetGenericArguments()[0] == typeof(DbServerProperty) ? Property : null;
                case nameof(IObjectDatabase.AddObject):
                {
                    if (args[0] is DbMob row)
                        return AddOne(row);
                    bool all = true;
                    foreach (DbMob each in ((IEnumerable<DataObject>)args[0]).OfType<DbMob>())
                        all &= AddOne(each);
                    return all;
                }
            }
            if (method.ReturnType == typeof(bool))
                return true;
            if (method.ReturnType == typeof(int))
                return 0;
            return null;
        }

        private bool AddOne(DbMob row)
        {
            AddCalls++;
            if (ThrowsFor(row))
                throw new InvalidOperationException("the store broke on this row");
            if (ReturnsFalseFor(row))
                return false;
            Mobs.Add(row);
            return true;
        }
    }

    private sealed class InertServer : GameServer
    {
        public IObjectDatabase TestDatabase;
        protected override IServerRules ServerRulesImpl => new NormalServerRules();
        protected override IObjectDatabase DataBaseImpl => TestDatabase;
    }

    /// <summary>One repair, as the tests see it.</summary>
    public sealed record Repair(string Name, string RepairName, string FailedTag, string AddedTag, Func<bool> Run,
        Func<DbKeep, IEnumerable<DbMob>, List<DbMob>> MissingRows)
    {
        public override string ToString() => Name;
    }

    private static readonly Repair Guards = new("Guards", BattlegroundPortalGuards.RepairName, BattlegroundPortalGuards.FailedTag,
        BattlegroundPortalGuards.LogTag, BattlegroundPortalGuards.Run, (keep, mobs) => BattlegroundPortalGuards.MissingRows(keep, mobs));

    private static readonly Repair Archers = new("Archers", BattlegroundPortalArchers.RepairName, BattlegroundPortalArchers.FailedTag,
        BattlegroundPortalArchers.LogTag, BattlegroundPortalArchers.Run,
        (keep, mobs) => BattlegroundPortalArchers.MissingRows(keep, mobs, BattlegroundPortalArchers.Layout));

    private static IEnumerable<TestCaseData> BothRepairs() =>
        new[] { Guards, Archers }.Select(repair => new TestCaseData(repair).SetName(repair.Name));

    private GameServer _previousServer;
    private string _previousRepairs;
    private Store _store;
    private TestLogCapture _logs;

    [SetUp]
    public void SetUp()
    {
        _previousServer = GameServer.Instance;
        _previousRepairs = ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS;
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = string.Empty;
        IObjectDatabase database = DispatchProxy.Create<IObjectDatabase, Store>();
        _store = (Store)(object)database;
        _store.Property = new DbServerProperty
        {
            Key = ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS_KEY,
            Value = string.Empty,
        };
        InertServer server = (InertServer)RuntimeHelpers.GetUninitializedObject(typeof(InertServer));
        server.TestDatabase = database;
        GameServer.LoadTestDouble(server);
        _logs = new TestLogCapture(nameof(BattlegroundPortalGuards), nameof(BattlegroundPortalArchers));
    }

    [TearDown]
    public void TearDown()
    {
        _logs.Dispose();
        GameServer.LoadTestDouble(_previousServer);
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = _previousRepairs;
    }

    private static bool IsAt(DbMob a, DbMob b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Region == b.Region;

    private bool IsMarkedDone(Repair repair) =>
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS.Split(',').Contains(repair.RepairName) ||
        _store.Property.Value.Split(',').Contains(repair.RepairName);

    private bool IsMarkedDoneEverywhere(Repair repair) =>
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS.Split(',').Contains(repair.RepairName) &&
        _store.Property.Value.Split(',').Contains(repair.RepairName);

    private IEnumerable<string> Lines(string tag) => _logs.Lines.Where(line => line.Contains(tag));

    private static int Number(string line, string field)
    {
        int at = line.IndexOf(field + "=", StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThanOrEqualTo(0), $"{field} in: {line}");
        string rest = line[(at + field.Length + 1)..];
        return int.Parse(new string(rest.TakeWhile(char.IsDigit).ToArray()));
    }

    // ---- everything succeeds: as today ----

    [TestCaseSource(nameof(BothRepairs))]
    public void EveryInsertSucceeds_SameRowsAsToday_MarkedDoneOnce_AFurtherRunAddsNothing(Repair repair)
    {
        _store.Keeps.AddRange(SpawnKeeps.Select(k => Keep(k.Id)));
        int expected = _store.Keeps.Sum(keep => repair.MissingRows(keep, []).Count);
        Assert.That(expected, Is.GreaterThan(0));

        Assert.That(repair.Run(), Is.True);

        Assert.That(_store.Mobs, Has.Count.EqualTo(expected));
        Assert.That(_store.Mobs.Select(m => (m.Region, m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(expected), "no duplicate");
        Assert.That(IsMarkedDoneEverywhere(repair), Is.True);
        Assert.That(Lines(repair.FailedTag), Is.Empty);
        Assert.That(Lines(repair.AddedTag).Sum(line => Number(line, "added")), Is.EqualTo(expected), "the count logged is the count added");
        Assert.That(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS.Split(',').Count(name => name == repair.RepairName), Is.EqualTo(1));

        int calls = _store.AddCalls;
        Assert.That(repair.Run(), Is.True);
        Assert.That(_store.AddCalls, Is.EqualTo(calls), "a further run adds nothing");
        Assert.That(_store.Mobs, Has.Count.EqualTo(expected));
    }

    // ---- an insert returns false ----

    [TestCaseSource(nameof(BothRepairs))]
    public void OneInsertReturnsFalse_LogsTheError_CountsTheAddedRows_IsNotMarkedDone(Repair repair)
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = repair.MissingRows(keep, []);
        DbMob target = layout[layout.Count / 2];
        _store.ReturnsFalseFor = row => IsAt(row, target);

        Assert.That(repair.Run(), Is.True, "a failure never stops the start");

        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 1));
        Assert.That(_store.Mobs.Any(m => IsAt(m, target)), Is.False);
        string[] failed = Lines(repair.FailedTag).ToArray();
        Assert.That(failed, Has.Length.EqualTo(1));
        Assert.That(failed[0], Does.Contain(repair.RepairName).And.Contain($"region={keep.Region}")
            .And.Contain($"id={keep.KeepID}").And.Contain(keep.Name));
        Assert.That(Number(failed[0], "missing"), Is.EqualTo(1));
        Assert.That(Number(failed[0], "added"), Is.EqualTo(layout.Count - 1));
        string[] added = Lines(repair.AddedTag).ToArray();
        Assert.That(added, Has.Length.EqualTo(1));
        Assert.That(Number(added[0], "added"), Is.EqualTo(layout.Count - 1), "the count added, not the count attempted");
        Assert.That(IsMarkedDone(repair), Is.False, "not marked done, so it runs again at the next start");
    }

    [TestCaseSource(nameof(BothRepairs))]
    public void EveryInsertReturnsFalse_AddsNothing_LogsNoAddedLine_IsNotMarkedDone(Repair repair)
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        int layoutCount = repair.MissingRows(keep, []).Count;
        _store.ReturnsFalseFor = _ => true;

        Assert.That(repair.Run(), Is.True);

        Assert.That(_store.Mobs, Is.Empty);
        Assert.That(Number(Lines(repair.FailedTag).Single(), "missing"), Is.EqualTo(layoutCount));
        Assert.That(Lines(repair.AddedTag), Is.Empty, "no rows were added, so no 'added' line");
        Assert.That(IsMarkedDone(repair), Is.False);
    }

    // ---- an insert throws ----

    [TestCaseSource(nameof(BothRepairs))]
    public void OneInsertThrows_TheExceptionDoesNotEscape_SameOutcome(Repair repair)
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = repair.MissingRows(keep, []);
        DbMob target = layout[0];
        _store.ThrowsFor = row => IsAt(row, target);

        bool result = false;
        Assert.DoesNotThrow(() => result = repair.Run());
        Assert.That(result, Is.True);

        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 1), "the other rows are still added");
        string[] failed = Lines(repair.FailedTag).ToArray();
        Assert.That(failed, Is.Not.Empty);
        Assert.That(failed.Any(line => line.Contains("missing=1") && line.Contains($"id={keep.KeepID}")), Is.True);
        Assert.That(Number(Lines(repair.AddedTag).Single(), "added"), Is.EqualTo(layout.Count - 1));
        Assert.That(IsMarkedDone(repair), Is.False);
    }

    // ---- a re-run ----

    /// <summary>
    /// The archers: a keep the failed run left one archer short gets exactly that archer on the next run, and then the
    /// repair marks itself done; nothing is duplicated.
    /// </summary>
    [TestCase(false), TestCase(true)]
    public void Archers_ARerun_AddsExactlyTheMissingRow_ThenMarksItselfDone(bool theInsertThrew)
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout);
        DbMob target = layout[layout.Count - 1];
        if (theInsertThrew)
            _store.ThrowsFor = row => IsAt(row, target);
        else
            _store.ReturnsFalseFor = row => IsAt(row, target);
        BattlegroundPortalArchers.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 1));
        Assert.That(IsMarkedDone(Archers), Is.False);

        _store.ReturnsFalseFor = _ => false;
        _store.ThrowsFor = _ => false;
        int callsBefore = _store.AddCalls;
        BattlegroundPortalArchers.Run();

        Assert.That(_store.AddCalls - callsBefore, Is.EqualTo(1), "only the missing row is inserted");
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count));
        Assert.That(_store.Mobs.Count(m => IsAt(m, target)), Is.EqualTo(1));
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z)).Distinct().Count(), Is.EqualTo(layout.Count), "no duplicate");
        Assert.That(IsMarkedDoneEverywhere(Archers), Is.True);

        callsBefore = _store.AddCalls;
        BattlegroundPortalArchers.Run();
        Assert.That(_store.AddCalls, Is.EqualTo(callsBefore), "done: a further run adds nothing");
    }

    [Test]
    public void Archers_ARerun_FillsASecondKeepTheFailedRunLeftEmpty_AndDoesNotTouchTheFirst()
    {
        DbKeep first = Keep(43), second = Keep(42);
        _store.Keeps.AddRange([first, second]);
        int firstCount = BattlegroundPortalArchers.MissingRows(first, [], BattlegroundPortalArchers.Layout).Count;
        int secondCount = BattlegroundPortalArchers.MissingRows(second, [], BattlegroundPortalArchers.Layout).Count;
        _store.ReturnsFalseFor = row => row.Region == second.Region && BattlegroundPortalArchers.InKeepArea(second, row.X, row.Y);
        BattlegroundPortalArchers.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(firstCount));
        Assert.That(IsMarkedDone(Archers), Is.False);
        Assert.That(Number(Lines(BattlegroundPortalArchers.FailedTag).Single(), "missing"), Is.EqualTo(secondCount));

        _store.ReturnsFalseFor = _ => false;
        BattlegroundPortalArchers.Run();

        Assert.That(_store.Mobs, Has.Count.EqualTo(firstCount + secondCount));
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z)).Distinct().Count(), Is.EqualTo(firstCount + secondCount), "no duplicate");
        Assert.That(IsMarkedDoneEverywhere(Archers), Is.True);
    }

    /// The guards: a re-run fills a keep the failed run did not reach (it is in the started entry, see the started-record
    /// tests below for a part-filled keep).
    /// cannot be told from the Thidranki guard rows the repair's layout was taken from.
    /// </summary>
    [Test]
    public void Guards_ARerun_FillsAKeepTheFailedRunLeftEmpty_AndDoesNotTouchTheFirst()
    {
        DbKeep first = Keep(43), second = Keep(42);
        _store.Keeps.AddRange([first, second]);
        int firstCount = BattlegroundPortalGuards.MissingRows(first, []).Count;
        int secondCount = BattlegroundPortalGuards.MissingRows(second, []).Count;
        _store.ReturnsFalseFor = row => row.Region == second.Region && BattlegroundPortalArchers.InKeepArea(second, row.X, row.Y);
        BattlegroundPortalGuards.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(firstCount));
        Assert.That(IsMarkedDone(Guards), Is.False);
        Assert.That(Number(Lines(BattlegroundPortalGuards.FailedTag).Single(), "missing"), Is.EqualTo(secondCount));

        _store.ReturnsFalseFor = _ => false;
        BattlegroundPortalGuards.Run();

        Assert.That(_store.Mobs, Has.Count.EqualTo(firstCount + secondCount));
        Assert.That(_store.Mobs.Select(m => (m.Region, m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(firstCount + secondCount), "no duplicate");
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
    }

    // ---- archers: own rows and rows from another source ----

    [Test]
    public void Archers_RowsAtLayoutPositions_AreOwn_AndOnlyTheMissingOnesAreAdded()
    {
        DbKeep keep = Keep(43);
        List<DbMob> all = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout);
        List<DbMob> missing = BattlegroundPortalArchers.MissingRows(keep, all.Skip(3), BattlegroundPortalArchers.Layout);
        Assert.That(missing.Select(m => (m.X, m.Y, m.Z)), Is.EquivalentTo(all.Take(3).Select(m => (m.X, m.Y, m.Z))));
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, all, BattlegroundPortalArchers.Layout), Is.Empty);
    }

    [TestCase("DOL.GS.Keeps.GuardArcher", 0)]
    [TestCase("DOL.GS.Keeps.GuardStaticArcher", 37)]
    public void Archers_AnArcherFromAnotherSource_LeavesTheKeepAlone_EvenBesideOwnRows(string classType, int offset)
    {
        DbKeep keep = Keep(43);
        List<DbMob> all = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout);
        // At a layout position but another class, or the right class a few units off a layout position.
        var foreign = new DbMob { ClassType = classType, Region = keep.Region, X = all[0].X + offset, Y = all[0].Y, Z = all[0].Z };
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, [foreign], BattlegroundPortalArchers.Layout), Is.Empty);
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, all.Skip(1).Append(foreign), BattlegroundPortalArchers.Layout), Is.Empty);
    }

    // ---- the two repairs in one start, across restarts (reviewer's finding, #1193) ----

    private static bool IsArcherRow(DbMob m) => m.ClassType == BattlegroundPortalArchers.StaticArcher;

    [Test]
    public void GuardsFailForAKeep_ArchersRunAfterThem_TheNextStartFillsTheGuards_ArchersUntouched()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        int guards = BattlegroundPortalGuards.MissingRows(keep, []).Count;
        int archers = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout).Count;
        _store.ReturnsFalseFor = row => !IsArcherRow(row);
        BattlegroundPortalGuards.Run();
        BattlegroundPortalArchers.Run();
        Assert.That(IsMarkedDone(Guards), Is.False);
        Assert.That(IsMarkedDone(Archers), Is.True);

        _store.ReturnsFalseFor = _ => false;
        BattlegroundPortalGuards.Run();
        BattlegroundPortalArchers.Run();

        Assert.That(_store.Mobs.Count(m => !IsArcherRow(m)), Is.EqualTo(guards), "the keep's guards are added on the re-run");
        Assert.That(_store.Mobs.Count(IsArcherRow), Is.EqualTo(archers), "the archers are untouched and not duplicated");
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(guards + archers));
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
        Assert.That(IsMarkedDoneEverywhere(Archers), Is.True);
    }

    [Test]
    public void AnArcherElsewhere_OnAKeepWithNoOtherGuards_StillCountsAsGuards()
    {
        DbKeep keep = Keep(43);
        DbMob own = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout)[0];
        var elsewhere = new DbMob { ClassType = BattlegroundPortalArchers.StaticArcher, Region = keep.Region, X = own.X + 37, Y = own.Y, Z = own.Z };
        var otherClassAtLayout = new DbMob { ClassType = "DOL.GS.Keeps.GuardArcher", Region = keep.Region, X = own.X, Y = own.Y, Z = own.Z };
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [elsewhere]), Is.Empty);
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [otherClassAtLayout]), Is.Empty);
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [own]), Is.Not.Empty, "the archers repair's own row does not");
    }

    // ---- the guards' started record (#1191, owner 2026-12-10, decision 1B) ----

    private string[] StartedEntries() =>
        _store.Property.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(e => e.StartsWith(BattlegroundPortalGuards.StartedPrefix)).ToArray();

    private HashSet<int> StartedIds() => BattlegroundPortalGuards.StartedKeeps(_store.Property.Value);

    private Func<DbMob, bool> InSet(IEnumerable<DbMob> rows)
    {
        var set = rows.Select(r => (r.X, r.Y, r.Z)).ToHashSet();
        return row => set.Contains((row.X, row.Y, row.Z));
    }

    [Test]
    public void TheStartedEntry_IsAPlainEntryOfTheRepairList_NeverTheDoneMarker()
    {
        string list = BattlegroundPortalGuards.WithStarted("a,b", [43, 42, 43]);
        Assert.That(list, Is.EqualTo("a,b," + BattlegroundPortalGuards.RepairName + "-started:42+43"));
        Assert.That(BattlegroundPortalGuards.AlreadyRan(list), Is.False);
        Assert.That(BattlegroundPortalGuards.StartedKeeps(list), Is.EquivalentTo(new[] { 42, 43 }));
        Assert.That(BattlegroundPortalGuards.WithStarted(list, [42]), Is.EqualTo("a,b," + BattlegroundPortalGuards.RepairName + "-started:42"));
        Assert.That(BattlegroundPortalGuards.WithStarted(list, []), Is.EqualTo("a,b"));
        Assert.That(BattlegroundPortalGuards.StartedKeeps(null), Is.Empty);
        Assert.That(BattlegroundPortalGuards.AlreadyRan(BattlegroundPortalGuards.WithRepair(list)), Is.True);
    }

    [TestCase(false), TestCase(true)]
    public void Guards_PartFilledKeep_NextStartAddsExactlyTheMissingRows_ClearsTheListAndMarksDone(bool theInsertsThrew)
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = BattlegroundPortalGuards.MissingRows(keep, []);
        Func<DbMob, bool> lost = InSet(layout.Take(4));
        if (theInsertsThrew) _store.ThrowsFor = lost; else _store.ReturnsFalseFor = lost;
        BattlegroundPortalGuards.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 4));
        Assert.That(IsMarkedDone(Guards), Is.False);
        Assert.That(StartedIds(), Is.EquivalentTo(new[] { keep.KeepID }), "the keep stays in the started entry");

        _store.ReturnsFalseFor = _ => false;
        _store.ThrowsFor = _ => false;
        int before = _store.AddCalls;
        BattlegroundPortalGuards.Run();

        Assert.That(_store.AddCalls - before, Is.EqualTo(4), "exactly the missing rows");
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count));
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(layout.Count), "no duplicate");
        Assert.That(StartedEntries(), Is.Empty);
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
        Assert.That(Lines(BattlegroundPortalGuards.LogTag).Any(l => l.Contains("top-up") && l.Contains("added=4")), Is.True);
    }

    [Test]
    public void Guards_TopUpFailsAgain_KeepStaysStartedAndNotDone_TheThirdStartFinishes()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = BattlegroundPortalGuards.MissingRows(keep, []);
        _store.ReturnsFalseFor = InSet(layout.Take(4));
        BattlegroundPortalGuards.Run();
        _store.ReturnsFalseFor = InSet(layout.Take(1));
        BattlegroundPortalGuards.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 1));
        Assert.That(StartedIds(), Is.EquivalentTo(new[] { keep.KeepID }));
        Assert.That(IsMarkedDone(Guards), Is.False);
        Assert.That(Number(Lines(BattlegroundPortalGuards.FailedTag).Last(), "missing"), Is.EqualTo(1));

        _store.ReturnsFalseFor = _ => false;
        BattlegroundPortalGuards.Run();

        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count));
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(layout.Count));
        Assert.That(StartedEntries(), Is.Empty);
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
    }

    [Test]
    public void StartUpSequence_GuardsPartFillAKeep_ArchersRun_NextStartCompletesTheGuards_ArchersUntouched()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        List<DbMob> layout = BattlegroundPortalGuards.MissingRows(keep, []);
        int archers = BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout).Count;
        _store.ReturnsFalseFor = InSet(layout.Skip(5));
        BattlegroundPortalGuards.Run();
        BattlegroundPortalArchers.Run();
        _store.ReturnsFalseFor = _ => false;
        BattlegroundPortalGuards.Run();
        BattlegroundPortalArchers.Run();

        Assert.That(_store.Mobs.Count(m => !IsArcherRow(m)), Is.EqualTo(layout.Count));
        Assert.That(_store.Mobs.Count(IsArcherRow), Is.EqualTo(archers));
        Assert.That(_store.Mobs.Select(m => (m.X, m.Y, m.Z, m.ClassType)).Distinct().Count(), Is.EqualTo(layout.Count + archers));
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
        Assert.That(IsMarkedDoneEverywhere(Archers), Is.True);
    }

    [Test]
    public void Thidranki_AKeepNotInTheStartedList_WithGuardsAndOneMissing_IsLeftAlone()
    {
        DbKeep keep = Keep(12);
        _store.Keeps.Add(keep);
        List<DbMob> layout = BattlegroundPortalGuards.MissingRows(keep, []);
        _store.Mobs.AddRange(layout.Skip(1)); // as if a base guard had been removed before the repair ever ran
        BattlegroundPortalGuards.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(layout.Count - 1));
        Assert.That(_store.AddCalls, Is.EqualTo(0));
        Assert.That(StartedEntries(), Is.Empty);
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
    }

    [Test]
    public void TheStartedEntryCannotBeWritten_NoRowIsInserted_TheErrorIsLogged_NotDone()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        _store.SaveFails = true;
        Assert.That(BattlegroundPortalGuards.Run(), Is.True);
        Assert.That(_store.AddCalls, Is.EqualTo(0));
        Assert.That(_store.Mobs, Is.Empty);
        Assert.That(Lines(BattlegroundPortalGuards.FailedTag).Any(l => l.Contains($"id={keep.KeepID}") && l.Contains("started entry")), Is.True);
        Assert.That(IsMarkedDone(Guards), Is.False);
        Assert.That(StartedEntries(), Is.Empty);
    }

    [Test]
    public void AWorldAlreadyMarkedDone_RunsNothing_AndGetsNoStartedList()
    {
        _store.Keeps.Add(Keep(43));
        string done = "other-repair," + BattlegroundPortalGuards.RepairName;
        _store.Property.Value = done;
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = done;
        BattlegroundPortalGuards.Run();
        Assert.That(_store.AddCalls, Is.EqualTo(0));
        Assert.That(_store.SaveCalls, Is.EqualTo(0));
        Assert.That(_store.Property.Value, Is.EqualTo(done));
        Assert.That(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS, Is.EqualTo(done));
    }

    [Test]
    public void KilledBetweenStartedAndTheFirstInsert_TheReRunFillsTheKeepCompletely_AndClearsTheList()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        string started = BattlegroundPortalGuards.WithStarted("", [keep.KeepID]);
        _store.Property.Value = started;
        ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = started;
        int guards = BattlegroundPortalGuards.MissingRows(keep, []).Count;
        BattlegroundPortalGuards.Run();
        Assert.That(_store.Mobs, Has.Count.EqualTo(guards));
        Assert.That(StartedEntries(), Is.Empty);
        Assert.That(IsMarkedDoneEverywhere(Guards), Is.True);
    }

    [Test]
    public void WrittenBeforeTheFirstInsert_AndTheListIsNotEmptyWhileRowsAreMissing()
    {
        DbKeep keep = Keep(43);
        _store.Keeps.Add(keep);
        string seenAtFirstInsert = null;
        _store.ReturnsFalseFor = _ =>
        {
            seenAtFirstInsert ??= _store.Property.Value;
            return false;
        };
        BattlegroundPortalGuards.Run();
        Assert.That(seenAtFirstInsert, Does.Contain(BattlegroundPortalGuards.StartedPrefix + keep.KeepID),
            "the keep id is saved before its first insert");
        Assert.That(IsMarkedDone(Guards), Is.False, "never done while the started list holds a keep");
    }
}
