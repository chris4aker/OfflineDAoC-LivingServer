using System;
using System.IO;
using NUnit.Framework;
using Coordinator = DOL.GS.AutonomousBotGroupCoordinator;

namespace DOL.UnitTests
{
    /// <summary>
    /// #600 step 2 on rc.5 (e3e9016370dd, Thidranki 2026-12-02): the muster parties formed only at the wave's muster, which
    /// stands only while a gate is shut; with the gates down (541 of 607 BG_WAVE_STATUS rows) the realm gathered at the keep
    /// rally and nobody was grouped (no BG_MUSTER_PARTY after 18:22; the fight boards single bots). The gamebots holding at
    /// the keep rally are now put into muster parties there by the wave's own rule. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BattlegroundRallyParties600
    {
        [TestCase(true, 0f, true)]
        [TestCase(true, 250f, true)]     // the rally's hold radius
        [TestCase(true, 900f, true)]     // the muster's gathered radius
        [TestCase(true, 901f, false)]    // walking up, not there yet
        [TestCase(false, 0f, false)]     // a committed stormer (IsRallying false) is never taken
        public void ABotAtItsRealmsRallyJoinsAParty(bool rallying, float toPoint, bool joins) =>
            Assert.That(Coordinator.AtRallyForParty(rallying, toPoint), Is.EqualTo(joins));

        private static string Source(string file)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "autonomous", file)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, file + " found");
            return File.ReadAllText(Path.Combine(dir!, "GameServer", "bots", "autonomous", file));
        }

        [Test]
        public void TheRallyPassRunsBeforeTheWaveRostersCanReturn()
        {
            string muster = Source("AutonomousBotGroupCoordinator.MusterParties.cs");
            int rallyPass = muster.IndexOf("FormRallyParties(now, utcNow, byId.Values);", StringComparison.Ordinal);
            int rostersEmpty = muster.IndexOf("if (rosters.Count == 0) return;", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(rallyPass, Is.GreaterThan(0), "the coordinator's muster turn forms the rally's parties");
                Assert.That(rostersEmpty, Is.GreaterThan(rallyPass), "with the gates down the wave has no roster: the rally pass runs first");
            });
        }

        [Test]
        public void TheRallyPassUsesTheRallysHoldersAndTheWavesRule()
        {
            string parties = Source("AutonomousBotGroupCoordinator.RallyParties.cs");
            string rally = Source("AutonomousBattlegroundKeepRally.cs");
            Assert.Multiple(() =>
            {
                Assert.That(parties, Does.Contain("AutonomousBattlegroundKeepRally.StandingRallies(now)"), "every standing rally");
                Assert.That(parties, Does.Contain("bot.CurrentRegionID == rally.Region && bot.Realm == rally.Realm &&"),
                    "the rally's own realm in its battleground");
                Assert.That(parties, Does.Contain(
                        "AtRallyForParty(AutonomousBattlegroundKeepRally.IsRallying(rally.Region, rally.Realm, bot.DatabaseID, out _),"),
                    "only the rally's holders, by the pure rule");
                Assert.That(parties, Does.Contain("Vector3.Distance(new(bot.X, bot.Y, bot.Z), rally.Point)"), "measured to the rally point");
                Assert.That(parties, Does.Contain(
                        "FormMusterParties(AutonomousRvrEventLayer.BattlegroundObjectiveId(rally.KeepId), rally.Realm, rally.Point, holders,"),
                    "the wave's own party rule, at the rally point, for the keep's objective");
                Assert.That(rally, Does.Contain("if (rally.Point is { } at && rally.KeepId > 0 && !IsLapsed(rally.LastAsked, now))"),
                    "a rally stands while it is placed and asked about");
                Assert.That(rally, Does.Contain("rally.Storming && rally.Committed.Contains(botId)) return false;"),
                    "IsRallying leaves out the committed stormers");
            });
        }
    }
}
