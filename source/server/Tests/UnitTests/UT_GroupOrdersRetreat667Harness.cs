using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 3e, retreat to the keep, through the real brains in the fight harness (RvrFightWorld, #520 / #605): a
    /// stand-in player with real gamebots befriended into his group, in Thidranki, fighting a Midgard gamebot. The region's
    /// keeps are given by the test (the harness has no keep manager). Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersRetreat667Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252;
        private const int X = 30_000, Y = 30_000;
        private static readonly Vector3 Keep = new(X - 4_000, Y, 0);

        private Func<double> _roll;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        public void Keeps()
        {
            _roll = CompanionRvrEngage.Roll;
            CompanionRvrEngage.Roll = () => 0.0;
            PlayerGroupOrders.RetreatKeeps = _ =>
            [
                new PlayerGroupOrders.RetreatKeep("Their Tower", new Vector3(X + 3_000, Y, 0), false, false, 3_000, true),
                new PlayerGroupOrders.RetreatKeep("Our Tower", Keep, true, false, 4_000, true),
            ];
        }

        [TearDown]
        public void Restore()
        {
            CompanionRvrEngage.Roll = _roll;
            PlayerGroupOrders.RetreatKeeps = null;
        }

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public readonly List<GameBot> Group = new();
            public GameBot Enemy;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make()
        {
            var scene = new Scene { World = new RvrFightWorld(6678) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 3e flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True);
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            eCharacterClass[] classes = [eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Cleric];
            for (int i = 0; i < classes.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, classes[i], 22, $"Companion{i}", "GroupPve");
                Assert.That(world.Place(bot, region, X + 100, Y + 60 * i), Is.True);
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True);
                scene.Group.Add(bot);
            }
            scene.Enemy = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 22, "Foe", "RvR");
            Assert.That(world.Place(scene.Enemy, region, X + 250, Y), Is.True);
            world.Tick();
            scene.Enemy.Brain?.Stop();
            scene.Player.TargetObject = scene.Enemy;
            return scene;
        }

        [Test]
        public void TheGroupDropsTheFightAndRunsToOurKeep()
        {
            using Scene scene = Make();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Attack, "command", out bool attacking);
            Assert.That(attacking, Is.True);
            scene.World.Run(3);
            Assert.That(scene.Group.Any(bot => bot.IsAttacking || bot.TargetObject == scene.Enemy), Is.True, "control: they fight");
            int before = (int)scene.Group.Average(bot => Vector2.Distance(new(bot.X, bot.Y), new(Keep.X, Keep.Y)));
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Retreat, "command", out bool given);
            Assert.That(given, Is.True, reply);
            Assert.That(scene.Group.All(bot => PlayerGroupOrders.RetreatFor(bot) is { } r && r.Point == Keep), Is.True,
                "123A: the nearest keep we hold, not theirs");
            scene.World.Run(4);
            int after = (int)scene.Group.Average(bot => Vector2.Distance(new(bot.X, bot.Y), new(Keep.X, Keep.Y)));
            Assert.Multiple(() =>
            {
                Assert.That(scene.Group.Any(bot => bot.IsAttacking && bot.TargetObject == scene.Enemy), Is.False, "they dropped the fight");
                Assert.That(after, Is.LessThan(before - 300), "they ran toward the keep");
                Assert.That(scene.Group.Count(bot => bot.IsSprinting), Is.GreaterThan(0), "sprinting");
            });
        }

        [Test]
        public void NoKeepOfOursChangesNothing()
        {
            using Scene scene = Make();
            PlayerGroupOrders.RetreatKeeps = _ => [new PlayerGroupOrders.RetreatKeep("Theirs", Vector3.Zero, false, false, 1_000, true)];
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Retreat, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.StartWith(PlayerGroupOrders.NoKeepLine));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
            });
        }

        [Test]
        public void TheNextOrderEndsIt()
        {
            using Scene scene = Make();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Retreat, "chat", out bool given);
            Assert.That(given, Is.True);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Regroup, "command", out _);
            Assert.That(scene.Group.Any(bot => PlayerGroupOrders.RetreatFor(bot) != null), Is.False);
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make();
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Retreat, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.That(PlayerGroupOrders.RetreatFor(outsider), Is.Null);
        }
    }
}
