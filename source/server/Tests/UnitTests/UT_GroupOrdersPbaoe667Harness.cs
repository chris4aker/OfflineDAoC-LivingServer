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
    /// #667 step 2c, the PBAoE order, through the real brains in the fight harness (RvrFightWorld, #520 / #605): a stand-in
    /// player with real gamebots befriended into his group (two of them with the stand-in point blank bomb), in Thidranki,
    /// against a pile of three Midgard gamebots that only stand there, one of them mezzed. The mezzed one vetoes every blast
    /// but the order's first bomb (121A), though the bots' own rule spares it while its pile-mates are free. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersPbaoe667Harness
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
            public readonly List<GameBot> Bombers = new();
            public readonly List<GameBot> Pile = new();
            public void Dispose() => World.Dispose();
        }

        private static Scene Make(bool bombers = true)
        {
            var scene = new Scene { World = new RvrFightWorld(6674) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 2c flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            eCharacterClass[] classes = [eCharacterClass.Armsman, eCharacterClass.Cleric, eCharacterClass.Wizard, eCharacterClass.Theurgist];
            for (int i = 0; i < classes.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, classes[i], 22, $"Companion{i}", "GroupPve");
                Assert.That(world.Place(bot, region, X - 100 - 40 * i, Y + 40 * i), Is.True, "companion placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
                if (bombers && classes[i] is eCharacterClass.Wizard or eCharacterClass.Theurgist)
                {
                    RvrFightKits.AddBomb(bot);
                    scene.Bombers.Add(bot);
                }
            }
            eCharacterClass[] pile = [eCharacterClass.Warrior, eCharacterClass.Healer, eCharacterClass.Runemaster];
            for (int j = 0; j < pile.Length; j++)
            {
                GameBot enemy = world.NewBot(eRealm.Midgard, pile[j], 22, $"Pile{j}", "RvR");
                Assert.That(world.Place(enemy, region, X + 700 + 40 * j, Y + 50 * (j - 1)), Is.True, "enemy placed");
                scene.Pile.Add(enemy);
            }
            world.Tick();
            foreach (GameBot enemy in scene.Pile)
                enemy.Brain?.Stop();
            scene.Pile[1].IsMezzed = true; // the mezzed one of the pile (its own brain is stopped, so it stays so)
            scene.Player.TargetObject = scene.Pile[0];
            return scene;
        }

        private static bool CastingBomb(GameBot bot) =>
            bot.IsCasting && bot.CurrentSpellHandler?.Spell?.ID == RvrFightKits.BombId;

        /// <summary>Runs the world; returns when each bot first began a bomb (ms from the start, or -1) and where it stood.</summary>
        private static Dictionary<GameBot, (long At, int FromPile)> Run(Scene scene, double seconds)
        {
            var first = scene.Group.ToDictionary(bot => bot, _ => (At: -1L, FromPile: -1));
            long start = GameLoop.GameLoopTime;
            scene.World.Run(seconds, _ =>
            {
                scene.Pile[1].IsMezzed = scene.Pile[1].IsAlive; // keep the sleeper asleep until hit (the veto is what's tested)
                foreach (GameBot bot in scene.Group)
                    if (first[bot].At < 0 && CastingBomb(bot))
                        first[bot] = (GameLoop.GameLoopTime - start, bot.GetDistanceTo(scene.Pile[1]));
            });
            return first;
        }

        [Test]
        public void TwoBombersWalkInAndBombTheMezzedPileTogether()
        {
            using Scene scene = Make();
            Assert.That(scene.Bombers.All(bot => (bot.Brain as BotBrain)?.IsOrderBomber() == true), Is.True, "precondition: two bombers");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True, reply);
            var first = Run(scene, 15);
            string picture = string.Join("\n", first.Select(kv => $"{kv.Key.Name} {(eCharacterClass)kv.Key.CharacterClass.ID} " +
                $"bomb at {kv.Value.At} ms, {kv.Value.FromPile} from the sleeper; now {kv.Key.GetDistanceTo(scene.Pile[1])}"));
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                {
                    Assert.That(first[bomber].At, Is.GreaterThanOrEqualTo(0), $"{bomber.Name} bombed, the mezzed one in reach\n" + picture);
                    Assert.That(first[bomber].FromPile, Is.LessThanOrEqualTo(350), $"{bomber.Name} walked in first\n" + picture);
                }
                long[] at = scene.Bombers.Select(b => first[b].At).ToArray();
                if (at.All(t => t >= 0))
                    Assert.That(Math.Abs(at[0] - at[1]), Is.LessThanOrEqualTo(RvrBombPlan.SyncHoldMilliseconds + 1_000),
                        "together: the first held for the other\n" + picture);
            });
        }

        /// <summary>How many bombs each bomber began in <paramref name="seconds"/> (the sleeper kept asleep throughout).</summary>
        private static Dictionary<GameBot, int> CountBombs(Scene scene, double seconds)
        {
            var count = scene.Bombers.ToDictionary(bot => bot, _ => 0);
            var casting = scene.Bombers.ToDictionary(bot => bot, _ => false);
            scene.World.Run(seconds, _ =>
            {
                scene.Pile[1].IsMezzed = scene.Pile[1].IsAlive;
                foreach (GameBot bot in scene.Bombers)
                {
                    bool now = CastingBomb(bot);
                    if (now && !casting[bot])
                        count[bot]++;
                    casting[bot] = now;
                }
            });
            return count;
        }

        [Test]
        public void WithoutTheLiftNobodyBombsTheMezzedPile()
        {
            // 121A's lift is the only way through: a bomber whose order has no lift left (as after its first bomb) walks in
            // and bombs nothing while one of the pile sleeps, by the order's step or any other casting path (review of #950).
            using Scene scene = Make();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            scene.World.Run(1, _ => scene.Pile[1].IsMezzed = scene.Pile[1].IsAlive);
            FieldInfo givenAt = typeof(BotBrain).GetField("_orderBombGivenAt", Hidden);
            FieldInfo done = typeof(BotBrain).GetField("_orderBombDone", Hidden);
            foreach (GameBot bomber in scene.Bombers)
            {
                Assert.That((long)givenAt.GetValue(bomber.Brain), Is.Not.EqualTo(0L), $"precondition: {bomber.Name} took the order");
                done.SetValue(bomber.Brain, true);
            }
            var bombs = CountBombs(scene, 15);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(0), $"{bomber.Name}: no bomb on the mezzed pile without the lift " +
                        $"(now {bomber.GetDistanceTo(scene.Pile[1])} from the sleeper)");
            });
        }

        [Test]
        public void AfterTheFirstBombTheVetoIsBack()
        {
            // 121A "for that bomb only": each bomber bombs the mezzed pile once, then the veto holds again while the order runs.
            using Scene scene = Make();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            var bombs = CountBombs(scene, 15);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(1), $"{bomber.Name}: the first bomb, and no second on the pile mezzed again");
            });
        }

        /// <summary>Reviewer's probe (#950 re-review): the whole pile asleep, so the bots' own rule spares nobody.</summary>
        private static Dictionary<GameBot, int> CountBombsAllAsleep(Scene scene, double seconds)
        {
            var count = scene.Bombers.ToDictionary(bot => bot, _ => 0);
            var casting = scene.Bombers.ToDictionary(bot => bot, _ => false);
            scene.World.Run(seconds, _ =>
            {
                foreach (GameBot enemy in scene.Pile)
                    enemy.IsMezzed = enemy.IsAlive;
                foreach (GameBot bot in scene.Bombers)
                {
                    bool now = CastingBomb(bot);
                    if (now && !casting[bot])
                        count[bot]++;
                    casting[bot] = now;
                }
            });
            return count;
        }

        [Test]
        public void ProbeWholePileAsleepTheLiftBombsOnce()
        {
            using Scene scene = Make();
            foreach (GameBot enemy in scene.Pile)
                enemy.IsMezzed = true;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            var bombs = CountBombsAllAsleep(scene, 15);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(1), $"{bomber.Name}: one bomb on the sleeping pile, then the veto");
            });
        }

        [Test]
        public void ProbeWholePileAsleepWithoutTheLiftNobodyBombs()
        {
            using Scene scene = Make();
            foreach (GameBot enemy in scene.Pile)
                enemy.IsMezzed = true;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            scene.World.Run(1, _ => { foreach (GameBot e in scene.Pile) e.IsMezzed = e.IsAlive; });
            FieldInfo done = typeof(BotBrain).GetField("_orderBombDone", Hidden);
            foreach (GameBot bomber in scene.Bombers)
                done.SetValue(bomber.Brain, true);
            var bombs = CountBombsAllAsleep(scene, 15);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(0), $"{bomber.Name}: no bomb without the lift");
            });
        }

        [Test]
        public void ControlUnderAttackTheMezVetoesAndNobodyWalksIn()
        {
            using Scene scene = Make();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Attack, "command", out bool given);
            Assert.That(given, Is.True);
            var first = Run(scene, 15);
            Assert.That(scene.Bombers.All(b => first[b].At < 0), Is.True, "no bomb on a mezzed pile of enemy players without the order");
        }

        [Test]
        public void AGroupWithNoBomberSaysSoAndNothingChanges()
        {
            using Scene scene = Make(bombers: false);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Assist, "command", out bool assisting);
            Assert.That(assisting, Is.True, "precondition: an order is running");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.Multiple(() =>
            {
                Assert.That(given, Is.False);
                Assert.That(reply, Does.Contain("PBAoE"));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Assist), "the order before goes on");
            });
        }

        [Test]
        public void ItNeedsASelectedEnemy()
        {
            using Scene scene = Make();
            scene.Player.TargetObject = null;
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.False);
            Assert.That(reply, Does.Contain("Select an enemy"));
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make();
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            RvrFightKits.AddBomb(outsider);
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                Assert.That(PlayerGroupOrders.BombLeader(outsider, out _, out _), Is.Null);
                Assert.That(PlayerGroupOrders.FocusFor(outsider, out bool applies), Is.Null);
                Assert.That(applies, Is.False);
            });
        }
    }
}
