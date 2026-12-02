using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;
using F = DOL.GS.CompanionRvrFormation;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 2b, kite back, through the real gates in the fight harness (RvrFightWorld, #520 / #605) on #665's scene: a
    /// stand-in player with real gamebots befriended into his group, in Thidranki (region 252) or a PvE region, against an
    /// enemy Midgard Berserker that stands 500 in front of him. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersKite667Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252, PveRegion = 665;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Wizard,
            eCharacterClass.Theurgist,
        ];

        private Func<double> _roll;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        public void CertainRolls()
        {
            _roll = CompanionRvrEngage.Roll;
            CompanionRvrEngage.Roll = () => 0.0;
            PlayerGroupOrders.KiteKeeps = _ => [];
            // The stand-in navmesh has no grounded walk: the proof is the straight line on its flat floor.
            F.ProveWalk = (bot, spot) =>
            {
                var from = new Vector2(bot.X, bot.Y);
                float length = Vector2.Distance(from, spot);
                if (length < RvrPositioning.SlotTolerance) return null;
                Vector2 to = length > RvrPositioning.MaxWalk ? from + (spot - from) / length * RvrPositioning.MaxWalk : spot;
                return new Vector3(to.X, to.Y, 0);
            };
        }

        [TearDown]
        public void RestoreRolls()
        {
            CompanionRvrEngage.Roll = _roll;
            F.ProveWalk = null;
            PlayerGroupOrders.KiteKeeps = null;
        }

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public readonly List<GameBot> Group = new();
            public GameBot Melee;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make(ushort regionId, bool enemy = true)
        {
            var scene = new Scene { World = new RvrFightWorld(6672) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(regionId, regionId, "#667 kite field (rehearsal)");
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
                double angle = 2 * Math.PI * i / Classes.Length;
                Assert.That(world.Place(bot, region, X + (int)(80 * Math.Cos(angle)), Y + (int)(80 * Math.Sin(angle))), Is.True);
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
            }
            if (enemy)
            {
                scene.Melee = world.NewBot(eRealm.Midgard, eCharacterClass.Berserker, 22, "Berserk", "RvR");
                Assert.That(world.Place(scene.Melee, region, X + 500, Y), Is.True, "enemy placed");
            }
            world.Tick();
            scene.Melee?.Brain?.Stop();
            // #972: in that tick the group's brains set off for their follow-formation slots, whose offsets come from
            // string.GetHashCode of the bot's name (AutonomousFormation.For): a different walk in every test process, so
            // the kite started from another layout each run, and now and then one where a caster opened too little gap.
            // The scene starts every run from the ring it was placed on.
            foreach (GameBot bot in scene.Group)
            {
                bot.Brain?.Stop();
                if (bot.IsMoving)
                    bot.StopMoving();
            }
            for (int i = 0; i < scene.Group.Count; i++)
            {
                double angle = 2 * Math.PI * i / Classes.Length;
                GameBot bot = scene.Group[i];
                Assert.That((bot.X, bot.Y, bot.IsMoving), Is.EqualTo((X + (int)(80 * Math.Cos(angle)), Y + (int)(80 * Math.Sin(angle)), false)),
                    $"{bot.Name} stands still on its ring spot when the scene starts (#972)");
            }
            return scene;
        }

        private static GameBot Of(Scene scene, eCharacterClass characterClass) =>
            scene.Group.First(b => b.CharacterClass?.ID == (int)characterClass);

        /// <summary>Only the formation turns run (brains stopped), as UT_CompanionRvrFormation665 does.</summary>
        private static void Turns(Scene scene, double seconds, Action<Scene> each = null)
        {
            foreach (GameBot bot in scene.Group)
                bot.Brain?.Stop();
            for (int i = 0; i < (int)(seconds * RvrFightWorld.TicksPerSecond); i++)
            {
                scene.World.Tick();
                foreach (GameBot bot in scene.Group)
                {
                    CompanionPvpEngagement.Observe(bot);
                    if (bot.Brain is BotBrain brain && !brain.TryCompanionFormationMove(scene.Melee))
                        brain.TryCompanionFormationSupport();
                }
                each?.Invoke(scene);
            }
        }

        private static string Picture(Scene scene) => string.Join("\n", scene.Group.Select(bot =>
            $"{bot.Name} {(eCharacterClass)bot.CharacterClass.ID} at=({bot.X},{bot.Y}) fromPlayer={bot.GetDistanceTo(scene.Player)} " +
            $"fromMelee={bot.GetDistanceTo(scene.Melee)} attacking={bot.IsAttacking} kites={PlayerGroupOrders.Kites(bot)}"));

        [Test]
        public void CastersAndHealersOpenTheGapWithinTheBoundAndMeleeScreen()
        {
            using Scene scene = Make(Thidranki);
            GameBot wizard = Of(scene, eCharacterClass.Wizard), cleric = Of(scene, eCharacterClass.Cleric);
            int wizardBefore = wizard.GetDistanceTo(scene.Melee), clericBefore = cleric.GetDistanceTo(scene.Melee);
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Kite, "command", out bool given);
            Assert.That(given, Is.True, reply);
            int farthest = 0;
            Turns(scene, 12, s => farthest = Math.Max(farthest, s.Group.Max(bot => bot.GetDistanceTo(s.Player))));
            GameBot armsman = Of(scene, eCharacterClass.Armsman);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Kite), "the order still runs");
                Assert.That(wizard.GetDistanceTo(scene.Melee), Is.GreaterThan(wizardBefore + 150), "the caster opened the gap\n" + Picture(scene));
                Assert.That(cleric.GetDistanceTo(scene.Melee), Is.GreaterThan(clericBefore + 150), "the healer opened the gap\n" + Picture(scene));
                Assert.That(farthest, Is.LessThanOrEqualTo(PlayerGroupOrders.KiteBound + (int)RvrPositioning.SlotTolerance),
                    "no leg ran past the player's bound\n" + Picture(scene));
                Assert.That(armsman.IsAttacking, Is.False, "the tank holds the screen instead of chasing");
                Assert.That(armsman.GetDistanceTo(scene.Melee), Is.GreaterThan(armsman.MeleeAttackRange), "it didn't run in\n" + Picture(scene));
            });
        }

        [Test]
        public void WithoutTheOrderNobodyKites()
        {
            using Scene scene = Make(Thidranki);
            Turns(scene, 2);
            Assert.That(scene.Group.Any(PlayerGroupOrders.Kites), Is.False);
        }

        [Test]
        public void TheNextOrderEndsIt()
        {
            using Scene scene = Make(Thidranki);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Kite, "chat", out bool given);
            Assert.That(given, Is.True);
            Assert.That(scene.Group.All(PlayerGroupOrders.Kites), Is.True, "every obeying bot kites");
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out _);
            Assert.That(scene.Group.Any(PlayerGroupOrders.Kites), Is.False);
        }

        [Test]
        public void OutsideTheWarZonesItAnswersItOnlyWorksThere()
        {
            using Scene scene = Make(PveRegion);
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Kite, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Is.EqualTo(PlayerGroupOrders.OnlyThere));
                Assert.That(scene.Group.Any(PlayerGroupOrders.Kites), Is.False);
            });
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make(Thidranki);
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Kite, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                Assert.That(PlayerGroupOrders.Kites(outsider), Is.False);
                Assert.That(F.Applies(outsider, scene.Player), Is.False);
            });
        }
    }
}
