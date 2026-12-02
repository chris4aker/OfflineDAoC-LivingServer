using System;
using System.Collections.Generic;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #664 step 3a in the fight harness (RvrFightWorld, #520 / #605), as #664's own harness sets the scene: a stand-in
    /// player (an Armsman) and real gamebots befriended into his group (a shield tank, a Cleric, a Wizard) in Thidranki
    /// (region 252), against enemy Midgard gamebots that swing at members of the group. Every brain is stopped, so only the
    /// tank's peel decisions under test act. Owner decision 125A: the healer's attacker first, then a caster's, then the
    /// player's. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_CompanionRvrPeel664Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252, PveRegion = 664;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public StandInPlayer Player;
            public GameBot Tank, Cleric, Wizard;
            public readonly List<GameBot> Enemies = new();
            public BotBrain TankBrain => (BotBrain)Tank.Brain;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make(ushort regionId = Thidranki, bool switchOn = true)
        {
            var settings = switchOn ? null : new Dictionary<string, object> { [CompanionRvrEngage.PropertyKey] = false };
            var scene = new Scene { World = new RvrFightWorld(6643, settings) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(regionId, regionId, "#664 step 3a field (rehearsal)");
            scene.Region = region;
            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            GameBot Join(eCharacterClass characterClass, string name, int x, int y)
            {
                GameBot bot = world.NewBot(eRealm.Albion, characterClass, 22, name, "GroupPve");
                Assert.That(world.Place(bot, region, x, y), Is.True, $"{name} placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, $"{name} joins the player's group");
                return bot;
            }
            scene.Tank = Join(eCharacterClass.Armsman, "Tank", X + 100, Y);
            scene.Cleric = Join(eCharacterClass.Cleric, "Cleric", X - 200, Y + 150);
            scene.Wizard = Join(eCharacterClass.Wizard, "Wizard", X - 200, Y - 150);
            // The stand-in's abilities come from a world database CI lacks: the tank is given Guard and Protect.
            scene.Tank.AddAbility(SkillBase.GetAbility(Abilities.Guard, 1), false);
            scene.Tank.AddAbility(SkillBase.GetAbility(Abilities.Protect, 1), false);
            foreach (GameBot bot in new[] { scene.Tank, scene.Cleric, scene.Wizard })
                bot.Brain?.Stop();
            world.Tick();
            return scene;
        }

        /// <summary>An enemy Midgard gamebot that stands next to <paramref name="victim"/> and swings at it.</summary>
        private static GameBot Swing(Scene scene, eCharacterClass characterClass, GameLiving victim, string name)
        {
            GameBot enemy = scene.World.NewBot(eRealm.Midgard, characterClass, 22, name, "RvR");
            Assert.That(scene.World.Place(enemy, scene.Region, victim.X + 60, victim.Y), Is.True, $"{name} placed");
            enemy.Brain?.Stop();
            scene.Enemies.Add(enemy);
            enemy.TargetObject = victim;
            enemy.StartAttack(victim);
            victim.attackComponent.AddAttacker(new AttackData
            {
                Attacker = enemy, Target = victim, AttackType = AttackData.eAttackType.MeleeOneHand, Interval = 4_000,
            });
            scene.World.Tick();
            Assert.That(enemy.IsAttacking || enemy.InCombat, Is.True, $"{name} is fighting");
            Assert.That(enemy.TargetObject, Is.SameAs(victim), $"{name} targets {victim.Name}");
            return enemy;
        }

        private static void Leave(GameBot enemy, GameLiving victim)
        {
            enemy.StopAttack();
            enemy.TargetObject = null;
            victim.attackComponent?.AttackerTracker?.Clear();
        }

        private static GameLiving Peel(Scene scene, out bool opinion)
        {
            opinion = scene.TankBrain.TryCompanionRvrProtectionTarget(out GameLiving target, out _);
            return target;
        }

        private static bool OldBeingHitInMelee(GameLiving member) =>
            (bool)typeof(BotBrain).GetMethod("BeingHitInMelee", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [member]);

        [Test]
        public void AnEnemyBotMeleeingTheCasterIsPeeledByTheTankAndGuardGoesOnTheCaster()
        {
            using Scene scene = Make();
            GameBot warrior = Swing(scene, eCharacterClass.Warrior, scene.Wizard, "Warrior");
            GameLiving peeled = Peel(scene, out bool opinion);
            bool handled = scene.TankBrain.TryCompanionRvrPeel();
            Assert.Multiple(() =>
            {
                Assert.That(OldBeingHitInMelee(scene.Wizard), Is.False, "before 3a an enemy bot never counted as hitting");
                Assert.That(opinion, Is.True, "the player's group's peel decides");
                Assert.That(peeled, Is.SameAs(warrior), "the tank pulls the warrior off the caster");
                Assert.That(scene.TankBrain.CompanionPeelAttacker, Is.SameAs(warrior));
                Assert.That(handled, Is.True, "Protect, Guard and Intercept by the player's group's rules");
                Assert.That(scene.TankBrain.CompanionGuardChoice, Is.SameAs(scene.Wizard),
                    "Guard goes on the caster being hit, not the idle healer");
                Assert.That(scene.World.ServiceErrors, Is.Zero, string.Join("\n", scene.World.Errors));
            });
        }

        [Test]
        public void TheTankPeelsTheHealerThenTheCasterThenThePlayer()
        {
            using Scene scene = Make();
            GameBot onPlayer = Swing(scene, eCharacterClass.Warrior, scene.Player, "OnPlayer");
            GameBot onWizard = Swing(scene, eCharacterClass.Berserker, scene.Wizard, "OnWizard");
            GameBot onCleric = Swing(scene, eCharacterClass.Thane, scene.Cleric, "OnCleric");
            Assert.That(Peel(scene, out _), Is.SameAs(onCleric), "125A: the healer's attacker first");
            Leave(onCleric, scene.Cleric);
            Assert.That(Peel(scene, out _), Is.SameAs(onWizard), "then the caster's");
            Leave(onWizard, scene.Wizard);
            Assert.That(Peel(scene, out _), Is.SameAs(onPlayer), "then the player's");
            Leave(onPlayer, scene.Player);
            Assert.That(Peel(scene, out bool opinion), Is.Null, "nobody on a groupmate: nothing to peel");
            Assert.That(opinion, Is.True);
        }

        [Test]
        public void GuardGoesOnTheHealerBeforeTheCasterWhenBothAreHit()
        {
            using Scene scene = Make();
            Swing(scene, eCharacterClass.Berserker, scene.Wizard, "OnWizard");
            Swing(scene, eCharacterClass.Thane, scene.Cleric, "OnCleric");
            Assert.That(scene.TankBrain.TryCompanionRvrPeel(), Is.True);
            Assert.That(scene.TankBrain.CompanionGuardChoice, Is.SameAs(scene.Cleric));
        }

        // ---- The real entries (review of #935): the hooks in FindProtectionTarget and MaintainTankPeel, and the filter that
        // keeps the old search from peeling an enemy the new rule refused. Each test fails when its hook is taken out.

        private static GameLiving FindProtectionTarget(Scene scene) =>
            (GameLiving)typeof(BotBrain).GetMethod("FindProtectionTarget", Hidden)!.Invoke(scene.TankBrain, null);

        private static void MaintainTankPeel(Scene scene) =>
            typeof(BotBrain).GetMethod("MaintainTankPeel", Hidden)!.Invoke(scene.TankBrain, null);

        [Test]
        public void FindProtectionTargetPeelsTheClericsAttackerBeforeThePlayers()
        {
            using Scene scene = Make();
            GameBot onPlayer = Swing(scene, eCharacterClass.Warrior, scene.Player, "OnPlayer");
            GameBot onCleric = Swing(scene, eCharacterClass.Thane, scene.Cleric, "OnCleric");
            Assert.That(FindProtectionTarget(scene), Is.SameAs(onCleric),
                "125A through the brain's own entry (today's search puts the player's attacker first)");
            Assert.That(onPlayer.TargetObject, Is.SameAs(scene.Player), "precondition: the player was hit too");
        }

        [Test]
        public void FindProtectionTargetLeavesAnEnemyTheNewRuleRefusedToTheOldSearch()
        {
            using Scene scene = Make();
            GameBot mezzed = Swing(scene, eCharacterClass.Warrior, scene.Wizard, "Mezzed");
            mezzed.IsMezzed = true;
            try
            {
                Assert.That(FindProtectionTarget(scene), Is.Null,
                    "a mezzed enemy is never peeled: the old search must not take it either");
            }
            finally
            {
                mezzed.IsMezzed = false;
            }
        }

        [Test]
        public void MaintainTankPeelPutsGuardOnTheHitCaster()
        {
            using Scene scene = Make();
            Swing(scene, eCharacterClass.Warrior, scene.Wizard, "Warrior");
            MaintainTankPeel(scene);
            Assert.That(scene.TankBrain.CompanionGuardChoice, Is.SameAs(scene.Wizard),
                "the brain's tick runs the player's group's peel (today's PeelSquishies leaves no choice)");
        }

        [Test]
        public void ATankClassPlayerIsNeverAGuardOrInterceptCharge()
        {
            // Today's behaviour, kept: the squishies are the non-tank members. He is still peeled for (rank 2).
            using Scene scene = Make();
            GameBot onPlayer = Swing(scene, eCharacterClass.Warrior, scene.Player, "OnPlayer");
            Assert.That(scene.TankBrain.TryCompanionRvrPeel(), Is.True);
            Assert.That(scene.TankBrain.CompanionGuardChoice, Is.Not.SameAs(scene.Player), "the Armsman player gets no Guard");
            Assert.That(Peel(scene, out _), Is.SameAs(onPlayer), "but his attacker is peeled");
        }

        [Test]
        public void WithTheSwitchOffTodaysPeelRuns()
        {
            using Scene scene = Make(switchOn: false);
            Swing(scene, eCharacterClass.Warrior, scene.Wizard, "Warrior");
            Peel(scene, out bool opinion);
            Assert.Multiple(() =>
            {
                Assert.That(opinion, Is.False, "no opinion: FindProtectionTarget's search");
                Assert.That(scene.TankBrain.TryCompanionRvrPeel(), Is.False, "no opinion: today's PeelSquishies");
            });
        }

        [Test]
        public void InPveTodaysPeelRuns()
        {
            using Scene scene = Make(PveRegion);
            Swing(scene, eCharacterClass.Warrior, scene.Wizard, "Warrior");
            Peel(scene, out bool opinion);
            Assert.Multiple(() =>
            {
                Assert.That(opinion, Is.False);
                Assert.That(scene.TankBrain.TryCompanionRvrPeel(), Is.False);
            });
        }

        [Test]
        public void AnAutonomousGamebotGroupIsUnchanged()
        {
            using var world = new RvrFightWorld(6644);
            Region region = world.AddRegion(Thidranki, Thidranki, "#664 step 3a autonomous (rehearsal)");
            GameBot tank = world.NewBot(eRealm.Albion, eCharacterClass.Armsman, 22, "AutoTank");
            GameBot wizard = world.NewBot(eRealm.Albion, eCharacterClass.Wizard, 22, "AutoWizard");
            Assert.That(world.Place(tank, region, X, Y), Is.True);
            Assert.That(world.Place(wizard, region, X - 150, Y), Is.True);
            world.Form([tank, wizard]);
            tank.AddAbility(SkillBase.GetAbility(Abilities.Guard, 1), false);
            tank.Brain?.Stop();
            wizard.Brain?.Stop();
            var brain = (BotBrain)tank.Brain;
            Assert.Multiple(() =>
            {
                Assert.That(brain.TryCompanionRvrProtectionTarget(out GameLiving target, out GamePlayer leader), Is.False,
                    "no player: the open-field tactics or today's peel, as before");
                Assert.That(target, Is.Null);
                Assert.That(leader, Is.Null);
                Assert.That(brain.TryCompanionRvrPeel(), Is.False);
            });
        }
    }
}
