using System;
using System.Collections.Generic;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 3d, the sprint order, in the fight harness (RvrFightWorld): a stand-in player with a gamebot befriended into
    /// his group, in Thidranki. Only the order's own turn runs (the brain stopped), so the walk is the test's. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersSprint667Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public GameBot Bot;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make()
        {
            var scene = new Scene { World = new RvrFightWorld(6677) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 3d flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True);
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            scene.Bot = world.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Runner", "GroupPve");
            Assert.That(world.Place(scene.Bot, region, X - 100, Y), Is.True);
            members.Add(scene.Bot);
            scene.Bot.Group = group;
            Assert.That(scene.Bot.EnterPlayerLedGroup(scene.Player), Is.True);
            world.Tick();
            scene.Bot.Brain?.Stop();
            return scene;
        }

        private static void Turn(Scene scene, int ticks = 3)
        {
            for (int i = 0; i < ticks; i++)
            {
                scene.World.Tick();
                (scene.Bot.Brain as BotBrain)?.GroupOrderSprintTick();
            }
        }

        [Test]
        public void ItSprintsWhileItMovesAndStopsWhenItStandsOrTheOrderEnds()
        {
            using Scene scene = Make();
            GameBot bot = scene.Bot;
            bot.PathTo(new Point3D(X - 2_000, Y, 0), bot.MaxSpeed);
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.False, "control: no order, no sprint");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Sprint, "command", out bool given);
            Assert.That(given, Is.True, reply);
            bot.PathTo(new Point3D(X - 2_000, Y, 0), bot.MaxSpeed);
            Turn(scene);
            Assert.That(bot.IsMoving, Is.True, "precondition: it walks");
            Assert.That(bot.IsSprinting, Is.True, "moving under the order: sprinting");
            bot.StopMoving();
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.False, "standing: off");
            bot.PathTo(new Point3D(X - 2_000, Y + 500, 0), bot.MaxSpeed);
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.True, "moving again: on");
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out _);
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.False, "the order over: off");
        }

        [Test]
        public void BelowTheEnduranceFloorItStops()
        {
            using Scene scene = Make();
            GameBot bot = scene.Bot;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Sprint, "chat", out bool given);
            Assert.That(given, Is.True);
            bot.PathTo(new Point3D(X - 2_000, Y, 0), bot.MaxSpeed);
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.True);
            bot.Endurance = bot.MaxEndurance * (PlayerGroupOrders.SprintFloorPercent - 5) / 100;
            Turn(scene, 1);
            Assert.That(bot.IsSprinting, Is.False, "below 10%: off");
        }

        [Test]
        public void ASprintItStartedOnItsOwnIsLeftAlone()
        {
            using Scene scene = Make();
            GameBot bot = scene.Bot;
            Assert.That(bot.Sprint(true), Is.True, "its own sprint (a retreat)");
            Turn(scene);
            Assert.That(bot.IsSprinting, Is.True, "no order: the tick doesn't touch it");
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make();
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Sprint, "command", out bool given);
            Assert.That(given, Is.True);
            outsider.PathTo(new Point3D(X - 2_000, Y + 300, 0), outsider.MaxSpeed);
            scene.World.Tick();
            (outsider.Brain as BotBrain)?.GroupOrderSprintTick();
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.SprintLeader(outsider), Is.Null);
                Assert.That(outsider.IsSprinting, Is.False);
            });
        }
    }
}
