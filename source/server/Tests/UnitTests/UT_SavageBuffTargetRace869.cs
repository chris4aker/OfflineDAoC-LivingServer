using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.Effects;
using DOL.GS.PlayerClass;
using DOL.GS.PropertyCalc;
using DOL.GS.Spells;
using NUnit.Framework;

namespace DOL.UnitTests
{
    // #869: a Savage's health-cost buff check read Body.TargetObject twice. When the target died and was cleared
    // between the two reads, the second cast threw a NullReferenceException and NpcService removed the bot from the
    // world (a player's companion vanished in a 1.2.2 session).
    [TestFixture, NonParallelizable]
    public class UT_SavageBuffTargetRace869
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
        private GameServer _previous;
        private PetTestLanguageScope _language;
        private readonly List<GameLiving> _actors = new();

        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => Empty;
            protected override GS.ServerRules.IServerRules ServerRulesImpl => new GS.ServerRules.NormalServerRules();
        }

        private sealed class Bot : GameBot
        {
            private Bot() : base((OfflineWorldBotRecord)null) { }
            public ICharacterClass Class;
            public Spell LastRequested;
            public override ICharacterClass CharacterClass => Class;
            public override byte Level => 50;
            public override bool IsAlive => true;
            public override bool IsCrowdControlled => false;
            public override bool IsMoving => false;
            public override bool IsAttacking => true;
            public override bool IsCasting => false;
            public override bool IsBeingInterrupted => false;
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
            public override ushort CurrentRegionID { get => 1; set { } }
            public override int Health { get; set; }
            public override int Mana { get; set; }
            public override int Endurance { get; set; }
            public override int MaxHealth => 100;
            public override int MaxMana => 100;
            public override int MaxEndurance => 100;
            public override int MeleeAttackRange => 200;
            public override int GetModified(eProperty p) => p == eProperty.SpellRange ? 100 : 3;
            public override int GetSkillDisabledDuration(Skill skill) => 0;
            public override bool CastSpell(Spell spell, SpellLine line, ISpellCastingAbilityHandler ability = null, bool checkLos = true)
            {
                LastRequested = spell;
                return true;
            }
        }

        // The target the bot is fighting. With DiesOnAliveCheck it still answers "alive", then dies at once and the bot's
        // target is cleared, as another service does when a monster dies in the same tick (the window #869 hit).
        private sealed class Target : GameNPC
        {
            public Bot Attacker;
            public bool DiesOnAliveCheck;
            public bool Dead; // built uninitialized: no field initializers run
            public override void OnMaxSpeedChange() { }
            public override bool IsAlive
            {
                get
                {
                    bool alive = !Dead;
                    if (DiesOnAliveCheck && Attacker != null)
                    {
                        // The killing blow lands on another thread right after this read: health gone, target cleared.
                        Health = 0;
                        Attacker.TargetObject = null;
                    }
                    return alive;
                }
            }
            public override int Health { get; set; }
            public override int MaxHealth => 100;
            public override int X => 50;
            public override int Y => 0;
            public override int Z => 0;
            public override ushort CurrentRegionID { get => 1; set { } }
        }

        private sealed class Brain : BotBrain
        {
            public override bool CheckSpells(eCheckSpellType type) => true;
            public bool InstantAllows(Spell spell) => CheckInstantDefensiveSpells(spell);
        }

        [SetUp]
        public void SetUp()
        {
            _previous = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
            _language = new PetTestLanguageScope();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameLiving actor in _actors)
            {
                ServiceObjectStore.Remove(actor.castingComponent);
                ServiceObjectStore.Remove(actor.effectListComponent);
            }
            _actors.Clear();
            _language.Dispose();
            GameServer.LoadTestDouble(_previous);
        }

        private static void Field(Type type, object target, string name, object value) =>
            type.GetField(name, Hidden).SetValue(target, value);

        private T Actor<T>() where T : GameLiving
        {
            T actor = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            actor.ObjectState = GameObject.eObjectState.Active;
            foreach (string mutex in new[] { "_changeHealthLock", "_changeManaLock", "_changeEnduranceLock", "_abilitiesLock" })
                Field(typeof(GameLiving), actor, mutex, new System.Threading.Lock());
            foreach (string p in new[] { "ItemBonus", "AbilityBonus", "BaseBuffBonusCategory", "SpecBuffBonusCategory", "OtherBonus", "DebuffCategory", "SpecDebuffCategory" })
                Field(typeof(GameLiving), actor, "<" + p + ">k__BackingField", new PropertyIndexer());
            Field(typeof(GameLiving), actor, "<TempProperties>k__BackingField", new PropertyCollection());
            Field(typeof(GameLiving), actor, "<BuffBonusMultCategory1>k__BackingField", new MultiplicativePropertiesHybrid());
            Field(typeof(GameLiving), actor, "m_effects", new GameEffectList(actor));
            Field(typeof(GameLiving), actor, "m_abilities", new Dictionary<string, Ability>());
            Field(typeof(GameLiving), actor, "<ActivePulseSpells>k__BackingField", new ConcurrentDictionary<eSpellType, Spell>());
            Field(typeof(GameNPC), actor, "m_brains", new ArrayList());
            Field(typeof(GameNPC), actor, "m_spells", new List<Spell>());
            actor.castingComponent = CastingComponent.Create(actor);
            ((GameNPC)(GameLiving)actor).castingComponent = (NpcCastingComponent)actor.castingComponent;
            actor.effectListComponent = EffectListComponent.Create(actor);
            actor.attackComponent = new AttackComponent(actor);
            var npc = (GameNPC)(GameLiving)actor;
            npc.movementComponent = new NpcMovementComponent(npc);
            actor.movementComponent = npc.movementComponent;
            _actors.Add(actor);
            return actor;
        }

        private (Bot bot, Brain brain, Target target) Fight()
        {
            Bot bot = Actor<Bot>();
            bot.Class = new ClassSavage();
            bot.Name = "Savage test";
            bot.Health = bot.Mana = bot.Endurance = 100;
            var brain = new Brain { Body = bot };
            Field(typeof(GameNPC), bot, "m_ownBrain", brain);
            Target target = Actor<Target>();
            target.Name = "Savage test target";
            target.Health = 100;
            target.Attacker = bot;
            bot.TargetObject = target;
            return (bot, brain, target);
        }

        private static Spell SavageBuff(eSpellType type) => new(new DbSpell
        {
            Type = type.ToString(),
            Target = "Self",
            CastTime = 0,
            Duration = 30,
        }, 1);

        [Test]
        public void LiveTargetInReachStillGetsTheBuff()
        {
            var (bot, brain, _) = Fight();
            Spell buff = SavageBuff(eSpellType.SavageDPSBuff);

            Assert.That(brain.InstantAllows(buff), Is.True, "the fixture must reach the Savage buff branch");
            Assert.That(bot.LastRequested, Is.SameAs(buff));
        }

        [TestCase(eSpellType.SavageDPSBuff)]
        [TestCase(eSpellType.SavageCombatSpeedBuff)]
        [TestCase(eSpellType.SavageEvadeBuff)]
        public void TargetClearedMidCheckNeitherThrowsNorCasts(eSpellType type)
        {
            var (bot, brain, target) = Fight();
            target.DiesOnAliveCheck = true;
            Spell buff = SavageBuff(type);

            bool cast = true;
            Assert.DoesNotThrow(() => cast = brain.InstantAllows(buff),
                "the bot's target cleared between two reads must not throw (NpcService would remove the bot)");
            Assert.That(cast, Is.False);
            Assert.That(bot.LastRequested, Is.Null);
            Assert.That(bot.TargetObject, Is.Null, "the race really happened");
        }

        [Test]
        public void NoTargetNeitherThrowsNorCasts()
        {
            var (bot, brain, _) = Fight();
            bot.TargetObject = null;
            Spell buff = SavageBuff(eSpellType.SavageDPSBuff);

            bool cast = true;
            Assert.DoesNotThrow(() => cast = brain.InstantAllows(buff));
            Assert.That(cast, Is.False);
            Assert.That(bot.LastRequested, Is.Null);
        }

        [Test]
        public void DeadTargetNeitherThrowsNorCasts()
        {
            var (bot, brain, target) = Fight();
            target.Dead = true;
            target.Health = 0;
            Spell buff = SavageBuff(eSpellType.SavageDPSBuff);

            bool cast = true;
            Assert.DoesNotThrow(() => cast = brain.InstantAllows(buff));
            Assert.That(cast, Is.False);
            Assert.That(bot.LastRequested, Is.Null);
        }
    }
}
