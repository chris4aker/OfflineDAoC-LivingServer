using System;
using System.IO;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #600 step 3 (owner 106A): the keep-attack profile. A committed siege fighter at the keep it attacks runs the group
    /// plan; a group at a keep fight fights on there (owner 101B), so the sight size-up never sends it back from the keep.
    /// Tests only.
    /// </summary>
    [TestFixture]
    public class UT_RvrKeepAttackProfile600
    {
        [TestCase(RvrTacticsProfile.Field, true)]
        [TestCase(RvrTacticsProfile.Battleground, true)]
        [TestCase(RvrTacticsProfile.KeepAttack, false)]
        [TestCase(RvrTacticsProfile.KeepDefense, false)]
        [TestCase(RvrTacticsProfile.PlayerGroup, true)]
        [TestCase(RvrTacticsProfile.Off, true)]
        public void AGroupAtAKeepFightNeverSizesUpAndFallsBack(RvrTacticsProfile profile, bool sizesUp) =>
            Assert.That(RvrKeepFight.SizesUpOnSight(profile), Is.EqualTo(sizesUp));

        [Test]
        public void ASiegeFighterAtItsKeepIsInTheKeepAttackProfileAndADefaultInstallActsOnIt()
        {
            var fighter = RvrScopeFacts.FreeGamebot with { Duty = eDutyLeaseKind.RvrEvent, AtObjective = true };
            Assert.Multiple(() =>
            {
                Assert.That(RvrTacticsScope.ProfileOf(fighter), Is.EqualTo(RvrTacticsProfile.KeepAttack));
                Assert.That(RvrTacticsSwitches.AllOn.ProfileOn(RvrTacticsProfile.KeepAttack), Is.True, "106A: on by default");
                Assert.That(RvrTacticsScope.AllowsField(fighter), Is.False, "never the open field's travel, roam or ice-bomb draw");
                Assert.That(RvrTacticsScope.ProfileOf(fighter with { SiegeOperator = true }), Is.EqualTo(RvrTacticsProfile.Off),
                    "an engine operator keeps its job");
                Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.KeepAttack, false), Is.True, "no stance retreat (101B)");
            });
        }

        private static string Source(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", relative)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, relative + " found");
            return File.ReadAllText(Path.Combine(dir!, "GameServer", relative));
        }

        [Test]
        public void TheSettingShipsOnAndIsReadAndTheSizeUpAsksTheProfile()
        {
            string scope = Source(Path.Combine("bots", "autonomous", "RvrTacticsScope.cs"));
            string sizeUp = Source(Path.Combine("bots", "autonomous", "AutonomousWorldBotController.SightSizeUp.cs"));
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "source", "tools", "release-server-settings.json")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "release-server-settings.json found");
            string release = File.ReadAllText(Path.Combine(dir!, "source", "tools", "release-server-settings.json"));
            Assert.Multiple(() =>
            {
                Assert.That(scope, Does.Contain("KeepAttackProfile = Properties.RVR_BOT_KEEP_ATTACK_TACTICS,"), "Current reads the setting");
                Assert.That(sizeUp, Does.Contain("RvrKeepFight.SizesUpOnSight(brain.RvrTacticsProfileNow())"),
                    "the size-up covers a party only outside a keep fight");
                Assert.That(release, Does.Contain("\"rvr_bot_keep_attack_tactics\": \"True\""), "the release world ships it on");
                var attribute = (DOL.GS.ServerProperties.ServerPropertyAttribute)Attribute.GetCustomAttribute(
                    typeof(DOL.GS.ServerProperties.Properties).GetField("RVR_BOT_KEEP_ATTACK_TACTICS")!,
                    typeof(DOL.GS.ServerProperties.ServerPropertyAttribute));
                Assert.That(attribute?.DefaultValue, Is.EqualTo(true), "on by default in the server code");
            });
        }
    }
}
