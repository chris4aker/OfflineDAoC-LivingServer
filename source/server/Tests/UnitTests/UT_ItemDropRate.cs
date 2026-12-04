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

namespace DOL.UnitTests
{
    /// <summary>
    /// #1083 (owner decisions 1A, 2B, 3A): item_drop_rate scales every random item roll, capped at 100, at both roll sites
    /// (LootList.GetLoot and ROGMobGenerator's RollDropChance), only for kills whose loot goes to a player or the player's
    /// group. Fixed drops, named and boss monsters and a gamebot's own kill are unchanged.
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

        /// <summary>Records the chance each generated-item roll is made at, and always fails the roll.</summary>
        private sealed class RecordingRog : ROGMobGenerator
        {
            public readonly List<int> Chances = new();
            protected override bool RollDropChance(int chance) { Chances.Add(chance); return false; }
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
        [TestCase(1, 0.25, 1)] [TestCase(100, 0.5, 100)] [TestCase(100, 2.0, 100)] [TestCase(0, 2.0, 0)]
        public void ARollsChanceIsScaledAndCapped(int chance, double rate, int expected)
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

        // ---- who it applies to (2B) and what is exempt (3A) -------------------------------------------------------------

        [Test]
        public void ASoloGamebotsKillIsUnchanged()
        {
            RateBot bot = Bot();
            Assert.That(ItemDropRate.ForKill(Mob(), bot, 0.5), Is.EqualTo(1.0));
            Assert.That(ItemDropRate.ForKill(Mob(), Pet(bot), 0.5), Is.EqualTo(1.0), "the bot's pet's kill");
            RateBot other = Bot();
            GroupOf(bot, other);
            Assert.That(ItemDropRate.ForKill(Mob(), bot, 0.5), Is.EqualTo(1.0), "a group of gamebots only");
        }

        [Test]
        public void APlayersKillAndThePlayersGroupsKillAreScaled()
        {
            RatePlayer player = Player();
            Assert.That(ItemDropRate.ForKill(Mob(), player, 0.5), Is.EqualTo(0.5), "the player alone");
            Assert.That(ItemDropRate.ForKill(Mob(), Pet(player), 0.5), Is.EqualTo(0.5), "the player's pet");
            RateBot gamebot = Bot();
            RateBot helper = Bot(helper: true);
            typeof(GameBot).GetProperty(nameof(GameBot.Owner)).SetValue(helper, player);
            GroupOf(player, gamebot, helper);
            Assert.That(ItemDropRate.ForKill(Mob(), gamebot, 0.5), Is.EqualTo(0.5), "a gamebot in the player's group");
            Assert.That(ItemDropRate.ForKill(Mob(), Pet(helper), 0.5), Is.EqualTo(0.5), "the player's helper's pet");
            Assert.That(ItemDropRate.ForKill(Mob(), gamebot, 2.0), Is.EqualTo(2.0));
        }

        [Test]
        public void NamedEpicAndBossKillsAreUnchanged()
        {
            RatePlayer player = Player();
            Assert.That(ItemDropRate.ForKill(Mob("Grimwold the Named"), player, 0.5), Is.EqualTo(1.0), "a named monster");
            RateEpic epic = Inert<RateEpic>();
            epic.Name = "an ancient epic";
            Assert.That(ItemDropRate.ForKill(epic, player, 0.5), Is.EqualTo(1.0), "an epic NPC");
            Assert.That(ItemDropRate.ForKill(null, player, 0.5), Is.EqualTo(1.0));
            Assert.That(ItemDropRate.ForKill(Mob(), null, 0.5), Is.EqualTo(1.0), "no killer");
        }

        // ---- roll site 2: ROGMobGenerator ------------------------------------------------------------------------------

        [Test]
        public void GeneratedItemRollsAreScaledForThePlayersGroupOnly()
        {
            RatePlayer player = Player();
            RateBot gamebot = Bot();
            GroupOf(player, gamebot);

            Properties.ITEM_DROP_RATE = 1.0;
            var normal = new RecordingRog();
            normal.GenerateLoot(Mob(), player);
            Properties.ITEM_DROP_RATE = 0.5;
            var half = new RecordingRog();
            half.GenerateLoot(Mob(), player);

            Assert.That(normal.Chances, Is.Not.Empty);
            Assert.That(half.Chances, Is.EqualTo(normal.Chances.Select(c => ItemDropRate.Scale(c, 0.5)).ToList()));
            Assert.That(half.Chances[0], Is.LessThan(normal.Chances[0]));
        }

        [Test]
        public void ASoloGamebotsGeneratedItemRollIsUnchanged()
        {
            RateBot bot = Bot();
            Properties.ITEM_DROP_RATE = 1.0;
            var normal = new RecordingRog();
            normal.GenerateLoot(Mob(), bot);
            Properties.ITEM_DROP_RATE = 0.5;
            var half = new RecordingRog();
            half.GenerateLoot(Mob(), bot);
            Assert.That(normal.Chances, Has.Count.EqualTo(1));
            Assert.That(half.Chances, Is.EqualTo(normal.Chances));
        }
    }
}
