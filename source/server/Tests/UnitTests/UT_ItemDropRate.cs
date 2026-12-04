using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.PlayerClass;
using DOL.GS.ServerProperties;
using DOL.GS.ServerRules;
using NUnit.Framework;
using static DOL.GS.IGameStaticItemOwner;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1083 (owner decisions 1A, 2B, 3A): item_drop_rate scales every random item roll, capped at 100 and as an exact
    /// fraction away from 1 (LootList rows, ROGMobGenerator, the material generators), only when the kill's loot owner (the
    /// first item owner, not the killing blow) is a player or the player's group. Fixed drops, named and boss monsters and
    /// a gamebot's own loot are unchanged.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_ItemDropRate
    {
        private sealed class RateBot : GameBot
        {
            private RateBot() : base((OfflineWorldBotRecord)null) { }
            public override byte Level { get; set; }
            public override int EffectiveLevel => Level;
            public override eRealm Realm { get; set; }
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
            public override ICharacterClass CharacterClass => new ClassEnchanter();
        }

        private sealed class RatePlayer : GamePlayer
        {
            private RatePlayer() : base(null, null) { }
            public override byte Level { get; set; }
            public override int EffectiveLevel => Level;
            public override eRealm Realm { get; set; }
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
            public override ICharacterClass CharacterClass => new ClassFighter();
        }

        private sealed class RateMob : GameNPC
        {
            public override byte Level { get; set; }
            public override int EffectiveLevel => Level;
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
        }

        private sealed class RateEpic : GameEpicNPC
        {
            public override byte Level { get; set; }
        }

        private sealed class RateServer : GameServer
        {
            protected override IServerRules ServerRulesImpl => new NormalServerRules();
            protected override IObjectDatabase DataBaseImpl => Empty;
        }

        public class EmptyRead : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (!method.Name.StartsWith("Select") && !method.Name.StartsWith("Find"))
                    throw new InvalidOperationException("drop rate test attempted a database write: " + method.Name);
                Type result = method.ReturnType;
                if (result.IsGenericType && typeof(IEnumerable).IsAssignableFrom(result))
                    return Activator.CreateInstance(typeof(List<>).MakeGenericType(result.GetGenericArguments()[0]));
                return null;
            }
        }

        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, EmptyRead>();

        /// <summary>Records the chance and rate each generated-item roll is made at, and always fails the roll.</summary>
        private sealed class RecordingRog : ROGMobGenerator
        {
            public readonly List<(int Chance, double Rate)> Rolls = new();
            protected override bool RollDropChance(int chance, double dropRate) { Rolls.Add((chance, dropRate)); return false; }
        }

        /// <summary>A generator registered by mob name that records the rate LootMgr hands it.</summary>
        private sealed class ProbeGenerator : LootGeneratorBase
        {
            public readonly List<double> Rates = new();
            public override LootList GenerateLoot(GameNPC mob, GameObject killer, double itemDropRate)
            {
                Rates.Add(itemDropRate);
                var list = new LootList(1);
                list.AddRandom(50, Item("probe"));
                return list;
            }
        }

        private GameServer _previousServer;
        private double _previousRate;
        private static long _nextId = 990000;

        [SetUp]
        public void SetUp()
        {
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((RateServer)RuntimeHelpers.GetUninitializedObject(typeof(RateServer)));
            _previousRate = Properties.ITEM_DROP_RATE;
        }

        [TearDown]
        public void TearDown()
        {
            Properties.ITEM_DROP_RATE = _previousRate;
            GameServer.LoadTestDouble(_previousServer);
        }

        private static void Field(Type type, object target, string name, object value) =>
            type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private static T Inert<T>() where T : GameLiving
        {
            T living = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            Field(typeof(GameLiving), living, "<TempProperties>k__BackingField", new PropertyCollection());
            if (living is GameNPC)
                Field(typeof(GameNPC), living, "m_brains", new ArrayList());
            return living;
        }

        private static RateBot Bot(bool helper = false)
        {
            RateBot bot = Inert<RateBot>();
            bot.Level = 10;
            bot.Realm = eRealm.Hibernia;
            bot.Name = "Drop rate bot";
            bot.DatabaseID = Interlocked.Increment(ref _nextId);
            typeof(GameBot).GetProperty(nameof(GameBot.IsAutonomousWorldBot)).SetValue(bot, !helper);
            typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper)).SetValue(bot, helper);
            Field(typeof(GameNPC), bot, "m_ownBrain", new BotBrain { Body = bot });
            return bot;
        }

        private static RatePlayer Player()
        {
            RatePlayer player = Inert<RatePlayer>();
            player.Level = 10;
            player.Realm = eRealm.Hibernia;
            return player;
        }

        private static RateMob Mob(string name = "large frog", byte level = 10)
        {
            RateMob mob = Inert<RateMob>();
            mob.Level = level;
            mob.Name = name;
            return mob;
        }

        private static RateMob Pet(GameLiving owner)
        {
            RateMob pet = Mob();
            Field(typeof(GameNPC), pet, "m_ownBrain", new ControlledMobBrain(owner) { Body = pet });
            return pet;
        }

        private static Group GroupOf(params GameLiving[] members)
        {
            Group group = new(members[0]);
            var list = (List<GameLiving>)typeof(Group).GetField("_groupMembers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(group);
            foreach (GameLiving member in members)
            {
                list.Add(member);
                member.Group = group;
            }
            return group;
        }

        private static DbItemTemplate Item(string id) => new() { Id_nb = id, Name = id, Realm = 0 };

        private static LootList Table(int dropCount, params int[] chances)
        {
            var list = new LootList(dropCount);
            for (int i = 0; i < chances.Length; i++)
                list.AddRandom(chances[i], Item("item" + i));
            return list;
        }

        // ---- the setting ----------------------------------------------------------------------------------------------

        [TestCase(0.25, 0.25)] [TestCase(0.5, 0.5)] [TestCase(0.75, 0.75)] [TestCase(1.0, 1.0)] [TestCase(1.5, 1.5)]
        [TestCase(2.0, 2.0)] [TestCase(0.0, 0.25)] [TestCase(-3.0, 0.25)] [TestCase(5.0, 2.0)] [TestCase(0.6, 0.5)]
        [TestCase(1.3, 1.5)] [TestCase(double.NaN, 1.0)]
        public void TheSettingIsOneOfTheSteps(double value, double expected)
        {
            Assert.That(ItemDropRate.Normalize(value), Is.EqualTo(expected));
        }

        [Test]
        public void TheServerDefaultIsOne()
        {
            FieldInfo field = typeof(Properties).GetField(nameof(Properties.ITEM_DROP_RATE));
            ServerPropertyAttribute attribute = field.GetCustomAttribute<ServerPropertyAttribute>();
            Assert.That(attribute.Key, Is.EqualTo("item_drop_rate"));
            Assert.That(attribute.Category, Is.EqualTo("rates"));
            Assert.That(attribute.DefaultValue, Is.EqualTo(1.0));
        }

        [TestCase(40, 0.5, 20)] [TestCase(40, 1.0, 40)] [TestCase(40, 2.0, 80)] [TestCase(60, 2.0, 100)]
        [TestCase(1, 0.25, 0.25)] [TestCase(3, 0.5, 1.5)] [TestCase(100, 0.5, 100)] [TestCase(100, 2.0, 100)] [TestCase(0, 2.0, 0)]
        public void ARollsChanceIsScaledAndCapped(double chance, double rate, double expected)
        {
            Assert.That(ItemDropRate.Scale(chance, rate), Is.EqualTo(expected));
        }

        // ---- roll site 1: LootList.GetLoot ------------------------------------------------------------------------------

        /// <summary>The roll as it was before #1083, copied from main 94792d13e.</summary>
        private static string[] OldGetLoot(LootList list)
        {
            var randoms = (IList)typeof(LootList).GetField("m_randomItemDrops", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(list);
            Type entryType = randoms[0].GetType();
            var candidates = new List<(DbItemTemplate Item, int Count)>();
            foreach (object entry in randoms)
            {
                int chance = (int)entryType.GetField("Chance").GetValue(entry);
                if (chance >= Util.Random(1, 100))
                    candidates.Add(((DbItemTemplate)entryType.GetField("ItemTemplate").GetValue(entry), (int)entryType.GetField("Count").GetValue(entry)));
            }
            var loot = new List<string>();
            for (int i = 0; i < list.DropCount && candidates.Count != 0; i++)
            {
                int index = Util.Random(candidates.Count - 1);
                loot.Add(candidates[index].Item.Id_nb);
                var c = candidates[index];
                if (--c.Count <= 0)
                    candidates.SwapRemoveAt(index);
                else
                    candidates[index] = c;
            }
            return loot.ToArray();
        }

        [Test]
        public void AtOneTheDropsAreTheSameAsBefore()
        {
            for (int seed = 1; seed <= 300; seed++)
            {
                string[] before;
                using (Util.SeededScope(seed))
                    before = OldGetLoot(Table(3, 5, 12, 25, 33, 50, 67, 80, 99));
                string[] now;
                using (Util.SeededScope(seed))
                    now = Table(3, 5, 12, 25, 33, 50, 67, 80, 99).GetLoot(1.0).Select(t => t.Id_nb).ToArray();
                Assert.That(now, Is.EqualTo(before), $"seed {seed}");
            }
        }

        private static double DropShare(double rate, int chance, int trials = 20000)
        {
            int drops = 0;
            using (Util.SeededScope(1083))
            {
                for (int i = 0; i < trials; i++)
                    drops += Table(1, chance).GetLoot(rate).Length;
            }
            return drops / (double)trials;
        }

        [Test]
        public void AtHalfTheChancePerRollIsHalved()
        {
            double normal = DropShare(1.0, 40);
            double half = DropShare(0.5, 40);
            Assert.That(normal, Is.EqualTo(0.40).Within(0.015));
            Assert.That(half, Is.EqualTo(0.20).Within(0.015));
            Assert.That(DropShare(2.0, 30), Is.EqualTo(0.60).Within(0.015), "2 doubles the chance");
        }

        /// <summary>Review of #1085: an integer chance with a floor of 1 kept a 1-5% row at 1% at a quarter.</summary>
        [TestCase(1, 0.25)] [TestCase(1, 0.5)] [TestCase(3, 0.25)] [TestCase(3, 0.5)]
        public void LowChancesScaleExactly(int chance, double rate)
        {
            const int trials = 400_000;
            int drops = 0;
            using (Util.SeededScope(1083 + chance))
            {
                for (int i = 0; i < trials; i++)
                    if (ItemDropRate.RollRow(chance, rate))
                        drops++;
            }
            double expected = chance * rate / 100.0;
            double sigma = Math.Sqrt(expected * (1 - expected) / trials);
            Assert.That(drops / (double)trials, Is.EqualTo(expected).Within(5 * sigma), $"{chance}% at {rate}");
        }

        [Test]
        public void ALowRowThroughTheLootListIsScaled()
        {
            double quarter = DropShare(0.25, 3, 100_000);
            Assert.That(quarter, Is.EqualTo(0.0075).Within(0.0015), "a 3% row at a quarter");
            Assert.That(DropShare(1.0, 3, 100_000), Is.EqualTo(0.03).Within(0.003), "and at 1 as before");
        }

        [Test]
        public void FixedDropsAreUnchanged()
        {
            for (int seed = 1; seed <= 200; seed++)
            {
                using (Util.SeededScope(seed))
                {
                    var list = new LootList(2);
                    list.AddFixed(Item("fixed"), 1);
                    list.AddRandom(100, Item("sure"));
                    string[] loot = list.GetLoot(0.25).Select(t => t.Id_nb).ToArray();
                    Assert.That(loot, Is.EquivalentTo(new[] { "fixed", "sure" }), $"seed {seed}");
                }
            }
        }

        // ---- who it applies to (2B: the loot owner) and what is exempt (3A) ---------------------------------------------

        private static ItemOwnerTotalDamagePair[] Owners(params (IGameStaticItemOwner Owner, double Damage)[] owners) =>
            owners.OrderByDescending(o => o.Damage).Select(o => new ItemOwnerTotalDamagePair(o.Owner, o.Damage)).ToArray();

        [Test]
        public void ASoloGamebotsLootIsUnchanged()
        {
            RateBot bot = Bot();
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((bot, 100)), 0.5), Is.EqualTo(1.0));
            RateBot other = Bot();
            Group bots = GroupOf(bot, other);
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((bots, 100)), 0.5), Is.EqualTo(1.0), "a group of gamebots only");
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((bot, 100)), 0.5), Is.EqualTo(1.0), "a gamebot in a bots-only group");
            var expedition = new RealmRaidLootOwner([bot, other], new RealmRaidLootOwner.Ledger());
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((expedition, 100)), 0.5), Is.EqualTo(1.0), "a bot expedition");
            Assert.That(ItemDropRate.ForLoot(Mob(), null, 0.5), Is.EqualTo(1.0), "no owner");
            Assert.That(ItemDropRate.ForLoot(Mob(), [], 0.5), Is.EqualTo(1.0), "no owner");
        }

        [Test]
        public void APlayersLootAndThePlayersGroupsLootAreScaled()
        {
            RatePlayer player = Player();
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((player, 100)), 0.5), Is.EqualTo(0.5), "the player alone");
            RateBot gamebot = Bot();
            RateBot helper = Bot(helper: true);
            typeof(GameBot).GetProperty(nameof(GameBot.Owner)).SetValue(helper, player);
            Group group = GroupOf(player, gamebot, helper);
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((group, 100)), 0.5), Is.EqualTo(0.5), "the player's group");
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((gamebot, 100)), 0.5), Is.EqualTo(0.5), "a gamebot in the player's group");
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((helper, 100)), 2.0), Is.EqualTo(2.0), "the player's helper");
        }

        /// <summary>Review of #1085: the loot goes to the top damage dealer, so the rate follows it, not the killing blow.</summary>
        [Test]
        public void TheRateFollowsTheLootOwnerNotTheKillingBlow()
        {
            RatePlayer player = Player();
            RateBot bot = Bot();
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((bot, 900), (player, 100)), 0.5), Is.EqualTo(1.0),
                "the gamebot did most of the damage: its loot keeps the normal rate, whoever landed the last hit");
            Assert.That(ItemDropRate.ForLoot(Mob(), Owners((player, 900), (bot, 100)), 0.5), Is.EqualTo(0.5),
                "the player did most of the damage: the player's loot is scaled");
        }

        [Test]
        public void TheKillsLootHandsTheLootOwnersRateToEveryGenerator()
        {
            const string name = "drop rate probe";
            var probe = new ProbeGenerator { ExclusivePriority = 1000 };
            LootMgr.RegisterLootGenerator(probe, name, null, null, 0);
            try
            {
                RatePlayer player = Player();
                RateBot bot = Bot();
                RateMob mob = Mob(name);
                mob.GuildName = string.Empty;
                Properties.ITEM_DROP_RATE = 0.5;
                // the gamebot lands the killing blow, the player gets the loot
                AbstractServerRules.LootFor(mob, bot, Owners((player, 900), (bot, 100)));
                // the player lands the killing blow, the gamebot gets the loot
                AbstractServerRules.LootFor(mob, player, Owners((bot, 900), (player, 100)));
                Assert.That(probe.Rates, Is.EqualTo(new[] { 0.5, 1.0 }));
            }
            finally
            {
                LootMgr.UnRegisterLootGenerator(probe, name, null, null, 0);
            }
        }

        [Test]
        public void NamedEpicAndBossKillsAreUnchanged()
        {
            RatePlayer player = Player();
            Assert.That(ItemDropRate.ForLoot(Mob("Grimwold the Named"), Owners((player, 1)), 0.5), Is.EqualTo(1.0), "a named monster");
            RateEpic epic = Inert<RateEpic>();
            epic.Name = "an ancient epic";
            Assert.That(ItemDropRate.ForLoot(epic, Owners((player, 1)), 0.5), Is.EqualTo(1.0), "an epic NPC");
            Assert.That(ItemDropRate.ForLoot(null, Owners((player, 1)), 0.5), Is.EqualTo(1.0));
        }

        // ---- the generators' own rolls --------------------------------------------------------------------------------

        [Test]
        public void GeneratedItemRollsGetTheKillsRate()
        {
            RatePlayer player = Player();
            RateBot gamebot = Bot();
            GroupOf(player, gamebot);
            var normal = new RecordingRog();
            normal.GenerateLoot(Mob(), player);
            var half = new RecordingRog();
            half.GenerateLoot(Mob(), player, 0.5);
            Assert.That(normal.Rolls, Is.Not.Empty);
            Assert.That(normal.Rolls.Select(r => r.Rate), Is.All.EqualTo(1.0), "the two-argument call rolls as before");
            Assert.That(half.Rolls.Select(r => r.Chance), Is.EqualTo(normal.Rolls.Select(r => r.Chance)));
            Assert.That(half.Rolls.Select(r => r.Rate), Is.All.EqualTo(0.5));
        }

        [Test]
        public void TheRandomGeneratorsTenPercentIsScaled()
        {
            double Share(double rate)
            {
                var generator = (LootGeneratorRandom)RuntimeHelpers.GetUninitializedObject(typeof(LootGeneratorRandom));
                int hits = 0;
                const int trials = 40_000;
                using (Util.SeededScope(10))
                {
                    for (int i = 0; i < trials; i++)
                    {
                        try { if (generator.GenerateLoot(Mob(), Player(), rate).GetLoot().Length > 0) hits++; }
                        catch (NullReferenceException) { hits++; } // passed the roll; the test mob has no zone to pick a realm from
                    }
                }
                return hits / (double)trials;
            }
            Assert.That(Share(1.0), Is.EqualTo(0.10).Within(0.008));
            Assert.That(Share(0.25), Is.EqualTo(0.025).Within(0.004));
        }
    }
}
