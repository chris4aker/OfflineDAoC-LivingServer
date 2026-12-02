using System.Collections.Generic;
using System.Reflection;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #603 step 2 (#992 re-review): the cast-time guard of the planned crowd control, through the real BotBrain on real
    /// gamebots in the fight harness (RvrFightWorld, the UT_CasterSpellChoice568Harness pattern). A stun breaks a mez, so
    /// an area stun is not cast where it would reach an enemy still mezzed; the single stun goes instead. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrCrowdControlChain603Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private static Spell Stun(int id, int radius, double cast) =>
            new(new DbSpell
            {
                SpellID = id, Name = "Stun" + id, Description = "Stun", Type = "Stun", Target = "Enemy", Range = 1500,
                Radius = radius, Power = 5, CastTime = cast, Duration = 9,
            }, 40);

        private static Spell Started(GameBot bot)
        {
            if (bot.castingComponent?.SpellHandler?.Spell is Spell casting)
                return casting;
            if (bot.castingComponent?.QueuedSpellHandler?.Spell is Spell queued)
                return queued;
            MethodInfo peek = bot.castingComponent?.GetType().GetMethod("TryPeekPendingSpell", Hidden | BindingFlags.Public);
            if (peek == null)
                return null;
            object[] args = { null };
            return peek.Invoke(bot.castingComponent, args) is true ? args[0] as Spell : null;
        }

        /// <summary>The healer's planned stun on a free subject 500 away, with a mezzed enemy <paramref name="neighbourGap"/> beyond it.</summary>
        private static (Spell Cast, bool Started) PlannedStun(int neighbourGap)
        {
            using var world = new RvrFightWorld(603, RvrFightRehearsal.Repeatable);
            Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone, "#603 flat field (rehearsal)");
            GameBot healer = world.NewBot(eRealm.Midgard, eCharacterClass.Healer, 50, "Healer");
            GameBot subject = world.NewBot(eRealm.Albion, eCharacterClass.Cleric, 50, "Subject");
            GameBot neighbour = world.NewBot(eRealm.Albion, eCharacterClass.Friar, 50, "Neighbour");
            Assert.That(world.Place(healer, region, X, Y) && world.Place(subject, region, X + 500, Y) &&
                        world.Place(neighbour, region, X + 500 + neighbourGap, Y), Is.True, "placed");
            Spell area = Stun(603_350, 350, 1.0), single = Stun(603_000, 0, 1.5);
            healer.Spells = new List<Spell> { area, single };
            world.Tick(); // the zones file what was placed
            healer.Mana = healer.MaxMana;
            neighbour.IsMezzed = true;
            try
            {
                Assert.Multiple(() =>
                {
                    Assert.That(neighbour.IsMezzed, Is.True, "diag: mezzed");
                    Assert.That(subject.GetNPCsInRadius(400), neighbourGap <= 400 ? Has.Member(neighbour) : Has.No.Member(neighbour), "diag: found by radius");
                    Assert.That(BotSiegeRuntime.LegalEnemy(healer, neighbour), Is.True, "diag: legal enemy");
                    Assert.That(neighbour.IsAlive, Is.True, "diag: alive");
                });
                object[] args = { subject, null, RvrControlKind.None, true };
                bool started = (bool)typeof(BotBrain).GetMethod("TryPlannedCrowdControl", Hidden)!.Invoke(healer.Brain, args)!;
                return (Started(healer), started);
            }
            finally
            {
                neighbour.IsMezzed = false;
            }
        }

        [Test]
        public void An_area_stun_is_not_cast_where_it_would_reach_an_enemy_still_mezzed()
        {
            (Spell near, bool nearStarted) = PlannedStun(200);
            (Spell far, bool farStarted) = PlannedStun(500);
            Assert.Multiple(() =>
            {
                Assert.That(farStarted, Is.True, "control: a stun is cast");
                Assert.That(far?.Radius, Is.EqualTo(350), "control: the mezzed enemy 500 beyond: the area stun (a pile job tries it first)");
                Assert.That(nearStarted, Is.True, "a stun is still cast");
                Assert.That(near?.Radius, Is.EqualTo(0), "the mezzed enemy 200 beyond is in reach of the area stun: the single stun instead");
            });
        }
    }
}
