using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using DOL.GS.Keeps;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #866: the realms' spawn (portal) keeps in Abermenai, Murdaigean and Caledonia had no guards, so an enemy could camp a
/// realm's spawn. BattlegroundPortalGuards adds Thidranki's layout to every battleground spawn keep that has none.
/// </summary>
[TestFixture]
public class UT_BattlegroundPortalGuards866
{
    // The shipped battleground portal keeps (OpenDAoC-Database keep.sql): id, region, realm, x, y, z, heading.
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

    private static IEnumerable<TestCaseData> EveryUnguardedSpawnKeep() =>
        SpawnKeeps.Where(k => k.Region != 252).Select(k => new TestCaseData(k.Id).SetName($"Keep{k.Id}_Region{k.Region}_{k.Realm}"));

    [TestCaseSource(nameof(EveryUnguardedSpawnKeep))]
    public void UnguardedSpawnKeep_GetsMasterWizardsAndGroundGuards(int id)
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == id));
        List<DbMob> rows = BattlegroundPortalGuards.MissingRows(keep, []);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Count(r => r.ClassType == BattlegroundPortalGuards.StaticCaster), Is.GreaterThanOrEqualTo(8),
                "Master Wizards on the walls");
            Assert.That(rows.Count(r => r.ClassType == BattlegroundPortalGuards.Fighter), Is.EqualTo(2), "guards on the ground");
            Assert.That(rows.Count(r => r.ClassType == BattlegroundPortalGuards.Hastener), Is.EqualTo(1));
            Assert.That(rows, Has.All.Matches<DbMob>(r => r.Region == keep.Region));
            Assert.That(rows, Has.All.Matches<DbMob>(r => BattlegroundPortalGuards.IsGuardOf(keep, r) ||
                                                        r.ClassType == BattlegroundPortalGuards.Hastener),
                "every guard stands in the portal keep's area, so it becomes a portal keep guard (level 255)");
        });
    }

    /// <summary>Each realm's layout, placed on its Thidranki keep, gives back upstream's Thidranki rows.</summary>
    [Test]
    public void Layout_ReproducesThidranki()
    {
        DbKeep hib = Keep(SpawnKeeps.Single(k => k.Id == 12));
        DbMob first = BattlegroundPortalGuards.MissingRows(hib, []).Single(r => r.ClassType == BattlegroundPortalGuards.Hastener);
        // OpenDAoC-Database mob.sql, region 252, FrontierHastener 802a1b0a: 19075, 19035, 4320, heading 3547
        Assert.That((first.X, first.Y, first.Z, (int)first.Heading), Is.EqualTo((19075, 19035, 4320, 3547)));
    }

    [Test]
    public void KeepThatHasGuards_IsLeftAlone()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 12));
        var existing = new DbMob { ClassType = "DOL.GS.Keeps.GuardStaticCaster", Region = 252, X = 18221, Y = 19611, Z = 4736 };
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [existing]), Is.Empty);
        var plainGuard = new DbMob { ClassType = "DOL.GS.GameGuard", Region = 252, X = 18221, Y = 19611, Z = 4736 };
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [plainGuard]), Is.Empty);
    }

    [Test]
    public void GuardsElsewhere_DoNotCount()
    {
        DbKeep keep = Keep(SpawnKeeps.Single(k => k.Id == 41));
        var farGuard = new DbMob { ClassType = "DOL.GS.Keeps.GuardFighter", Region = 251, X = 30000, Y = 30000, Z = 4000 };
        var otherRegion = new DbMob { ClassType = "DOL.GS.Keeps.GuardFighter", Region = 252, X = 18362, Y = 18257, Z = 4320 };
        var notAGuard = new DbMob { ClassType = "DOL.GS.GameMerchant", Region = 251, X = 18362, Y = 18257, Z = 4320 };
        Assert.That(BattlegroundPortalGuards.MissingRows(keep, [farGuard, otherRegion, notAGuard]), Is.Not.Empty);
    }

    [Test]
    public void NotASpawnKeep_GetsNothing()
    {
        var central = new DbKeep { KeepID = 32, Name = "Dun Murdaigean", Region = 251, Realm = 0, BaseLevel = 31 };
        Assert.That(BattlegroundPortalGuards.MissingRows(central, []), Is.Empty, "the central keep");
        // A portal keep outside the battlegrounds, standing like Thidranki's Hibernian keep, so only the region rule stops it.
        var frontierPortal = Keep((20, 100, eRealm.Hibernia, 18362, 18257, 4320, 3517));
        Assert.That(BattlegroundPortalGuards.MissingRows(frontierPortal, []), Is.Empty, "a frontier portal keep");
        // The central keep once a realm holds it: realm-owned, but not a portal keep (owner, 2026-12-04: central keeps
        // untouched).
        var capturedCentral = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 3517), baseLevel: 31);
        Assert.That(BattlegroundPortalGuards.MissingRows(capturedCentral, []), Is.Empty, "a central keep a realm holds");
        var turned = Keep((41, 251, eRealm.Hibernia, 18362, 18257, 4320, 100));
        Assert.That(BattlegroundPortalGuards.MissingRows(turned, []), Is.Empty, "a keep turned from the layout's heading");
    }

    [Test]
    public void Repair_RunsOnce()
    {
        Assert.That(BattlegroundPortalGuards.AlreadyRan(""), Is.False);
        string done = BattlegroundPortalGuards.WithRepair("hib-keep-levels-1.2.3");
        Assert.That(done, Is.EqualTo("hib-keep-levels-1.2.3," + BattlegroundPortalGuards.RepairName));
        Assert.That(BattlegroundPortalGuards.AlreadyRan(done), Is.True);
        Assert.That(BattlegroundPortalGuards.WithRepair(done), Is.EqualTo(done));
    }
}
