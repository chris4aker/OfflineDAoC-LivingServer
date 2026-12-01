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
    /// and 96A (Albion's damage order puts the Wizard 5th, behind the Paladin); 97B (the ice-bomb eight may form with 2 Ice
    /// Wizards and 1 Fire Wizard when a third Ice Wizard isn't free). Pure. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_IceWizards603
    {
        private const string Ice = RvrKeepFightWizards.IceRole;
        private const string Fire = "assist-dd";
        private static readonly HashSet<C> Curers = [C.Cleric, C.Minstrel, C.Friar];

        private const string Earth = "wizard-earth-cold";

        /// <summary>A bot; a Wizard on the Fire role gets the Fire build's id unless <paramref name="buildId"/> says otherwise.</summary>
        private static RvrRosterCandidate Bot(int index, C cls, string role = null, string buildId = null) =>
            new(index, cls, 50, Curers.Contains(cls), role,
                buildId ?? (cls == C.Wizard && role == Fire ? RvrKeepFightWizards.FireBuildId : null));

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

        [TestCase(C.Wizard, Fire, null, true, TestName = "The Fire build is a Fire Wizard")]
        [TestCase(C.Wizard, Fire, Earth, false, TestName = "The Earth build is not a Fire Wizard")]
        [TestCase(C.Wizard, Ice, "wizard-cold-earth", false, TestName = "The Ice build is not a Fire Wizard")]
        [TestCase(C.Wizard, null, "", false, TestName = "A Wizard without an era build is not a Fire Wizard")]
        [TestCase(C.Theurgist, Fire, null, false, TestName = "Only Wizards are Fire Wizards")]
        public void WhoIsAFireWizard(C cls, string role, string buildId, bool fire)
        {
            RvrRosterCandidate bot = Bot(0, cls, role, buildId);
            Assert.That(RvrKeepFightWizards.IsFireWizard(bot.Class, bot.EraBuildId), Is.EqualTo(fire));
        }

        [Test]
        public void TheFireBuildIdIsTheShippedFireBuild()
        {
            var build = DAoCLivingServer.Shared.EraBuildCatalog.Default.GetBuild(RvrKeepFightWizards.FireBuildId);
            Assert.That(build, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(build.ClassName, Is.EqualTo("Wizard"));
                Assert.That(build.Label, Is.EqualTo("Fire"));
                Assert.That(build.Role, Is.Not.EqualTo(RvrKeepFightWizards.IceRole));
            });
        }

        [Test]
        public void AThreeIcePoolFormsTheEightWithThreeIce()
        {
            // 97B: the Fire Wizard is taken only when no third Ice Wizard is free; here one is, and the Fire Wizard comes first.
            var pool = Pool((C.Wizard, Fire), (C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null),
                (C.Paladin, null), (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Ice));
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), pool, 7, 2, iceBombRoll: 0);
            Assert.Multiple(() =>
            {
                Assert.That(roster.Template, Is.EqualTo(RvrRosterTemplates.IceBombTemplate));
                Assert.That(roster.Picked.Count(i => pool[i].Class == C.Wizard && pool[i].EraRole == Ice), Is.EqualTo(3), "3 Ice Wizards");
                Assert.That(roster.Picked, Does.Not.Contain(0), "not the Fire Wizard");
                Assert.That(roster.Filled.Count(f => f.Role == RvrRosterRole.Bomber), Is.EqualTo(3));
            });
        }

        [Test]
        public void ATwoIcePlusFirePoolFormsTheEightWithTwoIceAndOneFire()
        {
            var pool = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null),
                (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Fire), (C.Mercenary, null), (C.Theurgist, null));
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), pool, 7, 2, iceBombRoll: 0);
            C[] classes = new[] { C.Cleric }.Concat(roster.Picked.Select(i => pool[i].Class)).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(roster.Template, Is.EqualTo(RvrRosterTemplates.IceBombTemplate));
                Assert.That(roster.Picked, Has.Length.EqualTo(7));
                Assert.That(roster.Picked.Count(i => pool[i].EraRole == Ice), Is.EqualTo(RvrRosterTemplates.IceBombMinimumIce), "2 Ice Wizards");
                Assert.That(roster.Picked, Does.Contain(7), "and the Fire Wizard");
                Assert.That(roster.Filled.Count(f => f.Role == RvrRosterRole.Bomber), Is.EqualTo(RvrRosterTemplates.IceBombBombers),
                    "3 bombers: two or more bomb the mezzed pile at once (53A)");
                Assert.That(classes.Count(c => c == C.Cleric), Is.EqualTo(2));
                Assert.That(classes.Count(c => c == C.Sorcerer), Is.EqualTo(1));
                Assert.That(classes.Count(c => c == C.Minstrel), Is.EqualTo(1));
                Assert.That(classes.Count(c => c == C.Paladin), Is.EqualTo(1));
                Assert.That(classes, Has.None.EqualTo(C.Sluaghbinder), "bots never play class 63");
                Assert.That(roster.Missing, Is.Empty);
            });
        }

        [Test]
        public void AnIceWizardLeaderFormsTheEightWithOneMoreIceAndAFire()
        {
            var pool = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null),
                (C.Wizard, Ice), (C.Wizard, Fire));
            RvrRoster roster = RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Wizard, Ice), pool, 7, 2, iceBombRoll: 0);
            Assert.Multiple(() =>
            {
                Assert.That(roster.Template, Is.EqualTo(RvrRosterTemplates.IceBombTemplate));
                Assert.That(roster.Picked, Does.Contain(5).And.Contain(6), "the pool's Ice Wizard and the Fire Wizard");
            });
        }

        [Test]
        public void TheIceBombFallsBackToTheStandardEightWhenItCannotBeFilled()
        {
            var oneIce = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null),
                (C.Wizard, Ice), (C.Wizard, Fire), (C.Wizard, Fire), (C.Mercenary, null), (C.Theurgist, null));
            var twoIceEarth = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null),
                (C.Paladin, null), (C.Wizard, Ice), (C.Wizard, Ice), (C.Mercenary, null));
            twoIceEarth.Add(Bot(twoIceEarth.Count, C.Wizard, Fire, Earth));
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Cleric, "healer"), oneIce, 7), Is.Null,
                    "1 Ice Wizard: Fire Wizards fill only the third bomber slot");
                Assert.That(RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), oneIce, 7, 2, iceBombRoll: 0).Template,
                    Is.EqualTo("eight-albion"), "the standard eight");
                Assert.That(RvrRosterTemplates.BuildIceBomb(Bot(-1, C.Cleric, "healer"), twoIceEarth, 7), Is.Null,
                    "an Earth Wizard is not the Fire Wizard");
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
            // Pools that can fill it: one with 3 Ice Wizards, one with 2 and a Fire Wizard (97B). The roll decides alone.
            var random = new Random(603);
            var pool = FullAlbionPool();
            var twoPlusOne = Pool((C.Cleric, "healer"), (C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null),
                (C.Paladin, null), (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Fire));
            const int eights = 20_000;
            int albion = 0, albionTwoPlusOne = 0, others = 0;
            for (int i = 0; i < eights; i++)
            {
                double roll = random.NextDouble();
                if (RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), pool, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate)
                    albion++;
                if (RvrRosterTemplates.Build(eRealm.Albion, Bot(-1, C.Cleric, "healer"), twoPlusOne, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate)
                    albionTwoPlusOne++;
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
                Assert.That(albionTwoPlusOne, Is.EqualTo(albion), "97B: the same roll with 2 Ice Wizards and a Fire Wizard");
                Assert.That(others, Is.Zero, "Albion only");
                Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, 0.0999), Is.True);
                Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, 0.10), Is.False);
            });
        }

        /// <summary>
        /// The realised rate (97Q/97B): leaders and pools of Albion gamebots drawn from the shipped class shares, era build
        /// weights and off-meta share, at the 10% roll. Strict 3-Ice (95A as built in #916) is the same pool without its
        /// Fire Wizards: a Fire Wizard fills only the third bomber slot, so that pool's roster is the strict rule's. The rates
        /// are written to the test output.
        /// </summary>
        [TestCase(30)]
        [TestCase(50)]
        [TestCase(80)]
        public void TheRealisedRateWithShippedSharesRisesWithTheFireWizard(int poolSize)
        {
            var catalog = DAoCLivingServer.Shared.EraBuildCatalog.Default;
            var random = new Random(603 + poolSize);
            RvrRosterCandidate Draw(int index)
            {
                var share = catalog.DrawClass("Albion", random);
                Assert.That(share, Is.Not.Null);
                ulong seed = (ulong)random.NextInt64();
                var build = catalog.IsOffMeta(seed) ? null : catalog.DrawBuild(share.ClassName, seed);
                var cls = (C)share.ClassId;
                return new(index, cls, 50, Curers.Contains(cls), build?.Role, build?.Id);
            }
            const int eights = 20_000;
            int strict = 0, withFire = 0, rolled = 0;
            for (int i = 0; i < eights; i++)
            {
                RvrRosterCandidate leader = Draw(-1);
                var pool = Enumerable.Range(0, poolSize).Select(Draw).ToList();
                double roll = random.NextDouble();
                if (!RvrRosterTemplates.RollsIceBomb(eRealm.Albion, roll))
                    continue;
                rolled++;
                bool formed = RvrRosterTemplates.Build(eRealm.Albion, leader, pool, 7, 2, iceBombRoll: roll).Template ==
                    RvrRosterTemplates.IceBombTemplate;
                var noFire = pool.Where(c => !RvrKeepFightWizards.IsFireWizard(c.Class, c.EraBuildId)).ToList();
                bool formedStrict = RvrRosterTemplates.BuildIceBomb(leader, noFire, 7) != null;
                Assert.That(formed || !formedStrict, "every eight the strict rule forms still forms");
                if (formed)
                    withFire++;
                if (formedStrict)
                    strict++;
            }
            TestContext.Progress.WriteLine($"UT_IceWizards603 realised ice-bomb rate, pool {poolSize}: rolled {rolled}/{eights}, " +
                $"strict 3-Ice {strict} ({100.0 * strict / eights:F2}%), 97B 2 Ice + 1 Fire {withFire} ({100.0 * withFire / eights:F2}%)");
            Assert.Multiple(() =>
            {
                Assert.That(withFire, Is.GreaterThanOrEqualTo(strict));
                Assert.That(withFire / (double)eights, Is.LessThan(RvrRosterTemplates.IceBombShare), "never above the roll");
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
