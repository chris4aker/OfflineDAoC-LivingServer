using System;
using System.Collections.Generic;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #664 step 3b in the fight harness (RvrFightWorld, #520 / #605), as steps 1 and 3a set the scene: a stand-in player
    /// (an Armsman) and real gamebots befriended into his group (a shield tank, a Cleric, a Wizard), made /spawn helpers, in Thidranki (region 252),
    /// against an enemy Midgard pet that swings at the Wizard while its owner stands off. The group thinks through
    /// CompanionPvpEngagement.Observe only (brains stopped), with certain perception rolls. Owner decision 126C: the group
    /// kills a Necromancer's pet; for any other pet its focus goes to the owner in sight within the bound, and only the bot
    /// being hit and the peeling tank fight the pet. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_CompanionRvrPets664Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Thidranki = 252, PveRegion = 664;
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
            public GameBot Tank, Cleric, Wizard, Owner, Merc;
            public GameNPC Pet;
            public BotBrain TankBrain => (BotBrain)Tank.Brain;
            public IEnumerable<GameBot> Group => Merc == null ? new[] { Tank, Cleric, Wizard } : new[] { Tank, Cleric, Wizard, Merc };
            public void Dispose()
            {
                CompanionPvpEngagement.Reset(Player);
                CompanionRvrEngage.Reset(Player);
                World.Dispose();
            }
        }

        /// <param name="ownerClass">The pet's owner: a Cabalist (another class's pet) or a Necromancer.</param>
        /// <param name="ownerDistance">How far east of the player the owner stands.</param>
        /// <param name="unregistered">The pet's summon never registers it with its owner (a Theurgist's pets, an Animist's
        /// turrets): only its brain knows the owner. <paramref name="petBrain"/> makes that brain.</param>
        /// <param name="recordHit">The group hears of the pet's hit (RecordThreat), as the brains do.</param>
        /// <param name="befriended">A fourth member, a befriended gamebot Mercenary that is no companion (Joins, not Leader).</param>
        private static Scene Make(eCharacterClass ownerClass, int ownerDistance, ushort regionId = Thidranki, bool switchOn = true,
            Func<GameLiving, ControlledMobBrain> petBrain = null, bool recordHit = true, bool befriended = false)
        {
            var settings = switchOn ? null : new Dictionary<string, object> { [CompanionRvrEngage.PropertyKey] = false };
            var scene = new Scene { World = new RvrFightWorld(6645, settings) };
            RvrFightWorld world = scene.World;
            Region region = world.AddRegion(regionId, regionId, "#664 step 3b field (rehearsal)");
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
                // A /spawn helper of the player (the threat memory, CompanionPvpEngagement.RecordThreat, is the companions').
                typeof(GameBot).GetProperty(nameof(GameBot.IsAutonomousWorldBot))!.SetValue(bot, false);
                typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper))!.SetValue(bot, true);
                typeof(GameBot).GetProperty(nameof(GameBot.Owner))!.SetValue(bot, scene.Player);
                return bot;
            }
            scene.Tank = Join(eCharacterClass.Armsman, "Tank", X + 100, Y);
            scene.Cleric = Join(eCharacterClass.Cleric, "Cleric", X - 200, Y + 150);
            scene.Wizard = Join(eCharacterClass.Wizard, "Wizard", X - 200, Y - 150);
            if (befriended)
            {
                GameBot merc = world.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 22, "Merc", "GroupPve");
                Assert.That(world.Place(merc, region, X + 50, Y + 200), Is.True, "Merc placed");
                members.Add(merc);
                merc.Group = group;
                Assert.That(merc.EnterPlayerLedGroup(scene.Player), Is.True, "Merc joins the player's group");
                merc.Brain?.Stop();
                scene.Merc = merc;
            }
            scene.Tank.AddAbility(SkillBase.GetAbility(Abilities.Guard, 1), false);
            scene.Tank.AddAbility(SkillBase.GetAbility(Abilities.Protect, 1), false);
            foreach (GameBot bot in scene.Group)
                bot.Brain?.Stop();

            // The enemy owner stands off; his pet comes in and swings at the Wizard.
            GameBot owner = world.NewBot(eRealm.Midgard, ownerClass, 22, $"Enemy{ownerClass}", "RvR");
            Assert.That(world.Place(owner, region, X + ownerDistance, Y), Is.True, "owner placed");
            owner.Brain?.Stop();
            scene.Owner = owner;
            var pet = new GameNPC { Name = $"{ownerClass}Pet", Realm = eRealm.Midgard, Level = 22 };
            ControlledMobBrain brain = petBrain?.Invoke(owner) ?? (ownerClass == eCharacterClass.Necromancer
                ? new NecromancerPetBrain(owner) : new ControlledMobBrain(owner));
            brain.Body = pet;
            typeof(GameNPC).GetField("m_ownBrain", Hidden).SetValue(pet, brain);
            if (petBrain == null)
            {
                if (owner.ControlledBrain == null)
                    owner.InitControlledBrainArray(1);
                owner.ControlledBrain = brain;
            }
            Assert.That(world.Place(pet, region, scene.Wizard.X + 60, scene.Wizard.Y), Is.True, "pet placed");
            scene.Pet = pet;
            Assert.That(CompanionPvpEngagement.Character(pet), petBrain == null ? Is.SameAs(owner) : Is.Null,
                petBrain == null ? "the pet resolves to its owner" : "as in game, the summon never registered it with its owner");
            pet.TargetObject = scene.Wizard;
            // A turret casts rather than swings (TurretPet.StartAttack only targets); the stand-in body swings otherwise.
            if (petBrain?.Invoke(owner) is not TurretBrain)
                pet.StartAttack(scene.Wizard);
            var hit = new AttackData
            {
                Attacker = pet, Target = scene.Wizard, AttackType = AttackData.eAttackType.MeleeOneHand, Interval = 4_000,
                AttackResult = eAttackResult.HitUnstyled, Damage = 10,
            };
            scene.Wizard.attackComponent.AddAttacker(hit);
            world.Tick();
            // The group hears of the hit as the brains do (BotBrain.OnAttackedByEnemy / OnGroupMemberAttacked).
            if (recordHit)
                Assert.That(CompanionPvpEngagement.RecordThreat(scene.Wizard, scene.Wizard, hit), Is.EqualTo(petBrain == null),
                    "a registered pet's hit is the group's threat; an unregistered one's only turns the group on its owner");
            return scene;
        }

        private static void ObserveFor(Scene scene, double seconds)
        {
            int ticks = (int)(seconds * RvrFightWorld.TicksPerSecond);
            for (int i = 0; i < ticks; i++)
            {
                scene.World.Tick();
                foreach (GameBot bot in scene.Group)
                    CompanionPvpEngagement.Observe(bot);
            }
        }

        [Test]
        public void AnotherClasssPetOnTheWizardTurnsTheGroupOntoItsOwnerAndOnlyTheWizardAndThePeelingTankFightIt()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, 1_500);
            ObserveFor(scene, 4);
            GameLiving peeled = scene.TankBrain.TryCompanionRvrProtectionTarget(out GameLiving peel, out _) ? peel : null;
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRvrPets.Kind(scene.Pet), Is.EqualTo(CompanionPetKind.Other));
                Assert.That(CompanionRvrPets.FocusFor(scene.Player, scene.Pet, false), Is.SameAs(scene.Owner),
                    "126C: the group's focus goes to the owner, seen 1,500 from the player");
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Owner), Is.True,
                    "the group took the owner as its focus (Observe)");
                Assert.That(CompanionRvrEngage.CurrentPick(scene.Player), Is.Not.SameAs(scene.Pet), "never the group's own pick");
                Assert.That(CompanionRvrEngage.MayFight(scene.Wizard, scene.Pet), Is.True, "the bot being hit fights the pet");
                Assert.That(CompanionRvrEngage.MayFight(scene.Cleric, scene.Pet), Is.False, "the Cleric leaves the pet alone");
                Assert.That(CompanionEngagementMode.Allows(scene.Cleric, scene.Pet), Is.False, "the shared gate refuses it too");
                Assert.That(peeled, Is.SameAs(scene.Pet), "the tank peels the pet off the caster");
                Assert.That(CompanionRvrEngage.MayFight(scene.Tank, scene.Pet), Is.True, "the peeling tank fights the pet");
                Assert.That(CompanionRvrEngage.MayFight(scene.Cleric, scene.Owner), Is.True, "everyone may fight the owner");
                Assert.That(scene.World.ServiceErrors, Is.Zero, string.Join("\n", scene.World.Errors));
            });
        }

        [Test]
        public void WithTheOwnerPastTheBoundTheGroupStaysOnItsPickAndStillLeavesThePetToTheHitBot()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, CompanionRvrEngage.AggressiveBound + 400);
            ObserveFor(scene, 4);
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRvrPets.FocusFor(scene.Player, scene.Pet, false), Is.Null, "the owner is past the bound");
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Owner), Is.False, "no focus on the owner");
                Assert.That(CompanionRvrEngage.CurrentPick(scene.Player), Is.Not.SameAs(scene.Pet), "the pet is never the pick");
                Assert.That(CompanionRvrEngage.MayFight(scene.Cleric, scene.Pet), Is.False);
                Assert.That(CompanionRvrEngage.MayFight(scene.Wizard, scene.Pet), Is.True);
            });
        }

        [Test]
        public void TheGroupKillsANecromancersPet()
        {
            using Scene scene = Make(eCharacterClass.Necromancer, 1_500);
            ObserveFor(scene, 2);
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRvrPets.Kind(scene.Pet), Is.EqualTo(CompanionPetKind.Necromancer));
                Assert.That(CompanionRvrPets.FocusFor(scene.Player, scene.Pet, false), Is.SameAs(scene.Pet),
                    "126C: the pet is the necro's body");
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Pet), Is.True, "the pet is the group's threat focus");
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Owner), Is.False, "not the shade");
                Assert.That(CompanionRvrEngage.MayFight(scene.Cleric, scene.Pet), Is.True, "every bot of the group fights it");
            });
        }

        private static void UnregisteredPetTurnsTheGroupOntoItsOwner(eCharacterClass ownerClass, Func<GameLiving, ControlledMobBrain> brain)
        {
            using Scene scene = Make(ownerClass, 1_500, petBrain: brain);
            ObserveFor(scene, 4);
            GameLiving peel = scene.TankBrain.TryCompanionRvrProtectionTarget(out GameLiving peeled, out _) ? peeled : null;
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRvrPets.PetOwner(scene.Pet), Is.SameAs(scene.Owner), "the owner, through the pet brain");
                Assert.That(CompanionRvrPets.Kind(scene.Pet), Is.EqualTo(CompanionPetKind.Other));
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Owner), Is.True, "the group's focus is the owner");
                Assert.That(CompanionRvrEngage.MayFight(scene.Cleric, scene.Pet), Is.False, "the Cleric leaves the pet alone");
                Assert.That(CompanionRvrEngage.MayFight(scene.Wizard, scene.Pet), Is.True, "the bot being hit fights it");
                Assert.That(peel, Is.SameAs(scene.Pet), "the tank peels it off the caster");
                Assert.That(CompanionRvrEngage.MayFight(scene.Tank, scene.Pet), Is.True, "and fights it");
            });
        }

        [Test]
        public void ATheurgistsPetIsCoveredThoughItIsNeverRegisteredWithItsOwner() =>
            UnregisteredPetTurnsTheGroupOntoItsOwner(eCharacterClass.Theurgist, owner => new TheurgistEarthPetBrain(owner));

        [Test]
        public void AnAnimistsTurretIsCoveredThoughItIsNeverRegisteredWithItsOwner() =>
            UnregisteredPetTurnsTheGroupOntoItsOwner(eCharacterClass.Animist, owner => new TurretFNFBrain(owner));

        [Test]
        public void TheGroupDoesNotTurnOnAnOwnerUnderHostileGuards()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, 1_500);
            RvrFightRehearsal.RehearsalLord guard = RvrFightRehearsal.RehearsalLord.Make(scene.Region);
            guard.Realm = eRealm.Midgard;
            guard.Level = 30;
            Assert.That(scene.World.Place(guard, scene.Region, X + 1_800, Y), Is.True, "a Midgard guard 300 past the owner");
            guard.Brain?.Stop();
            ObserveFor(scene, 4);
            Assert.Multiple(() =>
            {
                Assert.That(CompanionRvrPets.FocusFor(scene.Player, scene.Pet, false), Is.Null,
                    "as the group's own pick: the guards would join");
                Assert.That(CompanionPvpEngagement.Defending(scene.Cleric, scene.Owner), Is.False, "no focus on the owner");
                Assert.That(CompanionRvrEngage.MayFight(scene.Wizard, scene.Pet), Is.True, "the Wizard still fights the pet");
            });
        }

        [Test]
        public void TheGroupsOwnPickRanksANecromancersPetAsTheNecroAndAnotherPetLast()
        {
            // The group pick's own record of an enemy (CompanionRvrEngage.Candidate, what Choose ranks): the servant ranks as
            // its owner, a caster, so it comes before a fighter and ties with the necro; another class's pet ranks last.
            using (Scene necro = Make(eCharacterClass.Necromancer, 1_500, recordHit: false))
                Assert.That(CompanionRvrEngage.Candidate(necro.Player, necro.Pet, true).Rank,
                    Is.EqualTo(CompanionRvrEngage.Rank(RvrRole.Caster)), "126C: the pet is the necro's body");
            using (Scene other = Make(eCharacterClass.Cabalist, 1_500, recordHit: false))
                Assert.That(CompanionRvrEngage.Candidate(other.Player, other.Pet, true).Rank,
                    Is.EqualTo(CompanionRvrEngage.Rank(RvrRole.Pet)));
        }

        [Test]
        public void ABefriendedGamebotThatIsNoCompanionTakesTheOwnerToo()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, 1_500, befriended: true);
            ObserveFor(scene, 4);
            var pull = (GameLiving)typeof(BotBrain).GetField("_orderedPullTarget", Hidden)!.GetValue(scene.Merc.Brain);
            Assert.Multiple(() =>
            {
                Assert.That(CompanionPvpEngagement.Leader(scene.Merc), Is.Null, "precondition: no companion");
                Assert.That(CompanionRvrEngage.Joins(scene.Merc, scene.Player), Is.True, "precondition: joins the group's pick");
                Assert.That(pull, Is.SameAs(scene.Owner), "the whole group's focus, the Merc's too");
            });
        }

        [Test]
        public void WithTheSwitchOffOrInPveEveryBotMayFightThePetAsBefore()
        {
            using (Scene off = Make(eCharacterClass.Cabalist, 1_500, switchOn: false))
                Assert.That(CompanionRvrEngage.MayFight(off.Cleric, off.Pet), Is.True, "switch off: unchanged");
            using (Scene pve = Make(eCharacterClass.Cabalist, 1_500, PveRegion))
                Assert.That(CompanionRvrEngage.MayFight(pve.Cleric, pve.Pet), Is.True, "PvE: unchanged");
        }

        private static string Diag(Scene s) =>
            $"pick={CompanionRvrEngage.CurrentPick(s.Player)?.Name ?? "null"} holding={CompanionRvrEngage.Holding(s.Player)} " +
            $"knowsPet={CompanionRvrEngage.Knows(s.Player, s.Pet)} knowsOwner={CompanionRvrEngage.Knows(s.Player, s.Owner)} " +
            $"petEnemy={CompanionPvpEngagement.Enemy(s.Player, s.Pet)} applies={CompanionRvrEngage.Applies(s.Player)} " +
            $"inFight={CompanionRvrEngage.InEnemyFight(s.Player)} rankPet={CompanionRvrEngage.Candidate(s.Player, s.Pet, true).Rank} " +
            $"rankOwner={CompanionRvrEngage.Candidate(s.Player, s.Owner, true).Rank} petHp={s.Pet.HealthPercent} ownerHp={s.Owner.HealthPercent} " +
            $"petFrom={(int)s.Player.GetDistanceTo(s.Pet)} ownerFrom={(int)s.Player.GetDistanceTo(s.Owner)} " +
            $"allowPet={GameServer.ServerRules.IsAllowedToAttack(s.Tank, s.Pet, true)} allowOwner={GameServer.ServerRules.IsAllowedToAttack(s.Tank, s.Owner, true)}";

        [Test]
        public void Diag942Necro()
        {
            using Scene scene = Make(eCharacterClass.Necromancer, 1_500, recordHit: false);
            ObserveFor(scene, 4);
            Assert.Fail("NECRO " + Diag(scene));
        }

        [Test]
        public void Diag942NecroPickThroughChoose()
        {
            using Scene scene = Make(eCharacterClass.Necromancer, 1_500, recordHit: false);
            scene.Pet.StopAttack();
            scene.Pet.TargetObject = null;
            CompanionPvpEngagement.Reset(scene.Player);
            ObserveFor(scene, 3);
            Assert.Fail("NECRO_CHOOSE " + Diag(scene) + $" ownerAttackable={scene.Owner.IsAttackable} ownerVisible={BotSiegeRuntime.Visible(scene.Tank, scene.Owner)} ownerStealth={scene.Owner.IsStealthed} ownerAlive={scene.Owner.IsAlive} ownerState={scene.Owner.ObjectState} petVisible={BotSiegeRuntime.Visible(scene.Tank, scene.Pet)}");
        }

        [Test]
        public void Diag942Cabalist()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, CompanionRvrEngage.AggressiveBound + 400);
            ObserveFor(scene, 4);
            Assert.Fail("CABALIST_FAR " + Diag(scene));
        }

        [Test]
        public void AnAutonomousGamebotIsUnchanged()
        {
            using Scene scene = Make(eCharacterClass.Cabalist, 1_500);
            GameBot loner = scene.World.NewBot(eRealm.Albion, eCharacterClass.Cleric, 22, "Loner");
            Assert.That(scene.World.Place(loner, scene.Region, X - 300, Y), Is.True);
            loner.Brain?.Stop();
            Assert.That(CompanionRvrEngage.MayFight(loner, scene.Pet), Is.True, "no player's group: no 3b rule");
        }
    }
}
