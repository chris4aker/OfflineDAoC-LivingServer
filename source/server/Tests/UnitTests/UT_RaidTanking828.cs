using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #828 step 2 (owner 128A): raid tanks hold every raid boss for the whole raid (RaidTanking). Pure rules (the main tank
    /// and off-tank and the hand-over on a death, the taunter, the duties, the bosses left to their own rule, which bots may
    /// be picked) and the wiring through the real BotBrain.AttackMostWanted in the fight harness: a three-party raid on a
    /// boss with no catalog tactic, the boss on another party's healer. The review of #940: tactics win (Kvasir's cold
    /// carriers, the Air primal's melee and Spindler Broodmother's add party are never picked), the taunter is picked again
    /// when his target changes, the off-tank takes over when the main tank dies, and an ended attempt's picks go. Autonomous
    /// gamebots only. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidTanking828
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort PveRegion = 571;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private System.Func<int, Spell> _itemSpell;
        private bool _kvasirColdHeal;

        [SetUp]
        public void Remember()
        {
            _itemSpell = EpicEncounterTactics.ItemSpell;
            _kvasirColdHeal = EpicEncounterMechanics.AllowKvasirColdHeal;
            Reset();
        }

        [TearDown]
        public void Restore()
        {
            EpicEncounterTactics.ItemSpell = _itemSpell;
            EpicEncounterMechanics.AllowKvasirColdHeal = _kvasirColdHeal;
            Reset();
        }

        private static void Reset()
        {
            RaidTanking.ResetForTests();
            RaidAttemptRows.ResetForTests();
            EpicEncounterTactics.ResetAddPartiesForTests();
        }

        private static readonly PropertyInfo Clock = typeof(GameLoop).GetProperty(nameof(GameLoop.GameLoopTime));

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
                         "Torst" })
                Assert.That(RaidTanking.OwnRule(catalog, EpicEncounterTactics.For(catalog)), Is.True, catalog + ": the catalog taunt");
            Assert.That(RaidTanking.OwnRule("HighLordBaelerdoth", EpicEncounterTactics.For("HighLordBaelerdoth")), Is.False,
                "a catalog boss without a taunt rule gets the raid's tanks");
            Assert.That(RaidTanking.OwnRule("SomeDungeonBoss", null), Is.False, "every other raid boss");
        }

        /// <summary>
        /// #860 (rc.5, e3e9016): Summoner Roesia's catalog taunt left her out of the raid tanking (OwnRule), so her tanks held
        /// her 11.9 s a fight (taunts=12) against Cunovinda's 248.5 s (taunts=132), and 0 of her 78 taunt rows held. She has
        /// no adds and no spread for a catalog taunt to override, so she gets the raid tanking as Cunovinda does.
        /// </summary>
        [Test]
        public void SummonerRoesiaGetsTheRaidTanksAsCunovindaDoes()
        {
            foreach (string summoner in new[] { "SummonerRoesia", "SummonerCunovinda" })
            {
                EpicEncounterTactics.Tactic t = EpicEncounterTactics.For(summoner);
                Assert.That(t, Is.Not.Null, summoner + " keeps her catalog tactic (tether, fight at home)");
                Assert.That(t.TanksTaunt, Is.False, summoner + ": no catalog taunt");
                Assert.That(t.FightAtHomeRadius, Is.EqualTo(1000), summoner + ": her home is unchanged");
                Assert.That(RaidTanking.OwnRule(summoner, t), Is.False, summoner + ": main tank, off-tank, taunt back and protect");
            }
            Assert.That(EpicEncounterTactics.TauntOn(EpicEncounterTactics.For("SummonerRoesia"), 0), Is.False,
                "her taunt rows come from the raid tanking (rule=raid-*), not the catalog");
        }

        [Test]
        public void OnlyAutonomousTanksOutsideAPlayersGroupArePicked()
        {
            Assert.That(RaidTanking.MayTank(true, false, true), Is.True);
            Assert.That(RaidTanking.MayTank(false, false, true), Is.False, "a companion or a player");
            Assert.That(RaidTanking.MayTank(true, true, true), Is.False, "a gamebot in a player's group");
            Assert.That(RaidTanking.MayTank(true, false, false), Is.False, "not a tank");
        }

        [Test]
        public void TheTacticWinsOverTheHold()
        {
            var boss = (GameNPC)RuntimeHelpers.GetUninitializedObject(typeof(GameNPC));
            var add = (GameNPC)RuntimeHelpers.GetUninitializedObject(typeof(GameNPC));
            var A = EpicEncounterTactics.BotAction.Retarget;
            Assert.That(EpicEncounterTactics.LetsHold(default, boss, false), Is.True, "no opinion");
            Assert.That(EpicEncounterTactics.LetsHold(new(A, boss, null, "the boss"), boss, false), Is.True, "sent to him");
            Assert.That(EpicEncounterTactics.LetsHold(new(A, add, null, "his add"), boss, false), Is.False, "sent elsewhere");
            Assert.That(EpicEncounterTactics.LetsHold(new(EpicEncounterTactics.BotAction.StandOff, boss, null, "off him"), boss, false), Is.False);
            Assert.That(EpicEncounterTactics.LetsHold(new(EpicEncounterTactics.BotAction.LeadHome, boss, null, "home"), boss, false), Is.True,
                "leading him home is holding him");
            Assert.That(EpicEncounterTactics.LetsHold(new(EpicEncounterTactics.BotAction.Reposition, boss, null, "out of a hazard"), boss, false),
                Is.True, "a step that keeps it on him");
            Assert.That(EpicEncounterTactics.LetsHold(default, boss, true), Is.False, "must not hit him");
        }

        // ---- the harness: the real brain -----------------------------------------------------------------------------------

        private sealed class Raid
        {
            public RvrFightWorld World;
            public GameNPC Boss;
            public GameBot[] Tanks;
            public GameBot[] Healers;
            public Dictionary<GameBot, GameNPC> Adds = new();
            public Region Region;
            public Group[] Parties;
            public RaidAttemptTracker Tracker;
        }

        /// <summary>Plain monsters under the type names the rules are keyed by (DungeonRulesFor, the catalog's For): the real
        /// scripts load world templates in AddToWorld, which CI has not got.</summary>
        private sealed class Kvasir : GameNPC { }
        private sealed class AirPrimal : GameNPC { }
        private sealed class WaterPrimal : GameNPC { }
        private sealed class SpindlerBroodmother : GameNPC { }
        private sealed class SBAdds : GameNPC { }
        private sealed class HighLordBaelerdoth : GameNPC { }

        private static GameNPC Monster(RvrFightWorld world, Region region, string name, byte level, int x, int y) =>
            Monster<GameNPC>(world, region, name, level, x, y);

        private static GameNPC Monster<TNpc>(RvrFightWorld world, Region region, string name, byte level, int x, int y)
            where TNpc : GameNPC, new()
        {
            var npc = new TNpc { Name = name, Level = level, Realm = eRealm.None };
            Assert.That(world.Place(npc, region, x, y), Is.True, name + " placed");
            return npc;
        }

        /// <summary>
        /// Three bot-only parties of an autonomous raid around a boss with no catalog tactic, in one live raid attempt. Four
        /// tanks (so at least one has no duty); each was hit a moment ago by its own add, so its own choice is that add.
        /// </summary>
        private static Raid Make() => Make<GameNPC>("a raid boss");

        private static Raid Make<TBoss>(string bossName, System.Action<Raid> before = null) where TBoss : GameNPC, new()
        {
            var world = new RvrFightWorld(828, RvrFightRehearsal.Repeatable);
            Region region = world.AddRegion(PveRegion, PveRegion, "#828 raid floor (rehearsal)");
            var raid = new Raid { World = world, Region = region };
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
            raid.Parties =
            [
                world.Form(new List<GameLiving> { raid.Tanks[0], raid.Healers[0] }),
                world.Form(new List<GameLiving> { raid.Tanks[1], raid.Healers[1] }),
                world.Form(new List<GameLiving> { raid.Tanks[2], raid.Tanks[3], raid.Healers[2] }),
            ];
            raid.Boss = Monster<TBoss>(world, region, bossName, 65, X, Y);
            for (int i = 0; i < raid.Tanks.Length; i++)
                raid.Adds[raid.Tanks[i]] = Monster(world, region, "an add", 50, raid.Tanks[i].X + 120, Y + 150);
            before?.Invoke(raid);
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
            raid.Tracker = new RaidAttemptTracker("test-828", "dungeon", 0);
            raid.Tracker.Begin(raid.Boss, PveRegion, raiders, raiders, world.Now, -1);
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
                Assert.That(RaidTanking.PickOf(raid.Boss), Is.EqualTo(default(RaidTanking.Pick)), "nothing picked");
            }
        }

        private static void Think(Raid raid)
        {
            foreach (GameBot tank in raid.Tanks)
                RaidTanking.Think(tank, raid.World.Now);
        }

        private static void AssertNeverPicked(RaidTanking.Pick pick, IEnumerable<GameBot> barred, string why)
        {
            foreach (GameBot bot in barred)
            {
                Assert.That(pick.Main, Is.Not.SameAs(bot), bot.Name + " is not the main tank: " + why);
                Assert.That(pick.Off, Is.Not.SameAs(bot), bot.Name + " is not the off-tank: " + why);
                Assert.That(pick.Taunter, Is.Not.SameAs(bot), bot.Name + " does not taunt: " + why);
            }
        }

        private const int ColdDdId = 9_828;

        [Test]
        public void KvasirsColdCarriersNeverHoldHimAndAnotherTankDoes()
        {
            EpicEncounterMechanics.AllowKvasirColdHeal = true;
            var cold = new Spell(new DbSpell
            {
                SpellID = ColdDdId, Type = eSpellType.DirectDamage.ToString(), Target = "Enemy", Damage = 95,
                DamageType = (int)eDamageType.Cold, Range = 1500
            }, 50);
            EpicEncounterTactics.ItemSpell = id => id == ColdDdId ? cold : null;
            Raid raid = Make<Kvasir>("Icelord Kvasir", r =>
            {
                // TankA (the nearest, top ranked): a cold poison on its weapon. TankB: a cold reactive proc on its armor.
                Assert.That(r.Tanks[0].ActiveWeapon, Is.Not.Null, "TankA is armed");
                r.Tanks[0].ActiveWeapon.PoisonSpellID = ColdDdId;
                var plate = GameInventoryItem.Create(new DbItemTemplate
                {
                    Id_nb = "ut828-cold-plate", Name = "Cold proc plate", Level = 50, Object_Type = (int)eObjectType.Plate,
                    Item_Type = (int)eInventorySlot.TorsoArmor, ProcSpellID = ColdDdId, Condition = 50000, MaxCondition = 50000,
                    Durability = 50000, MaxDurability = 50000, Quality = 100, AllowedClasses = "0",
                });
                Assert.That(r.Tanks[1].Inventory.AddItem(eInventorySlot.TorsoArmor, plate), Is.True, "TankB wears it");
            });
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Assert.Multiple(() =>
                {
                    Assert.That(EpicEncounterTactics.MeleeForbidden(raid.Tanks[0], raid.Boss), Is.True, "TankA's weapon heals him");
                    Assert.That(EpicEncounterTactics.ArmorProcForbidden(raid.Tanks[1], raid.Boss), Is.True, "TankB's armor heals him");
                    Assert.That(EpicEncounterTactics.TacticLetsHold(raid.Tanks[0], raid.Boss, raid.World.Now), Is.False);
                    Assert.That(EpicEncounterTactics.TacticLetsHold(raid.Tanks[1], raid.Boss, raid.World.Now), Is.False);
                    Assert.That(EpicEncounterTactics.TacticLetsHold(raid.Tanks[2], raid.Boss, raid.World.Now), Is.True, "a clean tank");
                });
                Think(raid);
                RaidTanking.Pick pick = RaidTanking.PickOf(raid.Boss);
                AssertNeverPicked(pick, raid.Tanks.Take(2), "cold heals Kvasir");
                Assert.That(pick.Main, Is.Not.Null, "a clean tank holds him");
                Assert.That(pick.Off, Is.Not.Null, "and another is his off-tank");
                Assert.That(pick.Taunter, Is.SameAs(raid.Tanks[2]), "the nearest clean tank taunts him off the healer");
                Assert.That(raid.Tanks[0].TargetObject, Is.Not.SameAs(raid.Boss), "the cold weapon is not sent onto him");
                Assert.That(raid.Tanks[1].TargetObject, Is.Not.SameAs(raid.Boss), "nor the cold armor");
            }
        }

        [Test]
        public void TheAirPrimalsMeleeTanksGoToTheOtherPrimalNotOnTheFlyer()
        {
            Raid raid = Make<AirPrimal>("Corrupt Air Primal", r => Monster<WaterPrimal>(r.World, r.Region, "Corrupt Water Primal", 65, X - 400, Y + 400));
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Think(raid);
                RaidTanking.Pick pick = RaidTanking.PickOf(raid.Boss);
                AssertNeverPicked(pick, raid.Tanks, "melee can't reach the flyer: the tactic sends them to the Water primal");
                foreach (GameBot tank in raid.Tanks)
                    Assert.That(tank.TargetObject, Is.Not.SameAs(raid.Boss), tank.Name);
            }
        }

        [Test]
        public void SpindlerBroodmothersAddPartyTankStaysOnHerNewborns()
        {
            Raid raid = Make<SpindlerBroodmother>("Spindler Broodmother", r =>
            {
                Monster<SBAdds>(r.World, r.Region, "a newborn", 50, X - 200, Y - 300);
                // Party A (the nearest, top ranked tank) is her add party; B and C are not.
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[0], true, r.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[1], false, r.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[2], false, r.World.Now);
            });
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Assert.That(EpicEncounterTactics.TacticLetsHold(raid.Tanks[0], raid.Boss, raid.World.Now), Is.False, "the add party's tank");
                Think(raid);
                RaidTanking.Pick pick = RaidTanking.PickOf(raid.Boss);
                AssertNeverPicked(pick, raid.Tanks.Take(1), "the add party keeps her newborns off");
                Assert.That(pick.Main, Is.Not.Null, "another tank holds her");
                Assert.That(pick.Taunter, Is.SameAs(raid.Tanks[1]), "the nearest tank outside the add party taunts her");
            }
        }

        [Test]
        public void TheTacticProbeWritesNoEncounterState()
        {
            // High Lord Baelerdoth: a spread boss with no taunt rule. HealerA stands within his spread around his target (HealerC,
            // another party), so the tactic sends it out: the probe must not mark it sent out nor trace his target (the
            // EPIC_SPREAD_TARGET row is written only for a new entry of that trace).
            Raid raid = Make<HighLordBaelerdoth>("High Lord Baelerdoth");
            var traced = (System.Collections.IDictionary)typeof(EpicEncounterTactics)
                .GetField("SpreadTargets", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            using (raid.World)
            {
                try
                {
                    GameBot healer = raid.Healers[0];
                    raid.Boss.TargetObject = raid.Healers[2];
                    Assert.That(EpicEncounterTactics.For(raid.Boss)?.SpreadRadius, Is.GreaterThan(0), "a catalog spread boss");
                    EpicEncounterTactics.ResetSpreadForTests();
                    lock (traced) traced.Remove(raid.Boss);

                    Assert.That(EpicEncounterTactics.TacticLetsHold(healer, raid.Boss, raid.World.Now), Is.True,
                        "a spread step keeps a raider on him");
                    Assert.That(EpicEncounterTactics.Probing, Is.False, "the probe ended");
                    Assert.That(EpicEncounterTactics.WasSentOut(healer, raid.Boss, raid.World.Now), Is.False, "the probe sent nobody out");
                    lock (traced) Assert.That(traced.Contains(raid.Boss), Is.False, "the probe traced no target (no EPIC_SPREAD_TARGET)");

                    // Control: the real decision does both, so the probe reached the same spread step.
                    EpicEncounterTactics.Advice real = EpicEncounterTactics.Decide(healer, raid.Boss,
                        raid.World.Livings.OfType<GameNPC>().ToList(), EpicEncounterTactics.PartyIndex(healer), false);
                    Assert.That(real.Reason, Does.StartWith("spread:"), "the real decision steps it out");
                    Assert.That(EpicEncounterTactics.WasSentOut(healer, raid.Boss, raid.World.Now), Is.True, "the real decision marks it");
                    lock (traced) Assert.That(traced.Contains(raid.Boss), Is.True, "and traces his target");
                }
                finally
                {
                    EpicEncounterTactics.ResetSpreadForTests();
                    lock (traced) traced.Remove(raid.Boss);
                }
            }
        }

        [Test]
        public void TheTaunterIsPickedAgainWhenHisTargetChanges()
        {
            Raid raid = Make();
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Think(raid);
                Assert.That(RaidTanking.PickOf(raid.Boss).Taunter, Is.SameAs(raid.Tanks[0]));
                // The same moment, he turns to a tank: no stale taunter takes him off it.
                raid.Boss.TargetObject = raid.Tanks[1];
                Think(raid);
                Assert.That(RaidTanking.PickOf(raid.Boss).Taunter, Is.Null, "picked again: on a tank, nobody taunts");
            }
        }

        [Test]
        public void TheOffTankTakesOverWhenTheMainTankDies()
        {
            Raid raid = Make();
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Think(raid);
                RaidTanking.Pick before = RaidTanking.PickOf(raid.Boss);
                Assert.That(before.Main, Is.Not.Null);
                Assert.That(before.Off, Is.Not.Null);
                var main = (GameBot)before.Main;
                var off = (GameBot)before.Off;
                main.Health = 0;
                Assert.That(main.IsAlive, Is.False, "the main tank fell");
                long was = raid.World.Now;
                Clock.SetValue(null, was + RaidTanking.PickMilliseconds + 100);
                try
                {
                    Think(raid);
                }
                finally
                {
                    Clock.SetValue(null, was);
                }
                RaidTanking.Pick after = RaidTanking.PickOf(raid.Boss);
                Assert.That(after.Main, Is.SameAs(off), "the off-tank is the main tank now");
                Assert.That(after.Off, Is.Not.Null.And.Not.SameAs(main).And.Not.SameAs(off), "a new off-tank");
                Assert.That(RaidTanking.DutyOf(off, after), Is.Not.EqualTo(RaidTanking.Duty.None));
                Assert.That(off.TargetObject, Is.SameAs(raid.Boss), "and it holds him");
            }
        }

        [Test]
        public void AnEndedAttemptTakesItsPicksWithIt()
        {
            Raid raid = Make();
            using (raid.World)
            {
                raid.Boss.TargetObject = raid.Healers[2];
                Think(raid);
                Assert.That(RaidTanking.PickOf(raid.Boss).Main, Is.Not.Null);
                raid.Tracker.End("stopped", raid.Tanks.Length + raid.Healers.Length, -1, -1, -1, -1, -1, raid.World.Now);
                Assert.That(RaidTanking.PickOf(raid.Boss), Is.EqualTo(default(RaidTanking.Pick)), "forgotten with the attempt");
                Assert.That(RaidTanking.Think(raid.Tanks[0], raid.World.Now), Is.Null, "no live attempt: nobody is moved");
            }
        }
    }
}
