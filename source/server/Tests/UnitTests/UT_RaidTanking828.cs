using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #828 step 2 (owner 128A): raid tanks hold every raid boss for the whole raid (RaidTanking). Pure rules (the main tank
    /// and off-tank and the hand-over on a death, the taunter, the duties, the bosses left to their own rule, which bots may
    /// be picked) and the wiring through the real BotBrain.AttackMostWanted in the fight harness: a three-party raid on a
    /// boss with no catalog tactic, the boss on another party's healer. Autonomous gamebots only. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidTanking828
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort PveRegion = 571;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp, TearDown]
        public void Reset()
        {
            RaidTanking.ResetForTests();
            RaidAttemptRows.ResetForTests();
        }

        private static GameLiving Living() => (GameLiving)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));

        // ---- pure ----------------------------------------------------------------------------------------------------------

        [Test]
        public void TheMainTankAndOffTankComeDownTheRankingAndTheOffTankTakesOverOnADeath()
        {
            GameLiving a = Living(), b = Living(), c = Living();
            var (main, off) = RaidTanking.Assign<GameLiving>(null, null, [a, b, c]);
            Assert.That(main, Is.SameAs(a), "best ranked: main tank");
            Assert.That(off, Is.SameAs(b), "next: off-tank");

            (main, off) = RaidTanking.Assign(main, off, new[] { c, b, a });
            Assert.That((main, off), Is.EqualTo((a, b)), "a new ranking moves nobody while both still stand");

            // The main tank died (it is no longer among the tanks that may hold him).
            (main, off) = RaidTanking.Assign(main, off, new[] { b, c });
            Assert.That(main, Is.SameAs(b), "the off-tank takes over");
            Assert.That(off, Is.SameAs(c), "a new off-tank is picked");

            // The off-tank died.
            (main, off) = RaidTanking.Assign(main, off, new[] { b, a });
            Assert.That((main, off), Is.EqualTo((b, a)), "the main tank keeps the job; the risen tank is the new off-tank");

            (main, off) = RaidTanking.Assign(main, off, new[] { a });
            Assert.That((main, off), Is.EqualTo((a, (GameLiving)null)), "one tank left: it is the main tank");
            Assert.That(RaidTanking.Assign<GameLiving>(a, b, []), Is.EqualTo(((GameLiving)null, (GameLiving)null)));
        }

        [Test]
        public void TheNearestTankInReachTauntsHimOffANonTank()
        {
            GameLiving healer = Living(), near = Living(), far = Living(), outOfReach = Living();
            var tanks = new[] { (far, 900f), (near, 200f), (outOfReach, RaidTanking.Reach + 1f) };
            Assert.That(RaidTanking.Taunter(healer, false, tanks), Is.SameAs(near));
            Assert.That(RaidTanking.Taunter(far, true, tanks), Is.Null, "on a tank: nobody taunts him off it");
            Assert.That(RaidTanking.Taunter(healer, false, new[] { (outOfReach, RaidTanking.Reach + 1f) }), Is.Null, "none in reach");
            Assert.That(RaidTanking.Taunter<GameLiving>(null, false, tanks), Is.Null, "no target: no fight");
        }

        [Test]
        public void TheTaunterAndTheMainTankTauntTheOffTankOnlyAsTheTaunter()
        {
            GameLiving main = Living(), off = Living(), near = Living(), other = Living();
            var pick = new RaidTanking.Pick(main, off, near);
            Assert.That(RaidTanking.DutyOf(near, pick), Is.EqualTo(RaidTanking.Duty.Taunt));
            Assert.That(RaidTanking.DutyOf(main, pick), Is.EqualTo(RaidTanking.Duty.Main));
            Assert.That(RaidTanking.DutyOf(off, pick), Is.EqualTo(RaidTanking.Duty.Off));
            Assert.That(RaidTanking.DutyOf(other, pick), Is.EqualTo(RaidTanking.Duty.None));
            Assert.That(RaidTanking.DutyOf(main, new RaidTanking.Pick(main, off, main)), Is.EqualTo(RaidTanking.Duty.Taunt), "the main tank nearest");

            Assert.That(RaidTanking.Taunts(RaidTanking.Duty.Taunt, false), Is.True);
            Assert.That(RaidTanking.Taunts(RaidTanking.Duty.Main, false), Is.True, "the main tank takes him back from anyone");
            Assert.That(RaidTanking.Taunts(RaidTanking.Duty.Main, true), Is.False, "he is on it already");
            Assert.That(RaidTanking.Taunts(RaidTanking.Duty.Off, false), Is.False, "no passing him back and forth between tanks");
            Assert.That(RaidTanking.Taunts(RaidTanking.Duty.None, false), Is.False);
        }

        [Test]
        public void BossesWithTheirOwnTauntRuleAreLeftToIt()
        {
            foreach (string own in new[] { "Legion", "LordGildas", "SoulReckoner", "KingTuscar", "QueenKula" })
                Assert.That(RaidTanking.OwnRule(own, null), Is.True, own);
            foreach (string catalog in new[] { "Myrddraxis", "AidonTheArchwizard", "LurfosHerald", "OFGreenKnight", "GrandSummonerGovannon",
                         "SummonerRoesia", "Torst" })
                Assert.That(RaidTanking.OwnRule(catalog, EpicEncounterTactics.For(catalog)), Is.True, catalog + ": the catalog taunt");
            Assert.That(RaidTanking.OwnRule("HighLordBaelerdoth", EpicEncounterTactics.For("HighLordBaelerdoth")), Is.False,
                "a catalog boss without a taunt rule gets the raid's tanks");
            Assert.That(RaidTanking.OwnRule("SomeDungeonBoss", null), Is.False, "every other raid boss");
        }

        [Test]
        public void OnlyAutonomousTanksOutsideAPlayersGroupArePicked()
        {
            Assert.That(RaidTanking.MayTank(true, false, true), Is.True);
            Assert.That(RaidTanking.MayTank(false, false, true), Is.False, "a companion or a player");
            Assert.That(RaidTanking.MayTank(true, true, true), Is.False, "a gamebot in a player's group");
            Assert.That(RaidTanking.MayTank(true, false, false), Is.False, "not a tank");
        }

        // ---- the harness: the real brain -----------------------------------------------------------------------------------

        private sealed class Raid
        {
            public RvrFightWorld World;
            public GameNPC Boss;
            public GameBot[] Tanks;
            public GameBot[] Healers;
            public Dictionary<GameBot, GameNPC> Adds = new();
        }

        private static GameNPC Monster(RvrFightWorld world, Region region, string name, byte level, int x, int y)
        {
            var npc = new GameNPC { Name = name, Level = level, Realm = eRealm.None };
            Assert.That(world.Place(npc, region, x, y), Is.True, name + " placed");
            return npc;
        }

        /// <summary>
        /// Three bot-only parties of an autonomous raid around a boss with no catalog tactic, in one live raid attempt. Four
        /// tanks (so at least one has no duty); each was hit a moment ago by its own add, so its own choice is that add.
        /// </summary>
        private static Raid Make()
        {
            var world = new RvrFightWorld(828, RvrFightRehearsal.Repeatable);
            Region region = world.AddRegion(PveRegion, PveRegion, "#828 raid floor (rehearsal)");
            var raid = new Raid { World = world };
            GameBot Bot(eCharacterClass c, byte level, string name, int x, int y)
            {
                GameBot bot = world.NewBot(eRealm.Albion, c, level, name, "GroupPve");
                Assert.That(world.Place(bot, region, x, y), Is.True, name + " placed");
                return bot;
            }
            raid.Tanks =
            [
                Bot(eCharacterClass.Armsman, 50, "TankA", X + 150, Y),
                Bot(eCharacterClass.Armsman, 50, "TankB", X + 600, Y),
                Bot(eCharacterClass.Armsman, 48, "TankC", X + 900, Y),
                Bot(eCharacterClass.Armsman, 48, "TankD", X + 1_100, Y),
            ];
            raid.Healers =
            [
                Bot(eCharacterClass.Cleric, 50, "HealerA", X - 500, Y),
                Bot(eCharacterClass.Cleric, 50, "HealerB", X - 500, Y + 200),
                Bot(eCharacterClass.Cleric, 50, "HealerC", X - 300, Y - 200),
            ];
            world.Form(new List<GameLiving> { raid.Tanks[0], raid.Healers[0] });
            world.Form(new List<GameLiving> { raid.Tanks[1], raid.Healers[1] });
            world.Form(new List<GameLiving> { raid.Tanks[2], raid.Tanks[3], raid.Healers[2] });
            raid.Boss = Monster(world, region, "a raid boss", 65, X, Y);
            for (int i = 0; i < raid.Tanks.Length; i++)
                raid.Adds[raid.Tanks[i]] = Monster(world, region, "an add", 50, raid.Tanks[i].X + 120, Y + 150);
            world.Tick(); // the zones file what was placed

            foreach (GameBot tank in raid.Tanks)
            {
                var brain = (BotBrain)tank.Brain;
                GameNPC add = raid.Adds[tank];
                typeof(BotBrain).GetField("_recentDirectAttacker", Hidden).SetValue(brain, add);
                typeof(BotBrain).GetField("_recentDirectAttackTick", Hidden).SetValue(brain, world.Now);
                brain.ForceAddToAggroList(add, 500);
            }
            GameLiving[] raiders = [.. raid.Tanks, .. raid.Healers];
            new RaidAttemptTracker("test-828", "dungeon", 0).Begin(raid.Boss, PveRegion, raiders, raiders, world.Now, -1);
            return raid;
        }

        private static GameObject Choice(GameBot tank)
        {
            ((BotBrain)tank.Brain).AttackMostWanted();
            return tank.TargetObject;
        }

        [Test]
        public void TheBossOnAnotherPartysHealerIsTakenBackByTheNearestRaidTank()
        {
            Raid raid = Make();
            using (raid.World)
            {
                GameBot nearest = raid.Tanks[0];
                // Party B's healer: party A's tank (the nearest) never taunted for another party before; party C's two tanks
                // have no healer of theirs under him, so their own add stays their choice unless they have a duty.
                raid.Boss.TargetObject = raid.Healers[1];
                Assert.Multiple(() =>
                {
                    Assert.That(RaidAttempt.Of(nearest)?.Boss, Is.SameAs(raid.Boss), "the tank is in the boss's live attempt");
                    Assert.That(EpicEncounterTactics.IsTankLiving(nearest), Is.True);
                    Assert.That(EpicEncounterTactics.For(raid.Boss), Is.Null, "no catalog tactic");
                    Assert.That(nearest.Group.IsInTheGroup(raid.Healers[1]), Is.False, "the healer is in another party");
                });
                Assert.That(Choice(nearest), Is.SameAs(raid.Boss), "the nearest raid tank turns from its add to the boss");
                RaidTanking.Pick pick = RaidTanking.PickOf(raid.Boss);
                Assert.That(pick.Taunter, Is.SameAs(nearest), "and is the one that taunts him back");
                Assert.That(pick.Main, Is.Not.Null, "he has a main tank");
                Assert.That(pick.Off, Is.Not.Null.And.Not.SameAs(pick.Main), "and an off-tank");

                int idle = 0;
                foreach (GameBot tank in raid.Tanks.Skip(1))
                {
                    RaidTanking.Duty duty = RaidTanking.DutyOf(tank, pick);
                    GameObject chose = Choice(tank);
                    if (duty == RaidTanking.Duty.None)
                    {
                        idle++;
                        Assert.That(chose, Is.Not.SameAs(raid.Boss), tank.Name + ": no duty, it keeps its own fight");
                    }
                    else Assert.That(chose, Is.SameAs(raid.Boss), tank.Name + ": " + duty + " holds the boss");
                }
                Assert.That(idle, Is.GreaterThanOrEqualTo(1), "a tank with no duty keeps its own fight");
            }
        }

        [Test]
        public void TheBossOnATankIsNotTauntedOffItAndHealersAreNeverPicked()
        {
            Raid raid = Make();
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Tanks[1];
                Choice(raid.Tanks[0]);
                RaidTanking.Pick pick = RaidTanking.PickOf(raid.Boss);
                Assert.That(pick.Taunter, Is.Null, "on a tank: nobody taunts him off it");
                foreach (GameBot healer in raid.Healers)
                {
                    Assert.That(RaidTanking.DutyOf(healer, pick), Is.EqualTo(RaidTanking.Duty.None), healer.Name);
                    Assert.That(RaidTanking.Think(healer, raid.World.Now), Is.Null, healer.Name + ": a healer never holds him");
                }
            }
        }

        [Test]
        public void ABossOutOfTheFightMovesNobody()
        {
            Raid raid = Make();
            using (raid.World)
            {
                raid.Boss.TargetObject = null;
                Assert.That(Choice(raid.Tanks[0]), Is.Not.SameAs(raid.Boss), "before the pull nobody walks in early");
                Assert.That(RaidTanking.Holding(raid.Tanks[0], raid.Boss, raid.World.Now), Is.False);
            }
        }
    }
}
