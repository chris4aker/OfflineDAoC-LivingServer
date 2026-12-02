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
    /// #828 step 3 (owner Q131 = B): in an autonomous raid fight a tank's Protect goes on the raid healer the boss is on, in
    /// any party of the raid, else the raid healer nearest him, skipping a healer another tank protects; none when the boss's
    /// tactic bars the tank from holding him, and today's peel on a boss with his own taunt rule (RaidProtect). Pure rules,
    /// then the real BotBrain peel in the fight harness: a three-party raid where the boss's target is not the tank's party's
    /// first healer (today's choice). Outside a raid the peel is unchanged. Autonomous gamebots only. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidProtect828
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort PveRegion = 571;
        private const int X = 30_000, Y = 30_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        [TearDown]
        public void Reset()
        {
            RaidTanking.ResetForTests();
            RaidAttemptRows.ResetForTests();
            EpicEncounterTactics.ResetAddPartiesForTests();
        }

        private static GameLiving Living() => (GameLiving)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));

        private static RaidProtect.Candidate<GameLiving> C(GameLiving h, float toBoss, float toTank = 300, bool other = false) =>
            new(h, toBoss, toTank, other);

        // ---- pure ----------------------------------------------------------------------------------------------------------

        [Test]
        public void TheHealerTheBossIsOnComesFirstThenTheNearestHim()
        {
            GameLiving a = Living(), b = Living(), c = Living();
            Assert.That(RaidProtect.Pick(c, new[] { C(a, 100), C(b, 50), C(c, 900) }), Is.SameAs(c), "the boss is on him");
            Assert.That(RaidProtect.Pick(null, new[] { C(a, 400), C(b, 150), C(c, 900) }), Is.SameAs(b), "else the nearest the boss");
            Assert.That(RaidProtect.Pick(Living(), new[] { C(a, 400), C(b, 150) }), Is.SameAs(b),
                "the boss on someone else (a tank, a caster): the healer nearest him");
            Assert.That(RaidProtect.Pick<GameLiving>(a, []), Is.Null, "no healer: today's peel");
        }

        [Test]
        public void AHealerAnotherTankProtectsOrOutOfReachIsSkipped()
        {
            GameLiving a = Living(), b = Living(), c = Living();
            Assert.That(RaidProtect.Pick(a, new[] { C(a, 10, other: true), C(b, 300) }), Is.SameAs(b),
                "one Protect per healer: a second tank covers the next one");
            Assert.That(RaidProtect.Pick(a, new[] { C(a, 10, RaidProtect.Reach + 1), C(b, 300) }), Is.SameAs(b), "Protect's reach");
            Assert.That(RaidProtect.Pick(null, new[] { C(a, 100, other: true), C(c, 200, RaidProtect.Reach + 1) }), Is.Null);
            Assert.That(RaidProtect.Reach, Is.EqualTo(SkillHandler.ProtectAbilityHandler.PROTECT_DISTANCE));
        }

        [Test]
        public void TheTacticWinsOverProtect()
        {
            Assert.That(RaidProtect.Decide(false, true, true), Is.EqualTo(RaidProtect.Kind.None), "no raid fight: today's peel");
            Assert.That(RaidProtect.Decide(true, false, true), Is.EqualTo(RaidProtect.Kind.Withhold), "the tactic bars him: no Protect");
            Assert.That(RaidProtect.Decide(true, true, true), Is.EqualTo(RaidProtect.Kind.Protect));
            Assert.That(RaidProtect.Decide(true, true, false), Is.EqualTo(RaidProtect.Kind.None), "no healer to pick: today's peel");
        }

        [Test]
        public void AnyHealerOfTheRaidMayBeProtectedButNotATank()
        {
            Assert.That(RaidProtect.MayProtect(true, false), Is.True, "any healer: a gamebot, a companion, a player's bot, a player (Q131 = B)");
            Assert.That(RaidProtect.MayProtect(false, false), Is.False, "not a healer");
            Assert.That(RaidProtect.MayProtect(true, true), Is.False, "a healing tank (a paladin) is a tank");
        }

        [Test]
        public void OfTwoProtectsOnOneHealerOnlyTheLowestTanksStays()
        {
            Assert.That(RaidProtect.TakenByOther(false, [], 5), Is.False, "nobody protects him");
            Assert.That(RaidProtect.TakenByOther(true, [], 5), Is.False, "only ours");
            Assert.That(RaidProtect.TakenByOther(false, [9], 5), Is.True, "another tank's");
            Assert.That(RaidProtect.TakenByOther(true, [9], 5), Is.False, "both on him: ours stays (the lower id)");
            Assert.That(RaidProtect.TakenByOther(true, [3], 5), Is.True, "both on him: the other stays, ours moves on");
        }

        [Test]
        public void TheMainTankTakesTheHealerTheBossIsOnAndTheOthersLeaveHimToIt()
        {
            GameLiving a = Living(), b = Living();
            var protectedA = new[] { C(a, 10, other: true), C(b, 300) };
            Assert.That(RaidProtect.Pick(a, protectedA, RaidProtect.MainTank.ThisTank), Is.SameAs(a), "the main tank takes him from another tank");
            Assert.That(RaidProtect.Pick(a, new[] { C(a, 10, RaidProtect.Reach + 1), C(b, 300) }, RaidProtect.MainTank.ThisTank), Is.SameAs(b),
                "out of the main tank's reach: the plain pick");
            Assert.That(RaidProtect.Pick(a, new[] { C(a, 10), C(b, 300) }, RaidProtect.MainTank.OtherTank), Is.SameAs(b),
                "another tank leaves him to the main tank");
            Assert.That(RaidProtect.Pick(a, new[] { C(a, 10), C(b, 300) }), Is.SameAs(a), "no main tank in reach: the plain pick");
            Assert.That(RaidProtect.Pick(a, new[] { new RaidProtect.Candidate<GameLiving>(a, 10, 300, true, true), C(b, 300) },
                RaidProtect.MainTank.ThisTank), Is.SameAs(b), "a player's or a player-group tank's Protect is never taken: the next healer");
        }

        // ---- the harness: the real brain's peel ----------------------------------------------------------------------------

        private sealed class Raid
        {
            public RvrFightWorld World;
            public GameNPC Boss;
            public GameBot Tank, OtherTank, NoHealerTank;
            /// <summary>The tank's party: Healers[0] is its first healer (today's Protect), Healers[1] the one nearer the boss.</summary>
            public GameBot[] Healers;
            /// <summary>The other party's healer: the raid's healer nearest the boss.</summary>
            public GameBot OtherHealer;
            public Group[] Parties;
        }

        /// <summary>A real player's healer as far as the raid Protect choice reads him (no client: never sent a packet).</summary>
        private sealed class PlayerHealer : GamePlayer
        {
            private PlayerHealer() : base(null, null) { }
            public ICharacterClass Class;
            public int PositionX, PositionY;
            public override ICharacterClass CharacterClass => Class;
            public override bool IsAlive => true;
            public override int X => PositionX;
            public override int Y => PositionY;
            public override int Z => 0;
            public override ushort CurrentRegionID { get => PveRegion; set { } }
        }

        private static PlayerHealer NewPlayerHealer(GameBot cleric, int x, int y)
        {
            var player = (PlayerHealer)RuntimeHelpers.GetUninitializedObject(typeof(PlayerHealer));
            player.Class = cleric.CharacterClass;
            player.PositionX = x;
            player.PositionY = y;
            return player;
        }

        /// <summary>Puts <paramref name="bot"/> in a player's group as far as the bot-type rules read it (GameBot.IsPlayerLedGroup).</summary>
        private static void InPlayersGroup(GameBot bot) =>
            typeof(GameBot).GetProperty(nameof(GameBot.PlayerGroupLeader)).SetValue(bot,
                (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer)));

        private sealed class SpindlerBroodmother : GameNPC { }
        private sealed class SBAdds : GameNPC { }
        private sealed class Legion : GameNPC { }

        private static GameNPC Monster<TNpc>(RvrFightWorld world, Region region, string name, byte level, int x, int y)
            where TNpc : GameNPC, new()
        {
            var npc = new TNpc { Name = name, Level = level, Realm = eRealm.None };
            Assert.That(world.Place(npc, region, x, y), Is.True, name + " placed");
            return npc;
        }

        /// <summary>
        /// Three bot-only parties of an autonomous raid around a boss: the tank's party has two clerics, the first far from the
        /// boss, the second near him; the second party's cleric is nearest him of all; the third party is a tank and a wizard,
        /// no healer. <paramref name="raid"/> false: no raid attempt (an ordinary group fight).
        /// </summary>
        private static Raid Make<TBoss>(string bossName, bool raid = true, System.Action<Raid, Region> before = null,
            System.Func<Raid, GameLiving[]> extraRaiders = null)
            where TBoss : GameNPC, new()
        {
            var world = new RvrFightWorld(8283, RvrFightRehearsal.Repeatable);
            Region region = world.AddRegion(PveRegion, PveRegion, "#828 step 3 raid floor (rehearsal)");
            var r = new Raid { World = world };
            GameBot Bot(eCharacterClass c, string name, int x, int y)
            {
                GameBot bot = world.NewBot(eRealm.Albion, c, 50, name, "GroupPve");
                Assert.That(world.Place(bot, region, x, y), Is.True, name + " placed");
                return bot;
            }
            r.Tank = Bot(eCharacterClass.Armsman, "TankA", X + 150, Y);
            r.Healers = [Bot(eCharacterClass.Cleric, "FarCleric", X - 700, Y), Bot(eCharacterClass.Cleric, "NearCleric", X - 250, Y + 100)];
            r.OtherTank = Bot(eCharacterClass.Armsman, "TankB", X + 400, Y + 300);
            r.OtherHealer = Bot(eCharacterClass.Cleric, "OtherCleric", X - 100, Y - 100);
            r.NoHealerTank = Bot(eCharacterClass.Armsman, "TankC", X + 300, Y - 300);
            GameBot wizard = Bot(eCharacterClass.Wizard, "WizardC", X + 500, Y - 400);
            foreach (GameBot tank in new[] { r.Tank, r.OtherTank, r.NoHealerTank })
                if (!tank.HasAbility(Abilities.Protect))
                    tank.AddAbility(SkillBase.GetAbility(Abilities.Protect, 3), false);
            r.Parties =
            [
                world.Form(new List<GameLiving> { r.Tank, r.Healers[0], r.Healers[1] }),
                world.Form(new List<GameLiving> { r.OtherTank, r.OtherHealer }),
                world.Form(new List<GameLiving> { r.NoHealerTank, wizard }),
            ];
            r.Boss = Monster<TBoss>(world, region, bossName, 65, X, Y);
            before?.Invoke(r, region);
            world.Tick();
            if (raid)
            {
                GameLiving[] raiders = [r.Tank, r.OtherTank, r.NoHealerTank, .. r.Healers, r.OtherHealer, wizard, .. (extraRaiders?.Invoke(r) ?? [])];
                new RaidAttemptTracker("test-828-3", "dungeon", 0).Begin(r.Boss, PveRegion, raiders, raiders, world.Now, -1);
            }
            return r;
        }

        /// <summary>The tank's peel, as BotBrain.AttackMostWanted runs it, then the effect services start what it put on.</summary>
        private static void Peel(Raid r, GameBot tank)
        {
            typeof(BotBrain).GetField("_nextTankPeelTick", Hidden).SetValue(tank.Brain, 0L);
            typeof(BotBrain).GetMethod("MaintainTankPeel", Hidden).Invoke(tank.Brain, null);
            r.World.Tick();
        }

        private static GameLiving ProtectedBy(GameBot tank, IEnumerable<GameLiving> among) =>
            among.FirstOrDefault(h => h.effectListComponent.GetAbilityEffects(eEffect.Protect)
                .OfType<ProtectECSGameEffect>().Any(p => p.Source == tank && p.Target == h));

        private static GameLiving[] Everyone(Raid r) => [.. r.Healers, r.OtherHealer];

        [Test]
        public void ARaidTankProtectsThePartyHealerTheBossIsOnNotItsFirstHealer()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(r.Tank.HasAbility(Abilities.Protect), Is.True);
                    Assert.That(RaidAttempt.Of(r.Tank)?.Boss, Is.SameAs(r.Boss), "the tank is in the boss's live attempt");
                    Assert.That(r.Tank.Group.GetMembersInTheGroup().OfType<GameBot>().First(m => m != r.Tank), Is.SameAs(r.Healers[0]),
                        "today's peel would protect the far cleric");
                });
                r.Boss.TargetObject = r.Healers[1];
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[1]), "Protect is on the healer the boss is on");
            }
        }

        [Test]
        public void TheBossOnAnotherPartysHealerIsProtectedByTheTankAcrossParties()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.OtherHealer;
                Assert.That(r.Tank.Group.IsInTheGroup(r.OtherHealer), Is.False, "another party's healer");
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.OtherHealer), "Q131 = B: any healer in the raid");
            }
        }

        [Test]
        public void TheBossOnATankMakesTheTankProtectTheRaidHealerNearestHim()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.OtherTank;
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.OtherHealer), "the raid's healer nearest him, another party's");
            }
        }

        [Test]
        public void AHealerAnotherTankProtectsIsLeftToItAndTheNextIsCovered()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.OtherHealer;
                Peel(r, r.OtherTank);
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.OtherHealer), "its own party's healer the boss is on");
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.OtherHealer), "not taken from the other tank");
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[1]), "the next healer nearest him");
            }
        }

        [Test]
        public void ARaidTankWithNoHealerInItsPartyStillProtectsTheRaids()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.OtherHealer;
                Peel(r, r.NoHealerTank);
                Assert.That(ProtectedBy(r.NoHealerTank, Everyone(r)), Is.SameAs(r.OtherHealer));
            }
        }

        [Test]
        public void AGamebotTankInAPlayersGroupKeepsTodaysPeel()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                InPlayersGroup(r.Tank);
                Assert.That(r.Tank.IsPlayerLedGroup, Is.True);
                Assert.That(RaidAttempt.Of(r.Tank)?.Boss, Is.SameAs(r.Boss), "it is in the boss's live attempt");
                r.Boss.TargetObject = r.OtherHealer;
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[0]), "today's choice: its party's first healer");
            }
        }

        [Test]
        public void AGamebotHealerInAPlayersGroupIsProtectedByARaidTank()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                InPlayersGroup(r.OtherHealer);
                Assert.That(r.OtherHealer.IsPlayerLedGroup, Is.True);
                r.Boss.TargetObject = r.OtherHealer;
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.OtherHealer), "Q131 = B: a player's group's healer too");
            }
        }

        [Test]
        public void ARealPlayersHealerIsTheRaidTanksChoice()
        {
            PlayerHealer player = null;
            Raid r = Make<GameNPC>("a raid boss", extraRaiders: raid => [player = NewPlayerHealer(raid.Healers[0], X - 50, Y + 50)]);
            using (r.World)
            {
                Assert.That(RaidAttempt.Of(player)?.Boss, Is.SameAs(r.Boss), "the player is in the attempt");
                r.Boss.TargetObject = player;
                // A real player can't be put in the stand-in world (no client), so the choice MaintainTankPeel applies is read.
                RaidProtect.Choice choice = RaidProtect.ChooseFor(r.Tank, r.World.Now);
                Assert.That(choice.Kind, Is.EqualTo(RaidProtect.Kind.Protect));
                Assert.That(choice.Target, Is.SameAs(player), "Q131 = B: a real player's healer the boss is on");
                Assert.That(RaidProtect.RaidHealers(r.Tank, [player]), Is.EquivalentTo(new GameLiving[] { player }));
            }
        }

        [Test]
        public void TwoProtectsPutOnOneHealerInOneTickEndWithOne()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.OtherHealer;
                // The race: both tanks' peels fell on the same tick, and each saw him free.
                SkillHandler.ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(r.Tank, r.OtherHealer);
                SkillHandler.ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(r.OtherTank, r.OtherHealer);
                r.World.Tick();
                // His side of a pair is kept by name (EffectListComponent: "Guard, Intercept, and Protect use the names of both
                // the source and the target"). In game the names differ, so both stay on him (the review of #968); this world
                // has no translations, so the second may only renew the first and leave the second tank's own side dangling.
                // Either way, after both peels exactly one tank's Protect is on him and the other covers another healer.
                GameBot[] onHim = new[] { r.Tank, r.OtherTank }.Where(t => ProtectedBy(t, [r.OtherHealer]) != null).ToArray();
                Assert.That(onHim, Is.Not.Empty, "one is on him at least");
                Assert.That(r.Tank.effectListComponent.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                    .Any(p => p.Source == r.Tank && p.Target == r.OtherHealer), Is.True, "the first tank's own side");
                Assert.That(r.OtherTank.effectListComponent.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                    .Any(p => p.Source == r.OtherTank && p.Target == r.OtherHealer), Is.True, "the second tank's own side");
                GameBot keeper = onHim.Length == 2 ? onHim.OrderBy(t => t.ObjectID).First() : onHim[0];
                GameBot mover = keeper == r.Tank ? r.OtherTank : r.Tank;
                Peel(r, mover);
                Peel(r, keeper);
                Assert.That(ProtectedBy(keeper, Everyone(r)), Is.SameAs(r.OtherHealer), "one tank keeps him");
                GameLiving moved = ProtectedBy(mover, Everyone(r));
                Assert.That(moved, Is.Not.Null.And.Not.SameAs(r.OtherHealer), "the other moves on to the next healer");
                Assert.That(r.OtherHealer.effectListComponent.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                    .Count(p => p.Target == r.OtherHealer), Is.EqualTo(1), "one Protect left on him");
                Assert.That(mover.effectListComponent.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                    .Any(p => p.Source == mover && p.Target == r.OtherHealer), Is.False, "no side of the mover's left on him");
            }
        }

        /// <summary>The boss's main tank and another tank, from step 2's picks (RaidTanking.Think, as AttackMostWanted runs it).</summary>
        private static (GameBot Main, GameBot Other) MainAndOther(Raid r)
        {
            foreach (GameBot tank in new[] { r.Tank, r.OtherTank, r.NoHealerTank })
                RaidTanking.Think(tank, r.World.Now);
            var main = RaidTanking.PickOf(r.Boss).Main as GameBot;
            Assert.That(main, Is.Not.Null, "he has a main tank");
            return (main, new[] { r.Tank, r.OtherTank, r.NoHealerTank }.First(t => t != main));
        }

        [Test]
        public void TheMainTankTakesTheHealerTheBossIsOnFromAnotherTank()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                var (main, other) = MainAndOther(r);
                SkillHandler.ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(other, r.Healers[1]);
                r.World.Tick();
                Assert.That(ProtectedBy(other, Everyone(r)), Is.SameAs(r.Healers[1]), "another tank had him");
                Peel(r, main);
                Assert.That(ProtectedBy(main, Everyone(r)), Is.SameAs(r.Healers[1]), "the main tank takes him: his threat goes to the holder");
                Assert.That(ProtectedBy(other, Everyone(r)), Is.Null, "the other tank's Protect on him ended");
            }
        }

        [Test]
        public void AnotherTankLeavesTheHealerTheBossIsOnToTheMainTank()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                var (main, other) = MainAndOther(r);
                Peel(r, other);
                GameLiving chose = ProtectedBy(other, Everyone(r));
                Assert.That(chose, Is.Not.Null.And.Not.SameAs(r.Healers[1]), "left to the main tank");
                Peel(r, main);
                Assert.That(ProtectedBy(main, Everyone(r)), Is.SameAs(r.Healers[1]));
            }
        }

        [Test]
        public void TheMainTankLeavesAPlayersGroupTanksProtectOn()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                InPlayersGroup(r.OtherTank);
                Assert.That(RaidProtect.IsRaidTanks(r.OtherTank), Is.False, "a gamebot tank in a player's group");
                var (main, _) = MainAndOther(r);
                Assert.That(main, Is.Not.SameAs(r.OtherTank), "never the raid's main tank");
                SkillHandler.ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(r.OtherTank, r.Healers[1]);
                r.World.Tick();
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.Healers[1]), "its Protect is on the healer the boss is on");
                Peel(r, main);
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.Healers[1]), "the main tank never ends it");
                GameLiving chose = ProtectedBy(main, Everyone(r));
                Assert.That(chose, Is.Not.Null.And.Not.SameAs(r.Healers[1]), "the main tank protects the next healer");

                // Take itself, called on him anyway, ends nothing it doesn't own and puts nothing on.
                RaidProtect.Take(main, r.Healers[1]);
                r.World.Tick();
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.Healers[1]), "Take never ends it");
                Assert.That(ProtectedBy(main, [r.Healers[1]]), Is.Null, "nor puts the main tank's beside it");
            }
        }

        [Test]
        public void WithTheMainTankOutOfReachAnotherTankProtectsTheHealerTheBossIsOn()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                var (main, _) = MainAndOther(r);
                GameBot other = new[] { r.Tank, r.OtherTank, r.NoHealerTank }.First(t => t != main && t.IsWithinRadius(r.Healers[1], RaidProtect.Reach));
                // The main tank stands past Protect's reach of the healer (still within the hold radius of the boss).
                Assert.That(main.MoveTo(PveRegion, X + 1_400, Y, 0, 0), Is.True, "moved");
                r.World.Tick();
                Assert.That(RaidTanking.PickOf(r.Boss).Main, Is.SameAs(main), "still his main tank");
                Assert.That(main.IsWithinRadius(r.Healers[1], RaidProtect.Reach), Is.False);
                Assert.That(RaidProtect.MainFor(other, r.Boss, r.Healers[1]), Is.EqualTo(RaidProtect.MainTank.None));
                Peel(r, other);
                Assert.That(ProtectedBy(other, Everyone(r)), Is.SameAs(r.Healers[1]), "an in-reach tank protects him instead");
            }
        }

        [Test]
        public void WithAMainTankThatHasNoProtectAnotherTankProtectsTheHealerTheBossIsOn()
        {
            Raid r = Make<GameNPC>("a raid boss");
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                var (main, _) = MainAndOther(r);
                GameBot other = new[] { r.Tank, r.OtherTank, r.NoHealerTank }.First(t => t != main && t.IsWithinRadius(r.Healers[1], RaidProtect.Reach));
                Assert.That(main.RemoveAbility(Abilities.Protect), Is.True, "his main tank has no Protect");
                Assert.That(RaidProtect.MainFor(other, r.Boss, r.Healers[1]), Is.EqualTo(RaidProtect.MainTank.None));
                Peel(r, other);
                Assert.That(ProtectedBy(other, Everyone(r)), Is.SameAs(r.Healers[1]), "an in-reach tank protects him instead");
            }
        }

        [Test]
        public void OutsideARaidThePeelIsUnchanged()
        {
            Raid r = Make<GameNPC>("an ordinary monster", raid: false);
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                Assert.That(RaidAttempt.Of(r.Tank), Is.Null);
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[0]), "today's choice: the party's first healer");
                Peel(r, r.NoHealerTank);
                Assert.That(ProtectedBy(r.NoHealerTank, Everyone(r)), Is.Null, "no healer in its party: none, as today");
            }
        }

        [Test]
        public void ABossWithHisOwnTauntRuleKeepsTodaysPeel()
        {
            Raid r = Make<Legion>("Legion");
            using (r.World)
            {
                Assert.That(RaidTanking.OwnRule(r.Boss), Is.True);
                r.Boss.TargetObject = r.Healers[1];
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[0]), "today's choice: the party's first healer");
            }
        }

        [Test]
        public void SpindlerBroodmothersAddPartyTankPutsNoProtectOn()
        {
            Raid r = Make<SpindlerBroodmother>("Spindler Broodmother", before: (raid, region) =>
            {
                Monster<SBAdds>(raid.World, region, "a newborn", 50, X - 200, Y - 300);
                EpicEncounterTactics.SetAddPartyForTests(raid.Parties[0], true, raid.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(raid.Parties[1], false, raid.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(raid.Parties[2], false, raid.World.Now);
            });
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                Assert.That(EpicEncounterTactics.TacticLetsHold(r.Tank, r.Boss, r.World.Now), Is.False, "the add party keeps off her");
                Assert.That(EpicEncounterTactics.TacticLetsHold(r.OtherTank, r.Boss, r.World.Now), Is.True);
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.Null, "Protect would pull her onto the add party: none");
                Peel(r, r.OtherTank);
                Assert.That(ProtectedBy(r.OtherTank, Everyone(r)), Is.SameAs(r.Healers[1]),
                    "another party's tank protects the add party's healer she is on (Q131 = B)");
            }
        }

        [Test]
        public void ATankBarredByTheTacticEndsTheProtectItHad()
        {
            Raid r = Make<SpindlerBroodmother>("Spindler Broodmother", before: (raid, region) =>
                Monster<SBAdds>(raid.World, region, "a newborn", 50, X - 200, Y - 300));
            using (r.World)
            {
                r.Boss.TargetObject = r.Healers[1];
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[0], false, r.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[1], true, r.World.Now);
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[2], false, r.World.Now);
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.SameAs(r.Healers[1]), "not the add party: it protects");
                EpicEncounterTactics.SetAddPartyForTests(r.Parties[0], true, r.World.Now);
                Assert.That(EpicEncounterTactics.TacticLetsHold(r.Tank, r.Boss, r.World.Now), Is.False, "now it is the add party");
                Peel(r, r.Tank);
                Assert.That(ProtectedBy(r.Tank, Everyone(r)), Is.Null, "its Protect ends");
            }
        }
    }
}
