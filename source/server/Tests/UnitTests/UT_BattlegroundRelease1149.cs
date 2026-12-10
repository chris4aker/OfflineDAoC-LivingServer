using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DOL.GS;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using Upgrade = DOL.GS.ServerProperties.LivingServerSettingsUpgrade;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1149 (owner 2026-12-09, decision 8A: option 2 only): bg_release_to_portal_keep is on by default, so a player under
    /// the level cap who dies in a battleground releases at their realm's spawn keep there, with no bind and no bindstone.
    /// An outgrown character still releases to its bind, outside the battleground. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BattlegroundRelease1149
    {
        private const string Key = "bg_release_to_portal_keep";

        // ---- the release rule (pure) ----

        [TestCase(20, 24)]
        [TestCase(24, 24, Description = "at the cap")]
        [TestCase(1, 24)]
        public void UnderOrAtTheCap_InABattleground_ReleasesAtTheSpawnKeep(int level, int cap) =>
            Assert.That(BattlegroundPlayerRelease.ToSpawnKeep(switchOn: true, inBattleground: true, level, cap), Is.True);

        [TestCase(25, 24)]
        [TestCase(50, 24)]
        public void AnOutgrownCharacter_ReleasesToItsBind_OutsideTheBattleground(int level, int cap) =>
            Assert.That(BattlegroundPlayerRelease.ToSpawnKeep(switchOn: true, inBattleground: true, level, cap), Is.False);

        [Test]
        public void OutsideABattleground_TheReleaseIsTheBind() =>
            Assert.That(BattlegroundPlayerRelease.ToSpawnKeep(switchOn: true, inBattleground: false, level: 20, maxLevel: 0), Is.False);

        [Test]
        public void WithTheSwitchOff_TheReleaseIsThePeriodOne_ToTheBind() =>
            Assert.That(BattlegroundPlayerRelease.ToSpawnKeep(switchOn: false, inBattleground: true, level: 20, maxLevel: 24), Is.False);

        // ---- the default, in all three places ----

        private static string RepoFile(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, relative)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, relative + " not found beside the tests");
            return File.ReadAllText(Path.Combine(dir, relative));
        }

        [Test]
        public void TheServerDefaultIsOn()
        {
            ServerPropertyAttribute attribute = typeof(Properties)
                .GetField(nameof(Properties.BG_RELEASE_TO_PORTAL_KEEP), BindingFlags.Public | BindingFlags.Static)!
                .GetCustomAttribute<ServerPropertyAttribute>()!;
            Assert.That(attribute.Key, Is.EqualTo(Key));
            Assert.That(attribute.DefaultValue, Is.EqualTo(true));
        }

        [Test]
        public void TheReleaseWorldShipsItOn()
        {
            string json = RepoFile("source/tools/release-server-settings.json");
            Assert.That(Regex.IsMatch(json, "\"" + Key + "\"\\s*:\\s*\"True\""), Is.True, "release-server-settings.json");
        }

        [Test]
        public void TheLauncherDefaultIsOn_AndItSavesTheKey()
        {
            string launcher = RepoFile("source/tools/DAoCLivingServer.Launcher/SocialExpansionSettings.cs");
            Assert.That(launcher, Does.Contain("public bool BattlegroundReleaseToSpawnKeep { get; init; } = true;"), "Defaults");
            // Recommended is the block from its declaration to the settings list.
            string recommended = launcher[launcher.IndexOf("SocialExpansionSettings Recommended", System.StringComparison.Ordinal)..
                launcher.IndexOf("internal static readonly (string Key, string Category, string Description)[] Settings", System.StringComparison.Ordinal)];
            Assert.That(recommended, Does.Contain("BattlegroundReleaseToSpawnKeep = true"), "Recommended");
            Assert.That(launcher, Does.Contain("(\"" + Key + "\", \"pvp\","), "the launcher's row, in the server's category");
            Assert.That(launcher, Does.Contain("[\"" + Key + "\"] = Bool(BattlegroundReleaseToSpawnKeep)"), "saved");
            Assert.That(launcher, Does.Contain("ReadBool(\"" + Key + "\", d.BattlegroundReleaseToSpawnKeep)"), "read");
        }

        // ---- existing worlds: only an untouched old default moves, once ----

        private static Dictionary<string, (string Value, string DefaultValue)> Row(string value, string defaultValue) =>
            new() { [Key] = (value, defaultValue) };

        [Test]
        public void TheUpgradeLineIsOffToOn_In13()
        {
            Upgrade.Change change = Upgrade.Changes.Single(c => c.Key == Key);
            Assert.That((change.Since, change.OldDefault, change.NewDefault), Is.EqualTo(("1.3", "False", "True")));
            Assert.That(System.Version.Parse(Upgrade.Version), Is.GreaterThanOrEqualTo(System.Version.Parse("1.3")),
                "the recorded build covers the change, so it runs once");
        }

        [TestCase("1.2.3.4", Description = "a 1.2.3 world")]
        [TestCase("1.2", Description = "a 1.2 world")]
        [TestCase("", Description = "a world that never recorded a build")]
        public void AnUntouchedOldDefaultMoves(string recorded)
        {
            Upgrade.Change[] planned = Upgrade.PlanChanges(recorded, Row("False", "False"));
            Assert.That(planned.Select(change => (change.Key, change.NewDefault)), Is.EqualTo(new[] { (Key, "True") }));
        }

        [Test]
        public void ItMovesOnce()
        {
            Assert.That(Upgrade.PlanChanges("1.3", Row("False", "False")), Is.Empty, "a world that already ran 1.3");
            Assert.That(Upgrade.PlanChanges(Upgrade.Version, Row("False", "False")), Is.Empty);
        }

        [Test]
        public void ARowSomeoneSetIsKept()
        {
            Assert.That(Upgrade.PlanChanges("1.2.3.4", Row("False", "")), Is.Empty, "off, written by the launcher: the player's choice");
            Assert.That(Upgrade.PlanChanges("1.2.3.4", Row("False", "True")), Is.Empty, "switched off after the new default");
            Assert.That(Upgrade.PlanChanges("1.2.3.4", Row("True", "False")), Is.Empty, "already switched on by hand");
            Assert.That(Upgrade.PlanChanges("1.2.3.4", Row("True", "True")), Is.Empty, "already the new default");
        }

        [Test]
        public void AWorldWithNoRowTakesTheCodeDefault() =>
            Assert.That(Upgrade.PlanChanges("1.2.3.4", new Dictionary<string, (string Value, string DefaultValue)>()), Is.Empty);
    }
}
