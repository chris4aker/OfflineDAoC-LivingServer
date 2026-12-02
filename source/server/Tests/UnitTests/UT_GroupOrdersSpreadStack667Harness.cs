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
    /// #667 step 2a, spread out / stack up, through the real gates in the fight harness (RvrFightWorld, #520 / #605) on
    /// #665's scene: a stand-in player with real gamebots befriended into his group (two Clerics among them), in Thidranki
    /// (region 252) or a PvE region, against enemy Midgard gamebots that only stand there. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersSpreadStack667Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252, PveRegion = 665;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Cleric,
            eCharacterClass.Wizard, eCharacterClass.Theurgist, eCharacterClass.Cabalist,
        ];
        private static readonly eCharacterClass[] EnemyClasses =
        [
            eCharacterClass.Warrior, eCharacterClass.Healer, eCharacterClass.Runemaster, eCharacterClass.Berserker,
            eCharacterClass.Hunter, eCharacterClass.Shaman, eCharacterClass.Thane, eCharacterClass.Spiritmaster,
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
        public void RestoreRolls()
        {
            CompanionRvrEngage.Roll = _roll;
            F.ProveWalk = null;
        }

        /// <summary>As UT_CompanionRvrFormation665: the walk's proof is the straight line on the stand-in's flat floor.</summary>
        private static void FlatProof() => F.ProveWalk = (bot, spot) =>
        {
            var from = new Vector2(bot.X, bot.Y);
            float length = Vector2.Distance(from, spot);
            if (length < RvrPositioning.SlotTolerance) return null;
            Vector2 to = length > RvrPositioning.MaxWalk ? from + (spot - from) / length * RvrPositioning.MaxWalk : spot;
            return new Vector3(to.X, to.Y, 0);
        };

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public readonly List<GameBot> Group = new();
            public readonly List<GameBot> Enemies = new();
            public void Dispose() => World.Dispose();
        }

        /// <summary>The companions stand on a ring of 80 around the player (bunched: every two within a mez of each other).</summary>
        private static Scene Make(ushort regionId, bool enemies, bool formationSwitch = true)
        {
            var settings = formationSwitch ? null : new Dictionary<string, object> { [F.PropertyKey] = false };
            var scene = new Scene { World = new RvrFightWorld(667, settings) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(regionId, regionId, "#667 flat field (rehearsal)");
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
                Assert.That(world.Place(bot, region, X + (int)(80 * Math.Cos(angle)), Y + (int)(80 * Math.Sin(angle))), Is.True,
                    "companion placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
            }
            if (enemies)
                for (int j = 0; j < EnemyClasses.Length; j++)
                {
                    GameBot enemy = world.NewBot(eRealm.Midgard, EnemyClasses[j], 22, $"Enemy{j}", "RvR");
                    Assert.That(world.Place(enemy, region, X + 1_200, Y - 210 + 60 * j), Is.True, "enemy placed");
                    scene.Enemies.Add(enemy);
                }
            world.Tick();
            foreach (GameBot enemy in scene.Enemies)
                enemy.Brain?.Stop();
            return scene;
        }

        private static List<GameBot> Healers(Scene scene) =>
            scene.Group.Where(b => b.CharacterClass?.ID == (int)eCharacterClass.Cleric).ToList();

        /// <summary>Only the formation turn runs (brains stopped), as UT_CompanionRvrFormation665 does.</summary>
        private static void FormationTurns(Scene scene, double seconds)
        {
            foreach (GameBot bot in scene.Group)
                bot.Brain?.Stop();
            for (int i = 0; i < (int)(seconds * RvrFightWorld.TicksPerSecond); i++)
            {
                scene.World.Tick();
                foreach (GameBot bot in scene.Group)
                {
                    CompanionPvpEngagement.Observe(bot);
                    (bot.Brain as BotBrain)?.TryCompanionFormationSupport();
                }
            }
        }

        private static string Picture(Scene scene) => string.Join("\n", scene.Group.Select(bot =>
            $"{bot.Name} {(eCharacterClass)bot.CharacterClass.ID} at=({bot.X},{bot.Y}) fromPlayer={bot.GetDistanceTo(scene.Player)} " +
            $"state={(bot.Brain as BotBrain)?.FSM?.GetCurrentState()?.StateType} moving={bot.IsMoving} applies={F.Applies(bot, scene.Player)}"));

        [Test]
        public void ControlWithoutAnOrderNoEnemyMeansNoFormation()
        {
            using Scene scene = Make(Thidranki, enemies: false);
            FlatProof();
            FormationTurns(scene, 10);
            List<GameBot> healers = Healers(scene);
            Assert.That(F.Read(scene.Player, GameLoop.GameLoopTime), Is.Null, "no enemy, no fight read");
            Assert.That(healers[0].GetDistanceTo(healers[1]), Is.LessThan((int)RvrPositioning.MezSpread), "still bunched");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SpreadPlacesTheHealersApartBeforeContact(bool formationSwitch)
        {
            // Forced on for the order: before contact, and with the formation's own switch off.
            using Scene scene = Make(Thidranki, enemies: false, formationSwitch);
            FlatProof();
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Spread, "command", out bool given);
            Assert.That(given, Is.True, reply);
            Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Spread));
            FormationTurns(scene, 15);
            List<GameBot> healers = Healers(scene);
            Assert.Multiple(() =>
            {
                Assert.That(F.Read(scene.Player, GameLoop.GameLoopTime), Is.Not.Null, "the formation is laid with no enemy in sight");
                Assert.That(healers[0].GetDistanceTo(healers[1]), Is.GreaterThan((int)RvrPositioning.MezSpread - 60),
                    "the two healers stand more than a mez apart\n" + Picture(scene));
                foreach (GameBot bot in scene.Group)
                    Assert.That(bot.GetDistanceTo(scene.Player), Is.LessThanOrEqualTo(F.PlayerBound + (int)RvrPositioning.SlotTolerance),
                        $"{bot.Name} stays within the bound");
            });
        }

        [Test]
        public void SpreadEndingGivesTheFormationItsOwnRuleBack()
        {
            using Scene scene = Make(Thidranki, enemies: false, formationSwitch: false);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Spread, "command", out _);
            Assert.That(scene.Group.All(bot => F.Applies(bot, scene.Player)), Is.True, "on under the order");
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out bool given);
            Assert.That(given, Is.True, "the next order ends spread");
            Assert.Multiple(() =>
            {
                Assert.That(scene.Group.Any(bot => F.Applies(bot, scene.Player)), Is.False, "the switch is off again");
                Assert.That(F.Read(scene.Player, GameLoop.GameLoopTime), Is.Null, "no forced read without an enemy");
            });
        }

        [Test]
        public void StackHoldsEveryBotCloseInAFightAndWinsOverTheFormationsHold()
        {
            // Control: without the order the group's own pick (#664) opens the fight and the backline spreads (#665).
            // Only the formation turn runs here (as the spread tests): with the full brains the healers may still be on
            // their follow when the control is read (CI, #938), which says nothing about the formation.
            using (Scene control = Make(Thidranki, enemies: true))
            {
                FlatProof();
                FormationTurns(control, 15);
                List<GameBot> spread = Healers(control);
                Assert.That(spread[0].GetDistanceTo(spread[1]), Is.GreaterThan((int)RvrPositioning.MezSpread - 60),
                    "control: the formation spreads the healers\n" + Picture(control));
            }
            using Scene scene = Make(Thidranki, enemies: true);
            FlatProof();
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Stack, "chat", out bool given);
            Assert.That(given, Is.True, reply);
            int farthest = 0;
            scene.World.Run(15, _ =>
            {
                if (PlayerGroupOrders.Current(scene.Player) == GroupOrder.Stack)
                    farthest = Math.Max(farthest, scene.Group.Max(bot => bot.GetDistanceTo(scene.Player)));
            });
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Stack), "the order still runs");
                foreach (GameBot bot in scene.Group)
                {
                    Assert.That(bot.GetDistanceTo(scene.Player), Is.LessThanOrEqualTo(PlayerGroupOrders.StackRadius),
                        $"{bot.Name} holds within 150\n" + Picture(scene));
                    Assert.That(F.Applies(bot, scene.Player), Is.False, $"{bot.Name}: the formation is off under stack");
                    Assert.That((bot.Brain as BotBrain)?.CompanionFormationHolds(), Is.False, $"{bot.Name}: no back-member hold");
                }
                Assert.That(farthest, Is.LessThanOrEqualTo(PlayerGroupOrders.StackRadius + (int)RvrPositioning.SlotTolerance),
                    "nobody left the stack during the order\n" + Picture(scene));
            });
        }

        [Test]
        public void StacksGateKeepsFightersInAndLetsCastersCastAndEndsWithTheOrder()
        {
            using Scene scene = Make(Thidranki, enemies: true);
            foreach (GameBot bot in scene.Group)
                bot.Brain?.Stop();
            GameBot fighter = scene.Group.First(b => b.CharacterClass.ID == (int)eCharacterClass.Armsman);
            GameBot caster = scene.Group.First(b => b.CharacterClass.ID == (int)eCharacterClass.Wizard);
            GameBot enemy = scene.World.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 22, "Near", "RvR");
            Assert.That(scene.World.Place(enemy, scene.Region, X + 600, Y), Is.True, "enemy placed 600 from the player");
            scene.World.Tick();
            enemy.Brain?.Stop();
            Assert.That(CompanionEngagementMode.Allows(fighter, enemy), Is.True, "control: without the order it may go");
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Stack, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(CompanionEngagementMode.Restricts(fighter), Is.True, "the brain drops what the stack refuses");
                Assert.That(CompanionEngagementMode.Allows(fighter, enemy), Is.False, "a fighter doesn't run out 600");
                Assert.That(CompanionEngagementMode.Allows(caster, enemy), Is.True, "a caster casts from the stack");
                Assert.That(CompanionEngagementMode.Allows(fighter, scene.Player), Is.True, "a friend is never refused");
            });
            PlayerGroupOrders.Cancel(scene.Player, "stance");
            Assert.That(CompanionEngagementMode.Allows(fighter, enemy), Is.True, "the order over: as before");
        }

        [TestCase(GroupOrder.Spread)]
        [TestCase(GroupOrder.Stack)]
        public void OutsideTheWarZonesTheOrderAnswersItOnlyWorksThere(GroupOrder order)
        {
            using Scene scene = Make(PveRegion, enemies: false);
            string reply = PlayerGroupOrders.Give(scene.Player, order, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Is.EqualTo(PlayerGroupOrders.OnlyThere));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
                Assert.That(scene.Group.Any(bot => F.Applies(bot, scene.Player)), Is.False, "PvE is unchanged");
            });
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make(Thidranki, enemies: true);
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Armsman, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            scene.World.Tick();
            foreach (GroupOrder order in new[] { GroupOrder.Spread, GroupOrder.Stack })
            {
                PlayerGroupOrders.Give(scene.Player, order, "command", out bool given);
                Assert.That(given, Is.True, order.ToString());
                Assert.Multiple(() =>
                {
                    Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                    Assert.That(PlayerGroupOrders.Stacks(outsider), Is.False);
                    Assert.That(PlayerGroupOrders.StackMayFight(outsider, scene.Enemies[0]), Is.True);
                    Assert.That(F.Applies(outsider, scene.Player), Is.False, "not in his group: no formation");
                    Assert.That(CompanionEngagementMode.Restricts(outsider), Is.False);
                });
            }
        }
    }
}
