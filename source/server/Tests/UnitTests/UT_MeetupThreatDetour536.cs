using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #536, owner decision 2A (2026-12-03): a party member walking alone to its meetup goes around aggressive monsters above
    /// its party's pull ceiling, and only goes around: no pulls, no giving up. Tests only: not seen on the owner's PC yet.
    /// </summary>
    [TestFixture]
    public class UT_MeetupThreatDetour536
    {
        [Test]
        public void OnlyMonstersAboveTheCeilingAreGoneAround() => Assert.Multiple(() =>
        {
            // The rc.5 case: level-1 members (ceiling: orange to 1 = level 2) walking past level-4 smiera-gattos.
            int ceiling = AutonomousGroupCampBand.PartyCeiling(new[] { 1, 1, 1, 4 }, true, 0);
            Assert.That(ceiling, Is.EqualTo(2));
            Assert.That(AutonomousMeetupThreatPolicy.GoesAround(ceiling, 4), Is.True, "purple to the level 1s");
            Assert.That(AutonomousMeetupThreatPolicy.GoesAround(ceiling, 2), Is.False, "orange: walked past as before");
            Assert.That(AutonomousMeetupThreatPolicy.GoesAround(ceiling, 3), Is.True);
            Assert.That(AutonomousMeetupThreatPolicy.GoesAround(-1, 80), Is.False, "no ceiling (level 50, not PvE): unchanged");
        });

        [Test]
        public void ADetourIsTakenOnlyWhenOneExistsAndIsNotUsedUp() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousMeetupThreatPolicy.TakesDetour(true, 0), Is.True);
            Assert.That(AutonomousMeetupThreatPolicy.TakesDetour(true, AutonomousRouteThreatPolicy.MaxDetoursPerThreat - 1), Is.True);
            Assert.That(AutonomousMeetupThreatPolicy.TakesDetour(true, AutonomousRouteThreatPolicy.MaxDetoursPerThreat), Is.False);
            Assert.That(AutonomousMeetupThreatPolicy.TakesDetour(false, 0), Is.False, "no way around: walks on as before");
        });

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        [Test]
        public void TheMeetupWalkLooksAheadAndOnlyDetours()
        {
            string controller = Source("source/server/GameServer/bots/autonomous/AutonomousWorldBotController.cs");
            string guard = Source("source/server/GameServer/bots/autonomous/AutonomousWorldBotController.MeetupThreats.cs");
            int call = controller.IndexOf("GuardMeetupTravel(bot, approach); if (!IssuePath(bot, approach, preciseArrival: true))",
                StringComparison.Ordinal);
            int meeting = controller.IndexOf("\"Meeting up with group\",", StringComparison.Ordinal);
            int body = guard.IndexOf("private void GuardMeetupTravel(GameBot bot, Vector3 destination)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(call, Is.GreaterThan(0), "right before the walk order to the formation point");
                Assert.That(meeting, Is.GreaterThan(call), "in the meetup walk");
                Assert.That(body, Is.GreaterThan(0));
                string method = guard.Substring(Math.Max(0, body));
                Assert.That(method, Does.Contain("int ceiling = PartyPullCeiling(bot); if (ceiling < 0) return;"));
                Assert.That(method, Does.Contain("if (!AutonomousMeetupThreatPolicy.GoesAround(ceiling, npc.EffectiveLevel)) continue;"));
                Assert.That(method, Does.Contain("if (!AutonomousMeetupThreatPolicy.TakesDetour(detour.HasValue, detours)) return; " +
                    "_routeThreatDetours[blocker] = detours + 1; _routeRecoveryWaypoint = detour.Value;"));
                Assert.That(method, Does.Not.Contain("AddToAggroList"), "never pulls");
                Assert.That(method, Does.Not.Contain("AbandonCamp"), "never gives up");
                Assert.That(method, Does.Contain("AUTONOMOUS_MEETUP_THREAT_DETOUR"));
            });
        }
    }
}
