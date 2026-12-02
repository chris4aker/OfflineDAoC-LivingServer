using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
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
            Assert.That(Regex.IsMatch(Body(brain, "public BotGroupRetreat.Order RvrStanceRetreatOrder("),
                @"ownOrder && !RvrBattlegroundProfile\.HeedsStanceRetreat\(RvrTacticsProfileNow\(\),\s*_autonomousWorldController\?\.BattlegroundStorming\(bot\) == true\)\)\s*order = null;"),
                Is.True, "a stormer drops the stance's own retreat order");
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
}
