using System;
using System.IO;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #600 step 4 (owner 106A; the lone bot at a keep, owner 2026-12-02 on #1000): the keep-defence profile. A committed
    /// defender at its own keep runs the group plan from its post (no positioning moves), a group there fights on (101B),
    /// and a lone defender that is losing fights on while a lone attacker still takes the solo bail. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_RvrKeepDefenseProfile600
    {
        private static RvrDisengageDecision Lone(RvrTacticsProfile profile, bool edgeGone = false) =>
            RvrDisengage.Decide(new RvrDisengageFacts
            {
                Profile = profile, HealthPercent = 10, TargetHealthPercent = 100, Attackers = 3, EdgeGone = edgeGone,
            });

        [Test]
        public void ALoneDefenderFightsOnAndALoneAttackerBails() => Assert.Multiple(() =>
        {
            Assert.That(Lone(RvrTacticsProfile.KeepDefense),
                Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.KeepHold, false, "defends its keep")));
            Assert.That(Lone(RvrTacticsProfile.KeepAttack),
                Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.SoloBail, true, "losing")), "a lone attacker bails, as today");
            Assert.That(Lone(RvrTacticsProfile.Field).Run, Is.True, "the open field: as today");
            Assert.That(Lone(RvrTacticsProfile.Battleground).Run, Is.True, "a lone stormer: as today");
            Assert.That(Lone(RvrTacticsProfile.KeepDefense, edgeGone: true),
                Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.SoloBail, true, "edge")),
                "a stealther's lost opener still breaks off and re-hides: not losing badly");
            Assert.That(RvrDisengage.DefendsItsKeep(RvrTacticsProfile.KeepDefense), Is.True);
            Assert.That(RvrDisengage.DefendsItsKeep(RvrTacticsProfile.KeepAttack), Is.False);
        });

        [Test]
        public void AGroupOfDefendersStillHoldsAndTheRelicStillRuns() => Assert.Multiple(() =>
        {
            Assert.That(RvrDisengage.Decide(new RvrDisengageFacts
                {
                    Grouped = true, StanceRetreatCalled = true, Profile = RvrTacticsProfile.KeepDefense,
                }).Profile, Is.EqualTo(RvrDisengageProfile.SiegeHold), "101B");
            Assert.That(RvrDisengage.Decide(new RvrDisengageFacts { RelicCarrier = true, Profile = RvrTacticsProfile.KeepDefense }).Run,
                Is.True, "the relic carrier is decided first");
        });

        [TestCase(RvrTacticsProfile.KeepDefense, false)]
        [TestCase(RvrTacticsProfile.KeepAttack, true)]
        [TestCase(RvrTacticsProfile.Field, true)]
        [TestCase(RvrTacticsProfile.Battleground, true)]
        public void ADefenderKeepsItsPost(RvrTacticsProfile profile, bool moves) =>
            Assert.That(RvrKeepDefense.TakesPlaceMoves(profile), Is.EqualTo(moves));

        [TestCase(RvrTacticsProfile.KeepDefense, false)]
        [TestCase(RvrTacticsProfile.KeepAttack, false)]
        [TestCase(RvrTacticsProfile.Field, true)]
        public void AGroupAtAKeepFightNeverSizesUpAndFallsBack(RvrTacticsProfile profile, bool sizesUp) =>
            Assert.That(RvrKeepFight.SizesUpOnSight(profile), Is.EqualTo(sizesUp));

        [Test]
        public void ADefenderAtItsKeepIsInTheKeepDefenseProfileAndADefaultInstallActsOnIt()
        {
            var defender = RvrScopeFacts.FreeGamebot with { Duty = eDutyLeaseKind.RvrEvent, AtObjective = true, ObjectiveDefender = true };
            Assert.Multiple(() =>
            {
                Assert.That(RvrTacticsScope.ProfileOf(defender), Is.EqualTo(RvrTacticsProfile.KeepDefense));
                Assert.That(RvrTacticsSwitches.AllOn.ProfileOn(RvrTacticsProfile.KeepDefense), Is.True, "106A: on by default");
                Assert.That(RvrTacticsScope.AllowsField(defender), Is.False);
            });
        }

        private static string Find(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, relative)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, relative + " found");
            return File.ReadAllText(Path.Combine(dir!, relative));
        }

        [Test]
        public void TheCallSitesAskTheProfile()
        {
            string tactics = Find(Path.Combine("GameServer", "bots", "BotBrain.RvrTactics.cs"));
            string retreat = Find(Path.Combine("GameServer", "bots", "BotBrain.Retreat.cs"));
            string sizeUp = Find(Path.Combine("GameServer", "bots", "autonomous", "AutonomousWorldBotController.SightSizeUp.cs"));
            string scope = Find(Path.Combine("GameServer", "bots", "autonomous", "RvrTacticsScope.cs"));
            string release = Find(Path.Combine("source", "tools", "release-server-settings.json"));
            var attribute = (DOL.GS.ServerProperties.ServerPropertyAttribute)Attribute.GetCustomAttribute(
                typeof(DOL.GS.ServerProperties.Properties).GetField("RVR_BOT_KEEP_DEFENSE_TACTICS")!,
                typeof(DOL.GS.ServerProperties.ServerPropertyAttribute));
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain(
                        "Properties.RVR_BOT_POSITIONING && RvrKeepDefense.TakesPlaceMoves(RvrTacticsProfileNow()) && TryRvrPlaceMove(target)"),
                    "the positioning moves ask the profile");
                Assert.That(retreat, Does.Contain("Profile = RvrTacticsScope.ProfileOf(bot),"), "the solo bail passes the bot's profile");
                Assert.That(sizeUp, Does.Contain("RvrKeepFight.SizesUpOnSight(brain.RvrTacticsProfileNow())"), "no size-up fall-back at a keep");
                Assert.That(scope, Does.Contain("KeepDefenseProfile = Properties.RVR_BOT_KEEP_DEFENSE_TACTICS,"), "Current reads the setting");
                Assert.That(release, Does.Contain("\"rvr_bot_keep_defense_tactics\": \"True\""), "the release world ships it on");
                Assert.That(attribute?.DefaultValue, Is.EqualTo(true), "on by default in the server code");
            });
        }
    }
}
