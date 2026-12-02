using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 3c, the rez order, through the real brains in the fight harness (RvrFightWorld, #520 / #605): a stand-in
    /// player with real gamebots befriended into his group, one Cleric given a stand-in resurrection, two of the group dead
    /// (an Armsman near, a Cleric farther), in Thidranki with or without an enemy within 1,500. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersRez667Harness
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
            public GameBot Rezzer, DeadArmsman, DeadCleric, Outsider;
            public void Dispose() => World.Dispose();
        }

        private static Spell StandInRez(byte level) => new(new DbSpell
        {
            SpellID = 952_667, Name = "Stand-in Resurrection", Description = "Stand-in Resurrection", Type = "Resurrect",
            Target = "Corpse", Range = 1_500, Power = 0, CastTime = 4, ResurrectHealth = 10, ResurrectMana = 10,
        }, level);

        private static Scene Make(bool rezzer = true, bool dead = true, bool enemy = false)
        {
            var scene = new Scene { World = new RvrFightWorld(6676) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 step 3c flat field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            GameBot Add(eCharacterClass c, string name, int x, int y)
            {
                GameBot bot = world.NewBot(eRealm.Albion, c, 22, name, "GroupPve");
                Assert.That(world.Place(bot, region, x, y), Is.True, $"{name} placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, $"{name} joins the player's group");
                return bot;
            }
            scene.Rezzer = Add(eCharacterClass.Cleric, "Rezzer", X - 100, Y);
            if (rezzer)
                scene.Rezzer.Spells = new List<Spell>(scene.Rezzer.Spells ?? new List<Spell>()) { StandInRez(22) };
            scene.DeadArmsman = Add(eCharacterClass.Armsman, "Fallen", X + 150, Y);
            scene.DeadCleric = Add(eCharacterClass.Cleric, "FallenHealer", X + 400, Y + 100);
            GameBot foe = null;
            if (enemy)
            {
                foe = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 22, "Foe", "RvR");
                Assert.That(world.Place(foe, region, X + 1_200, Y), Is.True, "enemy placed 1,200 away");
            }
            world.Tick();
            foe?.Brain?.Stop();
            if (dead)
            {
                scene.DeadArmsman.Health = 0;
                scene.DeadCleric.Health = 0;
            }
            return scene;
        }

        private static GameLiving FirstRaised(Scene scene, double seconds)
        {
            GameLiving first = null;
            scene.World.Run(seconds, _ =>
            {
                if (first == null && scene.Rezzer.IsCasting &&
                    scene.Rezzer.castingComponent.SpellHandler?.Spell?.SpellType == eSpellType.Resurrect)
                    first = scene.Rezzer.TargetObject as GameLiving;
            });
            return first;
        }

        [Test]
        public void TheRezzerRaisesTheDeadHealerFirst()
        {
            using Scene scene = Make();
            Assert.That(scene.Rezzer.ResurrectionSpell, Is.Not.Null, "precondition: the stand-in resurrection");
            Assert.That(scene.DeadArmsman.IsAlive || scene.DeadCleric.IsAlive, Is.False, "precondition: two dead");
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Rez, "command", out bool given);
            Assert.That(given, Is.True, reply);
            Assert.That(PlayerGroupOrders.Warned(scene.Player), Is.False, "no enemy within 1,500");
            GameLiving first = FirstRaised(scene, 6);
            Assert.That(first, Is.SameAs(scene.DeadCleric), "122A: healers first, though the Armsman lies nearer");
        }

        [Test]
        public void WithTheEnemyWithin1500ItWarnsAndStillRezzes()
        {
            using Scene scene = Make(enemy: true);
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Rez, "chat", out bool given);
            Assert.That(given, Is.True);
            Assert.That(PlayerGroupOrders.Warned(scene.Player), Is.True, "122A: the warning");
            Assert.That(FirstRaised(scene, 6), Is.Not.Null, "it rezzes anyway (owner answer 5: obey)");
        }

        [Test]
        public void NobodyDeadOrNobodyToRezChangesNothing()
        {
            using (Scene alive = Make(dead: false))
            {
                string reply = PlayerGroupOrders.Give(alive.Player, GroupOrder.Rez, "command", out bool given);
                Assert.That(given, Is.False);
                Assert.That(reply, Does.StartWith(PlayerGroupOrders.NobodyDeadLine));
            }
            using Scene scene = Make(rezzer: false);
            string none = PlayerGroupOrders.Give(scene.Player, GroupOrder.Rez, "command", out bool noRezzer);
            Assert.Multiple(() =>
            {
                Assert.That(noRezzer, Is.False);
                Assert.That(none, Does.StartWith(PlayerGroupOrders.NoRezzerLine));
                Assert.That(PlayerGroupOrders.Current(scene.Player), Is.EqualTo(GroupOrder.None));
            });
        }

        [Test]
        public void ARezzerWithNoCorpseToTakeStillHeals()
        {
            // Review of #953: between its looks the order kept the turn of a rezzer with nothing to raise, so it skipped its
            // heals about every other think for up to 60 s. Here every corpse already has a raise offered.
            using Scene scene = Make();
            string reply = PlayerGroupOrders.Give(scene.Player, GroupOrder.Rez, "command", out bool given);
            Assert.That(given, Is.True, reply);
            scene.DeadArmsman.TempProperties.SetProperty("RESURRECT_CASTER", scene.Player);
            scene.DeadCleric.TempProperties.SetProperty("RESURRECT_CASTER", scene.Player);
            MethodInfo tryRez = typeof(BotBrain).GetMethod("TryGroupOrderRez", Hidden);
            var brain = (BotBrain)scene.Rezzer.Brain;
            bool first = (bool)tryRez.Invoke(brain, null);
            bool second = (bool)tryRez.Invoke(brain, null);
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.False, "no corpse to take: the turn is not the order's");
                Assert.That(second, Is.False, "nor within the second after that look");
            });
            scene.Player.Health = scene.Player.MaxHealth * 40 / 100;
            bool healed = false;
            scene.World.Run(6, _ =>
            {
                if (scene.Rezzer.IsCasting && scene.Rezzer.castingComponent.SpellHandler?.Spell?.SpellType == eSpellType.Heal)
                    healed = true;
            });
            Assert.That(healed, Is.True, "the rezzer heals the hurt player under the order");
        }

        [Test]
        public void AGamebotOutsideThePlayersGroupIsUntouched()
        {
            using Scene scene = Make();
            GameBot outsider = scene.World.NewBot(eRealm.Albion, eCharacterClass.Cleric, 22, "Outsider", "RvR");
            Assert.That(scene.World.Place(outsider, scene.Region, X - 300, Y + 300), Is.True);
            outsider.Spells = new List<Spell>(outsider.Spells ?? new List<Spell>()) { StandInRez(22) };
            scene.World.Tick();
            outsider.Brain?.Stop();
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Rez, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(PlayerGroupOrders.Obeys(outsider, scene.Player), Is.False);
                Assert.That(PlayerGroupOrders.RezLeader(outsider), Is.Null);
            });
        }
    }
}
