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
    /// #667 step 3a, <c>/order focus</c> through the real gates, on #664's Thidranki scene (RvrFightWorld): a stand-in
    /// player and real gamebots befriended into his group, against enemy Midgard gamebots that only stand there (brains
    /// stopped). The perception rolls are certain (CompanionRvrEngage.Roll = 0). Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrders667FocusHarness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Wizard,
        ];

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
            public readonly List<GameBot> Enemies = new();
            public void Dispose() => World.Dispose();
        }

        /// <param name="enemies">Each enemy's class and distance from the player (toward +X, 60 apart in Y).</param>
        private static Scene Make(bool switchOn, params (eCharacterClass Class, int Distance)[] enemies)
        {
            var settings = switchOn ? null : new Dictionary<string, object> { [PlayerGroupOrders.PropertyKey] = false };
            var scene = new Scene { World = new RvrFightWorld(6673, settings) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 3a flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            for (int i = 0; i < Classes.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, Classes[i], 22, $"Companion{i}", "GroupPve");
                Assert.That(world.Place(bot, region, X - 100 - 40 * i, Y + 40 * i), Is.True, "companion placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
            }
            for (int j = 0; j < enemies.Length; j++)
            {
                GameBot enemy = world.NewBot(eRealm.Midgard, enemies[j].Class, 22, $"Enemy{j}", "RvR");
                Assert.That(world.Place(enemy, region, X + enemies[j].Distance, Y + 60 * j), Is.True, "enemy placed");
                scene.Enemies.Add(enemy);
            }
            world.Tick();
            foreach (GameBot enemy in scene.Enemies)
                enemy.Brain?.Stop();
            foreach (GameBot bot in scene.Group)
                bot.Brain?.Stop();
            return scene;
        }

        private static bool Engaged(Scene scene) => scene.Group.Any(bot => bot.Brain is BotBrain { HasAggro: true });

        [Test]
        public void FocusPicksTheirHealerOverANearerFighter()
        {
            // The Warrior stands 600 away, the Healer 900: the order goes for the healer.
            using Scene scene = Make(true, (eCharacterClass.Warrior, 600), (eCharacterClass.Healer, 900));
            GameBot warrior = scene.Enemies[0], healer = scene.Enemies[1];
            Assert.That(PlayerGroupOrders.FocusTarget(scene.Player), Is.SameAs(healer), "the pick");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.True, reply);
                Assert.That(reply, Does.StartWith("Your group: FOCUS."));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Attack), "it runs as the attack order");
                Assert.That(PlayerGroupOrders.AttackTarget(scene.Player), Is.SameAs(healer));
                Assert.That(PlayerGroupOrders.AttackTarget(scene.Player), Is.Not.SameAs(warrior));
                GameBot fighter = scene.Group.First(bot => !BotPartyRoles.IsSupport(bot));
                Assert.That(PlayerGroupOrders.FocusFor(fighter, out bool applies), Is.SameAs(healer));
                Assert.That(applies, Is.True);
                Assert.That(Engaged(scene), Is.True, "the fighters went for it at once");
            });
        }

        [Test]
        public void TheWordAloneInGroupChatGivesIt()
        {
            using Scene scene = Make(true, (eCharacterClass.Healer, 800));
            Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "focus their healer!"), Is.True);
            Assert.That(PlayerGroupOrders.AttackTarget(scene.Player), Is.SameAs(scene.Enemies[0]));
        }

        [Test]
        public void WithNoHealerInSightNothingChanges()
        {
            using Scene scene = Make(true, (eCharacterClass.Warrior, 600), (eCharacterClass.Berserker, 700));
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out bool assisting);
            Assert.That(assisting, Is.True, "precondition: an order is running");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.Contain("no enemy healer"));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Assist), "the order before goes on");
                Assert.That(Engaged(scene), Is.False, "nobody was sent in");
                Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "focus"), Is.False, "the word changes nothing either");
            });
        }

        [Test]
        public void AHealerOutsideTheBoundIsNotPicked()
        {
            // /aggressive's bound is 2,000 from the player.
            using Scene scene = Make(true, (eCharacterClass.Healer, CompanionRvrEngage.AggressiveBound + 400));
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.That(given, Is.False);
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
        }

        [Test]
        public void AHealerUnderTheirGuardsIsNotPicked()
        {
            // Review of #937: the bots choose this target, so the #664 pick's rule holds: never under hostile guards.
            using Scene scene = Make(true, (eCharacterClass.Healer, 900));
            Assert.That(PlayerGroupOrders.FocusTarget(scene.Player), Is.SameAs(scene.Enemies[0]), "control: picked without the guard");
            RvrFightRehearsal.RehearsalLord guard = RvrFightRehearsal.RehearsalLord.Make(scene.Region);
            guard.Realm = eRealm.Midgard;
            guard.Level = 30;
            Assert.That(scene.World.Place(guard, scene.Region, X + 1_000, Y), Is.True, "guard placed, 100 past the healer");
            guard.Brain?.Stop();
            // The region's object index takes the guard in over a few ticks (as the #664 harness's ObserveFor).
            for (int i = 0; i < 2 * RvrFightWorld.TicksPerSecond; i++)
                scene.World.Tick();
            Assert.That(scene.Enemies[0].GetNPCsInRadius(2_100).Contains(guard), Is.True, "precondition: the guard is seen near the healer");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.FocusTarget(scene.Player), Is.Null,
                    $"no pick under the guards (guard alive={guard.IsAlive} state={guard.ObjectState} brain={guard.Brain?.GetType().Name} " +
                    $"aggro={(guard.Brain as DOL.AI.Brain.IOldAggressiveBrain)?.AggroRange} near={scene.Enemies[0].GetNPCsInRadius(2_100).Contains(guard)})");
                Assert.That(given, Is.False, reply);
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
                Assert.That(Engaged(scene), Is.False, "nobody was sent in");
            });
        }

        [Test]
        public void OnDefensiveTheBoundIsAThousand()
        {
            using Scene scene = Make(true, (eCharacterClass.Healer, 1_500));
            Assert.That(PlayerGroupOrders.FocusTarget(scene.Player), Is.SameAs(scene.Enemies[0]), "control: /aggressive's 2,000");
            CompanionEngagementMode.Set(scene.Player, defensive: true);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False, "1,500 is past /defensive's 1,000");
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
            });
        }

        [Test]
        public void WithTheSwitchOffFocusIsNoOrder()
        {
            using Scene scene = Make(false, (eCharacterClass.Healer, 800));
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.Contain("turned off"));
                Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "focus"), Is.False, "ordinary chat");
                Assert.That(Engaged(scene), Is.False);
            });
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make(true, (eCharacterClass.Warrior, 600), (eCharacterClass.Healer, 900));
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X + 200, Y + 300), Is.True);
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Focus, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                Assert.That(PlayerGroupOrders.FocusFor(outsider, out bool applies), Is.Null);
                Assert.That(applies, Is.False);
                Assert.That(PlayerGroupOrders.LetsThrough(outsider, scene.Enemies[1]), Is.False);
                Assert.That(outsider.Brain is BotBrain { HasAggro: true }, Is.False, "the outsider was not sent in");
            });
        }
    }
}
