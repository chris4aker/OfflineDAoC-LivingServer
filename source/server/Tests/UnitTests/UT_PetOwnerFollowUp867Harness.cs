using System.Collections.Concurrent;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #867 through the real BotBrain (the #1069 review): real gamebots in the fight harness (RvrFightWorld). A Midgard
    /// Berserker fought an Albion Necromancer's pet; the pet is dead and the Necromancer stands nearby, never having hit
    /// the Berserker, so it is not on the Berserker's list. The Necromancer must be the next pick, in the same turn.
    /// Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_PetOwnerFollowUp867Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private sealed class Scene
        {
            public RvrFightWorld World;
            public GameBot Subject;
            public GameBot Necromancer;
            public GameNPC Servant;
            public BotBrain Brain => (BotBrain)Subject.Brain;
        }

        /// <summary>The Necromancer <paramref name="necromancerDistance"/> from the Berserker; its pet, already dead, between them.</summary>
        private static Scene Make(int necromancerDistance)
        {
            var world = new RvrFightWorld(867, RvrFightRehearsal.Repeatable);
            try
            {
                Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone,
                    "#867 flat field (rehearsal)");
                var scene = new Scene { World = world };
                scene.Subject = world.NewBot(eRealm.Midgard, eCharacterClass.Berserker, 50, "Subject");
                Assert.That(world.Place(scene.Subject, region, X, Y), Is.True, "subject placed");
                scene.Necromancer = world.NewBot(eRealm.Albion, eCharacterClass.Necromancer, 50, "Necromancer");
                Assert.That(world.Place(scene.Necromancer, region, X + necromancerDistance, Y), Is.True, "necromancer placed");
                scene.Servant = new GameNPC { Name = "zombie servant", Level = 50, Realm = eRealm.Albion };
                scene.Servant.SetOwnBrain(new NecromancerPetBrain(scene.Necromancer));
                Assert.That(world.Place(scene.Servant, region, X + 150, Y), Is.True, "servant placed");
                world.Tick(); // the zones file what was placed

                // The Berserker fought the pet (as group defense adds it: the pet only), then the pet died.
                scene.Brain.ForceAddToAggroList(scene.Servant, 900);
                scene.Servant.Health = 0;
                Assert.That(scene.Servant.IsAlive, Is.False, "the pet is dead");
                Assert.That(Listed(scene, scene.Necromancer), Is.False, "the Necromancer never hit the Berserker");
                return scene;
            }
            catch
            {
                world.Dispose();
                throw;
            }
        }

        private static bool Listed(Scene scene, GameLiving living) =>
            ((ConcurrentDictionary<GameLiving, BotBrain.AggroAmount>)typeof(BotBrain)
                .GetProperty("AggroList", Hidden)!.GetValue(scene.Brain))!.ContainsKey(living);

        private static GameLiving Pick(Scene scene) => (GameLiving)typeof(BotBrain)
            .GetMethod("CleanUpAggroListAndGetHighestModifiedThreat", Hidden)!.Invoke(scene.Brain, null);

        [Test]
        public void TheDeadPetsOwnerIsThePickInTheSameTurn()
        {
            Scene scene = Make(400);
            using (scene.World)
            {
                Assert.That(Pick(scene), Is.SameAs(scene.Necromancer));
                Assert.That(Listed(scene, scene.Servant), Is.False, "the dead pet left the list");
                Assert.That(Listed(scene, scene.Necromancer), Is.True);
            }
        }

        [Test]
        public void AnOwnerBeyondTheAggroListsReachIsNotChased()
        {
            Scene scene = Make(BotBrain.MAX_AGGRO_LIST_DISTANCE + 1_000);
            using (scene.World)
            {
                Assert.That(Pick(scene), Is.Null);
                Assert.That(Listed(scene, scene.Necromancer), Is.False);
            }
        }

        [Test]
        public void TheAggroStateDoesNotEndWhenTheDeadPetWasOnlyTheTarget()
        {
            // A companion on its leader's target fought the pet without holding it on its list.
            Scene scene = Make(400);
            using (scene.World)
            {
                BotBrain brain = scene.Brain;
                brain.ClearAggroList();
                brain.FSM.SetCurrentState(eFSMStateType.AGGRO);
                scene.Subject.TargetObject = scene.Servant;
                Assert.That(brain.HasAggro, Is.False, "nothing on the list but the dead target");

                brain.FSM.GetCurrentState().Think();

                Assert.That(brain.FSM.GetCurrentState(), Is.SameAs(brain.FSM.GetState(eFSMStateType.AGGRO)),
                    "the bot stays in the fight");
                Assert.That(Listed(scene, scene.Necromancer), Is.True, "the Necromancer took the pet's place");
            }
        }
    }
}
