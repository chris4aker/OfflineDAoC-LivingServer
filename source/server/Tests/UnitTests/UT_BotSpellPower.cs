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
using DOL.GS.Styles;
using NUnit.Framework;

namespace DOL.UnitTests
{
    [TestFixture, NonParallelizable]
    public sealed class UT_BotSpellPower
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
        private readonly List<GameLiving> _actors = new();
        private GameServer _previous;
        private PetTestLanguageScope _language;
        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => Empty;
            protected override GS.ServerRules.IServerRules ServerRulesImpl => new GS.ServerRules.NormalServerRules();
        }
        private sealed class Bot : GameBot
        {
            private Bot() : base((OfflineWorldBotRecord)null) { }
            public ICharacterClass Class;
            public int Stat = 100;
            public int Focus;
            /// <summary>#1245: when set, a cast is only recorded (and reported as started), never run.</summary>
            public List<Spell> Casts;
            public override bool CastSpell(Spell spell, SpellLine line, ISpellCastingAbilityHandler ability = null, bool checkLos = true)
            {
                if (Casts == null) return base.CastSpell(spell, line, ability, checkLos);
                Casts.Add(spell);
                return true;
            }
            public override bool CastSpell(Spell spell, SpellLine line, bool checkLos)
            {
                if (Casts == null) return base.CastSpell(spell, line, checkLos);
                Casts.Add(spell);
                return true;
            }
            public override byte Level { get; set; }
            public override ICharacterClass CharacterClass => Class;
            public override int Mana { get; set; }
            public override int Endurance { get; set; }
            public override double Effectiveness => 1;
            public override SpellLine GetSpellLine(string key) => null;
            public override bool IsAlive => true;
            public override bool IsMoving => false;
            public override bool IsCrowdControlled => false;
            /// <summary>#1245: the bot is in combat (the brain's notion for the upkeep pick is <c>Body.InCombat</c>).</summary>
            public bool Fighting;
            public override bool InCombat => Fighting;
            public override bool IsBeingInterrupted => false;
            public override int GetBaseStat(eStat stat) => 100;
            public override int GetModifiedSpecLevel(string keyName) => Level;
            public override int GetModified(eProperty p) => p == eProperty.MaxMana
                ? new MaxManaCalculator().CalcValue(this, p)
                : p == (eProperty)Class.ManaStat ? Stat
                : p == eProperty.MaxConcentration ? new MaxConcentrationCalculator().CalcValue(this, p)
                : p is eProperty.SpellRange or eProperty.FatigueConsumption ? 100
                : p >= eProperty.Focus_Darkness && p <= eProperty.Focus_Summoning ? Focus : 0;
        }
        private sealed class Player : GamePlayer
        {
            private Player() : base(null, null) { }
            public ICharacterClass Class;
            public int Stat = 100;
            public int Focus;
            public override byte Level { get; set; }
            public override ICharacterClass CharacterClass => Class;
            public override int Endurance { get; set; }
            public override double Effectiveness => 1;
            public override SpellLine GetSpellLine(string key) => null;
            public override int GetBaseStat(eStat stat) => 100;
            public override int GetModifiedSpecLevel(string keyName) => Level;
            public override int GetModified(eProperty p) => p == eProperty.MaxMana
                ? new MaxManaCalculator().CalcValue(this, p)
                : p == eProperty.MaxConcentration ? new MaxConcentrationCalculator().CalcValue(this, p)
                : p == eProperty.FatigueConsumption ? 100
                : p == (eProperty)Class.ManaStat ? Stat
                : p >= eProperty.Focus_Darkness && p <= eProperty.Focus_Summoning ? Focus : 0;
        }
        private sealed class Brain : BotBrain
        {
            public int DefensiveTargetChecks;
            protected override GameLiving FindTargetForDefensiveSpell(Spell spell)
            {
                DefensiveTargetChecks++;
                return base.FindTargetForDefensiveSpell(spell);
            }
            public int InstantOffense;
            public int InstantDefense;
            public int Normal;
            public bool DefensiveAllowed(Spell spell) => CanCastDefensiveSpell(spell);
            public bool InstantDefensiveAllowed(Spell spell) => base.CheckInstantDefensiveSpells(spell);
            protected override bool CheckInstantOffensiveSpells(Spell spell) { InstantOffense++; return true; }
            protected override bool CheckInstantDefensiveSpells(Spell spell) { InstantDefense++; return true; }
            protected override bool CheckOffensiveSpells(Spell spell) { Normal++; return true; }
        }
        /// <summary>#1245: the real upkeep pick with the target search stubbed to the bot itself.</summary>
        private sealed class PickBrain : BotBrain
        {
            protected override GameLiving FindTargetForDefensiveSpell(Spell spell) => Body;
        }
        /// <summary>#1245: the real upkeep pick with the real target search (<c>FindTargetForDefensiveSpell</c> and <c>LivingHasEffect</c>).</summary>
        private sealed class RealPickBrain : BotBrain
        {
        }
        private sealed class DebitOnlyDamage : DirectDamageSpellHandler
        {
            public DebitOnlyDamage(GameLiving caster, Spell spell, SpellLine line) : base(caster, spell, line) { }
            public override bool StartSpell(GameLiving target) => true;
            public override int CalculateEnduranceCost() => 0;
            public override bool CheckDuringCast(GameLiving target) => true;
        }

        private sealed class RestBot : GameBot
        {
            private RestBot() : base((OfflineWorldBotRecord)null) { }
            public ICharacterClass Class;
            public bool Moving;
            public bool Attacking;
            public bool Casting;
            public int TestX;
            public override int X => TestX;
            public override int Y => 0;
            public override int Z => 0;
            public IControlledBrain Pet;
            public override ICharacterClass CharacterClass => Class;
            public override byte Level => 7;
            public override bool IsAlive => Health > 0;
            public override bool IsCrowdControlled => false;
            public override bool IsMoving => Moving;
            public override bool IsAttacking => Attacking;
            public override bool IsCasting => Casting;
            public override IControlledBrain ControlledBrain => Pet;
            public override int MaxHealth => 100;
            public override int MaxMana => 100;
            public override int MaxEndurance => 100;
            public override int Health { get; set; }
            public override int Mana { get; set; }
            public override int Endurance { get; set; }
            public override int GetModified(eProperty p) => p == eProperty.PowerRegenerationAmount
                ? new PowerRegenerationAmountCalculator().CalcValue(this, p) : p == eProperty.HealthRegenerationAmount ? 3 : 0;
            public int PowerTick() => PowerRegenerationTimerCallback(null);
            public int HealthTick() => HealthRegenerationTimerCallback(null);
            public int EnduranceTick() => EnduranceRegenerationTimerCallback(null);
        }

        [TestCase(typeof(ClassSpiritmaster))] [TestCase(typeof(ClassBonedancer))]
        [TestCase(typeof(ClassRunemaster))] [TestCase(typeof(ClassCabalist))]
        [TestCase(typeof(ClassWizard))] [TestCase(typeof(ClassEnchanter))]
        [TestCase(typeof(ClassEldritch))] [TestCase(typeof(ClassAnimist))]
        [TestCase(typeof(ClassSorcerer))] [TestCase(typeof(ClassTheurgist))]
        [TestCase(typeof(ClassMentalist))] [TestCase(typeof(ClassNecromancer))]
        public void BotLowPowerFollowsThePlayersHalvingRule_AndFastRestUsesSameRateAcrossRealms(Type type)
        {
            // Living Server 1.1.2 (owner 2026-11-03): one rule for bots and players. With the classic halving on, a list caster
            // bot below 50% power regenerates at half speed like a player; it used to be exempt.
            bool previousPenalty = GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT;
            double previousModifier = GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER;
            try
            {
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT = true;
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER = 1;
                foreach (bool temporary in new[] { false, true })
                {
                    var bot = NewRestBot(type, temporary);
                    bot.Mana = 20;
                    int low = new PowerRegenerationAmountCalculator().CalcValue(bot, eProperty.PowerRegenerationAmount);
                    bot.Mana = 75;
                    int high = new PowerRegenerationAmountCalculator().CalcValue(bot, eProperty.PowerRegenerationAmount);
                    Assert.That(high, Is.EqualTo(3), "level 7: (int)(2.5 + 7 x 0.2)");
                    Assert.That(low, Is.EqualTo(1), "half of 3.9, as for a player");
                    // The fast rest floor (10% of max power a tick) is unchanged, so a resting bot recovers the same either way.
                    foreach (int start in new[] { 20, 75 })
                    {
                        bot.Mana = start; SetRecovery(bot, true);
                        Assert.That(bot.PowerTick(), Is.EqualTo(1000));
                        Assert.That(bot.Mana, Is.EqualTo(start + 10));
                    }
                    bot.Health = 30; bot.Endurance = 20;
                    bot.HealthTick(); bot.EnduranceTick();
                    Assert.That(bot.Health, Is.EqualTo(40));
                    Assert.That(bot.Endurance, Is.EqualTo(30));
                }
                Player human = Actor<Player>(); human.Class = (ICharacterClass)Activator.CreateInstance(type); human.Level = 7; human.Stat = 100;
                Field(typeof(GameLiving), human, "m_mana", 10);
                int humanLow = new PowerRegenerationAmountCalculator().CalcValue(human, eProperty.PowerRegenerationAmount);
                Field(typeof(GameLiving), human, "m_mana", human.MaxMana);
                Assert.That(new PowerRegenerationAmountCalculator().CalcValue(human, eProperty.PowerRegenerationAmount), Is.GreaterThan(humanLow));
            }
            finally
            {
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT = previousPenalty;
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER = previousModifier;
            }
        }

        // Level 7: 2.5 + 7 x 0.2 = 3.9 a tick before the halving and the modifier, for a bot and a player alike.
        [TestCase(true, 1.0, 20, 1)] [TestCase(true, 1.0, 75, 3)]
        [TestCase(false, 1.0, 20, 3)] [TestCase(false, 1.0, 75, 3)]
        [TestCase(false, 1.5, 20, 5)] [TestCase(false, 1.5, 75, 5)]   // the Living Server default: 1.5 and no halving
        [TestCase(true, 1.5, 20, 2)] [TestCase(true, 1.5, 75, 5)]
        [TestCase(false, 2.0, 20, 7)]                                  // about patch 1.87's doubled rate
        public void PowerRegen_BotsAndPlayersFollowOneRule(bool halved, double modifier, int manaPercent, int expected)
        {
            bool previousPenalty = GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT;
            double previousModifier = GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER;
            try
            {
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT = halved;
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER = modifier;
                foreach (bool temporary in new[] { false, true })
                {
                    var bot = NewRestBot(typeof(ClassWizard), temporary);
                    bot.Mana = manaPercent;   // MaxMana is 100
                    Assert.That(new PowerRegenerationAmountCalculator().CalcValue(bot, eProperty.PowerRegenerationAmount), Is.EqualTo(expected),
                        temporary ? "companion" : "gamebot");
                }
                Player human = Actor<Player>(); human.Class = new ClassWizard(); human.Level = 7; human.Stat = 100;
                Field(typeof(GameLiving), human, "m_mana", human.MaxMana * manaPercent / 100);
                Assert.That(human.ManaPercent, Is.EqualTo(manaPercent).Within(1));
                Assert.That(new PowerRegenerationAmountCalculator().CalcValue(human, eProperty.PowerRegenerationAmount), Is.EqualTo(expected), "player");
            }
            finally
            {
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT = previousPenalty;
                GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER = previousModifier;
            }
        }

        [Test]
        public void PowerRegen_TheHalvingIsForListCastersOnly()
        {
            Assert.That(PowerRegenerationAmountCalculator.IsListCasterBelowHalf(new ClassWizard(), 49), Is.True);
            Assert.That(PowerRegenerationAmountCalculator.IsListCasterBelowHalf(new ClassWizard(), 50), Is.False);
            Assert.That(PowerRegenerationAmountCalculator.IsListCasterBelowHalf(new ClassCleric(), 10), Is.False, "a hybrid or healer keeps its rate");
            Assert.That(PowerRegenerationAmountCalculator.IsListCasterBelowHalf(null, 10), Is.False);
        }

        [Test]
        public void PowerRegen_TheLivingServerDefaultsAreFasterAndUnhalved()
        {
            var fields = typeof(GS.ServerProperties.Properties);
            object Default(string field) => ((GS.ServerProperties.ServerPropertyAttribute)fields.GetField(field)
                .GetCustomAttributes(typeof(GS.ServerProperties.ServerPropertyAttribute), false)[0]).DefaultValue;
            Assert.That(Default(nameof(GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_MODIFIER)), Is.EqualTo(1.5));
            Assert.That(Default(nameof(GS.ServerProperties.Properties.MANA_REGEN_AMOUNT_HALVED_BELOW_50_PERCENT)), Is.EqualTo(false));
        }

        private RestBot NewRestBot(Type type, bool temporary = false)
        {
            var bot = Actor<RestBot>(); bot.Class = (ICharacterClass)Activator.CreateInstance(type);
            bot.Health = 100; bot.Mana = 20; bot.Endurance = 100;
            Field(typeof(GameBot), bot, "<IsTemporaryGroupHelper>k__BackingField", temporary);
            Field(typeof(GameNPC), bot, "m_ownBrain", new Brain { Body = bot });
            return bot;
        }

        [TestCase("moving")] [TestCase("attack")] [TestCase("cast")] [TestCase("aggro")] [TestCase("pet")]
        public void CombatMovementAndPetCombatCannotReceiveFastRestTicks(string blocker)
        {
            var bot = NewRestBot(typeof(ClassSpiritmaster)); SetRecovery(bot, true);
            if (blocker == "moving") bot.Moving = true;
            if (blocker == "attack") bot.Attacking = true;
            if (blocker == "cast") bot.Casting = true;
            if (blocker == "aggro") ((Brain)bot.Brain).AddToAggroList(NewRestBot(typeof(ClassWizard)), 10);
            if (blocker == "pet")
            {
                var pet = NewRestBot(typeof(ClassSpiritmaster)); pet.Attacking = true;
                bot.Pet = new ControlledMobBrain(bot) { Body = pet };
            }
            Assert.That(bot.IsEnhancedResting, Is.False);
            bot.PowerTick();
            Assert.That(bot.Mana, Is.LessThan(30), "No 10% boost while active combat or movement owns the bot.");
        }

        [Test]
        public void RecoveringCasterDefersOptionalUpkeepButTravelHealerAndActiveCombatDoNot()
        {
            var caster = NewRestBot(typeof(ClassSpiritmaster));
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(caster), Is.False, "A stationary non-resting caster still needs its pet and buffs");
            SetRecovery(caster, true);
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(caster), Is.True);
            caster.Moving = true;
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(caster), Is.False, "Do not suppress travel upkeep");
            caster.Moving = false;
            SetRecovery(caster, false);
            caster.Mana = 100;
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(caster), Is.False);
            caster.Mana = 20; caster.Attacking = true;
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(caster), Is.False);
            Assert.That(BotRestRecovery.DeferOptionalCasterUpkeep(NewRestBot(typeof(ClassHealer))), Is.False);
        }

        [TestCase("attackPve")] [TestCase("attackPvp")]
        [TestCase("hitPve")] [TestCase("hitPvp")]
        public void PetCombatTimestampImmediatelyWakesOwnerWithoutDiscardingAggro(string combatEvent)
        {
            var bot = NewRestBot(typeof(ClassSpiritmaster));
            var pet = NewRestBot(typeof(ClassSpiritmaster));
            Field(typeof(GameNPC), pet, "m_ownBrain", new ControlledMobBrain(bot) { Body = pet });
            var brain = (Brain)bot.Brain;
            brain.AddToAggroList(NewRestBot(typeof(ClassWizard)), 10);
            brain.NextThinkTick = GameLoop.GameLoopTime + 1800;
            SetRecovery(bot, true);
            long tick = Math.Max(1, GameLoop.GameLoopTime);
            switch (combatEvent)
            {
                case "attackPve": pet.LastAttackTickPvE = tick; break;
                case "attackPvp": pet.LastAttackTickPvP = tick; break;
                case "hitPve": pet.LastAttackedByEnemyTickPvE = tick; break;
                case "hitPvp": pet.LastAttackedByEnemyTickPvP = tick; break;
            }
            Assert.That(bot.IsRecoveryResting, Is.False);
            Assert.That(bot.IsSitting, Is.False);
            Assert.That(brain.NextThinkTick, Is.EqualTo(GameLoop.GameLoopTime));
            Assert.That(brain.HasAggro, Is.True);
            Assert.That(Math.Max(bot.LastAttackTick, bot.LastAttackedByEnemyTick), Is.EqualTo(tick));
        }

        [TestCase(500, true)] [TestCase(2001, false)]
        public void OnlyLocalGroupCombatBlocksRest(int distance, bool expected)
        {
            var bot = NewRestBot(typeof(ClassSpiritmaster));
            var member = NewRestBot(typeof(ClassWizard));
            member.Attacking = true; member.TestX = distance;
            Group group = new(bot);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(bot); members.Add(member);
            bot.Group = group; member.Group = group;
            Assert.That(BotRestRecovery.BlocksRest(bot), Is.EqualTo(expected));
            SetRecovery(bot, true);
            Assert.That(bot.WakeRecoveryRestIfCombatBlocked(), Is.EqualTo(expected));
            Assert.That(bot.IsRecoveryResting, Is.EqualTo(!expected));
        }

        [Test]
        public void EnteringRestReschedulesOldCombatTimersOnce()
        {
            var bot = NewRestBot(typeof(ClassSpiritmaster));
            bot.Health = 30; bot.Endurance = 20; SetRecovery(bot, true);
            var timers = new[] { new ECSGameTimer(bot, _ => 0), new ECSGameTimer(bot, _ => 0), new ECSGameTimer(bot, _ => 0) };
            string[] names = { "m_healthRegenerationTimer", "m_powerRegenerationTimer", "m_enduRegenerationTimer" };
            try
            {
                for (int i = 0; i < timers.Length; i++) { Field(typeof(GameLiving), bot, names[i], timers[i]); timers[i].Start(14000); }
                typeof(GameBot).GetMethod("StartEnhancedRecoveryTimers", Hidden).Invoke(bot, null);
                foreach (var timer in timers) Assert.That(timer.TimeUntilElapsed, Is.LessThanOrEqualTo(1));
            }
            finally { foreach (var timer in timers) timer.Stop(); }
        }

        [SetUp] public void Setup()
        {
            _previous = GameServer.Instance;
            _language = new PetTestLanguageScope();
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
        }
        [TearDown] public void Cleanup()
        {
            foreach (GameLiving actor in _actors)
            {
                ServiceObjectStore.Remove(actor.castingComponent);
                ServiceObjectStore.Remove(actor.effectListComponent);
            }
            _actors.Clear();
            GameServer.LoadTestDouble(_previous);
            _language.Dispose();
        }

        [TestCase(typeof(ClassBonedancer))] [TestCase(typeof(ClassSpiritmaster))]
        [TestCase(typeof(ClassRunemaster))] [TestCase(typeof(ClassWizard))]
        [TestCase(typeof(ClassCabalist))] [TestCase(typeof(ClassSorcerer))]
        [TestCase(typeof(ClassTheurgist))] [TestCase(typeof(ClassNecromancer))]
        [TestCase(typeof(ClassEnchanter))] [TestCase(typeof(ClassEldritch))]
        [TestCase(typeof(ClassMentalist))] [TestCase(typeof(ClassAnimist))]
        [TestCase(typeof(ClassCleric))] [TestCase(typeof(ClassDruid))] [TestCase(typeof(ClassHealer))]
        [TestCase(typeof(ClassValewalker))]
        public void PoolsAndNativeCostsMatchPlayerForEveryCasterAndBotKind(Type cls)
        {
            foreach (byte level in new byte[] { 1, 10, 50 })
            foreach (bool temporary in new[] { false, true })
            {
                Bot bot = MakeBot(cls, level, temporary);
                Player player = Actor<Player>(); player.Class = bot.Class; player.Level = level;
                bot.Stat = player.Stat = 140;
                bot.Focus = player.Focus = level;
                bot.ItemBonus[eProperty.MaxMana] = player.ItemBonus[eProperty.MaxMana] = 20;
                bot.ItemBonus[eProperty.PowerPool] = player.ItemBonus[eProperty.PowerPool] = 30;
                bot.AbilityBonus[eProperty.PowerPool] = player.AbilityBonus[eProperty.PowerPool] = 5;
                Assert.That(bot.MaxMana, Is.EqualTo(player.MaxMana));
                Assert.That(bot.MaxMana, Is.GreaterThan(bot.CalculateMaxMana(level, 100)));
                foreach (int power in new[] { 2, 30, -20 })
                {
                    Spell spell = S(power, 2, level);
                    var line = new SpellLine("test", "test", "Darkness", true);
                    int nativePlayerCost = new SpellHandler(player, spell, line).PowerCost(player);
                    int expected = nativePlayerCost;
                    Assert.That(new SpellHandler(bot, spell, line).PowerCost(bot), Is.EqualTo(expected));
                    Assert.That(BotSpellPower.Cost(bot, spell, line), Is.EqualTo(expected));
                    bot.Mana = 1;
                    Assert.That(BotSpellPower.Cost(bot, spell, line), Is.EqualTo(expected), "full pool, not remaining power");
                }
            }
        }

        [Test] public void LowRankNukeCostsItsNativeAbsolutePower()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 1);
            bot.Mana = bot.MaxMana;
            Spell spell = S(2, 2);
            int cost = new SpellHandler(bot, spell, new SpellLine("test", "test", "", true)).PowerCost(bot);
            Assert.That(bot.MaxMana, Is.EqualTo(55));
            Assert.That(cost, Is.EqualTo(2));
            Assert.That(bot.Mana - cost, Is.EqualTo(53));
        }

        [TestCase(typeof(ClassShaman))] [TestCase(typeof(ClassWarden))]
        [TestCase(typeof(ClassSpiritmaster))] [TestCase(typeof(ClassCabalist))]
        public void ConcentrationCapacityMatchesPlayerRatherThanNpcInfinity(Type cls)
        {
            foreach(byte level in new byte[]{1,10,50})
            {
                Bot bot=MakeBot(cls,level);
                Player player=Actor<Player>(); player.Class=bot.Class; player.Level=level;
                bot.Stat=player.Stat=90;
                Assert.That(bot.MaxConcentration,Is.EqualTo(player.MaxConcentration));
                Assert.That(bot.MaxConcentration,Is.LessThan(1000000));
                Assert.That(bot.Concentration,Is.EqualTo(bot.MaxConcentration));
            }
        }

        [TestCase(false)] [TestCase(true)]
        public void BotConcentrationSpellCountIsUncappedButHumanLimitRemains(bool temporary)
        {
            Bot bot = MakeBot(typeof(ClassShaman), 50, temporary);
            Player human = Actor<Player>(); human.Class = bot.Class; human.Level = 50;
            Spell buff = new(new DbSpell { SpellID = 99881, Name = "Concentration test",
                Type = "StrengthBuff", Target = "Realm", Concentration = 1, Value = 10 }, 1);
            foreach (GameLiving caster in new GameLiving[] { bot, human })
            {
                var effects = (List<ECSGameSpellEffect>)typeof(EffectListComponent)
                    .GetField("_concentrationEffects", Hidden).GetValue(caster.effectListComponent);
                var handler = new SpellHandler(caster, buff, new SpellLine("test", "test", "", true));
                foreach (int count in new[] { 19, 20, 40 })
                {
                    effects.Clear();
                    // Only count is read by the cap; do not start real effects or timers.
                    effects.AddRange(new ECSGameSpellEffect[count]);
                    Assert.That(handler.CheckConcentrationCost(true), Is.EqualTo(caster is GameBot || count < 20));
                }
                Field(typeof(EffectListComponent), caster.effectListComponent, "_usedConcentration", caster.MaxConcentration);
                Assert.That(handler.CheckConcentrationCost(true), Is.False, "Point budget remains authoritative.");
                effects.Clear();
            }
        }

        [TestCase(false)] [TestCase(true)]
        public void ExhaustedConcentrationSkipsAllDefensiveSelectorsAndDoesNotWakeRest(bool temporary)
        {
            Bot bot = MakeBot(typeof(ClassShaman), 50, temporary);
            bot.Mana = bot.MaxMana;
            SetRecovery(bot, true);
            Spell buff = new(new DbSpell { SpellID = 99882, Name = "Concentration test",
                Type = "StrengthBuff", Target = "Realm", Concentration = 1, Power = 1, CastTime = 2, Value = 10 }, 1);
            Brain brain = (Brain)bot.Brain;
            Field(typeof(EffectListComponent), bot.effectListComponent, "_usedConcentration", bot.MaxConcentration);
            var selector = typeof(BotBrain).GetMethod("CheckDefensiveSpells", Hidden, null, new[] { typeof(List<Spell>) }, null);
            for (int tick = 0; tick < 10; tick++)
            {
                Assert.That(bot.CanAffordConcentration(buff), Is.False);
                Assert.That(brain.DefensiveAllowed(buff), Is.False);
                Assert.That(brain.InstantDefensiveAllowed(buff), Is.False);
                Assert.That(selector.Invoke(brain, new object[] { new List<Spell> { buff } }), Is.False);
                Assert.That(bot.CastSpell(buff, new SpellLine("test", "test", "", true)), Is.False);
            }
            Assert.That(brain.DefensiveTargetChecks, Is.Zero);
            Assert.That(bot.IsRecoveryResting, Is.True);
            Assert.That(bot.IsSitting, Is.False);
            Assert.That(bot.Mana, Is.EqualTo(bot.MaxMana));
            Assert.That(bot.castingComponent.HasPendingSkillRequests, Is.False);
            Field(typeof(EffectListComponent), bot.effectListComponent, "_usedConcentration", 0);
            Assert.That(bot.CanAffordConcentration(buff), Is.True);
            Assert.That(brain.DefensiveAllowed(buff), Is.True);
        }

        [TestCase(30,false)] [TestCase(50,false)] [TestCase(50,true)]
        public void BotStyleEnduranceMatchesNativePlayerDebit(int speed,bool missed)
        {
            Bot bot=MakeBot(typeof(ClassChampion),10);
            Player player=Actor<Player>(); player.Class=bot.Class; player.Level=10;
            var weapon=new DbInventoryItem{SPD_ABS=speed};
            var style=new Style(new DbStyle{EnduranceCost=12},null);
            bot.Endurance=player.Endurance=100;
            Assert.That(StyleProcessor.CheckEnduranceCost(bot,weapon,style),Is.True);
            StyleProcessor.ApplyEnduranceCost(bot,weapon,style,missed);
            StyleProcessor.ApplyEnduranceCost(player,weapon,style,missed);
            Assert.That(bot.Endurance,Is.EqualTo(player.Endurance));
            Assert.That(bot.Endurance,Is.LessThan(100));
            bot.Endurance=0;
            Assert.That(StyleProcessor.CheckEnduranceCost(bot,weapon,style),Is.False);
        }

        [Test] public void RangeOverridePercentageUsesBaseStatPoolNotItemBonuses()
        {
            Bot bot=MakeBot(typeof(ClassWarlock),50);
            Player player=Actor<Player>(); player.Class=bot.Class; player.Level=50;
            bot.ItemBonus[eProperty.PowerPool]=player.ItemBonus[eProperty.PowerPool]=50;
            var spell=S(-20,2,50,"Range","Self");
            var line=new SpellLine("test","test","test",false);
            Assert.That(new RangeSpellHandler(bot,spell,line).PowerCost(bot),
                Is.EqualTo(new RangeSpellHandler(player,spell,line).PowerCost(player)));
        }

        [Test] public void NativeCompletionDebitsOnce_AnotherTickDoesNotDebitAgain()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 1);
            bot.Mana = 55;
            var handler = new DebitOnlyDamage(bot, S(2, 2), new SpellLine("test", "test", "", true));
            handler.Target = bot;
            Field(typeof(SpellHandler), handler, "<CastState>k__BackingField", eCastState.Finished);
            handler.Tick();
            Assert.That(bot.Mana, Is.EqualTo(53));
            handler.Tick();
            Assert.That(bot.Mana, Is.EqualTo(53));
        }

        [Test] public void GenericNpcDispatchAndAffordabilityUseNativeLearnedFocusLine()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            bot.Focus = 50;
            Spell spell = S(30, 2, 50);
            var learned = new SpellLine("Darkness", "Darkness", "Darkness", true);
            Field(typeof(GameBot), bot, "_powerSpellLines", new Dictionary<int, SpellLine> { [spell.ID] = learned });
            var generic = new SpellLine(GlobalSpellsLines.Mob_Spells, GlobalSpellsLines.Mob_Spells, GlobalSpellsLines.Mob_Spells, true);
            Player player = Actor<Player>(); player.Class = bot.Class; player.Level = 50; player.Focus = 50;
            Assert.That(new SpellHandler(player, spell, learned).PowerCost(player), Is.EqualTo(23), "human focus cost is unchanged");
            int expected = 23;
            Assert.That(bot.PowerCost(spell), Is.EqualTo(expected));
            var handler = new DebitOnlyDamage(bot, spell, generic) { Target = bot };
            Field(typeof(SpellHandler), handler, "<CastState>k__BackingField", eCastState.Finished);
            bot.Mana = 100;
            handler.Tick();
            Assert.That(bot.Mana, Is.EqualTo(100 - expected));
        }

        [Test] public void PendingBotRequestsCannotStackCostsBeforeNativeValidation()
        {
            Bot bot = MakeBot(typeof(ClassBonedancer), 50);
            bot.Mana = 100;
            var line = new SpellLine("test", "test", "", true);
            Assert.That(bot.CastSpell(S(30, 0), line, false), Is.True);
            for (int i = 0; i < 10; i++)
                Assert.That(bot.CastSpell(S(33, 2), line, false), Is.False);
            Assert.That(bot.castingComponent.HasPendingSkillRequests, Is.True);
            Assert.That(bot.Mana, Is.EqualTo(100), "requesting or rejecting a spell does not spend power");
            bot.castingComponent.ClearSpellHandlers();
            Assert.That(bot.CastSpell(S(33, 2), line, false), Is.True, "clearing a request must not latch the bot idle");
        }

        [TestCase(typeof(ClassBonedancer))] [TestCase(typeof(ClassSpiritmaster))]
        [TestCase(typeof(ClassRunemaster))] [TestCase(typeof(ClassWizard))]
        [TestCase(typeof(ClassCabalist))] [TestCase(typeof(ClassSorcerer))]
        [TestCase(typeof(ClassTheurgist))] [TestCase(typeof(ClassNecromancer))]
        [TestCase(typeof(ClassEnchanter))] [TestCase(typeof(ClassEldritch))]
        [TestCase(typeof(ClassMentalist))] [TestCase(typeof(ClassAnimist))]
        public void AttackerCannotOverwriteRunningCastAndCanCastAgainAfterEveryCompletion(Type cls)
        {
            foreach (bool companion in new[] { false, true })
            {
                Bot bot = MakeBot(cls, 50, companion);
                bot.Mana = bot.MaxMana;
                var line = new SpellLine("test", "test", "", true);
                Spell spell = S(30, 3, 50);
                int cost = BotSpellPower.Cost(bot, spell, line);
                for (int cast = 0; cast < 6; cast++)
                {
                    var handler = new DebitOnlyDamage(bot, spell, line) { Target = bot };
                    Field(typeof(CastingComponent), bot.castingComponent, "<SpellHandler>k__BackingField", handler);
                    Field(typeof(SpellHandler), handler, "<CastState>k__BackingField", eCastState.Casting);
                    Field(typeof(SpellHandler), handler, "_castEndTick", long.MaxValue);
                    int before = bot.Mana;
                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                        Assert.That(bot.CastSpell(spell, line, false), Is.False);
                        Assert.That(bot.castingComponent.RequestCastSpell(spell, line, target: bot, checkLos: false), Is.False);
                        handler.Tick();
                        Assert.That(bot.Mana, Is.EqualTo(before));
                        Assert.That(bot.castingComponent.SpellHandler, Is.SameAs(handler));
                        Assert.That(handler.CastState, Is.EqualTo(eCastState.Casting));
                    }
                    Field(typeof(SpellHandler), handler, "<CastState>k__BackingField", eCastState.Finished);
                    handler.Tick(); handler.Tick();
                    Assert.That(bot.Mana, Is.EqualTo(before - cost));
                    Assert.That(bot.castingComponent.IsCasting, Is.False);
                    Assert.That(bot.CastSpell(spell, line, false), Is.True, "next blast must not be latched out");
                    bot.castingComponent.ClearSpellHandlers();
                }
                Assert.That(bot.Mana, Is.EqualTo(bot.MaxMana - 6 * cost));
            }
        }

        [Test] public void CasterSummonsBuffsAndDotsUseNativePercentageCost_FreeSpellsStayFree()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            foreach (string type in new[] { "SummonSpiritFighter", "StrengthBuff", "DamageOverTime", "DirectDamage" })
            {
                Assert.That(BotSpellPower.Cost(bot, S(-80, 3, 50, type), null),
                    Is.EqualTo((int)(bot.CalculateMaxMana(bot.Level, bot.GetBaseStat(bot.CharacterClass.ManaStat)) * 0.8)));
                Assert.That(BotSpellPower.Cost(bot, S(0, 3, 50, type), null), Is.Zero);
            }
        }

        [Test] public void NativePulseChargesOncePerDuePulse_NotEveryServiceOrAiTick()
        {
            Bot bot = MakeBot(typeof(ClassBonedancer), 50);
            bot.Mana = bot.MaxMana;
            Spell spell = new(new DbSpell { SpellID = 99982, Name = "Pulse test", Type = "SpeedDecrease",
                Target = "Enemy", Pulse = 1, Frequency = 50, Duration = 5, Power = 9, PulsePower = 77 }, 50);
            var handler = new DebitOnlyDamage(bot, spell, new SpellLine("test", "test", "", true));
            var pulse = new ECSPulseEffect(new(bot, 5000, 1, handler), 5000) { NextTick = GameLoop.GameLoopTime - 1 };
            bot.ActivePulseSpells[spell.SpellType] = spell;
            var tick = typeof(EffectService).GetMethod("TickPulsingEffect", BindingFlags.NonPublic | BindingFlags.Static);
            tick.Invoke(null, new object[] { pulse, spell, handler, bot });
            Assert.That(bot.Mana, Is.EqualTo(bot.MaxMana - 77));
            tick.Invoke(null, new object[] { pulse, spell, handler, bot });
            Assert.That(bot.Mana, Is.EqualTo(bot.MaxMana - 77));
            Player player = Actor<Player>(); player.Class = bot.Class; player.Level = 50;
            Assert.That(BotSpellPower.PulseCost(player, spell), Is.EqualTo(77));
            Assert.That(BotSpellPower.PulseCost(MakeBot(typeof(ClassHealer), 50), spell), Is.EqualTo(77));
        }

        [Test] public void FocusRootCannotLatchAttackerIntoChanneling_OrdinaryRootAndNukesRemainAllowed()
        {
            Bot bot = MakeBot(typeof(ClassBonedancer), 50);
            Spell focusRoot = new(new DbSpell { SpellID = 10082, Name = "Shroud of Doubt", Type = "SpeedDecrease",
                Target = "Enemy", Pulse = 1, Frequency = 50, Duration = 5, IsFocus = true, Power = 9, PulsePower = 5 }, 14);
            Assert.That(BotSpellPower.BlocksAttackerRotation(bot, focusRoot), Is.True);
            Assert.That(bot.CastSpell(focusRoot, null), Is.False);
            Assert.That(BotSpellPower.BlocksAttackerRotation(bot, S(9, 3, 14, "SpeedDecrease")), Is.False);
            Assert.That(BotSpellPower.BlocksAttackerRotation(bot, S(9, 3)), Is.False);
        }

        [Test] public void ActiveDotDoesNotSuppressRepeatedNukes()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            Spell dot = new(new DbSpell { SpellID = 99983, Name = "DoT", Type = "DamageOverTime",
                Target = "Enemy", Duration = 20, Damage = 10, Power = 2, CastTime = 3 }, 1);
            var effect = new ECSGameSpellEffect(new(bot, 20000, 1,
                new SpellHandler(bot, dot, new SpellLine("test", "test", "", true))));
            var effects = (Dictionary<eEffect, List<ECSGameEffect>>)typeof(EffectListComponent)
                .GetField("_effects", Hidden).GetValue(bot.effectListComponent);
            effects[EffectHelper.GetEffectFromSpell(dot)] = new() { effect };
            var needs = typeof(BotBrain).GetMethod("NeedsOffensiveSpellApplication", Hidden);
            Assert.That(needs.Invoke(bot.Brain, new object[] { bot, dot }), Is.EqualTo(false));
            for (int i = 0; i < 6; i++)
                Assert.That(needs.Invoke(bot.Brain, new object[] { bot, S(2, 3) }), Is.EqualTo(true));
        }

        [TestCase(typeof(ClassSkald))] [TestCase(typeof(ClassBard))] [TestCase(typeof(ClassMinstrel))]
        public void AllGenericDefensivePathsLeaveSongRotationToItsScheduler(Type cls)
        {
            Bot bot = MakeBot(cls, 50);
            bot.Mana = 100;
            var song = new Spell(new DbSpell { SpellID = 99984, Name = "Rest song", Type = "HealthRegenBuff",
                Target = "Group", Pulse = 1, Frequency = 50, Duration = 5, Value = 4 }, 1);
            Brain brain = (Brain)bot.Brain;
            Assert.That(brain.DefensiveAllowed(song), Is.False);
            Assert.That(brain.InstantDefensiveAllowed(song), Is.False);
            var listCheck = typeof(BotBrain).GetMethod("CheckDefensiveSpells", Hidden, null,
                new[] { typeof(List<Spell>) }, null);
            Assert.That(listCheck.Invoke(brain, new object[] { new List<Spell> { song } }), Is.EqualTo(false));
            Assert.That(bot.castingComponent.HasPendingSkillRequests, Is.False);
        }

        [Test] public void StoppingSongParentPreservesAlreadyAppliedChildBuff()
        {
            Bot bot = MakeBot(typeof(ClassSkald), 50);
            var spell = new Spell(new DbSpell { SpellID = 99985, Name = "Speed song", Type = "SpeedEnhancement",
                Target = "Group", Pulse = 1, Frequency = 50, Duration = 5, Value = 144 }, 3);
            var handler = new SpellHandler(bot, spell, new SpellLine("test", "test", "", true));
            var parent = new ECSPulseEffect(new(bot, 5000, 1, handler), 5000);
            var child = new ECSGameSpellEffect(new(bot, 5000, 1, handler));
            child.FinalizeState(EffectListComponent.AddEffectResult.Added);
            parent.ChildEffects[bot] = child;
            long expiry = child.ExpireTick;
            parent.OnStartEffect();
            parent.OnStopEffect();
            Assert.That(bot.ActivePulseSpells.ContainsKey(spell.SpellType), Is.False);
            Assert.That(child.IsActive, Is.True);
            Assert.That(child.IsEnding, Is.False);
            Assert.That(child.ExpireTick, Is.EqualTo(expiry), "no artificial extension of the old song");
        }

        [Test] public void UnaffordableBuffsDoNotQueueOrWakeRestingBot()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            bot.Mana = 1; SetRecovery(bot, true);
            Spell buff = S(30, 2, 1, "BaseArmorFactorBuff", "Self");
            var brain = (Brain)bot.Brain;
            for (int i = 0; i < 10; i++)
            {
                Assert.That(brain.DefensiveAllowed(buff), Is.False);
                Assert.That(brain.InstantDefensiveAllowed(S(30, 0, 1, "Bladeturn", "Self")), Is.False);
                Assert.That(bot.CastSpell(buff, new SpellLine("test", "test", "", true)), Is.False);
            }
            Assert.That(bot.Mana, Is.EqualTo(1));
            Assert.That(bot.IsRecoveryResting, Is.True);
            Assert.That(bot.IsSitting, Is.False);
            Assert.That(bot.castingComponent.HasPendingSkillRequests, Is.False);
        }

        [Test] public void OffensiveDecisionStopsAfterOneAcceptedInstant()
        {
            Bot bot = MakeBot(typeof(ClassBonedancer), 50);
            bot.Mana = 100;
            bot.Spells = new List<Spell> { S(30, 0) };
            bot.InstantHarmfulSpells = new List<Spell> { S(30, 0) };
            bot.InstantMiscSpells = new List<Spell> { S(30, 0, 1, "Bladeturn", "Self") };
            var brain = (Brain)bot.Brain;
            Assert.That(brain.CheckSpells(BotBrain.eCheckSpellType.Offensive), Is.True);
            Assert.That(brain.InstantOffense, Is.EqualTo(1));
            Assert.That(brain.InstantDefense, Is.Zero);
            Assert.That(brain.Normal, Is.Zero);
        }

        [Test] public void QuickcastIsIgnoredByBotsButStillWorksForHumans()
        {
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            Player player = Actor<Player>(); player.Class = bot.Class; player.Level = 50;
            var spell = S(30, 3);
            var line = new SpellLine("test", "test", "", true);
            foreach (GameLiving actor in new GameLiving[] { bot, player })
            {
                var handler = new SpellHandler(actor, spell, line);
                Field(typeof(SpellHandler), handler, "_quickcast", new QuickCastECSGameEffect(new(actor, 3000, 1)));
                Assert.That(handler.IsQuickCasting, Is.EqualTo(actor is GamePlayer));
                Assert.That(handler.PowerCost(actor), Is.EqualTo(actor is GamePlayer ? 60 : 30));
            }
        }

        [TestCase("Mesmerize", TestName = "an armed mez quickcasts: 2 s, double power")]
        [TestCase("Heal", TestName = "an armed heal quickcasts: 2 s, double power")]
        public void ArmedKeyCastQuickcastsAndOtherSpellsDoNot(string keyType)
        {
            // #531 step 2d: the bot's Quickcast effect is on, and BotQuickCast armed only the key cast.
            Bot bot = MakeBot(typeof(ClassSpiritmaster), 50);
            var line = new SpellLine("test", "test", "", true);
            Spell key = S(30, 3, 1, keyType, keyType == "Heal" ? "Realm" : "Enemy", id: 99982);
            Spell other = S(30, 3, id: 99983);
            var effect = new QuickCastECSGameEffect(new(bot, 3000, 1));
            SpellHandler Handler(Spell spell)
            {
                var handler = new SpellHandler(bot, spell, line);
                Field(typeof(SpellHandler), handler, "_quickcast", effect);
                return handler;
            }

            SpellHandler unarmed = Handler(key);
            int unarmedCost = unarmed.PowerCost(bot), unarmedTime = unarmed.CalculateCastingTime();
            Assert.That(unarmed.IsQuickCasting, Is.False, "not armed yet: no Quickcast");
            Assert.That(unarmedTime, Is.Not.EqualTo(2000), "a 3 s spell takes its own time");

            BotQuickCast.ArmForTest(bot, key);
            SpellHandler armed = Handler(key), notArmed = Handler(other);
            Assert.Multiple(() =>
            {
                Assert.That(armed.IsQuickCasting, Is.True, "the armed key cast quickcasts");
                Assert.That(armed.CalculateCastingTime(), Is.EqualTo(2000), "a flat 2 s");
                Assert.That(armed.PowerCost(bot), Is.EqualTo(2 * unarmedCost), "double power");
                Assert.That(unarmedCost, Is.GreaterThan(0));
                Assert.That(notArmed.IsQuickCasting, Is.False, "another spell on the same bot does not");
                Assert.That(notArmed.CalculateCastingTime(), Is.EqualTo(unarmedTime), "its own cast time");
                Assert.That(notArmed.PowerCost(bot), Is.EqualTo(unarmedCost), "its own power");
            });
        }

        #region #1245: the real buff pick (CheckDefensiveSpells(List<Spell>)) takes the highest affordable rank

        private static Spell Rank(int id, string type, int level, int concentration, int group) =>
            new(new DbSpell { SpellID = id, Name = $"{type} {level}", Type = type, Target = "Group", Concentration = concentration,
                Power = 1, CastTime = 2, Value = 10 + level, Duration = 600, Range = 1500, SpellGroup = group }, level);

        private static readonly Spell StrConLow1245 = Rank(99701, "StrengthConstitutionBuff", 28, 4, 801);
        private static readonly Spell StrConHigh1245 = Rank(99702, "StrengthConstitutionBuff", 38, 8, 801);
        private static readonly Spell DexQuiLow1245 = Rank(99711, "DexterityQuicknessBuff", 27, 4, 802);
        private static readonly Spell DexQuiHigh1245 = Rank(99712, "DexterityQuicknessBuff", 37, 8, 802);

        /// <summary>A level 44 Shaman bot, as a /bot companion (neither autonomous nor a helper) unless a flag says otherwise, with
        /// <paramref name="free"/> concentration free; every cast the pick starts is recorded in <c>Casts</c>.</summary>
        private Bot RankBot(int free, bool autonomous = false, bool helper = false, byte level = 44, bool realTarget = false)
        {
            Bot bot = MakeBot(typeof(ClassShaman), level, helper);
            Field(typeof(GameNPC), bot, "m_ownBrain", realTarget ? new RealPickBrain { Body = bot } : new PickBrain { Body = bot });
            if (autonomous) Field(typeof(GameBot), bot, "<IsAutonomousWorldBot>k__BackingField", true);
            bot.Mana = bot.MaxMana;
            Field(typeof(EffectListComponent), bot.effectListComponent, "_usedConcentration", Math.Max(0, bot.MaxConcentration - free));
            Assume.That(bot.Concentration, Is.EqualTo(free), "the concentration pool this test sets up");
            bot.Casts = new List<Spell>();
            return bot;
        }

        private static bool PickBuff(Bot bot, params Spell[] book)
        {
            var pick = typeof(BotBrain).GetMethod("CheckDefensiveSpells", Hidden, null, new[] { typeof(List<Spell>) }, null);
            return (bool)pick.Invoke(bot.Brain, new object[] { new List<Spell>(book) });
        }

        [Test]
        public void ACompanionsPickCastsTheHigherRankEveryTimeWhenBothFit()
        {
            Bot bot = RankBot(free: 20);
            Assume.That(bot.CastsHighestBuffRank, Is.True, "a /bot companion");
            for (int i = 0; i < 80; i++)
                Assert.That(PickBuff(bot, StrConLow1245, StrConHigh1245, DexQuiLow1245, DexQuiHigh1245), Is.True);
            Assert.That(bot.Casts, Is.All.AnyOf(StrConHigh1245, DexQuiHigh1245), "the old random pick cast a lower rank about half the time");
            Assert.That(bot.Casts, Does.Contain(StrConHigh1245).And.Contain(DexQuiHigh1245), "the choice between the two buffs stays open");
        }

        [Test]
        public void ACompanionsPickCastsTheLowerRankWhenOnlyItFits()
        {
            Bot bot = RankBot(free: 5);
            for (int i = 0; i < 40; i++)
                Assert.That(PickBuff(bot, StrConHigh1245, StrConLow1245), Is.True);
            Assert.That(bot.Casts, Is.All.EqualTo(StrConLow1245), "8 does not fit, 4 does");
            Bot none = RankBot(free: 3);
            Assert.That(PickBuff(none, StrConHigh1245, StrConLow1245), Is.False);
            Assert.That(none.Casts, Is.Empty);
        }

        [Test]
        public void AnAutonomousGamebotPicksAtRandomAsOnMain()
        {
            Bot bot = RankBot(free: 20, autonomous: true);
            Assert.That(bot.CastsHighestBuffRank, Is.False, "an autonomous gamebot");
            for (int i = 0; i < 200; i++)
                PickBuff(bot, StrConLow1245, StrConHigh1245);
            Assert.That(bot.Casts, Does.Contain(StrConLow1245).And.Contain(StrConHigh1245), "still any rank at random");
        }

        [Test]
        public void ALevel50HelperPicksTheHighestByLevelAsOnMain()
        {
            Bot bot = RankBot(free: 20, helper: true, level: 50);
            Assume.That(bot.IsEndgameCompanion, Is.True);
            for (int i = 0; i < 40; i++)
                PickBuff(bot, StrConLow1245, StrConHigh1245);
            Assert.That(bot.Casts, Is.All.EqualTo(StrConHigh1245));
        }

        [Test]
        public void ASpawnHelperBelow50CastsTheHighestRankToo_Decision2026_12_18()
        {
            Bot bot = RankBot(free: 20, helper: true, level: 44);
            Assert.That(bot.CastsHighestBuffRank, Is.True, "a /spawn helper below level 50 follows the rule");
            Assert.That(bot.IsEndgameCompanion, Is.False);
            for (int i = 0; i < 200; i++)
                PickBuff(bot, StrConLow1245, StrConHigh1245);
            Assert.That(bot.Casts, Is.All.EqualTo(StrConHigh1245), "the old random pick cast the lower rank about half the time");
            Bot tight = RankBot(free: 5, helper: true, level: 44);
            for (int i = 0; i < 20; i++)
                PickBuff(tight, StrConLow1245, StrConHigh1245);
            Assert.That(tight.Casts, Is.All.EqualTo(StrConLow1245), "the lower rank when only it fits");
        }

        [Test]
        public void ALevel50HelperIsNotChangedByTheRuleItNowFollows()
        {
            Bot bot = RankBot(free: 20, helper: true, level: 50);
            Assert.That(bot.CastsHighestBuffRank, Is.True);
            // Its spell list already holds only the top ranks (HighestRanks), so the rule has nothing to drop.
            var book = new List<Spell> { StrConLow1245, StrConHigh1245, DexQuiLow1245, DexQuiHigh1245 };
            List<Spell> top = TemporaryCompanionBalance.HighestRanks(book, 50, SkillBase.GetSpellByID);
            Assert.That(top, Is.EquivalentTo(new[] { StrConHigh1245, DexQuiHigh1245 }));
            var kept = new List<Spell>(top);
            BotBuffRankPolicy.KeepHighestRanks(kept, static spell => spell, SkillBase.GetSpellByID);
            Assert.That(kept, Is.EqualTo(top), "the rule changes nothing in a level 50 helper's list");
            for (int i = 0; i < 40; i++)
                PickBuff(bot, top.ToArray());
            Assert.That(bot.Casts, Is.All.AnyOf(StrConHigh1245, DexQuiHigh1245));
        }

        [Test]
        public void TheEpicSpecialForcesAndTheNoLiferBuffbotsAreGamebotsAndStayOut()
        {
            // Both are built through the autonomous constructor (IsAutonomousWorldBot, never hired, never a helper).
            Bot bot = RankBot(free: 20, autonomous: true, level: 50);
            Assert.That(bot.CastsHighestBuffRank, Is.False);
            Assert.That(BotBuffRankPolicy.Applies(autonomousWorldBot: true, hiredCompanion: false), Is.False);
        }

        // ---- the second piece (owner, 2026-12-18): a lower rank already running is replaced out of combat.

        private static readonly SpellLine TestLine = new("test", "test", "", true);

        /// <summary>Puts <paramref name="spell"/>, cast by <paramref name="caster"/>, on <paramref name="target"/> as a running effect
        /// (the effect list only; no timers, no concentration entry).</summary>
        private static ECSGameSpellEffect Running(GameLiving target, GameLiving caster, Spell spell, double effectiveness = 1)
        {
            var effect = new ECSGameSpellEffect(new(target, 20000, effectiveness, new SpellHandler(caster, spell, TestLine)));
            var effects = (Dictionary<eEffect, List<ECSGameEffect>>)typeof(EffectListComponent)
                .GetField("_effects", Hidden).GetValue(target.effectListComponent);
            if (!effects.TryGetValue(effect.EffectType, out List<ECSGameEffect> list))
                effects[effect.EffectType] = list = new List<ECSGameEffect>();
            list.Add(effect);
            return effect;
        }

        private static bool Has(Bot bot, Spell spell) => ((BotBrain)bot.Brain).LivingHasEffect(bot, spell);

        private List<Spell> Picks(Bot bot, int times, params Spell[] book)
        {
            for (int i = 0; i < times; i++)
                PickBuff(bot, book);
            return bot.Casts;
        }

        [Test]
        public void OutOfCombatAnOwnLowerRankIsMissingWhenTheHigherFits_AndTheHigherIsCast()
        {
            Bot bot = RankBot(free: 8, realTarget: true);
            Running(bot, bot, StrConLow1245);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConLow1245), Is.True, "the rank that runs is never recast over itself");
                Assert.That(Has(bot, StrConHigh1245), Is.False, "the higher rank is missing: the engine replaces the lower one");
                Assert.That(Has(bot, DexQuiHigh1245), Is.False, "a buff the target lacks altogether, as before");
                Assert.That(Picks(bot, 30, StrConLow1245, StrConHigh1245), Is.All.EqualTo(StrConHigh1245), "the real pick casts the higher rank");
            });
        }

        [Test]
        public void AnOwnLowerRankIsNotReplacedInCombat()
        {
            Bot bot = RankBot(free: 8, realTarget: true);
            Running(bot, bot, StrConLow1245);
            bot.Fighting = true;
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConHigh1245), Is.True, "in combat the lower rank counts as running, as on main");
                Assert.That(Picks(bot, 10, StrConLow1245, StrConHigh1245), Is.Empty);
            });
            bot.Fighting = false;
            Assert.That(Has(bot, StrConHigh1245), Is.False, "out of combat again");
        }

        [Test]
        public void AnotherCastersBuffOfAnyRankStillCountsAsHasIt()
        {
            Bot bot = RankBot(free: 20, realTarget: true);
            Bot other = MakeBot(typeof(ClassShaman), 44);
            Running(bot, other, StrConLow1245);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConHigh1245), Is.True, "another buffer's lower rank: never fight over the target");
                Assert.That(Has(bot, StrConLow1245), Is.True);
                Assert.That(Picks(bot, 10, StrConLow1245, StrConHigh1245), Is.Empty);
            });
            Bot mixed = RankBot(free: 20, realTarget: true);
            Running(mixed, mixed, StrConLow1245);
            Running(mixed, other, StrConLow1245);
            Assert.That(Has(mixed, StrConHigh1245), Is.True, "an own lower rank beside another caster's buff: the other one decides");
        }

        [Test]
        public void ANonRuleBotKeepsTheOldHasItAnswer()
        {
            Bot bot = RankBot(free: 20, autonomous: true, realTarget: true);
            Assert.That(bot.CastsHighestBuffRank, Is.False);
            Running(bot, bot, StrConLow1245);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConHigh1245), Is.True, "an autonomous gamebot: any rank counts, exactly as on main");
                Assert.That(Picks(bot, 20, StrConLow1245, StrConHigh1245), Is.Empty);
            });
        }

        [Test]
        public void AHigherRankThatDoesNotFitLeavesTheLowerRunningAndIsNotTriedInALoop()
        {
            // The higher rank costs 8, the running lower one holds 4 of the pool: 7 free. The engine checks the higher rank while
            // the lower one still counts (EffectListComponent.HandleConcentration -> SpellHandler.CheckConcentrationCost), so no credit.
            Bot bot = RankBot(free: 7, realTarget: true);
            Running(bot, bot, StrConLow1245);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConHigh1245), Is.True, "7 free does not fit 8: the lower rank stays");
                Assert.That(Picks(bot, 50, StrConLow1245, StrConHigh1245), Is.Empty, "nothing is cast, over and over");
            });
            Field(typeof(EffectListComponent), bot.effectListComponent, "_usedConcentration", bot.MaxConcentration - 8);
            Assert.That(Has(bot, StrConHigh1245), Is.False, "exactly 8 free: it fits now");
            Bot dry = RankBot(free: 20, realTarget: true);
            Running(dry, dry, StrConLow1245);
            dry.Mana = 0;
            Assert.That(Has(dry, StrConHigh1245), Is.True, "no power for the higher rank: the lower stays, no loop");
        }

        [Test]
        public void AfterTheHigherRankLandsTheLowerIsNeverCastOverIt()
        {
            Bot bot = RankBot(free: 20, realTarget: true);
            Running(bot, bot, StrConHigh1245);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConLow1245), Is.True);
                Assert.That(Has(bot, StrConHigh1245), Is.True);
                Assert.That(Picks(bot, 50, StrConLow1245, StrConHigh1245), Is.Empty, "neither rank is cast again while the higher runs");
            });
        }

        [Test]
        public void ARunningRankThatTheHigherDoesNotBeatIsNotReplaced()
        {
            // The engine replaces an effect only with a better one (ECSGameEffect.IsBetterThan, by value), so a higher level with a
            // value that is not larger would be refused by the engine and tried again at every pass.
            Spell same = Rank(99721, "StrengthConstitutionBuff", 38, 8, 801);
            Spell weaker = new(new DbSpell { SpellID = 99722, Name = "weaker", Type = "StrengthConstitutionBuff", Target = "Group",
                Concentration = 8, Power = 1, CastTime = 2, Value = 5, Duration = 600, Range = 1500, SpellGroup = 801 }, 39);
            Bot bot = RankBot(free: 20, realTarget: true);
            Running(bot, bot, same);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, weaker), Is.True, "a higher level with a smaller value: no replacement");
                Assert.That(Has(bot, StrConHigh1245), Is.True, "a rank that is not lower than the running one: no replacement");
                Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(StrConHigh1245, StrConLow1245), Is.True);
                Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(StrConLow1245, StrConHigh1245), Is.False);
                Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(StrConHigh1245, StrConHigh1245), Is.False);
                Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(DexQuiHigh1245, StrConLow1245), Is.False, "another buff");
                Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(weaker, same), Is.False);
            });
        }

        [Test]
        public void ATimedOwnLowerRankIsNotReplaced_OnlyConcentrationBuffsAreUpgraded()
        {
            // Limit of the second piece: a buff with no concentration cost (a timed one) keeps the answer of main. The engine would
            // replace an own timed lower rank too; whether to is an owner question on #1245.
            Spell timedLow = Rank(99731, "StrengthConstitutionBuff", 28, 0, 803);
            Spell timedHigh = Rank(99732, "StrengthConstitutionBuff", 38, 0, 803);
            Bot bot = RankBot(free: 20, realTarget: true);
            Running(bot, bot, timedLow);
            Assert.Multiple(() =>
            {
                Assert.That(timedHigh.IsConcentration, Is.False);
                Assert.That(Has(bot, timedHigh), Is.True, "a timed lower rank still counts as running");
                Assert.That(Picks(bot, 20, timedLow, timedHigh), Is.Empty);
            });
        }

        [Test]
        public void ARankAboveTheBotsLevelIsNeverCastOverALowerOne()
        {
            Spell tooHigh = Rank(99741, "StrengthConstitutionBuff", 46, 8, 801);
            Bot bot = RankBot(free: 20, realTarget: true, level: 44);
            Running(bot, bot, StrConLow1245);
            Assert.That(Has(bot, tooHigh), Is.True, "level 46 for a level 44 bot");
            bot.Level = 46;
            Assert.That(Has(bot, tooHigh), Is.False, "the same rank once the bot is level 46");
        }

        [Test]
        public void TheBrainDoesNotAskForAReplacementTheEngineRefuses_EffectivenessIsCompared()
        {
            // The running lower rank was cast at 1.5 (a gear bonus since lost): 38 x 1.5 = 57 against the higher rank's 48 x 1.0.
            // The engine (IsBetterThan, value x effectiveness) would refuse the higher one, so the bot must not recast it.
            Bot bot = RankBot(free: 20, realTarget: true);
            Running(bot, bot, StrConLow1245, effectiveness: 1.5);
            Assert.Multiple(() =>
            {
                Assert.That(Has(bot, StrConHigh1245), Is.True);
                Assert.That(Picks(bot, 50, StrConLow1245, StrConHigh1245), Is.Empty, "nothing is cast, so nothing repeats");
            });
            Bot same = RankBot(free: 20, realTarget: true);
            Running(same, same, StrConLow1245, effectiveness: 1.2);
            Assert.That(Has(same, StrConHigh1245), Is.False, "48 against 38 x 1.2 = 45.6: the engine accepts");
            Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(StrConHigh1245, StrConLow1245, null, 1.0, 1.5), Is.False);
            Assert.That(BotBuffRankPolicy.ReplacesOwnLowerRank(StrConHigh1245, StrConLow1245, null, 1.5, 1.5), Is.True);
        }

        [Test]
        public void ASpawnHelperBelow50ReplacesItsOwnLowerRankToo()
        {
            Bot bot = RankBot(free: 8, helper: true, level: 44, realTarget: true);
            Running(bot, bot, StrConLow1245);
            Assert.That(Has(bot, StrConHigh1245), Is.False);
            Assert.That(Picks(bot, 20, StrConLow1245, StrConHigh1245), Is.All.EqualTo(StrConHigh1245));
        }

        #endregion

        private Bot MakeBot(Type cls, byte level, bool temporary = false)
        {
            Bot bot = Actor<Bot>(); bot.Class = (ICharacterClass)Activator.CreateInstance(cls); bot.Level = level;
            bot.Stat = 100;
            Field(typeof(GameBot), bot, "<IsTemporaryGroupHelper>k__BackingField", temporary);
            Field(typeof(GameNPC), bot, "m_ownBrain", new Brain { Body = bot });
            return bot;
        }
        private T Actor<T>() where T : GameLiving
        {
            var actor = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            actor.ObjectState = GameObject.eObjectState.Active;
            foreach (string mutex in new[] { "_changeHealthLock", "_changeManaLock", "_changeEnduranceLock", "_disabledSkillsLock" })
                Field(typeof(GameLiving), actor, mutex, new System.Threading.Lock());
            foreach (string p in new[] { "ItemBonus", "AbilityBonus", "BaseBuffBonusCategory", "SpecBuffBonusCategory", "OtherBonus", "DebuffCategory", "SpecDebuffCategory" })
                Field(typeof(GameLiving), actor, "<" + p + ">k__BackingField", new PropertyIndexer());
            Field(typeof(GameLiving), actor, "<TempProperties>k__BackingField", new PropertyCollection());
            Field(typeof(GameLiving), actor, "m_effects", new GameEffectList(actor));
            Field(typeof(GameLiving), actor, "m_abilities", new Dictionary<string, Ability>());
            Field(typeof(GameLiving), actor, "m_disabledSkills", new Dictionary<(int, Type), KeyValuePair<long, Skill>>());
            Field(typeof(GameLiving), actor, "<ActivePulseSpells>k__BackingField", new ConcurrentDictionary<eSpellType, Spell>());
            if (actor is GameNPC npc)
            {
                Field(typeof(GameNPC), npc, "m_brains", new ArrayList());
                Field(typeof(GameNPC), npc, "m_spells", new List<Spell>());
            }
            actor.castingComponent = CastingComponent.Create(actor);
            if (actor is GameNPC npcActor)
                npcActor.castingComponent = (NpcCastingComponent)actor.castingComponent;
            actor.effectListComponent = EffectListComponent.Create(actor);
            _actors.Add(actor);
            return actor;
        }
        private static Spell S(int power, double cast, int level = 1, string type = "DirectDamage", string target = "Enemy", int id = 99981) =>
            new(new DbSpell { SpellID = id, Name = "Power test", Type = type, Target = target,
                Power = power, CastTime = cast, Damage = 10, Range = 1500 }, level);
        private static void Field(Type type, object owner, string name, object value) => type.GetField(name, Hidden).SetValue(owner, value);
        private static void SetRecovery(GameBot bot, bool value) => Field(typeof(GameBot), bot, "_recoveryRestLocked", value);
    }
}
