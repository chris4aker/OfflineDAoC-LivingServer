using System;
using System.Linq;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #667 step 2c (owner, 2026-12-01, 2A): the planned bomb's lift of the bots' protection of mezzed enemies, by its own
    /// rules (BotPvpCrowdControl.ArmBombLift / TakeBombLift / DisarmBombLift / LiftFor), in a small fight world: an Albion
    /// caster beside a mezzed Midgard bot with a free one near, so the protection holds. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_BotBombLift667
    {
        private const ushort Thidranki = 252;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public GameBot Caster, Other, Sleeper, Free;
            public Spell Bomb, Bolt;
            public void Dispose() => World.Dispose();
        }

        private static Scene Make()
        {
            var scene = new Scene { World = new RvrFightWorld(6678) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(Thidranki, Thidranki, "#667 bomb lift (rehearsal)");
            GameBot Add(eRealm realm, eCharacterClass c, string name, int x, int y)
            {
                GameBot bot = world.NewBot(realm, c, 22, name, "RvR");
                Assert.That(world.Place(bot, region, x, y), Is.True, $"{name} placed");
                return bot;
            }
            scene.Caster = Add(eRealm.Albion, eCharacterClass.Wizard, "Caster", X, Y);
            scene.Other = Add(eRealm.Albion, eCharacterClass.Wizard, "Other", X, Y + 60);
            scene.Sleeper = Add(eRealm.Midgard, eCharacterClass.Healer, "Sleeper", X + 200, Y);
            scene.Free = Add(eRealm.Midgard, eCharacterClass.Warrior, "Free", X + 240, Y + 60);
            RvrFightKits.AddBomb(scene.Caster);
            RvrFightKits.AddBomb(scene.Other);
            world.Tick();
            foreach (GameBot bot in new[] { scene.Caster, scene.Other, scene.Sleeper, scene.Free })
                bot.Brain?.Stop();
            scene.Sleeper.IsMezzed = true;
            scene.Bomb = scene.Caster.Spells.First(spell => spell.ID == RvrFightKits.BombId);
            scene.Bolt = scene.Caster.Spells.First(spell => spell.ID == RvrFightKits.BoltId);
            Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.True,
                "precondition: the mezzed one is protected while the other is free");
            return scene;
        }

        private static void Ticks(Scene scene, int count)
        {
            for (int i = 0; i < count; i++)
                scene.World.Tick();
        }

        [Test]
        public void AnArmedLiftIsTakenOnceByThatSpell()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            Assert.Multiple(() =>
            {
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.True, "the armed cast takes it");
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.False, "once only");
            });
        }

        [Test]
        public void AnotherSpellIsNotGrantedAndClearsTheArm()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            Assert.Multiple(() =>
            {
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bolt), Is.False, "another spell gets nothing");
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.False, "and the arm is gone");
            });
        }

        [Test]
        public void AnExpiredArmIsNotGranted()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            long armedAt = GameLoop.GameLoopTime;
            while (GameLoop.GameLoopTime - armedAt < BotPvpCrowdControl.BombLiftArmMilliseconds + 100)
                scene.World.Tick();
            Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.False, "past its window");
        }

        [Test]
        public void AnArmWithinItsWindowIsGranted()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            Ticks(scene, 5);
            Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.True);
        }

        [Test]
        public void DisarmClearsTheArm()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            BotPvpCrowdControl.DisarmBombLift(scene.Caster);
            Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.False);
        }

        [Test]
        public void AnotherCasterGetsNothing()
        {
            using Scene scene = Make();
            BotPvpCrowdControl.ArmBombLift(scene.Caster, scene.Bomb);
            Assert.Multiple(() =>
            {
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Other, scene.Bomb), Is.False, "another caster's cast");
                Assert.That(BotPvpCrowdControl.TakeBombLift(scene.Caster, scene.Bomb), Is.True, "the arm is still the caster's");
            });
        }

        [Test]
        public void TheScopeLiftsTheProtectionForItsCasterOnly()
        {
            using Scene scene = Make();
            using (BotPvpCrowdControl.LiftFor(scene.Caster))
                Assert.Multiple(() =>
                {
                    Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.False, "lifted for the caster");
                    Assert.That(BotPvpCrowdControl.Protected(scene.Other, scene.Sleeper), Is.True, "not for another caster");
                });
            Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.True, "back after the scope");
        }

        [Test]
        public void TheScopeIsRestoredWhenNestedAndAfterAnException()
        {
            using Scene scene = Make();
            using (BotPvpCrowdControl.LiftFor(scene.Caster))
            {
                using (BotPvpCrowdControl.LiftFor(scene.Other))
                {
                    Assert.That(BotPvpCrowdControl.Protected(scene.Other, scene.Sleeper), Is.False, "the inner scope's caster");
                    Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.True, "only the innermost lifts");
                }
                Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.False, "the outer scope is back");
                Assert.That(BotPvpCrowdControl.Protected(scene.Other, scene.Sleeper), Is.True, "the inner one is gone");
            }
            Assert.Throws<InvalidOperationException>(() =>
            {
                using (BotPvpCrowdControl.LiftFor(scene.Caster))
                    throw new InvalidOperationException("thrown inside the scope");
            });
            Assert.Multiple(() =>
            {
                Assert.That(BotPvpCrowdControl.Protected(scene.Caster, scene.Sleeper), Is.True, "restored after the exception");
                Assert.That(BotPvpCrowdControl.Protected(scene.Other, scene.Sleeper), Is.True);
            });
        }
    }
}
