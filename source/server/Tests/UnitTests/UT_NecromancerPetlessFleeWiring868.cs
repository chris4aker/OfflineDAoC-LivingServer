using System.Reflection;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #868 in the fight harness (RvrFightWorld): the brain side of the petless Necromancer's run on a live gamebot. A
    /// Necromancer short of power for its summon loses its pet with an enemy beside it: its retreat turn
    /// (BotBrain.TryHoldRetreat) takes a "necro" plan, still holds that same plan past the 4 s break-contact time while it
    /// stays hunted and short of power, and lets go once it has the power to summon. Every brain is stopped, so only the
    /// retreat turn under test acts. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_NecromancerPetlessFleeWiring868
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 40_000, Y = 40_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private static bool HoldRetreat(BotBrain brain) =>
            (bool)typeof(BotBrain).GetMethod("TryHoldRetreat", Hidden)!.Invoke(brain, null);

        private static long ActiveRetreatId(BotBrain brain) =>
            (long)typeof(BotBrain).GetField("_activeRetreatId", Hidden)!.GetValue(brain);

        private static string PersonalRetreatKind(BotBrain brain)
        {
            object plan = typeof(BotBrain).GetField("_personalRetreat", Hidden)!.GetValue(brain);
            return plan == null ? null : (string)plan.GetType().GetField("Kind")!.GetValue(plan);
        }

        private static void LosePet(GameBot necromancer) =>
            typeof(GameBot).GetMethod("NotePetlessNecromancer", Hidden)!.Invoke(necromancer, [null]);

        [Test]
        public void A_petless_necromancer_runs_until_it_can_summon_again()
        {
            using var world = new RvrFightWorld(8680);
            Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone,
                "#868 petless Necromancer run (rehearsal)");
            GameBot necro = world.NewBot(eRealm.Albion, eCharacterClass.Necromancer, 50, "PetlessNecro");
            var summon = new Spell(new DbSpell
            {
                SpellID = 868_001, Name = "Stand-in Servant", Description = "Stand-in Servant", Type = "SummonNecroPet",
                Target = "Self", Power = 20, CastTime = 3.0,
            }, 50);
            necro.Spells = [summon];
            GameBot hunter = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, "PetHunter");
            Assert.That(world.Place(necro, region, X, Y), Is.True);
            Assert.That(world.Place(hunter, region, X + 300, Y), Is.True);
            foreach (GameBot bot in new[] { necro, hunter })
                bot.Brain?.Stop();
            world.Tick();
            var brain = (BotBrain)necro.Brain;
            int cost = necro.PowerCost(summon);
            Assert.That(necro.MaxMana, Is.GreaterThan(cost), "the stand-in summon is affordable on a full pool");

            void Hunt()
            {
                hunter.MoveTo(region.ID, necro.X + 300, necro.Y, necro.Z, 0);
                necro.attackComponent.AttackerTracker.AddOrUpdate(hunter, true, GameLoop.GameLoopTime + 60_000);
                necro.Mana = 0;
            }

            bool enabled = BotGroupRetreat.Enabled;
            try
            {
                BotGroupRetreat.Enabled = true;
                LosePet(necro);
                Hunt();
                Assert.That(HoldRetreat(brain), Is.True, "petless, hunted and short of power: the run owns the turn");
                long started = ActiveRetreatId(brain);
                Assert.Multiple(() =>
                {
                    Assert.That(started, Is.Not.Zero);
                    Assert.That(PersonalRetreatKind(brain), Is.EqualTo("necro"));
                });

                world.Run(5.0);
                Hunt();
                Assert.That(HoldRetreat(brain), Is.True, "past the 4 s break-contact time, still hunted and short of power");
                Assert.Multiple(() =>
                {
                    Assert.That(PersonalRetreatKind(brain), Is.EqualTo("necro"));
                    Assert.That(ActiveRetreatId(brain), Is.EqualTo(started), "the same plan, not a fresh one every half second");
                });

                Hunt();
                necro.Mana = necro.MaxMana;
                Assert.That(HoldRetreat(brain), Is.False, "the power for its summon: the run ends and pet upkeep resummons");
                Assert.That(ActiveRetreatId(brain), Is.Zero);
            }
            finally
            {
                BotGroupRetreat.Enabled = enabled;
            }
        }
    }
}
