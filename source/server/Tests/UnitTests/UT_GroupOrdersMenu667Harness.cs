using System;
using System.Collections.Generic;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 4, the order menu, in the fight harness (RvrFightWorld): a stand-in player with gamebots befriended into
    /// his group, in Thidranki. A right-click opens the menu on a bot that takes his orders, and a link's whisper gives the
    /// order. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersMenu667Harness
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
            public readonly List<GameBot> Group = new();
            public void Dispose() => World.Dispose();
        }

        private static Scene Make(bool switchOn = true)
        {
            var settings = switchOn ? null : new Dictionary<string, object> { [PlayerGroupOrders.PropertyKey] = false };
            var scene = new Scene { World = new RvrFightWorld(6679, settings) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 4 flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True);
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            eCharacterClass[] classes = [eCharacterClass.Armsman, eCharacterClass.Cleric];
            for (int i = 0; i < classes.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, classes[i], 22, $"Companion{i}", "GroupPve");
                Assert.That(world.Place(bot, region, X - 100, Y + 60 * i), Is.True);
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True);
                scene.Group.Add(bot);
            }
            world.Tick();
            return scene;
        }

        [Test]
        public void ARightClickOpensTheMenuAndALinkGivesTheOrder()
        {
            using Scene scene = Make();
            GameBot bot = scene.Group[0];
            Assert.That(bot.Interact(scene.Player), Is.True, "the menu opens");
            Assert.That(bot.WhisperReceive(scene.Player, "assist"), Is.True, "the [assist] link");
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Assist));
            Assert.That(bot.WhisperReceive(scene.Player, "regroup"), Is.True);
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Regroup), "the next link is the next order");
            Assert.That(bot.WhisperReceive(scene.Player, "camp"), Is.True, "the [camp] call");
            Assert.That(PartyCamp.Camped(scene.Player), Is.True);
            Assert.That(bot.WhisperReceive(scene.Player, "follow"), Is.True, "the [follow] call");
            Assert.That(PartyCamp.Camped(scene.Player), Is.False);
            Assert.That(PlayerGroupOrders.FromMenu(bot, scene.Player, PlayerGroupOrders.MenuLink), Is.True, "[orders] reopens it");
        }

        [Test]
        public void ATargetOrderFromTheMenuAsksForAnEnemy()
        {
            using Scene scene = Make();
            GameBot bot = scene.Group[0];
            scene.Player.TargetObject = bot; // right-clicking the bot selected it
            Assert.That(bot.WhisperReceive(scene.Player, "attack"), Is.True, "the word is still taken as an order");
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None), "no enemy selected: nothing changes");
        }

        [Test]
        public void NoMenuWithTheSwitchOffOrOnABotThatDoesNotTakeHisOrders()
        {
            using (Scene off = Make(switchOn: false))
            {
                Assert.That(PlayerGroupOrders.ShowMenu(off.Group[0], off.Player), Is.False, "switch off");
                Assert.That(PlayerGroupOrders.FromMenu(off.Group[0], off.Player, "assist"), Is.False);
            }
            using Scene scene = Make();
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.ShowMenu(outsider, scene.Player), Is.False, "not in his group");
                Assert.That(PlayerGroupOrders.FromMenu(outsider, scene.Player, "assist"), Is.False);
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
            });
            scene.Group[1].Stance = eBotStance.Passive;
            Assert.That(PlayerGroupOrders.ShowMenu(scene.Group[1], scene.Player), Is.False, "a passive bot keeps to that");
        }

        [Test]
        public void OrdinaryWhispersStayOrdinary()
        {
            using Scene scene = Make();
            Assert.That(PlayerGroupOrders.FromMenu(scene.Group[0], scene.Player, "how are you today"), Is.False);
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
        }
    }
}
