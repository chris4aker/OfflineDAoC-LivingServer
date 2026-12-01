using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using C = DOL.GS.eCharacterClass;

namespace DOL.UnitTests
{
    /// <summary>
    /// #603, owner's answers of 2026-12-01: 94A (Ice Wizards have a keep-defence and siege role; the open field stays mostly
    /// fire), 95A (about 1 Albion eight in 10 is the ice-bomb make-up: 2 Clerics, Sorcerer, Minstrel, Paladin, 3 Ice Wizards)
    /// and 96A (Albion's damage order puts the Wizard 5th, behind the Paladin). Pure. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_IceWizards603
    {
        private const string Ice = RvrKeepFightWizards.IceRole;
        private const string Fire = "assist-dd";
        private static readonly HashSet<C> Curers = [C.Cleric, C.Minstrel, C.Friar];

        private static RvrRosterCandidate Bot(int index, C cls, string role = null) => new(index, cls, 50, Curers.Contains(cls), role);

        private static List<RvrRosterCandidate> Pool(params (C Class, string Role)[] members) =>
            members.Select((m, i) => Bot(i, m.Class, m.Role)).ToList();

        /// <summary>A pool that can fill the ice-bomb eight for any leader that fits it, with extras of every kind.</summary>
        private static List<RvrRosterCandidate> FullAlbionPool() => Pool(
            (C.Mercenary, null), (C.Cleric, "healer"), (C.Wizard, Fire), (C.Cleric, "healer"), (C.Sorcerer, "assist-dd"),
            (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null), (C.Wizard, Ice), (C.Armsman, null),
            (C.Wizard, Ice), (C.Wizard, Ice), (C.Theurgist, null), (C.Wizard, Ice), (C.Cleric, "healer"));

        // ---- 94A -------------------------------------------------------------------------------------------------------

        [TestCase(C.Wizard, "pbae", true, TestName = "The Ice PBAE Wizard is an Ice Wizard")]
        [TestCase(C.Wizard, "assist-dd", false, TestName = "A Fire or Earth Wizard is not")]
        [TestCase(C.Wizard, null, false, TestName = "A Wizard without an era build is not")]
        [TestCase(C.Eldritch, "pbae", false, TestName = "Another realm's PBAoE caster is not")]
        [TestCase(C.Theurgist, "pbae", false, TestName = "Only Wizards")]
        public void WhoIsAnIceWizard(C cls, string role, bool ice) =>
            Assert.That(RvrKeepFightWizards.IsIceWizard(cls, role), Is.EqualTo(ice));

        [Test]
        public void TheIceBuildIsTheShippedIcePbaeBuild()
        {
            var build = DAoCLivingServer.Shared.EraBuildCatalog.Default.GetBuild("wizard-cold-earth");
            Assert.That(build, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(build.Role, Is.EqualTo(RvrKeepFightWizards.IceRole));
                Assert.That(build.Weight, Is.EqualTo(0.15).Within(1e-9), "D8 and 94A: the Ice PBAE weight stays 0.15");
                Assert.That(DAoCLivingServer.Shared.EraBuildCatalog.Default.GetClass("Wizard").Builds
                    .Count(b => b.Role == RvrKeepFightWizards.IceRole), Is.EqualTo(1), "one Wizard build is the ice one");
            });
        }

        [Test]
        public void AForceWithAnIceWizardRanksFirstForKeepFights() => Assert.Multiple(() =>
        {
            Assert.That(RvrKeepFightWizards.KeepFightRank([(C.Armsman, null), (C.Wizard, Ice)]), Is.EqualTo(0));
            Assert.That(RvrKeepFightWizards.KeepFightRank([(C.Armsman, null), (C.Wizard, Fire)]), Is.EqualTo(1));
            Assert.That(RvrKeepFightWizards.KeepFightRank([]), Is.EqualTo(1));
            Assert.That(RvrKeepFightWizards.KeepFightRank(null), Is.EqualTo(1));
        });

        private sealed record F(string Name, int Claim, bool InRegion, bool IceWizard, float Distance);

        private static string[] RecruitOrder(params F[] forces) => forces
            .OrderBy(f => RvrKeepFightWizards.RecruitKey(f.Claim, f.InRegion, f.IceWizard ? 0 : 1, f.InRegion ? f.Distance : float.MaxValue))
            .Select(f => f.Name).ToArray();

        [Test]
        public void DefenceAndSiegeRecruitingPrefersIceWizards()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RecruitOrder(new("near-fire", 1, true, false, 100), new("far-ice", 1, true, true, 50_000_000)),
                    Is.EqualTo(new[] { "far-ice", "near-fire" }), "an Ice Wizard's force in the region before a nearer one without");
                Assert.That(RecruitOrder(new("away-ice", 1, false, true, 0), new("region-fire", 1, true, false, 50_000_000)),
                    Is.EqualTo(new[] { "region-fire", "away-ice" }), "a force outside the keep's region still comes after");
                Assert.That(RecruitOrder(new("ice", 1, true, true, 100), new("claim", 0, true, false, 900)),
                    Is.EqualTo(new[] { "claim", "ice" }), "the claiming guild's warbands still answer first");
                Assert.That(RecruitOrder(new("b", 1, true, false, 900), new("a", 1, true, false, 100), new("c", 1, false, false, 0)),
                    Is.EqualTo(new[] { "a", "b", "c" }), "without an Ice Wizard: by distance, as before");
                Assert.That(RecruitOrder(new("ice-far", 1, true, true, 900), new("ice-near", 1, true, true, 100)),
                    Is.EqualTo(new[] { "ice-near", "ice-far" }), "among Ice Wizard forces: by distance");
            });
        }

        [Test]
        public void ThePulseRecruitsWithTheKeepFightKey()
        {
            // PulseDefense needs live gamebots; its recruiting order is pinned in the source text.
            string root = TestContext.CurrentContext.TestDirectory;
            const string relative = "source/server/GameServer/bots/autonomous/AutonomousRvrEventLayer.Defense.cs";
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            string source = Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
            Assert.That(source, Does.Contain(
                "forces.OrderBy(f => RvrKeepFightWizards.RecruitKey( AutonomousBotGuildKeeps.ClaimDefenseRank(claimGuildId, f.Members), " +
                "f.Members.Any(b => b.CurrentRegionID == active.Target.RegionId), " +
                "RvrKeepFightWizards.KeepFightRank(f.Members.Select(b => ((eCharacterClass)(b.CharacterClass?.ID ?? 0), b.BotSpec?.EraRole))),"));
        }

        [Test]
        public void TheOpenFieldEightTakesAFireWizardFirst()
        {
            // The skeleton fills six slots; one damage slot is left, and the Ice Wizard comes first in the pool.
            var pool = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Paladin, null),
                (C.Minstrel, null), (C.Theurgist, null), (C.Wizard, Ice), (C.Wizard, Fire));
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Mercenary), pool, 7, 2);
            Assert.Multiple(() =>
            {
                Assert.That(roster.Template, Is.EqualTo("eight-albion"));
                Assert.That(roster.Picked, Does.Contain(7), "the Fire Wizard");
                Assert.That(roster.Picked, Does.Not.Contain(6), "not the Ice Wizard");
            });
        }

        // ---- 95A -------------------------------------------------------------------------------------------------------

        [Test]
        public void TheIceBombEightIsTheOwnersMakeUp()
        {
            var pool = FullAlbionPool();
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), pool, 7, 2, iceBombRoll: 0.05);
            C[] classes = new[] { C.Cleric }.Concat(roster.Picked.Select(i => pool[i].Class)).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(roster.Template, Is.EqualTo(RvrRosterTemplates.IceBombTemplate));
                Assert.That(roster.Picked, Has.Length.EqualTo(7));
                Assert.That(classes.Count(c => c == C.Cleric), Is.EqualTo(2), "2 Clerics");
                Assert.That(classes.Count(c => c == C.Sorcerer), Is.EqualTo(1), "a Sorcerer");
                Assert.That(classes.Count(c => c == C.Minstrel), Is.EqualTo(1), "a Minstrel");
                Assert.That(classes.Count(c => c == C.Paladin), Is.EqualTo(1), "a Paladin");
                Assert.That(classes.Count(c => c == C.Wizard), Is.EqualTo(3), "3 Wizards");
                Assert.That(roster.Picked.Where(i => pool[i].Class == C.Wizard).All(i => pool[i].EraRole == Ice), Is.True, "all on the Ice build");
                Assert.That(roster.Picked, Does.Contain(5), "the Sorcerer on the AE mez (crowd-control) build first");
                Assert.That(roster.CrowdControlLabel, Is.EqualTo("Sorcerer(cc-mezzer)"));
                Assert.That(roster.Filled.Count(f => f.Role == RvrRosterRole.Bomber), Is.EqualTo(RvrRosterTemplates.IceBombBombers));
                Assert.That(RvrRosterTemplates.IceBombBombers, Is.GreaterThanOrEqualTo(RvrBombPlan.MinimumBombers),
                    "two or more bombers bomb the mezzed pile at once (53A)");
                Assert.That(roster.Missing, Is.Empty);
                Assert.That(classes, Has.None.EqualTo(C.Sluaghbinder), "bots never play class 63");
            });
        }

        [Test]
        public void AnIceWizardLeaderTakesABomberSlot()
        {
            var pool = FullAlbionPool();
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Wizard, Ice), pool, 7, 2, iceBombRoll: 0);
            Assert.That(roster.Template, Is.EqualTo(RvrRosterTemplates.IceBombTemplate));
            Assert.That(roster.Picked.Count(i => pool[i].Class == C.Wizard), Is.EqualTo(2), "two more Ice Wizards from the pool");
        }

        [Test]
        public void TheIceBombFallsBackToTheStandardEightWhenItCannotBeFilled()
        {
            var twoIce = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null),
                (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Fire), (C.Mercenary, null), (C.Theurgist, null));
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Cleric, "healer"), twoIce, 7), Is.Null,
                    "a Fire Wizard never fills a bomber slot");
                Assert.That(RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), twoIce, 7, 2, iceBombRoll: 0).Template,
                    Is.EqualTo("eight-albion"));
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Mercenary), FullAlbionPool(), 7), Is.Null,
                    "a leader who fits no slot");
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Wizard, Fire), FullAlbionPool(), 7), Is.Null,
                    "a Fire Wizard leader fits no slot");
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Cleric, "healer"), FullAlbionPool(), 6), Is.Null,
                    "fewer than seven to take");
            });
        }

        [Test]
        public void AboutOneAlbionEightInTenIsIceBomb()
        {
            var random = new Random(603);
            var pool = FullAlbionPool();
            const int eights = 20_000;
            int albion = 0, others = 0;
            for (int i = 0; i < eights; i++)
            {
                double roll = random.NextDouble();
                if (RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), pool, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate)
                    albion++;
                if (RvrRosterTemplates.Build(eRealm.Midgard, Bot(-1, C.Healer), pool, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate ||
                    RvrRosterTemplates.Build(eRealm.Hibernia, Bot(-1, C.Druid), pool, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate)
                    others++;
            }
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.IceBombShare, Is.EqualTo(0.10), "95A: 1 in 10");
                Assert.That(albion / (double)eights, Is.InRange(0.09, 0.11), "about 1 Albion eight in 10");
                Assert.That(others, Is.Zero, "Albion only");
                Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, 0.0999), Is.True);
                Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, 0.10), Is.False);
            });
        }

        [Test]
        public void TheDefaultRollKeepsTheStandardEight()
        {
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), FullAlbionPool(), 7, 2);
            Assert.That(roster.Template, Is.EqualTo("eight-albion"));
        }

        // ---- 96A -------------------------------------------------------------------------------------------------------

        [Test]
        public void AlbionsDamageOrderPutsTheWizardBehindThePaladin()
        {
            Assert.That(RvrRosterTemplates.DamageOrderOf(eRealm.Albion).Take(6), Is.EqualTo(new[]
                { C.Mercenary, C.Armsman, C.Reaver, C.Paladin, C.Wizard, C.Cabalist }));
            Assert.That(RvrRosterTemplates.DamageOrderOf(eRealm.Albion), Has.None.EqualTo(C.Sluaghbinder));
        }
    }
}
