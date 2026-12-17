using System.Reflection;
using DOL.AI.Brain;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1247 (part of #1073), follow-ups A and B of the re-check of #1240: an earlier archer that holds a personal retreat does not hold a
    /// later archer's True Sight back (its think ends before the realm actives), and <see cref="BotBrain.RetreatHeld"/> says what the think does:
    /// a retreat is active AND the bot is not on a stable-master route (<c>BotBrain.Think</c>: <c>IsOnStableMasterRoute == false &amp;&amp; TryHoldRetreat()</c>).
    /// Real gamebots of one group in the rehearsal world (<see cref="TrueSightStagger1239"/>), the real
    /// <see cref="AutonomousBotRealmAbilities.UseActives"/> for the later archer. The retreat is the brain's own state (its active retreat id, as
    /// <c>BeginRetreat</c> leaves it). Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrRetreatHeld1247
    {
        private const int Seed = 1247;
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly RvrCounterPlan Stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);

        /// <summary>The state a brain holds while its think runs a retreat (what BeginRetreat sets); 0 ends it.</summary>
        private static void SetRetreat(GameBot bot, long id) =>
            typeof(BotBrain).GetField("_activeRetreatId", Hidden)!.SetValue((BotBrain)bot.Brain, id);

        private static void SetStableRoute(GameBot bot, bool on) =>
            typeof(GameBot).GetProperty(nameof(GameBot.IsOnStableMasterRoute))!.SetValue(bot, on);

        private static bool Held(GameBot bot) => ((BotBrain)bot.Brain).RetreatHeld;

        [Test]
        public void An_earlier_archer_in_a_personal_retreat_does_not_hold_the_next_back_and_one_that_is_not_does()
        {
            using var control = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            control.LookTogether(1);
            bool heldByReady = !control.Running(1);
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            SetRetreat(world.Archers[0], 777);
            Assert.That(Held(world.Archers[0]), Is.True, "control: the first archer's think holds the retreat");
            world.LookTogether(1);
            Assert.Multiple(() =>
            {
                Assert.That(heldByReady, Is.True, "control: an earlier archer that would fire holds the later one");
                Assert.That(world.Running(1), Is.True, "the first archer's think ends before the actives, so the second is not held back");
                Assert.That(world.Running(0), Is.False);
                Assert.That(world.Errors + control.Errors, Is.Zero);
            });
        }

        [Test]
        public void A_retreat_id_on_a_bot_on_a_stable_master_route_is_not_a_held_retreat_its_think_reaches_the_actives()
        {
            using var world = new TrueSightStagger1239(Seed, 2, Stealth, assassin: false);
            GameBot first = world.Archers[0];
            SetRetreat(first, 777);
            SetStableRoute(first, true);
            Assert.Multiple(() =>
            {
                Assert.That(((BotBrain)first.Brain).RetreatHeld, Is.False, "a retreat is active but the bot is on a stable route: the think passes it");
                SetStableRoute(first, false);
                Assert.That(((BotBrain)first.Brain).RetreatHeld, Is.True, "off the route: held");
                SetRetreat(first, 0);
                Assert.That(((BotBrain)first.Brain).RetreatHeld, Is.False, "no retreat: not held");
                SetStableRoute(first, true);
                Assert.That(((BotBrain)first.Brain).RetreatHeld, Is.False, "on a route with no retreat: not held");
            });
            // the later archer: the first one boarded with its retreat id still set, so it reaches the actives and holds the second back
            SetRetreat(first, 777);
            world.LookTogether(1);
            Assert.Multiple(() =>
            {
                Assert.That(world.Running(1), Is.False, "the boarded first archer would fire, so it holds the second back, as in its own think");
                Assert.That(world.Errors, Is.Zero);
            });
        }
    }
}
