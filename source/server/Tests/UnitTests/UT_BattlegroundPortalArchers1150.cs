using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using DOL.GS.Keeps;
using NUnit.Framework;
using Spawn = DOL.GS.Keeps.BattlegroundPortalGuards.Spawn;

namespace DOL.GS.Tests;

/// <summary>
/// #1150 (owner 2026-12-09, 9A and the layout answer A): archers on the walls of each realm's spawn keep in the four
/// bracketed battlegrounds, Thidranki included: two beside each Master Wizard on a wall, one on either side along the
/// wall, at the wizard's height (14 Albion, 12 Midgard, 12 Hibernia); the central keeps get none; a one-time repair that
/// only adds rows. The positions are derived from the wizards', so they are pinned here against the wizards' own rows.
/// Tests only.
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

    private static readonly IReadOnlyDictionary<eRealm, Spawn[]> Real = BattlegroundPortalArchers.Layout;

    private static readonly Dictionary<eRealm, int> ExpectedArchers = new()
    {
        [eRealm.Albion] = 14, [eRealm.Midgard] = 12, [eRealm.Hibernia] = 12,
    };

    private static readonly Dictionary<eRealm, int> ExpectedWallWizards = new()
    {
        [eRealm.Albion] = 7, [eRealm.Midgard] = 6, [eRealm.Hibernia] = 6,
    };

    private static Spawn[] WallWizards(eRealm realm) =>
        BattlegroundPortalGuards.Layout[realm].Where(BattlegroundPortalArchers.IsWallWizard).ToArray();

    private static double Distance(Spawn a, Spawn b) => System.Math.Sqrt(System.Math.Pow(a.Dx - b.Dx, 2) + System.Math.Pow(a.Dy - b.Dy, 2));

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
        List<DbMob> rows = BattlegroundPortalArchers.MissingRows(keep, [], Real);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(ExpectedArchers[data.Realm]));
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.ClassType == BattlegroundPortalArchers.StaticArcher));
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.Region == keep.Region));
            Assert.That(rows, Has.All.Matches<DbMob>(r => BattlegroundPortalArchers.IsArcherOf(keep, r)),
                "every archer stands in the portal keep's area, so it becomes a portal keep guard (level 255)");
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.Z != keep.Z), "placed relative to the keep");
        });
    }

    [Test]
    public void AllFourBattlegrounds_AreCovered()
    {
        var regions = SpawnKeeps.Where(k => BattlegroundPortalArchers.MissingRows(Keep(k), [], Real).Count > 0)
            .Select(k => k.Region).Distinct().OrderBy(region => region);
        Assert.That(regions, Is.EqualTo(new ushort[] { 250, 251, 252, 253 }), "Caledonia, Murdaigean, Thidranki, Abermenai");
    }

    // ---- the layout: where the archers stand ----

    [Test]
    public void TheWallWizards_AreSevenSixSix_AndTheGroundCastersAreNotOnAWall()
    {
        Assert.Multiple(() =>
        {
            foreach (eRealm realm in ExpectedWallWizards.Keys)
            {
                Assert.That(WallWizards(realm), Has.Length.EqualTo(ExpectedWallWizards[realm]), realm.ToString());
                Assert.That(WallWizards(realm), Has.All.Matches<Spawn>(w => w.Dz >= 256), "walls are +256 and up");
                var ground = BattlegroundPortalGuards.Layout[realm]
                    .Where(w => w.ClassType == BattlegroundPortalGuards.StaticCaster && !BattlegroundPortalArchers.IsWallWizard(w));
                Assert.That(ground, Has.All.Matches<Spawn>(w => w.Dz <= 100), "ground casters get no archers");
            }
        });
    }

    [Test]
    public void TheLayoutHasTwoArchersPerWallWizard_14_12_12()
    {
        Assert.Multiple(() =>
        {
            foreach (eRealm realm in ExpectedArchers.Keys)
            {
                Assert.That(Real[realm], Has.Length.EqualTo(ExpectedArchers[realm]), realm.ToString());
                Assert.That(Real[realm], Has.Length.EqualTo(2 * WallWizards(realm).Length), realm.ToString());
                Assert.That(Real[realm], Has.Length.LessThanOrEqualTo(BattlegroundPortalArchers.PeriodCounts[realm]), realm.ToString());
                Assert.That(Real[realm], Has.All.Matches<Spawn>(a => a.ClassType == BattlegroundPortalArchers.StaticArcher));
            }
        });
    }

    [Test]
    public void EveryArcher_IsExactlyTheSideStepFromExactlyOneWizard_AtItsHeight_AlongTheWall()
    {
        Assert.That(BattlegroundPortalArchers.SideStep, Is.EqualTo(100));
        Assert.Multiple(() =>
        {
            foreach (eRealm realm in ExpectedArchers.Keys)
            {
                foreach (Spawn archer in Real[realm])
                {
                    // Positions are whole units, so "exactly" is within the rounding of two coordinates.
                    Spawn[] near = WallWizards(realm)
                        .Where(w => System.Math.Abs(Distance(archer, w) - BattlegroundPortalArchers.SideStep) <= 1.5).ToArray();
                    Assert.That(near, Has.Length.EqualTo(1), $"{realm} archer at {archer.Dx},{archer.Dy}: exactly one wizard at the side step");
                    Spawn wizard = near[0];
                    Assert.That(archer.Dz, Is.EqualTo(wizard.Dz), "the wizard's own height, unchanged");
                    Assert.That(archer.Heading, Is.EqualTo(wizard.Heading), "faces as the wizard does");
                    // Along the wall: the step is at a right angle to the wizard's heading (which faces out from the wall).
                    double angle = wizard.Heading * 2 * System.Math.PI / 4096;
                    double facing = (archer.Dx - wizard.Dx) * -System.Math.Sin(angle) + (archer.Dy - wizard.Dy) * System.Math.Cos(angle);
                    Assert.That(System.Math.Abs(facing), Is.LessThanOrEqualTo(1.0), "no step toward or away from where the wizard faces");
                }
            }
        });
    }

    [Test]
    public void EachWallWizard_HasTwoArchers_OnOppositeSides()
    {
        Assert.Multiple(() =>
        {
            foreach (eRealm realm in ExpectedArchers.Keys)
            {
                foreach (Spawn wizard in WallWizards(realm))
                {
                    Spawn[] mine = Real[realm].Where(a => System.Math.Abs(Distance(a, wizard) - BattlegroundPortalArchers.SideStep) <= 1.5).ToArray();
                    Assert.That(mine, Has.Length.EqualTo(2), $"{realm} wizard at {wizard.Dx},{wizard.Dy}");
                    double angle = wizard.Heading * 2 * System.Math.PI / 4096;
                    double side0 = (mine[0].Dx - wizard.Dx) * System.Math.Cos(angle) + (mine[0].Dy - wizard.Dy) * System.Math.Sin(angle);
                    double side1 = (mine[1].Dx - wizard.Dx) * System.Math.Cos(angle) + (mine[1].Dy - wizard.Dy) * System.Math.Sin(angle);
                    Assert.That(side0 * side1, Is.LessThan(0), "one on either side of the wizard");
                    Assert.That(System.Math.Abs(side0 + side1), Is.LessThanOrEqualTo(1.5), "equal steps either way");
                }
            }
        });
    }

    [Test]
    public void NoArcher_StandsWithinTheClearance_OfAnyOtherPlacedGuard_OrArcher()
    {
        Assert.That(BattlegroundPortalArchers.MinClearance, Is.LessThan(BattlegroundPortalArchers.SideStep));
        Assert.Multiple(() =>
        {
            foreach (eRealm realm in ExpectedArchers.Keys)
            {
                Spawn[] archers = Real[realm];
                for (int i = 0; i < archers.Length; i++)
                {
                    foreach (Spawn guard in BattlegroundPortalGuards.Layout[realm])
                        Assert.That(Distance(archers[i], guard), Is.GreaterThanOrEqualTo(BattlegroundPortalArchers.MinClearance),
                            $"{realm} archer {i} and the {guard.ClassType} at {guard.Dx},{guard.Dy}");
                    for (int j = i + 1; j < archers.Length; j++)
                        Assert.That(Distance(archers[i], archers[j]), Is.GreaterThanOrEqualTo(BattlegroundPortalArchers.MinClearance),
                            $"{realm} archers {i} and {j}");
                }
            }
        });
    }

    [Test]
    public void Build_PlacesTwoArchersEitherSide_ForAKnownWizard()
    {
        // A wizard facing west (heading 1024: toward -x) stands on a wall running north-south: its archers are 100 north
        // and south of it. One facing south (heading 0: toward +y) is on a wall running east-west.
        var guards = new Dictionary<eRealm, Spawn[]>
        {
            [eRealm.Albion] =
            [
                new(BattlegroundPortalGuards.StaticCaster, -600, 200, 400, 1024),
                new(BattlegroundPortalGuards.StaticCaster, 300, 900, 300, 0),
                new(BattlegroundPortalGuards.StaticCaster, 50, 50, 10, 1024), // a ground caster: none
                new(BattlegroundPortalGuards.Fighter, 0, 0, 400, 1024),       // not a caster: none
            ],
        };
        Spawn[] archers = BattlegroundPortalArchers.Build(guards)[eRealm.Albion];
        Assert.That(archers.Select(a => (a.Dx, a.Dy, a.Dz, a.Heading)), Is.EquivalentTo(new[]
        {
            (-600, 100, 400, (ushort)1024), (-600, 300, 400, (ushort)1024),
            (200, 900, 300, (ushort)0), (400, 900, 300, (ushort)0),
        }));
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
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, wizardsAndGuards, Real),
            Has.Count.EqualTo(12));
    }

    [TestCase("DOL.GS.Keeps.GuardStaticArcher")]
    [TestCase("DOL.GS.Keeps.GuardArcher")]
    public void AKeepThatHasAnArcher_IsLeftAlone(string classType)
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 12));
        var archer = new DbMob { ClassType = classType, Region = 252, X = 18221, Y = 19611, Z = 4736 };
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, [archer], Real), Is.Empty);
    }

    [Test]
    public void ArchersElsewhere_DoNotCount()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 13));
        // Thidranki Faste's own archers (the central keep), an archer of another region and a ranged monster.
        var central = new DbMob { ClassType = "DOL.GS.Keeps.GuardStaticArcher", Region = 252, X = 32218, Y = 37987, Z = 4592 };
        var otherRegion = new DbMob { ClassType = "DOL.GS.Keeps.GuardStaticArcher", Region = 251, X = 54053, Y = 24680, Z = 4320 };
        var notAGuard = new DbMob { ClassType = "DOL.GS.GameNPC", Region = 252, X = 54053, Y = 24680, Z = 4320 };
        Assert.That(BattlegroundPortalArchers.MissingRows(keep, [central, otherRegion, notAGuard], Real), Is.Not.Empty);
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
            Assert.That(BattlegroundPortalArchers.MissingRows(central, [], Real), Is.Empty, central.Name);
        // A central keep a realm holds, even standing exactly like that realm's spawn keep: still not a portal keep.
        var captured = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 3517), baseLevel: 31);
        Assert.That(BattlegroundPortalArchers.MissingRows(captured, [], Real), Is.Empty, "a central keep a realm holds");
    }

    [Test]
    public void OtherKeeps_GetNone()
    {
        // A portal keep outside the bracketed battlegrounds (Cathal Valley has its own archers), standing like Thidranki's.
        var cathal = Keep((3, 165, eRealm.Hibernia, 18362, 18257, 4320, 3517), baseLevel: 100);
        Assert.That(BattlegroundPortalArchers.MissingRows(cathal, [], Real), Is.Empty, "a portal keep outside regions 250-253");
        var turned = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 100));
        Assert.That(BattlegroundPortalArchers.MissingRows(turned, [], Real), Is.Empty, "a keep turned from the layout's heading");
        Assert.That(BattlegroundPortalArchers.MissingRows(null, [], Real), Is.Empty);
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
        Assert.That(BattlegroundPortalArchers.IsReady(Real), Is.True);
        Assert.That(BattlegroundPortalArchers.IsReady(null), Is.False);
        var missingOne = Real.Where(pair => pair.Key != eRealm.Midgard).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.That(BattlegroundPortalArchers.IsReady(missingOne), Is.False);
        var emptyOne = Real.ToDictionary(pair => pair.Key, pair => pair.Key == eRealm.Albion ? System.Array.Empty<Spawn>() : pair.Value);
        Assert.That(BattlegroundPortalArchers.IsReady(emptyOne), Is.False);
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
