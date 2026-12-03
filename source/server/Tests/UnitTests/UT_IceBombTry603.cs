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
    /// #603, rc.5 diagnostic (0 ice-bomb eights in 70 Albion eights): the <c>RVR_ICE_BOMB_TRY</c> row's pure parts, what a pool
    /// holds for the ice-bomb eight (<see cref="RvrRosterTemplates.IceBombSupplyOf"/>) and the first slot it can't fill
    /// (<see cref="RvrRosterTemplates.IceBombMissing"/>), and the row's wiring. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_IceBombTry603
    {
        private const string Ice = RvrKeepFightWizards.IceRole;
        private const string Fire = "assist-dd";

        private static RvrRosterCandidate Bot(int index, C cls, string role = null, string buildId = null) =>
            new(index, cls, 50, cls is C.Cleric or C.Minstrel, role,
                buildId ?? (cls == C.Wizard && role == Fire ? RvrKeepFightWizards.FireBuildId : null));

        private static List<RvrRosterCandidate> Pool(params (C Class, string Role)[] members) =>
            members.Select((m, i) => Bot(i, m.Class, m.Role)).ToList();

        /// <summary>Everything the eight needs besides a Cleric leader: a Cleric, Sorcerer, Minstrel, Paladin, 3 Ice Wizards.</summary>
        private static List<RvrRosterCandidate> Whole() => Pool((C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null),
            (C.Paladin, null), (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Ice));

        private static readonly RvrRosterCandidate ClericLeader = Bot(-1, C.Cleric, "healer");

        [Test]
        public void TheSupplyCountsEachKindOnce()
        {
            var pool = Pool((C.Wizard, Ice), (C.Wizard, Fire), (C.Wizard, null), (C.Cleric, "healer"), (C.Cleric, "healer"),
                (C.Sorcerer, "assist-dd"), (C.Minstrel, null), (C.Paladin, null), (C.Armsman, null), (C.Theurgist, null));
            pool.Add(Bot(pool.Count, C.Wizard, "assist-dd", "wizard-earth-cold"));
            RvrRosterTemplates.IceBombSupply supply = RvrRosterTemplates.IceBombSupplyOf(pool);
            Assert.That(supply, Is.EqualTo(new RvrRosterTemplates.IceBombSupply(Ice: 1, Fire: 1, WizardsNoBuild: 1, Clerics: 2,
                Sorcerers: 1, Minstrels: 1, Paladins: 1)), "an Earth Wizard is none of the three Wizard counts");
            Assert.That(RvrRosterTemplates.IceBombSupplyOf(null), Is.EqualTo(default(RvrRosterTemplates.IceBombSupply)));
        }

        [Test]
        public void AWholePoolIsMissingNothingAndTheBuildAgrees() => Assert.Multiple(() =>
        {
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, Whole(), [], 7), Is.EqualTo("none"));
            Assert.That(RvrRosterTemplates.BuildIceBombFromRealm(ClericLeader, Whole(), [], 7), Is.Not.Null);
        });

        [Test]
        public void TheReasonsBeforeAnySlot() => Assert.Multiple(() =>
        {
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, Whole(), [], 6), Is.EqualTo("size"), "an eight short of 8 places");
            Assert.That(RvrRosterTemplates.IceBombMissing(Bot(-1, C.Armsman), Whole(), [], 7), Is.EqualTo("leader"));
            Assert.That(RvrRosterTemplates.IceBombMissing(Bot(-1, C.Wizard, Fire), Whole(), [], 7), Is.EqualTo("leader"),
                "a Fire Wizard leader fits no slot");
        });

        private static IEnumerable<TestCaseData> OneSlotShort()
        {
            yield return new TestCaseData(C.Cleric, "MainHealer:Cleric").SetName("NoSecondCleric");
            yield return new TestCaseData(C.Sorcerer, "CrowdControl:Sorcerer").SetName("NoSorcerer");
            yield return new TestCaseData(C.Minstrel, "Speed:Minstrel").SetName("NoMinstrel");
            yield return new TestCaseData(C.Paladin, "ShieldTank:Paladin").SetName("NoPaladin");
        }

        [TestCaseSource(nameof(OneSlotShort))]
        public void TheFirstEmptySupportSlotIsNamed(C removed, string missing)
        {
            var pool = Whole();
            pool.RemoveAt(pool.FindIndex(c => c.Class == removed));
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, pool, [], 7), Is.EqualTo(missing));
                Assert.That(RvrRosterTemplates.BuildIceBombFromRealm(ClericLeader, pool, [], 7), Is.Null, "the build agrees");
            });
        }

        [Test]
        public void TheIceWizardSlots() => Assert.Multiple(() =>
        {
            var two = Whole();
            two.RemoveAt(two.FindLastIndex(c => c.Class == C.Wizard));
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, two, [], 7), Is.EqualTo("Bomber:IceOrFireWizard"));
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, two, [Bot(0, C.Wizard, Fire)], 7), Is.EqualTo("none"),
                "97B: a Fire Wizard takes the third bomber slot");
            var one = two.Where(c => c.Class != C.Wizard).Append(Bot(9, C.Wizard, Ice)).ToList();
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, one, [Bot(0, C.Wizard, Fire)], 7), Is.EqualTo("Bomber:IceWizard"),
                "one Ice Wizard and a Fire Wizard are short of the second Ice Wizard");
            var noBuild = Whole().Where(c => c.Class != C.Wizard).Concat(Pool((C.Wizard, null), (C.Wizard, null), (C.Wizard, null))).ToList();
            Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, noBuild, [], 7), Is.EqualTo("Bomber:IceWizard"),
                "Wizards without an era build never fill a bomber slot");
            Assert.That(RvrRosterTemplates.BuildIceBombFromRealm(ClericLeader, noBuild, [], 7), Is.Null, "the build agrees");
        });

        [Test]
        public void TheRealmWideDrawCountsAfterThePool()
        {
            var pool = Pool((C.Cleric, "healer"), (C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null));
            var realm = Pool((C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Ice));
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, pool, [], 7), Is.EqualTo("Bomber:IceWizard"));
                Assert.That(RvrRosterTemplates.IceBombMissing(ClericLeader, pool, realm, 7), Is.EqualTo("none"));
                Assert.That(RvrRosterTemplates.BuildIceBombFromRealm(ClericLeader, pool, realm, 7), Is.Not.Null);
            });
        }

        [Test]
        public void TheRowIsWrittenForEveryTryAndBudgeted()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            const string relative = "source/server/GameServer/bots/autonomous/AutonomousBotGroupCoordinator.RvrTactics.cs";
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            string tactics = Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
            int log = tactics.IndexOf("if (triesIceBomb) LogIceBombTry(", StringComparison.Ordinal);
            int pending = tactics.IndexOf("RvrPendingIceBomb[leader] = new PendingIceBomb(", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(log, Is.GreaterThan(0).And.LessThan(pending), "logged for a try, whether or not the leader fits");
                Assert.That(tactics, Does.Contain("RvrLogBudget.Take(\"RVR_ICE_BOMB_TRY\", now, 30)"));
                Assert.That(tactics, Does.Contain("RVR_ICE_BOMB_TRY realm="));
                foreach (string field in new[] { "scope=", "hit=", "owed=", "leaderFits=", "realmCandidates=", "ice=", "fire=",
                             "wizardsNoBuild=", "built=", "missing=" })
                    Assert.That(tactics, Does.Contain(field), field);
            });
        }
    }
}
