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
    /// against a pile of three Midgard gamebots that only stand there, one of them mezzed (or all three). The bots' own rule
    /// spares a mezzed enemy while its pile-mates are free; the order's first bomb lifts that and the mez veto (121A and the
    /// owner's answer of 2026-12-01), for that one cast. Tests only.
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

        /// <summary>
        /// How many bombs each bomber began in <paramref name="seconds"/>, the sleepers kept asleep throughout (the pile's
        /// enemies listed in <paramref name="asleep"/>), and the lowest health each enemy of the pile reached.
        /// </summary>
        private static (Dictionary<GameBot, int> Bombs, Dictionary<GameBot, int> Lowest) CountBombs(Scene scene, double seconds,
            params int[] asleep)
        {
            var count = scene.Bombers.ToDictionary(bot => bot, _ => 0);
            var casting = scene.Bombers.ToDictionary(bot => bot, _ => false);
            var lowest = scene.Pile.ToDictionary(enemy => enemy, enemy => enemy.Health);
            scene.World.Run(seconds, _ =>
            {
                foreach (int i in asleep)
                    scene.Pile[i].IsMezzed = scene.Pile[i].IsAlive;
                foreach (GameBot enemy in scene.Pile)
                    lowest[enemy] = Math.Min(lowest[enemy], enemy.Health);
                foreach (GameBot bot in scene.Bombers)
                {
                    bool now = CastingBomb(bot);
                    if (now && !casting[bot])
                        count[bot]++;
                    casting[bot] = now;
                }
            });
            return (count, lowest);
        }

        private static readonly int[] WholePile = [0, 1, 2];

        [Test]
        public void WholePileAsleepEachBomberBombsOnce()
        {
            // 121A on the classic opener, the whole pile mezzed (nobody there is spared by the bots' own rule): each bomber
            // bombs once, with the veto lifted for that bomb only, and the veto holds again after it.
            using Scene scene = Make();
            foreach (GameBot enemy in scene.Pile)
                enemy.IsMezzed = true;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            var (bombs, lowest) = CountBombs(scene, 15, WholePile);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(1), $"{bomber.Name}: one bomb on the sleeping pile, then the veto");
                foreach (GameBot enemy in scene.Pile)
                    Assert.That(lowest[enemy], Is.LessThan(enemy.MaxHealth), $"{enemy.Name}: the bomb hit the sleeping pile");
            });
        }

        [Test]
        public void WholePileAsleepWithoutTheLiftNobodyBombs()
        {
            // The same pile with the order's lift already spent (as after its first bomb): the order's step weighs the blast
            // as any other, the mezzed pile vetoes it, and nobody bombs.
            using Scene scene = Make();
            foreach (GameBot enemy in scene.Pile)
                enemy.IsMezzed = true;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            scene.World.Run(1, _ => { foreach (GameBot e in scene.Pile) e.IsMezzed = e.IsAlive; });
            FieldInfo givenAt = typeof(BotBrain).GetField("_orderBombGivenAt", Hidden);
            FieldInfo done = typeof(BotBrain).GetField("_orderBombDone", Hidden);
            foreach (GameBot bomber in scene.Bombers)
            {
                Assert.That((long)givenAt.GetValue(bomber.Brain), Is.Not.EqualTo(0L), $"precondition: {bomber.Name} took the order");
                done.SetValue(bomber.Brain, true);
            }
            var (bombs, _) = CountBombs(scene, 15, WholePile);
            Assert.Multiple(() =>
            {
                foreach (GameBot bomber in scene.Bombers)
                    Assert.That(bombs[bomber], Is.EqualTo(0), $"{bomber.Name}: no bomb on the sleeping pile without the lift");
            });
        }

        [Test]
        public void MixedPileTheOrderedFirstBombHitsTheSleeperAndTheOrdersLaterBombsDoNot()
        {
            // Owner, 2026-12-01 (#667): for the order's first bomb the bots' protection of mezzed enemies gives way, so the
            // bomb hits the sleeper beside the free ones. The order's later bombs (it keeps burning there) take no lift:
            // they spare the sleeper again while its pile-mates are free.
            using Scene scene = Make();
            GameBot sleeper = scene.Pile[1];
            int start = sleeper.Health;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Bomb, "command", out bool given);
            Assert.That(given, Is.True);
            // Tick by tick until both first bombs have landed. The free ones are kept up throughout, so the order's target and
            // the pile last (the order ends when its target falls).
            GameBot[] free = [scene.Pile[0], scene.Pile[2]];
            var bombed = scene.Bombers.ToDictionary(bot => bot, _ => false);
            int lowest = start;
            for (int tick = 0; tick < 15 * RvrFightWorld.TicksPerSecond; tick++)
            {
                scene.World.Tick();
                sleeper.IsMezzed = sleeper.IsAlive;
                foreach (GameBot up in free)
                    if (up.IsAlive) up.Health = up.MaxHealth;
                lowest = Math.Min(lowest, sleeper.Health);
                foreach (GameBot bot in scene.Bombers)
                    bombed[bot] |= CastingBomb(bot);
                if (bombed.Values.All(b => b) && !scene.Bombers.Any(CastingBomb))
                    break;
            }
            Assert.That(bombed.Values.All(b => b), Is.True, "precondition: both bombers bombed");
            Assert.That(lowest, Is.LessThan(start), "the ordered first bomb hit the mezzed one beside the free ones");

            // The order runs on, the bombers kept in power. The other free one (not the order's target) is hit by bombs only:
            // each drop in its health is a later bomb that landed.
            GameBot witness = scene.Pile[2];
            int afterFirst = sleeper.Health, sleeperLowest = afterFirst, laterBombs = 0, landed = 0;
            int witnessBefore = witness.Health;
            var diag = new List<string>();
            var casting = scene.Bombers.ToDictionary(bot => bot, _ => false);
            scene.World.Run(12, _ =>
            {
                sleeper.IsMezzed = sleeper.IsAlive;
                if (witness.Health < witnessBefore) landed++;
                foreach (GameBot up in free)
                    if (up.IsAlive) up.Health = up.MaxHealth;
                witnessBefore = witness.Health;
                foreach (GameBot bot in scene.Bombers)
                {
                    bot.Mana = bot.MaxMana;
                    bool now = CastingBomb(bot);
                    if (now && !casting[bot])
                    {
                        laterBombs++;
                        diag.Add($"{GameLoop.GameLoopTime} {bot.Name} began; lifts={(bot.CurrentSpellHandler as DOL.GS.Spells.SpellHandler)?.LiftsMezProtection} sleeper at {bot.GetDistanceTo(sleeper)} target at {bot.GetDistanceTo(scene.Pile[0])} done={typeof(BotBrain).GetField("_orderBombDone", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(bot.Brain)}");
                    }
                    if (!now && casting[bot]) diag.Add($"{GameLoop.GameLoopTime} {bot.Name} ended; sleeper hp {sleeper.Health} witness {witness.Health}");
                    casting[bot] = now;
                }
                sleeperLowest = Math.Min(sleeperLowest, sleeper.Health);
            });
            Assert.Fail(string.Join("\n", diag));
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.Bomb), "precondition: the order still runs");
                Assert.That(laterBombs, Is.GreaterThan(0), "precondition: the order bombed the pile again");
                Assert.That(landed, Is.GreaterThan(0), $"precondition: a later bomb landed (began {laterBombs})");
                Assert.That(sleeperLowest, Is.GreaterThanOrEqualTo(afterFirst), "the order's later bombs spared the sleeper");
            });
        }

        [Test]
        public void MixedPileAnOrdinaryBlastSparesTheSleeper()
        {
            // The control: a bot's ordinary point blank spell in the same pile (no order, no plan) spares the mezzed one
            // while its pile-mates are free (the 2026-10-27 rule, unchanged).
            using Scene scene = Make();
            GameBot sleeper = scene.Pile[1];
            GameBot caster = scene.World.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, "Ordinary", "RvR");
            Assert.That(scene.World.Place(caster, scene.Region, X + 740, Y + 20), Is.True);
            RvrFightKits.AddBomb(caster);
            scene.World.Tick();
            caster.Brain?.Stop();
            caster.TargetObject = scene.Pile[0];
            Spell bomb = caster.Spells.First(spell => spell.ID == RvrFightKits.BombId);
            MethodInfo cast = typeof(BotBrain).GetMethod("CastPointBlank", Hidden);
            Assert.That((bool)cast.Invoke(caster.Brain, new object[] { bomb, 2 }), Is.True, "precondition: the bomb was cast");
            int sleeperStart = sleeper.Health, freeStart = scene.Pile[0].Health;
            int sleeperLowest = sleeperStart, freeLowest = freeStart;
            scene.World.Run(5, _ =>
            {
                sleeper.IsMezzed = sleeper.IsAlive;
                sleeperLowest = Math.Min(sleeperLowest, sleeper.Health);
                freeLowest = Math.Min(freeLowest, scene.Pile[0].Health);
            });
            Assert.Multiple(() =>
            {
                Assert.That(freeLowest, Is.LessThan(freeStart), "precondition: the bomb landed on the free ones");
                Assert.That(sleeperLowest, Is.EqualTo(sleeperStart), "the ordinary blast spared the mezzed one");
            });
        }

        [Test]
        public void MixedPileThePlanBombHitsTheSleepers()
        {
            // 53A's plan bomb (TryRvrBomb), owner 2026-12-01 (#667, 2A): two open-field gamebot bombers of one group, no
            // player, against a pile of three with two asleep and one free. The plan's bomb hits the sleepers too.
            var world = new RvrFightWorld(6677);
            try
            {
                Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 2c plan bomb (rehearsal)");
                var bombers = new List<GameBot>();
                for (int i = 0; i < 2; i++)
                {
                    GameBot bot = world.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, $"Planner{i}", "RvR");
                    Assert.That(world.Place(bot, region, X - 400, Y + 60 * i), Is.True);
                    RvrFightKits.AddBomb(bot);
                    bombers.Add(bot);
                }
                world.Form(bombers.Cast<GameLiving>().ToList());
                var pile = new List<GameBot>();
                eCharacterClass[] classes = [eCharacterClass.Warrior, eCharacterClass.Healer, eCharacterClass.Runemaster];
                for (int j = 0; j < classes.Length; j++)
                {
                    GameBot enemy = world.NewBot(eRealm.Midgard, classes[j], 22, $"Heap{j}", "RvR");
                    Assert.That(world.Place(enemy, region, X + 40 * j, Y + 50 * (j - 1)), Is.True);
                    pile.Add(enemy);
                }
                world.Tick();
                foreach (GameBot enemy in pile)
                    enemy.Brain?.Stop();
                GameBot[] sleepers = [pile[1], pile[2]];
                var start = sleepers.ToDictionary(s => s, s => s.Health);
                var lowest = sleepers.ToDictionary(s => s, s => s.Health);
                int bombs = 0;
                var casting = bombers.ToDictionary(bot => bot, _ => false);
                var states = new HashSet<RvrBombAction>();
                world.Run(20, _ =>
                {
                    foreach (GameBot sleeper in sleepers)
                    {
                        sleeper.IsMezzed = sleeper.IsAlive;
                        lowest[sleeper] = Math.Min(lowest[sleeper], sleeper.Health);
                    }
                    foreach (GameBot bot in bombers)
                    {
                        if (bot.Brain is BotBrain brain) states.Add(brain.RvrBombState);
                        bool now = CastingBomb(bot);
                        if (now && !casting[bot]) bombs++;
                        casting[bot] = now;
                    }
                });
                string picture = $"bombs={bombs} states={string.Join(",", states)} tactics={string.Join(",", bombers.Select(b => (b.Brain as BotBrain)?.RvrTacticsActive()))}";
                Assert.That(bombs, Is.GreaterThan(0), "precondition: the plan bombed the pile\n" + picture);
                Assert.Multiple(() =>
                {
                    foreach (GameBot sleeper in sleepers)
                        Assert.That(lowest[sleeper], Is.LessThan(start[sleeper]), $"{sleeper.Name}: the plan's bomb hit the sleeper\n" + picture);
                });
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void NoPointBlankFromTheAttackListOnASleepingPile()
        {
            // Review of #950: the generic attack-spell list offers a point blank spell once the bot stands within 32 of its
            // target, past TryPointBlankArea's blast rule. With the whole pile mezzed (nobody spared by the bots' own rule)
            // and no order, a bomber standing on its target casts nothing that would wake them.
            using Scene scene = Make();
            GameBot bomber = scene.Bombers[0];
            bomber.Brain?.Stop();
            bomber.Spells = bomber.Spells.Where(spell => spell.ID == RvrFightKits.BombId).ToList();
            foreach (GameBot enemy in scene.Pile)
                enemy.IsMezzed = true;
            GameBot target = scene.Pile[0];
            bomber.MoveTo(target.CurrentRegionID, target.X + 10, target.Y, target.Z, target.Heading);
            bomber.TargetObject = target;
            Assert.That(bomber.GetDistanceTo(target), Is.LessThanOrEqualTo(32), "precondition: within the list's reach of its target");
            var brain = (BotBrain)bomber.Brain;
            brain.CheckSpells(BotBrain.eCheckSpellType.Offensive);
            Assert.That(bomber.IsCasting || bomber.castingComponent.HasPendingSkillRequests, Is.False,
                "no point blank spell on the sleeping pile from the attack list");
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
