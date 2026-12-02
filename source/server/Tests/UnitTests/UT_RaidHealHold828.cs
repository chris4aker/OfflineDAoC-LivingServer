using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;
using H = DOL.GS.RaidHealHold;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #828 step 4: an autonomous raid healer holds a cast-time single heal on a tank at 50% or more whom another healer's heal
    /// already landing brings to 80%, and heals the most hurt other patient under 80% instead, else nothing (RaidHealHold).
    /// Pure rules, then the real BotBrain.CheckHeals in the fight harness: two clerics and a tank on an epic boss, the first
    /// cleric's heal landing on the tank. Controls: the tank under 50%, an ordinary monster. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidHealHold828
    {
        // ---- pure ----------------------------------------------------------------------------------------------------------

        [Test]
        public void OnlyAnAutonomousRaidHealerInARaidFightHolds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(H.Applies(true, false, true, true), Is.True);
                Assert.That(H.Applies(false, false, true, true), Is.False, "a companion heals as before");
                Assert.That(H.Applies(true, true, true, true), Is.False, "a gamebot in a player's group heals as before");
                Assert.That(H.Applies(true, false, false, true), Is.False, "not a healer");
                Assert.That(H.Applies(true, false, true, false), Is.False, "not a raid or epic fight");
            });
        }

        [Test]
        public void ATankAlreadyBeingHealedToEightyWaits()
        {
            Assert.Multiple(() =>
            {
                Assert.That(H.Holds(true, true, 70, 300, 95), Is.True);
                Assert.That(H.Holds(true, true, 50, 300, 80), Is.True, "50% and 80% are on the line");
                Assert.That(H.Holds(true, true, 49, 600, 95), Is.False, "under 50% heals still stack");
                Assert.That(H.Holds(true, true, 70, 0, 70), Is.False, "no heal landing on him");
                Assert.That(H.Holds(true, true, 70, 50, 79.9), Is.False, "the heal landing leaves him under 80%");
                Assert.That(H.Holds(true, false, 70, 300, 95), Is.False, "not a tank");
                Assert.That(H.Holds(false, true, 70, 300, 95), Is.False, "the rule does not apply");
                Assert.That(H.TankAtOrAbovePercent, Is.EqualTo(RaidHealerPower.TriagePatientBelowPercent));
            });
        }

        [Test]
        public void TheHeldHealerTakesTheNextPatientUnderEighty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(H.NextPatient(true, false, 60, false, false), Is.True);
                Assert.That(H.NextPatient(true, false, 80, false, false), Is.False, "80% needs no heal");
                Assert.That(H.NextPatient(true, true, 30, false, false), Is.False, "not the held tank");
                Assert.That(H.NextPatient(false, false, 30, false, false), Is.False, "dead");
                Assert.That(H.NextPatient(true, false, 30, true, false), Is.False, "the Green Knight's hold (#412) comes first");
                Assert.That(H.NextPatient(true, false, 60, false, true), Is.False, "in power triage only under 50% (#860)");
                Assert.That(H.NextPatient(true, false, 49, false, true), Is.True);
            });
        }

        [Test]
        public void OnlyAHealThatLandsAtOnceCounts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BotGroupSupport.IsLandingHeal(eSpellType.Heal, 0), Is.True);
                Assert.That(BotGroupSupport.IsLandingHeal(eSpellType.SpreadHeal, 0), Is.True);
                Assert.That(BotGroupSupport.IsLandingHeal(eSpellType.HealOverTime, 20), Is.False);
                Assert.That(BotGroupSupport.IsLandingHeal(eSpellType.Heal, 20), Is.False, "a heal with a duration");
                Assert.That(BotGroupSupport.IsLandingHeal(eSpellType.CurePoison, 0), Is.False);
            });
        }

        [Test]
        public void TheRowCountsTheHeldTurns()
        {
            var w = new RaidHealerPowerLog.Window { Start = 0 };
            w.TankHeld = 4;
            Assert.Multiple(() =>
            {
                Assert.That(w.Due(60_000), Is.True, "a held turn alone is worth a row");
                Assert.That(w.Line(249, 61_000), Is.EqualTo(
                    "RAID_HEALER_POWER region=249 transfers=0 power=0 givers=0 receivers=0 songs=0 triage=0 held=0 seconds=61 tankHeld=4"));
            });
        }

        [Test]
        public void OnlyALiveClaimOfAnotherHealerCounts()
        {
            const long now = 10_000;
            Assert.Multiple(() =>
            {
                Assert.That(BotGroupSupport.CountsClaim(false, true, true, now - 100, now + 3_000, now, false), Is.True,
                    "a new claim counts before the casting service takes the cast");
                Assert.That(BotGroupSupport.CountsClaim(false, true, true, now - 2_000, now + 1_000, now, true), Is.True,
                    "an old claim whose cast is still going");
                Assert.That(BotGroupSupport.CountsClaim(false, true, true, now - 501, now + 3_000, now, false), Is.False,
                    "older than 500 ms and no longer cast (interrupted): nothing is landing");
                Assert.That(BotGroupSupport.CountsClaim(false, true, true, now - 500, now + 3_000, now, false), Is.True, "500 ms is on the line");
                Assert.That(BotGroupSupport.CountsClaim(true, true, true, now - 100, now + 3_000, now, true), Is.False, "the healer's own claim");
                Assert.That(BotGroupSupport.CountsClaim(false, false, true, now - 100, now + 3_000, now, true), Is.False, "another target");
                Assert.That(BotGroupSupport.CountsClaim(false, true, true, now - 3_000, now, now, true), Is.False, "expired");
                Assert.That(BotGroupSupport.CountsClaim(false, true, false, now - 100, now + 3_000, now, true), Is.False, "a dead healer");
            });
        }

        private sealed class Who { public string Name; public override string ToString() => Name; }

        private static BotGroupSupport.ReserveCandidate<Who> C(Who who, bool tank, int health, double incoming) =>
            new(who, tank, health, incoming, health + incoming);

        [Test]
        public void TheReservationSkipsAHeldTank()
        {
            Who tank = new() { Name = "tank" }, caster = new() { Name = "caster" };
            Assert.Multiple(() =>
            {
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 60, 25) }, tank, true), Is.Null,
                    "a tank another claim brings to 85%: no heal reserved on him");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 60, 25) }, tank, false), Is.SameAs(tank),
                    "the hold does not apply: reserved as before");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 60, 25), C(caster, false, 75, 15) }, caster, true),
                    Is.SameAs(caster), "re-aimed from the tank to the other raider");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 60, 25), C(caster, false, 70, 20) }, tank, false),
                    Is.SameAs(tank), "without the hold the lower projection wins");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 45, 40) }, tank, true), Is.SameAs(tank),
                    "under 50% he is still reserved");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(tank, true, 60, 0), C(caster, false, 70, 0) }, caster, true),
                    Is.SameAs(tank), "no heal landing on him: the lowest is reserved");
                Assert.That(BotGroupSupport.PickReserved(new[] { C(caster, false, 80, 0) }, caster, true), Is.Null, "80% needs no heal");
            });
        }

        [Test]
        public void TheHoldRunsAfterTheGroupHealTurnsIntoASingleHealAndTheReservationAlwaysKnowsIt()
        {
            string support = Source("source/server/GameServer/bots/BotGroupSupport.cs");
            string brain = Source("source/server/GameServer/bots/BotBrain.cs");
            Assert.Multiple(() =>
            {
                Assert.That(support, Does.Contain("GameLiving best = PickReserved(pool, preferred, holdTanks);"));
                Assert.That(support, Does.Contain("double incoming = ClaimedOn(state, bot, target, now, ref counted);"));
                Assert.That(brain, Does.Contain("spellTarget = BotGroupSupport.ReserveHeal(BotBody, spellToCast, spellTarget, holdTankHeals);"));
                Assert.That(brain, Does.Contain("bool holdTankHeals = spellToCast != null && spellTarget != null && RaidHealHold.Applies(BotBody.IsAutonomousWorldBot, BotBody.IsPlayerLedGroup, IsHealer, InRaidPowerFight(raidSupport, bossFight));"),
                    "the reservation's skip follows the rule, not the turn's own pick");
                Assert.That(brain.IndexOf("if (RaidHealHold.Holds(true, true,", StringComparison.Ordinal),
                    Is.GreaterThan(brain.IndexOf("spellToCast = CheckHealSpell(BotBody.HealBig) ? BotBody.HealBig :", StringComparison.Ordinal)),
                    "a group heal turned into a big heal for a raider outside the party is held too");
            });
        }

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        // ---- the harness: the real CheckHeals ----------------------------------------------------------------------------

        private const ushort PveRegion = 571;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        /// <summary>A plain monster under a catalog boss's type name (EpicEncounterTactics.For is keyed by type name).</summary>
        private sealed class SpiritOfLordEmthoro : GameNPC { }

        private sealed class Scene
        {
            public RvrFightWorld World;
            public GameNPC Monster;
            public GameBot Tank, First, Second;
        }

        /// <summary>A tank (the party's leader, on the monster and just hit by it) and two clerics in one autonomous party.
        /// Brains stopped: the test runs each cleric's heal turn itself.</summary>
        private static Scene Make<TMonster>(string name) where TMonster : GameNPC, new()
        {
            var world = new RvrFightWorld(8284, RvrFightRehearsal.Repeatable);
            Region region = world.AddRegion(PveRegion, PveRegion, "#828 step 4 raid floor (rehearsal)");
            GameBot Bot(eCharacterClass c, string botName, int x, int y)
            {
                GameBot bot = world.NewBot(eRealm.Albion, c, 50, botName, "GroupPve");
                Assert.That(world.Place(bot, region, x, y), Is.True, botName + " placed");
                return bot;
            }
            var scene = new Scene
            {
                World = world,
                Tank = Bot(eCharacterClass.Armsman, "Tank", X + 150, Y),
                First = Bot(eCharacterClass.Cleric, "FirstCleric", X - 400, Y),
                Second = Bot(eCharacterClass.Cleric, "SecondCleric", X - 400, Y + 150),
            };
            world.Form(new List<GameLiving> { scene.Tank, scene.First, scene.Second });
            var monster = new TMonster { Name = name, Level = 65, Realm = eRealm.None };
            Assert.That(world.Place(monster, region, X, Y), Is.True, name + " placed");
            scene.Monster = monster;
            world.Tick();
            foreach (GameLiving living in new GameLiving[] { scene.Tank, scene.First, scene.Second, monster })
                ((GameNPC)living).Brain?.Stop();
            scene.Tank.TargetObject = monster;
            scene.Tank.LastAttackedByEnemyTickPvE = world.Now;
            return scene;
        }

        /// <summary>One heal turn of <paramref name="cleric"/>, then a tick so the casting service takes its request.</summary>
        private static void HealTurn(Scene scene, GameBot cleric)
        {
            scene.Tank.LastAttackedByEnemyTickPvE = scene.World.Now;
            var brain = (BotBrain)cleric.Brain;
            brain.AlreadyCheckedHeals = false;
            brain.CheckHeals();
            scene.World.Tick();
        }

        private static bool HealsAt(GameBot cleric, GameLiving target) =>
            cleric.castingComponent.SpellHandler is { } handler && handler.Target == target && handler.Spell.IsHealing;

        /// <summary>The tank at <paramref name="percent"/> health: under 80% (a raid healer's line) and, at 70%, under an
        /// ordinary party healer's (65% for a tank counted 10 points lower, BotHealTriage165).</summary>
        private static void Hurt(Scene scene, int percent = 70)
        {
            scene.Tank.Health = scene.Tank.MaxHealth * percent / 100;
            Assert.That(scene.Tank.IsAlive, Is.True);
        }

        /// <summary>The tank's health with one heal of the first cleric's single heal, in percent.</summary>
        private static double WithOneHeal(Scene scene)
        {
            Spell heal = Heal(scene.First);
            Assert.That(heal, Is.Not.Null, "the cleric's kit has a cast-time single heal");
            Assert.That(heal.IsInstantCast, Is.False);
            return BotGroupSupport.ProjectedHealthPercent(scene.Tank.Health, scene.Tank.MaxHealth, GameBot.HealAmount(heal, scene.Tank));
        }

        [Test]
        public void TheSecondClericHoldsItsHealOnATankAlreadyBeingHealed()
        {
            Scene scene = Make<SpiritOfLordEmthoro>("Spirit of Lord Emthoro");
            using (scene.World)
            {
                Hurt(scene);
                Assert.Multiple(() =>
                {
                    Assert.That(EpicEncounterTactics.For(scene.Monster), Is.Not.Null, "an epic boss: a raid fight");
                    Assert.That(BotHealTriage165.IsTank(scene.Tank), Is.True);
                    Assert.That(scene.Tank.HealthPercent, Is.GreaterThanOrEqualTo(H.TankAtOrAbovePercent), "the tank is not in danger");
                    Assert.That(WithOneHeal(scene), Is.GreaterThanOrEqualTo(H.ProjectedEnoughPercent), "one heal brings him to 80%");
                    Assert.That(scene.Second.IsAutonomousWorldBot, Is.True);
                });
                HealTurn(scene, scene.First);
                Assert.That(HealsAt(scene.First, scene.Tank), Is.True, "the first cleric heals the tank");
                Assert.That(BotGroupSupport.IncomingHealFromOthers(scene.Second, scene.Tank), Is.GreaterThan(0),
                    "the first cleric's heal is landing on him");
                HealTurn(scene, scene.Second);
                Assert.That(HealsAt(scene.Second, scene.Tank), Is.False, "the second cleric holds: no second heal on him");
            }
        }

        /// <summary>The first cleric's single heal (the kit has one).</summary>
        private static Spell Heal(GameBot cleric) => cleric.HealEfficient ?? cleric.HealBig;

        [Test]
        public void ARaidClaimHoldsTheSecondClericUntilItsCastIsGone()
        {
            Scene scene = Make<SpiritOfLordEmthoro>("Spirit of Lord Emthoro");
            using (scene.World)
            {
                Hurt(scene);
                Assert.That(WithOneHeal(scene), Is.GreaterThanOrEqualTo(H.ProjectedEnoughPercent));
                // The first cleric's raid claim on the tank (as ReserveHeal writes one), its cast not started: the claims path,
                // which is how healers of different parties of a realm raid see each other.
                BotGroupSupport.ClaimHealForTests(scene.First, scene.Tank, Heal(scene.First), scene.World.Now);
                Assert.That(scene.First.IsCasting, Is.False);
                Assert.That(BotGroupSupport.IncomingHealFromOthers(scene.Second, scene.Tank), Is.GreaterThan(0), "the claim counts");
                Assert.That(BotGroupSupport.IncomingHealFromOthers(scene.First, scene.Tank), Is.EqualTo(0), "never the healer's own");
                HealTurn(scene, scene.Second);
                Assert.That(HealsAt(scene.Second, scene.Tank), Is.False, "the second cleric holds for the claimed heal");

                // 600 ms on, the claimed cast never came (interrupted): nothing is landing, so the second cleric heals him.
                scene.World.Run(0.6);
                Assert.That(BotGroupSupport.IncomingHealFromOthers(scene.Second, scene.Tank), Is.EqualTo(0), "a stale claim");
                HealTurn(scene, scene.Second);
                Assert.That(HealsAt(scene.Second, scene.Tank), Is.True, "no heal landing: the tank is healed");
            }
        }

        [Test]
        public void AClericIsNeverHeldByItsOwnClaim()
        {
            Scene scene = Make<SpiritOfLordEmthoro>("Spirit of Lord Emthoro");
            using (scene.World)
            {
                Hurt(scene);
                BotGroupSupport.ClaimHealForTests(scene.First, scene.Tank, Heal(scene.First), scene.World.Now);
                HealTurn(scene, scene.First);
                Assert.That(HealsAt(scene.First, scene.Tank), Is.True, "its own claim is not another healer's heal");
            }
        }

        [Test]
        public void ATankUnderHalfStillGetsBothHeals()
        {
            Scene scene = Make<SpiritOfLordEmthoro>("Spirit of Lord Emthoro");
            using (scene.World)
            {
                Hurt(scene, 45);
                HealTurn(scene, scene.First);
                Assert.That(HealsAt(scene.First, scene.Tank), Is.True);
                HealTurn(scene, scene.Second);
                Assert.That(HealsAt(scene.Second, scene.Tank), Is.True, "under 50% heals stack, as before");
            }
        }

        [Test]
        public void OutsideARaidFightHealsStackAsBefore()
        {
            Scene scene = Make<GameNPC>("an ordinary monster");
            using (scene.World)
            {
                Hurt(scene);
                Assert.That(EpicEncounterTactics.For(scene.Monster), Is.Null);
                HealTurn(scene, scene.First);
                Assert.That(HealsAt(scene.First, scene.Tank), Is.True);
                HealTurn(scene, scene.Second);
                Assert.That(HealsAt(scene.Second, scene.Tank), Is.True, "an ordinary party fight is unchanged");
            }
        }
    }
}
