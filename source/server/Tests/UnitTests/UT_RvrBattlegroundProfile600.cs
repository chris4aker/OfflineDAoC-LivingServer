using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using DOL.AI.Brain;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #600 step 2 (owner 105A): the battleground fight profile. A battleground wave's gamebots run the group plan, and the
    /// wave's gather hold and storm still decide what they may fight; a stormer fights on instead of taking the stance's
    /// retreat (owner 101B). The pure rules, then pins that the plan's hooks and the controller ask them. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_RvrBattlegroundProfile600
    {
        [TestCase(RvrTacticsProfile.Field, null, true)]
        [TestCase(RvrTacticsProfile.Field, false, true)] // the field plan decides alone, as before
        [TestCase(RvrTacticsProfile.Field, true, true)]
        [TestCase(RvrTacticsProfile.Battleground, true, true)]
        [TestCase(RvrTacticsProfile.Battleground, false, false)] // the gather hold or the storm forbids it
        [TestCase(RvrTacticsProfile.Battleground, null, true)] // no controller to ask (a test bot)
        [TestCase(RvrTacticsProfile.Off, false, true)]
        public void The_hold_binds_only_the_battleground_profile(RvrTacticsProfile profile, bool? holdAllows, bool goes) =>
            Assert.That(RvrBattlegroundProfile.PlanMayGoFor(profile, holdAllows), Is.EqualTo(goes));

        [TestCase(RvrTacticsProfile.Field, false, true)]
        [TestCase(RvrTacticsProfile.Field, true, true)]
        [TestCase(RvrTacticsProfile.Battleground, false, true)] // a gatherer or rally holder runs to its guards (#533)
        [TestCase(RvrTacticsProfile.Battleground, true, false)] // a stormer fights on (101B)
        public void A_stormer_fights_on_and_everyone_else_takes_the_stance_retreat(RvrTacticsProfile profile, bool storming, bool heeds) =>
            Assert.That(RvrBattlegroundProfile.HeedsStanceRetreat(profile, storming), Is.EqualTo(heeds));

        private static string GameServer(string relative) => File.ReadAllText(Path.GetFullPath(Path.Combine(
            TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "GameServer", relative)));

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
        public void The_plans_call_interrupt_crowd_control_and_opener_ask_the_hold() => Assert.Multiple(() =>
        {
            string brain = GameServer("bots/BotBrain.RvrTactics.cs");
            Assert.That(Regex.IsMatch(Body(brain, "private bool RvrMayGoFor("), @"&&\s*RvrHoldAllows\(enemy\);"), Is.True,
                "the call and the interrupt subject (RvrMayGoFor)");
            Assert.That(Regex.IsMatch(brain, @"RvrHoldAllows\(GameLiving enemy\)\s*=>\s*RvrBattlegroundProfile\.PlanMayGoFor\(RvrTacticsProfileNow\(\),\s*_autonomousWorldController\?\.BattlegroundPlanAllows\(BotBody, enemy\)\)"),
                Is.True, "the brain asks the wave's controller under the profile it gated on");
            Assert.That(Regex.IsMatch(Body(brain, "public bool? RvrTacticsCrowdControl()"), @"subject == null \|\| !RvrHoldAllows\(subject\)"),
                Is.True, "the crowd-control subject");
            Assert.That(Regex.IsMatch(Body(brain, "private bool TryRvrOpener("), @"!RvrHoldAllows\(centre\)"), Is.True, "the opener's centre");
            // review of #983: the plan's bomb walk, and the walk in progress, ask the hold for the pile's centre
            string bomb = GameServer("bots/BotBrain.RvrBomb.cs");
            Assert.That(Regex.IsMatch(Body(bomb, "private bool TryRvrBomb("), @"pile\.Centre\?\.Living is not GameLiving centre \|\| !RvrHoldAllows\(centre\)"),
                Is.True, "the bomb's pile centre");
            Assert.That(Regex.IsMatch(Body(bomb, "private bool ContinueRvrBomb("), @"!RvrHoldAllows\(centre\)"), Is.True,
                "the bomb walk in progress");
            Assert.That(Regex.IsMatch(Body(brain, "public BotGroupRetreat.Order RvrStanceRetreatOrder("),
                @"ownOrder && !RvrDisengage\.Decide\(new RvrDisengageFacts\s*\{\s*Grouped = true, StanceRetreatCalled = true, Profile = RvrTacticsProfileNow\(\),\s*Storming = _autonomousWorldController\?\.BattlegroundStorming\(bot\) == true,\s*\}\)\.Run\)\s*order = null;"),
                Is.True, "a stormer drops the stance's own retreat order (#533 step 3: through RvrDisengage, which asks HeedsStanceRetreat)");
        });

        [Test]
        public void The_controller_answers_with_the_one_gather_hold_rule() => Assert.Multiple(() =>
        {
            string controller = GameServer("bots/autonomous/AutonomousWorldBotController.BattlegroundTactics.cs");
            string allows = Body(controller, "public bool BattlegroundPlanAllows(");
            Assert.That(allows, Does.Contain("BattlegroundMusterHold(bot, out Vector3 point)"));
            Assert.That(allows, Does.Contain("return MusterAllowsFight(bot, hold, point, target);"),
                "the rule the threat scan and the combat drop ask, as a fight the bot answers (not picking)");
            Assert.That(controller, Does.Contain("public bool BattlegroundStorming(GameBot bot) => bot != null && BattlegroundStormHold(bot);"));
        });

        [Test]
        public void The_open_field_travel_readers_ask_for_the_field_profile() => Assert.Multiple(() =>
        {
            string hooks = GameServer("bots/autonomous/AutonomousWorldBotController.RvrTactics.cs");
            Assert.That(Body(hooks, "private bool RvrTacticsTravelHold("), Does.Contain("brain?.RvrTacticsFieldActive() != true"));
            Assert.That(Body(hooks, "private CampDestination RvrTacticsRoamDestination("),
                Does.Contain("BotBrain.RvrTacticsProfileOf(bot) != RvrTacticsProfile.Field"));
            Assert.That(Body(hooks, "private bool RvrTacticsRoamTurn("), Does.Contain("brain?.RvrTacticsFieldActive() != true"));
        });
    }

    /// <summary>
    /// Review of #983: a held gatherer through the real brain in the fight harness (RvrFightWorld). Two Albion battleground
    /// bombers of one group gather at their wave's staging point in the Caledonia stand-in; a mezzed Midgard pile stands
    /// 1,000 out, beyond the gatherer's 700 and not firing on the realm (AutonomousBattlegroundWave.GathererMayEngage). The
    /// hold refuses that fight, so the plan's bomb (TryRvrBomb) does not walk out to it. With no controller to ask (no
    /// hold) the same bombers do walk in: the pile is a bomb target. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrBattlegroundProfile600Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp, TearDown]
        public void Forget()
        {
            AutonomousBattlegroundRallyContact.Clear();
            Waves().Remove((RvrFightRehearsal.BattlegroundRegion, eRealm.Albion));
        }

        private static IDictionary Waves() =>
            (IDictionary)typeof(AutonomousBattlegroundWave).GetField("Waves", Hidden)!.GetValue(null);

        /// <summary>Albion's wave gathers at <paramref name="staging"/> (as AutonomousBattlegroundWave.ShouldGather leaves it).</summary>
        private static void Gathering(Vector3 staging)
        {
            System.Type waveType = typeof(AutonomousBattlegroundWave).GetNestedType("Wave", BindingFlags.NonPublic)!;
            object wave = System.Activator.CreateInstance(waveType, nonPublic: true)!;
            waveType.GetField("Staging")!.SetValue(wave, (Vector3?)staging);
            Waves()[(RvrFightRehearsal.BattlegroundRegion, eRealm.Albion)] = wave;
        }

        private static AutonomousWorldBotController GathererController(Vector3 staging)
        {
            var controller = new AutonomousWorldBotController();
            typeof(AutonomousWorldBotController).GetField("_battlegroundGatherStaging", Hidden)!.SetValue(controller, (Vector3?)staging);
            return controller;
        }

        private static void Controller(BotBrain brain, AutonomousWorldBotController controller) =>
            typeof(BotBrain).GetField("_autonomousWorldController", Hidden)!.SetValue(brain, controller);

        private static bool TryRvrBomb(BotBrain brain, long now) =>
            (bool)typeof(BotBrain).GetMethod("TryRvrBomb", Hidden)!.Invoke(brain, [now])!;

        [Test]
        public void AHeldGathererDoesNotWalkOutToBombAPileTheHoldRefuses()
        {
            // The board searches the area (rvr_board_from_contacts off), so it lists the pile at once, with no contacts
            // gathered over a run first: this test calls the bomb's turn directly.
            var settings = new Dictionary<string, object>(RvrFightRehearsal.Repeatable) { ["rvr_board_from_contacts"] = false };
            var world = new RvrFightWorld(6001, settings);
            try
            {
                Region region = world.AddRegion(RvrFightRehearsal.BattlegroundRegion, RvrFightRehearsal.BattlegroundZone,
                    "Caledonia flat stand-in (rehearsal)");
                var staging = new Vector3(X, Y, 0);
                Gathering(staging);
                var bombers = new List<GameBot>();
                for (int i = 0; i < 2; i++)
                {
                    GameBot bot = world.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, $"Gatherer{i}", "Battleground");
                    Assert.That(world.Place(bot, region, X, Y + 60 * i), Is.True);
                    RvrFightKits.AddBomb(bot);
                    bombers.Add(bot);
                }
                world.Form(bombers.Cast<GameLiving>().ToList());
                var pile = new List<GameBot>();
                eCharacterClass[] classes = [eCharacterClass.Warrior, eCharacterClass.Healer, eCharacterClass.Runemaster];
                for (int j = 0; j < classes.Length; j++)
                {
                    GameBot enemy = world.NewBot(eRealm.Midgard, classes[j], 22, $"Heap{j}", "RvR");
                    Assert.That(world.Place(enemy, region, X + 1_000 + 40 * j, Y + 50 * (j - 1)), Is.True);
                    pile.Add(enemy);
                }
                world.Tick(); // the zones file what was placed
                foreach (GameBot enemy in pile)
                {
                    enemy.Brain?.Stop();
                    enemy.TargetObject = null;
                }
                pile[1].IsMezzed = true;
                pile[2].IsMezzed = true;

                GameBot gatherer = bombers[0];
                var brain = (BotBrain)gatherer.Brain;
                AutonomousWorldBotController controller = GathererController(staging);
                Controller(brain, controller);
                long now = GameLoop.GameLoopTime;
                Assert.Multiple(() =>
                {
                    Assert.That(BotBrain.RvrTacticsProfileOf(gatherer), Is.EqualTo(RvrTacticsProfile.Battleground),
                        "precondition: a gathering wave's bot runs the battleground profile");
                    Assert.That(typeof(BotBrain).GetMethod("IsRvrBomber", Hidden)!.Invoke(brain, null), Is.EqualTo(true), "precondition: a bomber");
                    Assert.That(controller.BattlegroundPlanAllows(gatherer, pile[1]), Is.False,
                        "precondition: the gather hold refuses a sleeper 1,000 from the muster that is not firing on the realm");
                });

                Assert.That(brain.RvrBoard()?.Enemies.Count(e => e.Living is GameBot b && pile.Contains(b)), Is.EqualTo(3),
                    "precondition: the group's board lists the pile");
                Assert.That(TryRvrBomb(brain, now), Is.False, "the held gatherer does not take the bomb walk");
                Assert.Multiple(() =>
                {
                    Assert.That(brain.RvrBombState, Is.EqualTo(RvrBombAction.None), "no bomb under way");
                    Assert.That(gatherer.IsMoving, Is.False, "it stays at its muster");
                });

                // the same bomber with no controller to ask (no hold): the plan walks in on the pile
                Controller(brain, null);
                Assert.That(TryRvrBomb(brain, now + 2_000), Is.True, "with no hold the plan's bomb walks in (the pile is a target)");
                Assert.That(brain.RvrBombState, Is.Not.EqualTo(RvrBombAction.None));
            }
            finally
            {
                world.Dispose();
            }
        }
    }
}
