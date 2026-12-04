using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DOL.GS;
using DOL.GS.Keeps;
using NUnit.Framework;
using Rally = DOL.GS.AutonomousBattlegroundKeepRally;

namespace DOL.UnitTests
{
    /// <summary>
    /// #855: battleground keep storms never captured on rc.3 (build 1226c04e6f56, Thidranki 2026-11-28/29: 219 storms, all 215
    /// BG_GATE_CLEAR rows "stalled", 40 of 707 gate guards killed, the keep never taken). Thidranki Faste's guards in the world
    /// data (OpenDAoC world rows, region 252), measured from outer gate 252000301 (34333, 38275, 3720): a FrontierHastener 210
    /// out on the gate's floor, seven GuardFighters 419-1,099 out (-5 to +10), wall casters +255 to +271, the lord and three
    /// archers +872. The hastener is a GameKeepGuard flagged PEACE: counted as a gate guard it never fell, so no clear could
    /// end "cleared", and it was the guard the storm called whenever no fighter was on a stormer. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BattlegroundKeepStorm855
    {
        // #1041: making a guard runs GameObject's type initializer, which reads the data quests from GameServer.Database. Run
        // alone, no other class had set a server up, the initializer threw and every later GameObject test in the run failed
        // with it. Every test now has a server with an empty database (as #1019 gave UT_RaidRoesiaLoop850 its logger).
        private EpicTestServerScope _server;

        [SetUp]
        public void SetUp() => _server = new EpicTestServerScope();

        [TearDown]
        public void TearDown() => _server.Dispose();

        private static T Guard<T>() where T : GameKeepGuard => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        [Test]
        public void TheHastenerIsNoGuardTheStormCanFight()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rally.CanBeFought(Guard<FrontierHastener>()), Is.False, "PEACE: nobody can attack it");
                Assert.That(Rally.CanBeFought(Guard<GuardFighter>()), Is.True);
                Assert.That(Rally.CanBeFought(Guard<GuardStaticCaster>()), Is.True);
                Assert.That(Rally.CanBeFought(null), Is.False);
            });
        }

        [Test]
        public void AGuardThatCantBeFoughtIsNoGateGuard()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Rally.IsGateGuard(false, 210, 0), Is.True, "the rule before #855 counted Thidranki Faste's hastener");
                Assert.That(Rally.IsGateGuard(false, 210, 0, canBeFought: false), Is.False, "the hastener, 210 from the gate");
                Assert.That(Rally.IsGateGuard(false, 419, -4, canBeFought: true), Is.True, "the nearest fighter");
                Assert.That(Rally.IsGateGuard(false, 650, 256, canBeFought: true), Is.False, "a wall caster");
            });
        }

        [TestCase(false, false, 150f, 0f, Rally.ClearStep.Strike)]
        [TestCase(false, false, 150f, 140f, Rally.ClearStep.Strike)]
        [TestCase(false, false, 150f, 170f, Rally.ClearStep.Approach)]   // a melee bot down the slope from its guard
        [TestCase(false, false, 150f, -170f, Rally.ClearStep.Approach)]
        [TestCase(false, true, 700f, 200f, Rally.ClearStep.Approach)]    // a caster in reach but off the floor
        [TestCase(false, true, 700f, 0f, Rally.ClearStep.Strike)]
        [TestCase(true, false, 600f, 200f, Rally.ClearStep.StandBack)]   // healers heal from where they stand
        public void AStormerWhoseGuardIsOffItsFloorWalksToIt(bool healer, bool ranged, float toGuard, float heightGap,
            Rally.ClearStep step) =>
            Assert.That(Rally.ClearAction(healer, ranged, toGuard, heightGap), Is.EqualTo(step));

        [Test]
        public void AStrikeStepIsNeverOneTheFightTurnDrops()
        {
            // The clear's strike and the fight turn's floor rule agree: every target the clear strikes from where the bot
            // stands is one StrikesFromHere keeps (before #855 a melee bot 170 under its guard was stopped by both, in turn).
            foreach (float gap in new[] { -250f, -170f, -151f, -150f, 0f, 150f, 151f, 250f })
            foreach (bool ranged in new[] { false, true })
            foreach (float toGuard in new[] { 50f, 150f, 600f, 700f, 1_000f })
                if (Rally.ClearAction(false, ranged, toGuard, gap) == Rally.ClearStep.Strike)
                    Assert.That(Rally.StrikesFromHere(false, toGuard, System.Math.Abs(gap)), Is.True,
                        $"gap {gap}, ranged {ranged}, toGuard {toGuard}");
        }

        // Thidranki Faste's gate guards (flat distance to the gate, height, can be fought), from the world rows above.
        private static readonly (int Id, float ToGate, float Height, bool Fightable)[] ThidrankiGate =
        {
            (1, 210, 0, false), // FrontierHastener
            (2, 419, -4, true), (3, 530, -5, true), (4, 722, 10, true), (5, 848, 0, true),
            (6, 984, 0, true), (7, 1_053, 0, true), (8, 1_099, 0, true),
        };

        /// <summary>
        /// A storm on Thidranki Faste stepped through the rally's own rules, one count (5 s) at a time: the gate's guards and
        /// the called one (IsGateGuard, CallGateGuard), the clear (ClearHolds; a called fighter falls after three counts of the
        /// whole storm on it, a called guard nobody can attack is walked past), then, once the gate is clear, the climb from the
        /// tower's foot (NextClimb), whether the attempt goes on (AttemptOver) and the lord's fall, which takes the keep (the
        /// claim). The guard layout is the world data; the kill and damage rates are a model, so this pins the rules' chain, not
        /// a win rate.
        /// </summary>
        private static (string Clear, int GateKills, bool Claimed) Storm(bool hastenerCounted)
        {
            const long count = Rally.CountMilliseconds;
            var alive = ThidrankiGate.ToDictionary(guard => guard.Id);
            int called = 0, onCalled = 0, gateKills = 0;
            long now = 0, lastKill = 0;
            string clear = null;
            // The clear.
            while (clear == null)
            {
                var facts = alive.Values
                    .Where(guard => Rally.IsGateGuard(false, guard.ToGate, guard.Height, hastenerCounted || guard.Fightable))
                    .Select(guard => new Rally.GateGuardFact(guard.Id, guard.ToGate, false)).ToList();
                if (facts.Count == 0 || !Rally.ClearHolds(facts.Count, now - lastKill))
                {
                    clear = facts.Count == 0 ? "cleared" : "stalled";
                    break;
                }
                int pick = Rally.CallGateGuard(facts, called);
                int id = facts[pick].Id;
                onCalled = id == called ? onCalled + 1 : 1;
                called = id;
                if (alive[id].Fightable && onCalled >= 3)
                {
                    alive.Remove(id);
                    gateKills++;
                    lastKill = now;
                    called = 0;
                }
                now += count;
            }
            if (clear != "cleared") return (clear, gateKills, false);
            // Through the gate, to the foot and up.
            int engaged = 30, standing = engaged;
            long attempt = 0, lordLostAt = attempt;
            var climb = new Rally.FootClimb();
            int lordPercent = 100, lowest = 100, up = 0;
            for (long t = attempt; t < attempt + 10 * 60_000; t += count)
            {
                int atFoot = up == 0 ? standing : 0;
                climb = Rally.NextClimb(climb, atFoot, 0, up, t, out bool went);
                if (went) up = standing;
                if (up > 0)
                {
                    // Up the tower: the lord loses ground while at least eight stand beside him, and stormers fall to him.
                    if (up >= 8)
                    {
                        lordPercent = System.Math.Max(0, lordPercent - 6);
                        if (lordPercent < lowest) { lowest = lordPercent; lordLostAt = t; }
                    }
                    if (t % 15_000 == 0) up = standing = System.Math.Max(0, standing - 1);
                }
                if (lordPercent == 0) return (clear, gateKills, true);
                if (Rally.AttemptOver(engaged, standing, lordPercent, lowest, t - lordLostAt, up) != null)
                    return (clear, gateKills, false);
            }
            return (clear, gateKills, false);
        }

        [Test]
        public void TheThidrankiStorm_StalledWithTheHastenerCounted()
        {
            var (clear, kills, claimed) = Storm(hastenerCounted: true);
            Assert.Multiple(() =>
            {
                Assert.That(clear, Is.EqualTo("stalled"), "rc.3: all 215 clears stalled");
                Assert.That(kills, Is.Zero, "the hastener is called first and walked past: no fighter is fought");
                Assert.That(claimed, Is.False, "no clear, so the walkthrough stops at the gate");
            });
        }

        [Test]
        public void TheThidrankiStorm_ClearsTheGateClimbsAndReachesTheClaim()
        {
            var (clear, kills, claimed) = Storm(hastenerCounted: false);
            Assert.Multiple(() =>
            {
                Assert.That(clear, Is.EqualTo("cleared"));
                Assert.That(kills, Is.EqualTo(7), "every fighter at the gate");
                Assert.That(claimed, Is.True, "the lord falls: the keep is taken");
            });
        }

        private static string Source(string file)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "autonomous", file)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, file + " found");
            return File.ReadAllText(Path.Combine(dir!, "GameServer", "bots", "autonomous", file));
        }

        [Test]
        public void TheLiveCountsUseTheRules()
        {
            string rally = Source("AutonomousBattlegroundKeepRally.cs");
            string controller = Source("AutonomousWorldBotController.Battleground.cs");
            Assert.Multiple(() =>
            {
                Assert.That(rally, Does.Contain("z - gate.Z, CanBeFought(guard))"), "IsGateGuardOf passes CanBeFought");
                Assert.That(rally.Split("keep.Guards.Values.Where(IsThreatPost)").Length - 1, Is.EqualTo(2),
                    "the tower's foot and the rally keep clear only of guards that can be fought");
                Assert.That(rally, Does.Contain("upPeak={rally.UpPeak}"), "BG_RALLY_REGROUP says how many got up the tower");
                Assert.That(controller, Does.Contain("ClearAction(healer, ranged, bot.GetDistanceTo(called), called.Z - bot.Z)"),
                    "the clear passes the height gap");
            });
        }
    }
}
