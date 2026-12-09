using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using DOL.GS.Keeps;
using NUnit.Framework;
using Spawn = DOL.GS.Keeps.BattlegroundPortalGuards.Spawn;

namespace DOL.GS.Tests;

/// <summary>
/// #1150 (owner 2026-12-09, 9A): archers on the walls of each realm's spawn keep in the four bracketed battlegrounds,
/// Thidranki included; the central keeps get none; a one-time repair that only adds rows. The wall coordinates are not in
/// yet (Cathal Valley's don't fit the Thidranki map; the open question is on #1150), so the placement rules are tested
/// with a stand-in layout and the shipped layout is pinned empty. Tests only.
/// </summary>
[TestFixture]
public class UT_BattlegroundPortalArchers1150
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

    private static DbKeep Keep((int Id, ushort Region, eRealm Realm, int X, int Y, int Z, ushort Heading) k, byte baseLevel = 255) =>
        new() { KeepID = k.Id, Name = k.Realm + " Portal Keep", Region = k.Region, Realm = (byte)k.Realm, X = k.X, Y = k.Y,
            Z = k.Z, Heading = k.Heading, BaseLevel = baseLevel };

    /// <summary>
    /// A stand-in layout for the placement rules only: NOT wall positions and never shipped. Each realm gets as many spawns
    /// as its period count, spread on a ring well inside the keep's area.
    /// </summary>
    private static readonly IReadOnlyDictionary<eRealm, Spawn[]> StandIn = BattlegroundPortalArchers.PeriodCounts.ToDictionary(
        pair => pair.Key,
        pair => Enumerable.Range(0, pair.Value)
            .Select(i => new Spawn(BattlegroundPortalArchers.StaticArcher, 100 * (i % 5) - 200, 150 * (i / 5) - 300, 400, (ushort)(i * 200)))
            .ToArray());

    private static IEnumerable<TestCaseData> EverySpawnKeep() =>
        SpawnKeeps.Select(k => new TestCaseData(k.Id).SetName($"Keep{k.Id}_Region{k.Region}_{k.Realm}"));

    // ---- counts ----

    [Test]
    public void PeriodCounts_AreCathalValleys()
    {
        // The base world data, mob rows of region 165 within 4,000 of each portal keep: 16 Bowman Commander, 16 Viking
        // Archer, 17 Master Ranger.
        Assert.That(BattlegroundPortalArchers.PeriodCounts[eRealm.Albion], Is.EqualTo(16));
        Assert.That(BattlegroundPortalArchers.PeriodCounts[eRealm.Midgard], Is.EqualTo(16));
        Assert.That(BattlegroundPortalArchers.PeriodCounts[eRealm.Hibernia], Is.EqualTo(17));
    }

    [TestCaseSource(nameof(EverySpawnKeep))]
    public void EverySpawnKeep_ThidrankiIncluded_GetsItsRealmsCount_AllArchers_InItsKeepArea(int id)
    {
        var data = SpawnKeeps.Single(k => k.Id == id);
        DbKeep keep = Keep(data);
        List<DbMob> rows = BattlegroundPortalArchers.MissingRows(keep, [], StandIn);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(BattlegroundPortalArchers.PeriodCounts[data.Realm]));
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.ClassType == BattlegroundPortalArchers.StaticArcher));
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.Region == keep.Region));
            Assert.That(rows, Has.All.Matches<DbMob>(r => BattlegroundPortalArchers.IsArcherOf(keep, r)),
                "every archer stands in the portal keep's area, so it becomes a portal keep guard (level 255)");
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.Z == keep.Z + 400), "placed relative to the keep");
        });
    }

    [Test]
    public void AllFourBattlegrounds_AreCovered()
    {
        var regions = SpawnKeeps.Where(k => BattlegroundPortalArchers.MissingRows(Keep(k), [], StandIn).Count > 0)
            .Select(k => k.Region).Distinct().OrderBy(region => region);
        Assert.That(regions, Is.EqualTo(new ushort[] { 250, 251, 252, 253 }), "Caledonia, Murdaigean, Thidranki, Abermenai");
    }

    // ---- keep-area placement ----

    [Test]
    public void ASpawnOutsideTheKeepArea_IsLeftOut()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 14));
        var layout = new Dictionary<eRealm, Spawn[]>
        {
            [eRealm.Albion] =
            [
                new(BattlegroundPortalArchers.StaticArcher, 600, -500, 400, 0),
                new(BattlegroundPortalArchers.StaticArcher, 4001, 0, 400, 0), // past the 4,000 area: would not be the keep's guard
                new(BattlegroundPortalArchers.StaticArcher, 3000, 3000, 400, 0),
            ],
        };
        List<DbMob> rows = BattlegroundPortalArchers.MissingRows(keep, [], layout);
        Assert.That(rows.Select(r => (r.X - keep.X, r.Y - keep.Y)), Is.EqualTo(new[] { (600, -500) }));
        Assert.That(BattlegroundPortalArchers.InKeepArea(keep, keep.X + 4000, keep.Y), Is.True, "the edge counts");
        Assert.That(BattlegroundPortalArchers.InKeepArea(keep, keep.X + 4001, keep.Y), Is.False);
    }

    // ---- only adds, and only where there is no archer yet ----

    [Test]
    public void TheMasterWizards_DoNotCount_SoThidrankiGetsItsArchers()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 12));
        DbMob[] wizardsAndGuards =
        [
            new() { ClassType = BattlegroundPortalGuards.StaticCaster, Region = 252, X = 18221, Y = 19611, Z = 4736 },
            new() { ClassType = BattlegroundPortalGuards.Fighter, Region = 252, X = 18983, Y = 20057, Z = 4080 },
            new() { ClassType = BattlegroundPortalGuards.Hastener, Region = 252, X = 19075, Y = 19035, Z = 4320 },
        ];
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, wizardsAndGuards, StandIn),
            Has.Count.EqualTo(BattlegroundPortalArchers.PeriodCounts[eRealm.Hibernia]));
    }

    [TestCase("DOL.GS.Keeps.GuardStaticArcher")]
    [TestCase("DOL.GS.Keeps.GuardArcher")]
    public void AKeepThatHasAnArcher_IsLeftAlone(string classType)
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 12));
        var archer = new DbMob { ClassType = classType, Region = 252, X = 18221, Y = 19611, Z = 4736 };
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, [archer], StandIn), Is.Empty);
    }

    [Test]
    public void ArchersElsewhere_DoNotCount()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 13));
        // Thidranki Faste's own archers (the central keep), an archer of another region and a ranged monster.
        var central = new DbMob { ClassType = "DOL.GS.Keeps.GuardStaticArcher", Region = 252, X = 32218, Y = 37987, Z = 4592 };
        var otherRegion = new DbMob { ClassType = "DOL.GS.Keeps.GuardStaticArcher", Region = 251, X = 54053, Y = 24680, Z = 4320 };
        var notAGuard = new DbMob { ClassType = "DOL.GS.GameNPC", Region = 252, X = 54053, Y = 24680, Z = 4320 };
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, [central, otherRegion, notAGuard], StandIn), Is.Not.Empty);
    }

    // ---- the central keeps get none ----

    [Test]
    public void TheCentralKeeps_GetNone()
    {
        // Thidranki Faste and Caer Caledon as the base world data has them, and Dun Murdaigean unowned.
        var faste = new DbKeep { KeepID = 11, Name = "Thidranki Faste", Region = 252, Realm = 1, X = 33089, Y = 38271, Z = 3720, Heading = 2915, BaseLevel = 26 };
        var caledon = new DbKeep { KeepID = 31, Name = "Caer Caledon", Region = 250, Realm = 1, X = 33089, Y = 38271, Z = 3720, Heading = 2915, BaseLevel = 46 };
        var murdaigean = new DbKeep { KeepID = 32, Name = "Dun Murdaigean", Region = 251, Realm = 0, BaseLevel = 31 };
        foreach (DbKeep central in new[] { faste, caledon, murdaigean })
            Assert.That(BattlegroundPortalArchers.MissingRows(central, [], StandIn), Is.Empty, central.Name);
        // A central keep a realm holds, even standing exactly like that realm's spawn keep: still not a portal keep.
        var captured = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 3517), baseLevel: 31);
        Assert.That(BattlegroundPortalArchers.MissingRows(captured, [], StandIn), Is.Empty, "a central keep a realm holds");
    }

    [Test]
    public void OtherKeeps_GetNone()
    {
        // A portal keep outside the bracketed battlegrounds (Cathal Valley has its own archers), standing like Thidranki's.
        var cathal = Keep((3, 165, eRealm.Hibernia, 18362, 18257, 4320, 3517), baseLevel: 100);
        Assert.That(BattlegroundPortalArchers.MissingRows(cathal, [], StandIn), Is.Empty, "a portal keep outside regions 250-253");
        var turned = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 100));
        Assert.That(BattlegroundPortalArchers.MissingRows(turned, [], StandIn), Is.Empty, "a keep turned from the layout's heading");
        Assert.That(BattlegroundPortalArchers.MissingRows(null, [], StandIn), Is.Empty);
        Assert.That(BattlegroundPortalArchers.MissingRows(Keep(SpawnKeeps[0]), [], null), Is.Empty);
    }

    // ---- the repair runs once ----

    [Test]
    public void Repair_RunsOnce_UnderItsOwnName()
    {
        Assert.That(BattlegroundPortalArchers.RepairName, Is.Not.EqualTo(BattlegroundPortalGuards.RepairName));
        Assert.That(BattlegroundPortalArchers.AlreadyRan(""), Is.False);
        Assert.That(BattlegroundPortalArchers.AlreadyRan(null), Is.False);
        // A world that already ran #866's repair still runs this one.
        string ranGuards = BattlegroundPortalGuards.WithRepair("hib-keep-levels-1.2.3");
        Assert.That(BattlegroundPortalArchers.AlreadyRan(ranGuards), Is.False);
        string done = BattlegroundPortalArchers.WithRepair(ranGuards);
        Assert.That(done, Is.EqualTo(ranGuards + "," + BattlegroundPortalArchers.RepairName));
        Assert.That(BattlegroundPortalArchers.AlreadyRan(done), Is.True);
        Assert.That(BattlegroundPortalArchers.WithRepair(done), Is.EqualTo(done), "never listed twice");
        Assert.That(BattlegroundPortalGuards.AlreadyRan(done), Is.True, "the other repair's record is kept");
    }

    // ---- the shipped layout ----

    [Test]
    public void ALayoutIsReady_OnlyWithArchersForAllThreeRealms()
    {
        Assert.That(BattlegroundPortalArchers.IsReady(StandIn), Is.True);
        Assert.That(BattlegroundPortalArchers.IsReady(null), Is.False);
        var missingOne = StandIn.Where(pair => pair.Key != eRealm.Midgard).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.That(BattlegroundPortalArchers.IsReady(missingOne), Is.False);
        var emptyOne = StandIn.ToDictionary(pair => pair.Key, pair => pair.Key == eRealm.Albion ? System.Array.Empty<Spawn>() : pair.Value);
        Assert.That(BattlegroundPortalArchers.IsReady(emptyOne), Is.False);
    }

    /// <summary>
    /// Until the wall positions are settled on #1150 the shipped layout is empty, so the repair adds nothing (and Run
    /// leaves it unmarked). When the layout lands this test is replaced by the pins below taking effect.
    /// </summary>
    [Test]
    public void TheShippedLayout_HasNoMadeUpCoordinates_Yet()
    {
        Assert.That(BattlegroundPortalArchers.IsReady(BattlegroundPortalArchers.Layout), Is.False);
        foreach (var k in SpawnKeeps)
            Assert.That(BattlegroundPortalArchers.MissingRows(Keep(k), [], BattlegroundPortalArchers.Layout), Is.Empty);
    }

    /// <summary>Pins for whatever layout ships: archers only, never more than the period count, every one in its keep's area.</summary>
    [Test]
    public void TheShippedLayout_KeepsToTheRules()
    {
        foreach (var (realm, spawns) in BattlegroundPortalArchers.Layout)
        {
            Assert.That(BattlegroundPortalArchers.PeriodCounts.ContainsKey(realm), Is.True, realm.ToString());
            Assert.That(spawns.Length, Is.LessThanOrEqualTo(BattlegroundPortalArchers.PeriodCounts[realm]), realm.ToString());
            Assert.That(spawns, Has.All.Matches<Spawn>(spawn => spawn.ClassType == BattlegroundPortalArchers.StaticArcher));
            DbKeep keep = Keep(SpawnKeeps.First(k => k.Realm == realm));
            Assert.That(BattlegroundPortalArchers.MissingRows(keep, [], BattlegroundPortalArchers.Layout), Has.Count.EqualTo(spawns.Length),
                realm + ": every spawn is inside the keep's area");
        }
    }
}
