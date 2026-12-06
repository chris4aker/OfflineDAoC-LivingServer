using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 3b, "CC that target", through the real brains in the fight harness (RvrFightWorld, #520 / #605): a stand-in
    /// player with real gamebots befriended into his group (a Sorcerer with the stand-in mez among them), in Thidranki,
    /// against a Midgard gamebot that only stands there. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersControl667Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252;
        private const int X = 30_000, Y = 30_000;

        private Func<double> _roll;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        public void CertainRolls()
        {
            _roll = CompanionRvrEngage.Roll;
            CompanionRvrEngage.Roll = () => 0.0;
        }

        [TearDown]
        public void RestoreRolls() => CompanionRvrEngage.Roll = _roll;

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public readonly List<GameBot> Group = new();
            public GameBot Enemy;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make(params eCharacterClass[] classes)
        {
            var scene = new Scene { World = new RvrFightWorld(6675) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 3b flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            for (int i = 0; i < classes.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, classes[i], 22, $"Companion{i}", "GroupPve");
                Assert.That(world.Place(bot, region, X - 100 - 40 * i, Y + 40 * i), Is.True, "companion placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
            }
            scene.Enemy = world.NewBot(eRealm.Midgard, eCharacterClass.Healer, 22, "Target", "RvR");
            Assert.That(world.Place(scene.Enemy, region, X + 700, Y), Is.True, "enemy placed");
            world.Tick();
            scene.Enemy.Brain?.Stop();
            scene.Player.TargetObject = scene.Enemy;
            return scene;
        }

        [Test]
        public void TheSorcererMezzesTheTargetAndTheGroupLeavesItAlone()
        {
            using Scene scene = Make(eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Sorcerer, eCharacterClass.Cleric);
            GameBot sorcerer = scene.Group.First(b => b.CharacterClass.ID == (int)eCharacterClass.Sorcerer);
            Assert.That((sorcerer.Brain as BotBrain)?.BestOrderedHold(scene.Enemy), Is.Not.Null, "precondition: the Sorcerer has a mez");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Control, "command", out bool given);
            Assert.That(given, Is.True, reply);
            Assert.That(PlayerGroupOrders.Controller(scene.Player), Is.SameAs(sorcerer), "the mezzer is the caster");
            long mezzedAt = -1, heldFor = 0;
            bool hitWhileHeld = false;
            scene.World.Run(12, _ =>
            {
                if (!scene.Enemy.IsMezzed) return;
                if (mezzedAt < 0) mezzedAt = GameLoop.GameLoopTime;
                heldFor = GameLoop.GameLoopTime - mezzedAt;
                hitWhileHeld |= scene.Group.Any(bot => bot.IsAttacking && bot.TargetObject == scene.Enemy);
            });
            Assert.Multiple(() =>
            {
                Assert.That(mezzedAt, Is.GreaterThanOrEqualTo(0), "the target was mezzed");
                Assert.That(hitWhileHeld, Is.False, "nobody swung at it while it was held");
                Assert.That(heldFor, Is.GreaterThan(3_000), "it stayed held (the group switched off it)");
                Assert.That(CompanionEngagementMode.Allows(scene.Group[0], scene.Enemy), Is.EqualTo(!scene.Enemy.IsMezzed),
                    "the held target is refused, and only while held");
            });
        }

        [Test]
        public void AnAlreadyHeldTargetChangesNothing()
        {
            using Scene scene = Make(eCharacterClass.Sorcerer, eCharacterClass.Armsman);
            scene.Enemy.IsMezzed = true;
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Control, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.StartWith(PlayerGroupOrders.AlreadyHeldLine));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
            });
        }

        [Test]
        public void AGroupThatCannotHoldItSaysSo()
        {
            using Scene scene = Make(eCharacterClass.Armsman, eCharacterClass.Mercenary);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out bool assisting);
            Assert.That(assisting, Is.True);
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Control, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.StartWith(PlayerGroupOrders.NoControlLine));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Assist), "the order before goes on");
            });
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make(eCharacterClass.Sorcerer, eCharacterClass.Armsman);
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Sorcerer, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Control, "command", out bool given);
            Assert.That(given, Is.True);
            scene.Enemy.IsMezzed = true;
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                Assert.That(PlayerGroupOrders.ControlLeader(outsider, out _), Is.Null);
                Assert.That(PlayerGroupOrders.Controls(outsider), Is.False);
                Assert.That(PlayerGroupOrders.ControlSpares(outsider, scene.Enemy), Is.False);
            });
        }
    }
}
