using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #867 (FarmVibes, 2026-11-30): bots killed an enemy Necromancer's pet and then left the 1 HP Necromancer alone until a
    /// real player hit it. A dead pet now hands its aggro to its owner in the same AI turn (<see cref="PetOwnerFollowUp"/>).
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_PetOwnerFollowUp867
    {
        private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly HashSet<GameNPC> _gone = [];
        private EpicTestServerScope _server;

        // GameObject's static constructor reads the quest cache from the server's database: an empty stand-in, so the
        // fixture runs on its own (#1069 review: alone, every test hit TypeInitializationException).
        [OneTimeSetUp]
        public void StandInServer()
        {
            DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);
            _server = new EpicTestServerScope();
        }

        [OneTimeTearDown]
        public void PutServerBack() => _server?.Dispose();

        [SetUp]
        public void Forget() => _gone.Clear();

        private bool IsGone(GameNPC npc) => _gone.Contains(npc);

        private static T Make<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private static GameNPC PetOf(GameLiving owner) => PetOf<GameNPC, ControlledMobBrain>(owner);

        private static TPet PetOf<TPet, TBrain>(GameLiving owner) where TPet : GameNPC where TBrain : ControlledMobBrain
        {
            TBrain brain = Make<TBrain>();
            typeof(ControlledMobBrain).GetField("m_owner", Hidden)!.SetValue(brain, owner);
            TPet pet = Make<TPet>();
            typeof(GameNPC).GetField("m_ownBrain", Hidden)!.SetValue(pet, brain);
            return pet;
        }

        private static List<KeyValuePair<GameLiving, long>> Aggro(params (GameLiving living, long amount)[] entries) =>
            entries.Select(e => new KeyValuePair<GameLiving, long>(e.living, e.amount)).ToList();

        [Test]
        public void ADeadNecromancerPetHandsItsAggroToTheNecromancer()
        {
            GamePlayer necromancer = Make<GamePlayer>();
            NecromancerPet servant = PetOf<NecromancerPet, NecromancerPetBrain>(necromancer);
            _gone.Add(servant);

            List<PetOwnerFollowUp.Handover> plan = PetOwnerFollowUp.Plan(Aggro((servant, 900)), servant, IsGone, _ => true);

            Assert.That(plan, Has.Count.EqualTo(1));
            Assert.That(plan[0].Owner, Is.SameAs(necromancer));
            Assert.That(plan[0].Pet, Is.SameAs(servant));
            Assert.That(plan[0].Aggro, Is.EqualTo(900), "the pet's whole threat moves, so the owner outranks the rest");
        }

        [Test]
        public void ANecromancerBotIsFinishedToo()
        {
            GameBot necromancerBot = Make<GameBot>();
            NecromancerPet servant = PetOf<NecromancerPet, NecromancerPetBrain>(necromancerBot);
            _gone.Add(servant);

            Assert.That(PetOwnerFollowUp.Plan(Aggro((servant, 40)), null, IsGone, _ => true).Single().Owner,
                Is.SameAs(necromancerBot));
        }

        [Test]
        public void ALivingPetKeepsItsAggro()
        {
            GamePlayer necromancer = Make<GamePlayer>();
            NecromancerPet servant = PetOf<NecromancerPet, NecromancerPetBrain>(necromancer);

            Assert.That(PetOwnerFollowUp.Plan(Aggro((servant, 900)), servant, IsGone, _ => true), Is.Empty);
        }

        [Test]
        public void TheOwnerIsNotChasedWhenTheBotMayNotFinishIt()
        {
            // Out of range, in a safe area, of the bot's own realm, dead or elsewhere: the bot's check says no.
            GamePlayer necromancer = Make<GamePlayer>();
            NecromancerPet servant = PetOf<NecromancerPet, NecromancerPetBrain>(necromancer);
            _gone.Add(servant);
            GameLiving asked = null;

            List<PetOwnerFollowUp.Handover> plan = PetOwnerFollowUp.Plan(Aggro((servant, 900)), servant, IsGone,
                owner => { asked = owner; return false; });

            Assert.That(plan, Is.Empty);
            Assert.That(asked, Is.SameAs(necromancer));
        }

        [Test]
        public void ADeadPetTheBotOnlyTargetedStillLeadsToItsOwner()
        {
            // A companion on its player's target (leader focus) fought the pet without holding it in its aggro list.
            GamePlayer theurgist = Make<GamePlayer>();
            GameNPC elemental = PetOf(theurgist);
            _gone.Add(elemental);

            PetOwnerFollowUp.Handover handover = PetOwnerFollowUp.Plan(Aggro(), elemental, IsGone, _ => true).Single();

            Assert.That(handover.Owner, Is.SameAs(theurgist));
            Assert.That(handover.Aggro, Is.EqualTo(PetOwnerFollowUp.TargetOnlyAggro));
        }

        [Test]
        public void AnOwnerAlreadyOnTheListIsNotAddedTwiceForTheTarget()
        {
            GamePlayer necromancer = Make<GamePlayer>();
            NecromancerPet servant = PetOf<NecromancerPet, NecromancerPetBrain>(necromancer);
            _gone.Add(servant);

            Assert.That(PetOwnerFollowUp.Plan(Aggro((servant, 0), (necromancer, 50)), servant, IsGone, _ => true),
                Has.Count.EqualTo(1), "one handover from the list entry, none extra from the target");
            Assert.That(PetOwnerFollowUp.Plan(Aggro((necromancer, 50)), servant, IsGone, _ => true), Is.Empty);
        }

        [Test]
        public void AnEmptyPetsHandoverIsAtLeastOne()
        {
            GamePlayer spiritmaster = Make<GamePlayer>();
            GameNPC spirit = PetOf(spiritmaster);
            _gone.Add(spirit);

            Assert.That(PetOwnerFollowUp.Plan(Aggro((spirit, 0)), null, IsGone, _ => true).Single().Aggro, Is.EqualTo(1));
        }

        [Test]
        public void AMonstersAddLeavesTheMonsterAlone()
        {
            // PvE is unchanged: a boss's summoned add dying does not pull the boss.
            GameNPC boss = Make<GameNPC>();
            GameNPC add = PetOf(boss);
            _gone.Add(add);

            Assert.That(PetOwnerFollowUp.OwnerOf(add, IsGone), Is.Null);
            Assert.That(PetOwnerFollowUp.Plan(Aggro((add, 500)), add, IsGone, _ => true), Is.Empty);
        }

        [Test]
        public void ABonedancerSubPetLeadsToItsCommanderWhileItLives()
        {
            GamePlayer bonedancer = Make<GamePlayer>();
            GameNPC commander = PetOf(bonedancer);
            GameNPC subPet = PetOf(commander);
            _gone.Add(subPet);

            Assert.That(PetOwnerFollowUp.OwnerOf(subPet, IsGone), Is.SameAs(commander));

            _gone.Add(commander);
            Assert.That(PetOwnerFollowUp.OwnerOf(subPet, IsGone), Is.SameAs(bonedancer));
        }

        [Test]
        public void ABotIsNeverTreatedAsAPet()
        {
            // A companion bot belongs to its player but is fought in its own right; its death leads nowhere.
            GameBot companion = Make<GameBot>();
            _gone.Add(companion);

            Assert.That(PetOwnerFollowUp.OwnerOf(companion, IsGone), Is.Null);
            Assert.That(PetOwnerFollowUp.OwnerOf(Make<GameNPC>(), IsGone), Is.Null, "a monster with no brain is no pet");
        }

        [Test]
        public void EveryGonePetInTheListHandsOver()
        {
            GamePlayer enchanter = Make<GamePlayer>();
            GamePlayer cabalist = Make<GamePlayer>();
            GameNPC underhill = PetOf(enchanter);
            GameNPC simulacrum = PetOf(cabalist);
            GameNPC livingMonster = Make<GameNPC>();
            _gone.Add(underhill);
            _gone.Add(simulacrum);

            List<PetOwnerFollowUp.Handover> plan = PetOwnerFollowUp.Plan(
                Aggro((underhill, 10), (livingMonster, 30), (simulacrum, 20)), null, IsGone, _ => true);

            Assert.That(plan.Select(h => h.Owner), Is.EqualTo(new GameLiving[] { enchanter, cabalist }));
        }
    }
}
