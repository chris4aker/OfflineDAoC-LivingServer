using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #533 step 3: one disengage decision (<see cref="RvrDisengage.Decide"/>) for every way a gamebot leaves a fight: the
    /// carrier run, the PvE party run, the field stance retreat, the siege hold (owner 101B: a group at a keep fights on)
    /// and the solo bail. The decision table per profile, the old rules unchanged through it, pins that the old call sites
    /// route through it, and Speed of Sound on a run. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_RvrDisengage533
    {
        private static RvrDisengageDecision Stance(RvrTacticsProfile profile, bool storming = false, bool called = true) =>
            RvrDisengage.Decide(new RvrDisengageFacts
            {
                Grouped = true, StanceRetreatCalled = called, Profile = profile, Storming = storming,
            });

        // ---- the decision table per profile ----

        [TestCase(false, false, true, "carrier", TestName = "Carrier: free, runs home")]
        [TestCase(true, false, false, "crowd-controlled", TestName = "Carrier: mezzed or stunned, fights")]
        [TestCase(false, true, false, "blocked", TestName = "Carrier: cornered, fights")]
        [TestCase(true, true, false, "crowd-controlled", TestName = "Carrier: held wins over cornered")]
        public void The_carrier_runs_unless_held_or_cornered(bool held, bool cornered, bool runs, string reason)
        {
            RvrDisengageDecision d = RvrDisengage.Decide(new RvrDisengageFacts
            {
                RelicCarrier = true, CarrierHeld = held, CarrierCornered = cornered, Grouped = true, StanceRetreatCalled = true,
                Profile = RvrTacticsProfile.KeepAttack, HealthPercent = 5, Attackers = 5,
            });
            Assert.That(d, Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.CarrierRun, runs, reason)),
                "the relic is decided first, whatever else the facts say");
        }

        [TestCase(RvrTacticsProfile.Field, false, RvrDisengageProfile.FieldStance, true, TestName = "Stance: an open-field group runs")]
        [TestCase(RvrTacticsProfile.Battleground, false, RvrDisengageProfile.FieldStance, true, TestName = "Stance: a battleground gatherer or rally holder runs to its guards")]
        [TestCase(RvrTacticsProfile.Battleground, true, RvrDisengageProfile.SiegeHold, false, TestName = "Stance: a battleground stormer fights on (101B)")]
        [TestCase(RvrTacticsProfile.KeepAttack, false, RvrDisengageProfile.SiegeHold, false, TestName = "Stance: a siege fighter at its keep fights on (101B)")]
        [TestCase(RvrTacticsProfile.KeepDefense, false, RvrDisengageProfile.SiegeHold, false, TestName = "Stance: a keep defender at its keep fights on (101B)")]
        [TestCase(RvrTacticsProfile.KeepAttack, true, RvrDisengageProfile.SiegeHold, false, TestName = "Stance: a storming siege fighter fights on (101B)")]
        public void A_called_back_group_runs_unless_it_fights_at_a_keep(RvrTacticsProfile profile, bool storming,
            RvrDisengageProfile expected, bool runs)
        {
            RvrDisengageDecision d = Stance(profile, storming);
            Assert.That(d.Profile, Is.EqualTo(expected));
            Assert.That(d.Run, Is.EqualTo(runs));
        }

        [TestCase(RvrTacticsProfile.Field)]
        [TestCase(RvrTacticsProfile.Battleground)]
        [TestCase(RvrTacticsProfile.KeepDefense)]
        public void A_group_the_planner_has_not_called_back_fights_on(RvrTacticsProfile profile) =>
            Assert.That(Stance(profile, called: false), Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.None, false, "no call")));

        [Test]
        public void No_keep_profile_ever_takes_the_stance_retreat() => Assert.Multiple(() =>
        {
            // owner 101B (#533, 2026-12-01): a gamebot group losing a siege fights on at the keep until it dies; this is the
            // guard #600 step 3 relies on when it turns the keep profiles on
            foreach (bool storming in new[] { false, true })
            {
                Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.KeepAttack, storming), Is.True);
                Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.KeepDefense, storming), Is.True);
                Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.Field, storming), Is.False);
            }
            Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.Battleground, true), Is.True);
            Assert.That(RvrDisengage.HoldsAtTheKeep(RvrTacticsProfile.Battleground, false), Is.False);
        });

        [Test]
        public void The_party_run_is_the_M6_rule_unchanged()
        {
            int[] counts = { 0, 1, 2, 3, 4 };
            int[] percents = { 0, 4, 20, 34, 49, 60, 100 };
            int checkedRows = 0;
            foreach (int uncontrolled in counts)
            foreach (int monsters in counts)
            foreach (int tanks in counts.Take(3))
            foreach (int healers in counts.Take(3))
            foreach (int power in percents)
            foreach (int tankHealth in percents)
            foreach (bool mez in new[] { false, true })
            {
                RvrDisengageDecision d = RvrDisengage.Decide(new RvrDisengageFacts
                {
                    Grouped = true, PveParty = true, UncontrolledOnGroup = uncontrolled, MonstersOnGroup = monsters,
                    LivingTanks = tanks, LivingHealers = healers, BestHealerPowerPercent = power,
                    LowestTankHealthPercent = tankHealth, MezzerReady = mez,
                });
                Assert.That(d.Profile, Is.EqualTo(RvrDisengageProfile.PartyRun));
                if (d.Run != BotGroupRetreat.ShouldRun(uncontrolled, monsters, tanks, healers, power, tankHealth, mez))
                    Assert.Fail($"party row {uncontrolled},{monsters},{tanks},{healers},{power},{tankHealth},{mez}");
                checkedRows++;
            }
            Assert.That(checkedRows, Is.GreaterThan(10_000));
            // the veteran review's own rows
            Assert.That(RvrDisengage.Decide(new RvrDisengageFacts
            {
                Grouped = true, PveParty = true, UncontrolledOnGroup = 4, MonstersOnGroup = 4, LivingTanks = 1, LivingHealers = 2,
                BestHealerPowerPercent = 60, LowestTankHealthPercent = 40,
            }).Run, Is.True);
        }

        [Test]
        public void The_solo_bail_is_the_old_rule_unchanged_and_a_lost_edge_always_runs()
        {
            int[] percents = { 0, 10, 29, 30, 49, 50, 51, 70, 100 };
            foreach (int health in percents)
            foreach (int target in percents)
            foreach (int attackers in new[] { 0, 1, 2, 3 })
            foreach (bool heal in new[] { false, true })
            foreach (bool control in new[] { false, true })
            {
                var facts = new RvrDisengageFacts
                {
                    HealthPercent = health, TargetHealthPercent = target, Attackers = attackers, HealReady = heal, ControlReady = control,
                };
                RvrDisengageDecision d = RvrDisengage.Decide(facts);
                Assert.That(d.Profile, Is.EqualTo(RvrDisengageProfile.SoloBail));
                if (d.Run != BotGroupRetreat.SoloShouldBail(health, target, attackers, heal, control))
                    Assert.Fail($"solo row {health},{target},{attackers},{heal},{control}");
                // #522: a stealther whose opener lost its edge runs whatever its health
                Assert.That(RvrDisengage.Decide(facts with { EdgeGone = true }),
                    Is.EqualTo(new RvrDisengageDecision(RvrDisengageProfile.SoloBail, true, "edge")));
            }
        }

        // ---- Speed of Sound on a run ----

        [TestCase(true, 1_000L, false, ExpectedResult = true, TestName = "SoS run: running, an enemy realm's hit a second ago")]
        [TestCase(true, RvrRealmActives.VanishHitWindowMilliseconds, false, ExpectedResult = true, TestName = "SoS run: the hit at the window's edge")]
        [TestCase(true, RvrRealmActives.VanishHitWindowMilliseconds + 1, false, ExpectedResult = false, TestName = "SoS run: no enemy realm's hit lately (monsters)")]
        [TestCase(true, -1L, false, ExpectedResult = false, TestName = "SoS run: never hit by an enemy realm")]
        [TestCase(false, 1_000L, false, ExpectedResult = false, TestName = "SoS run: not running")]
        [TestCase(true, 1_000L, true, ExpectedResult = false, TestName = "SoS run: already running Speed of Sound")]
        public bool SpeedOfSoundFiresOnARunFromAnRvrFight(bool retreat, long since, bool running) =>
            RvrRealmActives.SpeedOfSoundOnRunWanted(retreat, since, running);

        // ---- the old call sites route through the one decision ----

        private static string GameServerRoot => Path.GetFullPath(Path.Combine(
            TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "GameServer"));

        private static string GameServer(string relative) => File.ReadAllText(Path.Combine(GameServerRoot, relative));

        private static string Body(string text, string signature)
        {
            int start = text.IndexOf(signature, System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
            int open = text.IndexOf('{', start), depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0)
                    return text.Substring(start, i - start + 1);
            }
            return text.Substring(start);
        }

        [Test]
        public void The_flee_call_sites_ask_the_one_decision() => Assert.Multiple(() =>
        {
            Assert.That(Body(GameServer("bots/autonomous/AutonomousBotGroupCoordinator.GroupRun.cs"), "private static void CheckGroupRun("),
                Does.Contain("if (!RvrDisengage.Decide(new RvrDisengageFacts").And.Contain("PveParty = true"), "the party run");
            Assert.That(Body(GameServer("bots/BotBrain.Retreat.cs"), "private PersonalRetreat ConsiderSoloBail("),
                Does.Contain("if (!RvrDisengage.Decide(new RvrDisengageFacts").And.Contain("EdgeGone = edgeGone"), "the solo bail");
            Assert.That(Body(GameServer("bots/BotBrain.RvrTactics.cs"), "public BotGroupRetreat.Order RvrStanceRetreatOrder("),
                Does.Contain("ownOrder && !RvrDisengage.Decide(new RvrDisengageFacts").And.Contain("StanceRetreatCalled = true"),
                "the field stance and the siege hold");
            string carrier = Body(GameServer("bots/autonomous/AutonomousWorldBotController.Relic.cs"), "private bool RelicCarrierRuns(");
            Assert.That(carrier, Does.Contain("RvrDisengage.Decide(new RvrDisengageFacts").And.Contain("if (!decision.Run)"), "the carrier run");
            Assert.That(Body(GameServer("bots/BotBrain.Retreat.cs"), "private void BeginRetreat("),
                Does.Contain("RvrRealmActives.TrySpeedOfSoundOnRetreat(bot);").And.Contain("RvrRealmActives.TryVanishOnRetreat(bot);"),
                "Speed of Sound and Vanish as a run begins");
        });

        [Test]
        public void Only_the_one_decision_calls_the_old_flee_rules()
        {
            var callers = new Regex(@"\b(?:BotGroupRetreat\.ShouldRun|BotGroupRetreat\.SoloShouldBail|RvrBattlegroundProfile\.HeedsStanceRetreat)\(");
            string[] outside = Directory.EnumerateFiles(GameServerRoot, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                               !path.EndsWith("RvrDisengage.cs"))
                .Where(path => callers.IsMatch(File.ReadAllText(path)))
                .Select(path => Path.GetRelativePath(GameServerRoot, path))
                .ToArray();
            Assert.That(outside, Is.Empty, "a flee rule asked outside RvrDisengage.Decide");
        }
    }
}
