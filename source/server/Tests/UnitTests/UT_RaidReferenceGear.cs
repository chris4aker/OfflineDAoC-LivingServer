using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.GS.PropertyCalc;
using DOL.GS.ServerProperties;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1243 (part of #1236). Owner, 2026-12-17 and 2026-12-18: the reference gear is the period standard, capped resists
    /// (26% from items in every damage type) and capped armour, and the Epic Special Forces wear it; stats and hit points stay
    /// as the pieces roll them. These tests pin the one definition (<see cref="RaidReferenceGear"/>), that a Special Force built
    /// by the real creation path ends with exactly that from its items, that nothing else about its item bonuses changed, and
    /// that no other kind of bot takes the rule. Tests only: nothing here was seen in game.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidReferenceGear
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, ReadOnly>();

        public class ReadOnly : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (!method.Name.StartsWith("Select") && !method.Name.StartsWith("Find"))
                    throw new InvalidOperationException("No database writes allowed: " + method.Name);
                Type type = method.ReturnType;
                return type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type)
                    ? Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()[0])) : null;
            }
        }

        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => Empty;
            protected override GS.ServerRules.IServerRules ServerRulesImpl => new GS.ServerRules.NormalServerRules();
        }

        /// <summary>A /spawn companion's player.</summary>
        private sealed class Owner : GamePlayer
        {
            private Owner() : base(null, null) { }
            public override byte Level { get; set; }
            public override DOL.GS.PacketHandler.IPacketLib Out => null;
        }

        private GameServer _previous;
        private PetTestLanguageScope _language;
        private bool _eraBuilds;
        private TestLogCapture _logs;
        private TestPropertyCalculators _calculators;
        private readonly List<GameBot> _constructed = new();
        private static long _nextId = 9_881_000;

        [SetUp]
        public void Setup()
        {
            _previous = GameServer.Instance;
            _language = new PetTestLanguageScope();
            _eraBuilds = EraBuildsSwitch;
            EraBuildsSwitch = false;
            _calculators = new TestPropertyCalculators();
            _logs = new TestLogCapture("GameBot", "BotEquipment", "BotDatabase", "CreationStartupEquipment", "AutonomousStarterGear",
                "AutonomousBotStatusPersistence", "BotInventory", "HiredCompanions165");
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
            ClearHires();
            GameBot.SpecRefundLog.ResetForTests();
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (GameBot bot in _constructed)
            {
                if (bot.castingComponent != null) ServiceObjectStore.Remove(bot.castingComponent);
                if (bot.effectListComponent != null) ServiceObjectStore.Remove(bot.effectListComponent);
                if (bot.movementComponent != null) ServiceObjectStore.Remove(bot.movementComponent);
                if (bot.Owner != null) DOL.Events.GameEventMgr.RemoveAllHandlersForObject(bot.Owner);
            }
            _constructed.Clear();
            ClearHires();
            EraBuildsSwitch = _eraBuilds;
            _logs.Dispose();
            _calculators.Dispose();
            GameServer.LoadTestDouble(_previous);
            _language.Dispose();
        }

        // ---- the definition

        [Test]
        public void TheReferenceCoversEveryDamageTypeAtTheGamesItemCap()
        {
            eProperty[] nine = [eProperty.Resist_Body, eProperty.Resist_Cold, eProperty.Resist_Crush, eProperty.Resist_Energy,
                eProperty.Resist_Heat, eProperty.Resist_Matter, eProperty.Resist_Slash, eProperty.Resist_Spirit, eProperty.Resist_Thrust];
            Assert.That(RaidReferenceGear.ResistProperties, Is.EquivalentTo(nine));
            (eProperty Property, int Value)[] pairs = RaidReferenceGear.ItemResists().ToArray();
            Assert.That(pairs.Select(p => p.Property), Is.EquivalentTo(nine));
            Assert.That(pairs.Select(p => p.Value), Is.All.EqualTo(ResistCalculator.ItemBonusCap(50)));
            Assert.That(RaidReferenceGear.ItemResist(), Is.EqualTo(26), "the period cap: half the level plus one");
            Assert.That(RaidReferenceGear.ReferenceLevel, Is.EqualTo(50));
        }

        [Test]
        public void TheItemResistCapIsTheOneThePropertyCalculatorAppliesToAnItemSum()
        {
            // A living above the cap is held at it by CalcValueFromItems, so the reference is the highest value the game takes.
            var bot = Track(GameBot.CreateEpicSpecialForce(Record(eCharacterClass.Wizard, 50, 0)));
            foreach (eProperty resist in RaidReferenceGear.ResistProperties)
            {
                bot.ItemBonus[resist] = 90;
                Assert.That(new ResistCalculator().CalcValueFromItems(bot, resist), Is.EqualTo(RaidReferenceGear.ItemResist(bot.Level)), resist.ToString());
            }
        }

        [TestCase(eObjectType.Cloth, 50, 0)]
        [TestCase(eObjectType.Leather, 100, 10)]
        [TestCase(eObjectType.Studded, 100, 19)]
        [TestCase(eObjectType.Reinforced, 100, 19)]
        [TestCase(eObjectType.Chain, 100, 27)]
        [TestCase(eObjectType.Scale, 100, 27)]
        [TestCase(eObjectType.Plate, 100, 34)]
        public void CappedArmourIsWhatTheGeneratorMakesForEveryArmourType(eObjectType armour, int factor, int absorb)
        {
            Assert.That(RaidReferenceGear.ItemArmourFactor(armour), Is.EqualTo(factor));
            Assert.That(RaidReferenceGear.Absorb(armour), Is.EqualTo(absorb));
            Assert.That(RaidReferenceGear.WornArmourFactor(armour), Is.EqualTo(factor * 0.99).Within(1e-9), "quality 99");
            Assert.That(RaidReferenceGear.ArmourTypes, Does.Contain(armour));
            // The pieces the Special Forces are really built from.
            foreach (eInventorySlot slot in new[] { eInventorySlot.HeadArmor, eInventorySlot.TorsoArmor, eInventorySlot.FeetArmor })
            {
                DbItemTemplate piece = BotEquipment.CreateEndgameCompanionItem(eRealm.Albion, eCharacterClass.Armsman, armour, slot);
                Assert.That(piece.DPS_AF, Is.EqualTo(factor), $"{armour} {slot}");
                Assert.That(piece.SPD_ABS, Is.EqualTo(absorb), $"{armour} {slot}");
                Assert.That(piece.Quality, Is.EqualTo(RaidReferenceGear.ArmourQuality), $"{armour} {slot}");
            }
        }

        [Test]
        public void TheArmourFactorCapIsTheOneTheBotCalculatorUses()
        {
            var bot = Track(GameBot.CreateEpicSpecialForce(Record(eCharacterClass.Armsman, 50, 0)));
            foreach (eObjectType armour in RaidReferenceGear.ArmourTypes)
            {
                bot.GetArmorFactorCap(armour, out int itemCap);
                Assert.That(RaidReferenceGear.ItemArmourFactor(armour), Is.EqualTo(itemCap), armour.ToString());
            }
        }

        // ---- the Special Forces wear it (the real creation path)

        public static IEnumerable<TestCaseData> SpecialForcesClasses() =>
            AutonomousEpicSpecialForces.PartyClasses.SelectMany(p => p.Value.Distinct().Select(c => new TestCaseData(p.Key, c).SetName($"{p.Key} {c}")));

        [TestCaseSource(nameof(SpecialForcesClasses))]
        public void ASpecialForceEndsWithExactlyTheCappedResistFromItsItemsInEveryDamageType(eRealm realm, eCharacterClass cls)
        {
            GameBot bot = Track(GameBot.CreateEpicSpecialForce(Record(cls, 50, 0)));
            Assert.That(bot.IsEpicSpecialForce, Is.True);
            Assert.That(bot.Inventory.EquippedItems.Count(), Is.GreaterThan(6), "the endgame kit was built, not an empty inventory");
            foreach (eProperty resist in RaidReferenceGear.ResistProperties)
            {
                Assert.That(bot.ItemBonus[resist], Is.EqualTo(26), $"{cls} {resist}: the items' total");
                Assert.That(new ResistCalculator().CalcValueFromItems(bot, resist), Is.EqualTo(26), $"{cls} {resist}: what the game takes from items");
            }
        }

        [Test]
        public void TheRuleHoldsAfterEveryLaterRefresh()
        {
            GameBot bot = Track(GameBot.CreateEpicSpecialForce(Record(eCharacterClass.Cleric, 50, 0)));
            for (int i = 0; i < 3; i++)
            {
                bot.RefreshItemBonuses();
                foreach (eProperty resist in RaidReferenceGear.ResistProperties)
                    Assert.That(bot.ItemBonus[resist], Is.EqualTo(26), $"refresh {i} {resist}");
            }
        }

        [TestCase(eCharacterClass.Wizard)]
        [TestCase(eCharacterClass.Armsman)]
        [TestCase(eCharacterClass.Healer)]
        [TestCase(eCharacterClass.Hero)]
        public void OnlyTheNineResistTotalsAreSetAndEveryOtherItemBonusStaysAsRolled(eCharacterClass cls)
        {
            GameBot bot = Track(GameBot.CreateEpicSpecialForce(Record(cls, 50, 0)));
            Dictionary<eProperty, int> worn = Snapshot(bot);
            // Switch the rule off for one refresh to read what the pieces alone give: stats, hit points, skills, everything.
            PropertyInfo flag = typeof(GameBot).GetProperty(nameof(GameBot.IsEpicSpecialForce));
            flag.SetValue(bot, false);
            Dictionary<eProperty, int> rolled;
            try
            {
                bot.RefreshItemBonuses();
                rolled = Snapshot(bot);
            }
            finally
            {
                flag.SetValue(bot, true);
                bot.RefreshItemBonuses();
            }
            foreach (eProperty property in Enum.GetValues<eProperty>().Distinct())
            {
                if (RaidReferenceGear.ResistProperties.Contains(property))
                    continue;
                Assert.That(worn[property], Is.EqualTo(rolled[property]), $"{cls} {property}");
            }
            Assert.That(Snapshot(bot), Is.EqualTo(worn), "back on, the same totals");
        }

        // ---- nobody else takes it

        [Test]
        public void AnOrdinaryGamebotKeepsItsItemBonuses()
        {
            GameBot bot = Track(new GameBot(Record(eCharacterClass.Armsman, 50, ++_nextId)));
            Assert.That(bot.IsEpicSpecialForce, Is.False);
            bot.RefreshItemBonuses();
            foreach (eProperty resist in RaidReferenceGear.ResistProperties)
                Assert.That(bot.ItemBonus[resist], Is.Not.EqualTo(26), resist.ToString());
            AssertARolledLineSurvives(bot);
        }

        [Test]
        public void AHiredCompanionKeepsItsItemBonuses()
        {
            OfflineWorldBotRecord record = Record(eCharacterClass.Cleric, 50, ++_nextId);
            typeof(HiredCompanions165).GetMethod("RegisterForTests", HiddenStatic)!.Invoke(null,
                [new OfflineHiredCompanionRecord { BotId = record.BotId, OwnerCharacterID = "owner-1", OwnerName = "Owner" }]);
            GameBot bot = Track(new GameBot(record));
            Assert.That(bot.IsHiredCompanion, Is.True);
            bot.RefreshItemBonuses();
            foreach (eProperty resist in RaidReferenceGear.ResistProperties)
                Assert.That(bot.ItemBonus[resist], Is.Not.EqualTo(26), resist.ToString());
            AssertARolledLineSurvives(bot);
        }

        [Test]
        public void ANoLiferBuffbotKeepsItsItemBonuses()
        {
            // In memory only, like a Special Force, but not one: the rule is the Special Forces', not every in-memory bot's.
            GameBot bot = Track(GameBot.CreateNoLiferBuffBot(Record(eCharacterClass.Cleric, 50, ++_nextId), 4101));
            Assert.That(bot.IsNoLiferBuffBot, Is.True);
            Assert.That(bot.IsEpicSpecialForce, Is.False);
            bot.RefreshItemBonuses();
            foreach (eProperty resist in RaidReferenceGear.ResistProperties)
                Assert.That(bot.ItemBonus[resist], Is.Not.EqualTo(26), resist.ToString());
            AssertARolledLineSurvives(bot);
        }

        [TestCase(eObjectType.Cloth)]
        [TestCase(eObjectType.Leather)]
        [TestCase(eObjectType.Studded)]
        [TestCase(eObjectType.Reinforced)]
        [TestCase(eObjectType.Chain)]
        [TestCase(eObjectType.Scale)]
        [TestCase(eObjectType.Plate)]
        public void TheWornArmourFactorIsWhatTheBotCalculatorGives(eObjectType armour)
        {
            // The test world has no skill tables, so the member's own armour is generic (not armour to the calculator): wear the
            // generator's real pieces of each type in three slots, full condition, no buffs.
            GameBot bot = Track(GameBot.CreateEpicSpecialForce(Record(eCharacterClass.Armsman, 50, 0)));
            foreach (eArmorSlot slot in new[] { eArmorSlot.HEAD, eArmorSlot.TORSO, eArmorSlot.FEET })
            {
                DbInventoryItem old = bot.Inventory.GetItem((eInventorySlot)slot);
                Assert.That(old, Is.Not.Null, slot.ToString());
                bot.Inventory.RemoveItemWithoutDbDeletion(old);
                DbItemTemplate piece = BotEquipment.CreateEndgameCompanionItem(eRealm.Albion, eCharacterClass.Armsman, armour, (eInventorySlot)slot);
                Assert.That(bot.Inventory.AddItem((eInventorySlot)slot, GameInventoryItem.Create(piece)), Is.True);
                Assert.That(bot.GetArmorAF(slot), Is.EqualTo(RaidReferenceGear.WornArmourFactor(armour)).Within(1e-6), $"{armour} {slot}");
            }
        }

        // ---- helpers

        /// <summary>The bot wears a neck piece with one rolled heat line of 7: it stays 7, not 26.</summary>
        private static void AssertARolledLineSurvives(GameBot bot)
        {
            var template = new DbItemTemplate
            {
                Name = "rolled heat line", Object_Type = (int)eObjectType.Magical, Item_Type = (int)eInventorySlot.Neck,
                Level = 50, Quality = 99, Bonus1 = 7, Bonus1Type = (int)eProperty.Resist_Heat,
            };
            Assert.That(bot.Inventory.AddItem(eInventorySlot.Neck, GameInventoryItem.Create(template)), Is.True);
            bot.RefreshItemBonuses();
            Assert.That(bot.ItemBonus[eProperty.Resist_Heat], Is.EqualTo(7), "its own rolled line, as before");
        }

        private static Dictionary<eProperty, int> Snapshot(GameBot bot) =>
            Enum.GetValues<eProperty>().Distinct().ToDictionary(p => p, p => bot.ItemBonus[p]);

        private static OfflineWorldBotRecord Record(eCharacterClass cls, int level, long botId) => new()
        {
            BotId = botId, Name = $"Reference{cls}{level}{botId}", Realm = (int)RealmOf(cls), ClassId = (int)cls,
            RaceId = (int)RaceOf(cls), Level = level, Health = 100, Mana = 10, Endurance = 100,
        };

        private static eRealm RealmOf(eCharacterClass cls) =>
            AutonomousEpicSpecialForces.PartyClasses.FirstOrDefault(p => p.Value.Contains(cls)).Key is var realm && realm != 0 ? realm : eRealm.Albion;

        private static eRace RaceOf(eCharacterClass cls) =>
            RealmOf(cls) switch { eRealm.Midgard => eRace.Norseman, eRealm.Hibernia => eRace.Celt, _ => eRace.Briton };

        private GameBot OwnerBot(eCharacterClass cls)
        {
            var owner = (Owner)RuntimeHelpers.GetUninitializedObject(typeof(Owner));
            owner.Level = 50;
            return Track(new GameBot(owner, (byte)cls, $"Helper{cls}{++_nextId}", (byte)RaceOf(cls), temporaryGroupHelper: true, botLevel: 0));
        }

        private GameBot Track(GameBot bot)
        {
            _constructed.Add(bot);
            return bot;
        }

        private static void ClearHires() => typeof(HiredCompanions165).GetMethod("ClearForTests", HiddenStatic)!.Invoke(null, null);

        private static bool EraBuildsSwitch
        {
            get => typeof(Properties).GetField("BOT_ERA_BUILDS")?.GetValue(null) as bool? ?? false;
            set => typeof(Properties).GetField("BOT_ERA_BUILDS")?.SetValue(null, value);
        }
    }
}
