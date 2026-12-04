using System;
using System.Collections;
using System.Data.SQLite;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.Database;
using DOL.Database.Handlers;
using DOL.GS;
using DOL.GS.ServerProperties;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1084: each gamebot's personality type, traits and skill tier are written into its offline_world_bots row on every
    /// status save (BotRosterProfile), for the launcher's roster. Companions get NULL; an old world's rows load with NULL.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_BotRosterProfile
    {
        private sealed class RosterBot : GameBot
        {
            private RosterBot() : base((OfflineWorldBotRecord)null) { }
            public override eRealm Realm { get; set; }
        }

        private sealed class RosterServer : GameServer
        {
            protected override IServerRules ServerRulesImpl => new NormalServerRules();
            protected override IObjectDatabase DataBaseImpl => Empty;
        }

        /// <summary>Reads only: GameObject's static set-up reads the quest cache; nothing here writes.</summary>
        public class EmptyRead : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (!method.Name.StartsWith("Select") && !method.Name.StartsWith("Find"))
                    throw new InvalidOperationException("roster profile test attempted a database write: " + method.Name);
                Type result = method.ReturnType;
                if (result.IsGenericType && typeof(IEnumerable).IsAssignableFrom(result))
                    return Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(result.GetGenericArguments()[0]));
                return null;
            }
        }

        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, EmptyRead>();

        private bool _profiles;
        private GameServer _previousServer;

        [SetUp]
        public void SetUp()
        {
            _profiles = Properties.BOT_SKILL_PROFILES;
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((RosterServer)RuntimeHelpers.GetUninitializedObject(typeof(RosterServer)));
        }

        [TearDown]
        public void TearDown()
        {
            Properties.BOT_SKILL_PROFILES = _profiles;
            GameServer.LoadTestDouble(_previousServer);
        }

        private static RosterBot Bot(long id, bool helper = false)
        {
            RosterBot bot = (RosterBot)RuntimeHelpers.GetUninitializedObject(typeof(RosterBot));
            typeof(GameLiving).GetField("<TempProperties>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(bot, new PropertyCollection());
            typeof(GameNPC).GetField("m_brains", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bot, new ArrayList());
            bot.DatabaseID = id;
            bot.Realm = eRealm.Midgard;
            typeof(GameBot).GetProperty(nameof(GameBot.IsAutonomousWorldBot)).SetValue(bot, !helper);
            typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper)).SetValue(bot, helper);
            return bot;
        }

        [Test]
        public void TraitsAreFiveDigitsInOrder()
        {
            Assert.That(BotRosterProfile.TraitsText(new BotPersonalityTraits(2, 5, 4, 8, 3)), Is.EqualTo("2,5,4,8,3"));
        }

        [TestCase(1L, true)] [TestCase(7L, true)] [TestCase(42L, false)] [TestCase(1234L, true)] [TestCase(98765L, false)]
        [TestCase(5555L, true)]
        public void TheValuesMatchTheBotsPersonalityAndTier(long id, bool profiles)
        {
            Properties.BOT_SKILL_PROFILES = profiles;
            RosterBot bot = Bot(id);
            var record = new OfflineWorldBotRecord();
            BotRosterProfile.Write(record, bot);

            BotPersonality expected = AutonomousBotPersonality.For(id);
            BotPersonalityTraits t = expected.Traits;
            Assert.That(record.PersonalityType, Is.EqualTo(AutonomousBotPersonality.DisplayName(AutonomousBotPersonality.TypeFor(id))));
            Assert.That(record.PersonalityType, Is.AnyOf("Leveler", "Socialite", "Daredevil", "Explorer", "Crafter", "No Lifer"));
            Assert.That(record.PersonalityTraits, Is.EqualTo($"{t.Curiosity},{t.Risk},{t.Sociability},{t.Patience},{t.Chattiness}"));
            Assert.That(record.PersonalityTraits, Does.Match(@"^[0-9],[0-9],[0-9],[0-9],[0-9]$"));
            Assert.That(record.SkillTier, Is.EqualTo(BotSkill.TierOf(bot).ToString()));
            Assert.That(record.SkillTier, Is.AnyOf("Casual", "Average", "Veteran"));
        }

        [Test]
        public void ACompanionsRowHoldsNull()
        {
            RosterBot helper = Bot(77, helper: true);
            var record = new OfflineWorldBotRecord { PersonalityType = "Leveler", PersonalityTraits = "1,2,3,4,5", SkillTier = "Casual" };
            BotRosterProfile.Write(record, helper);
            Assert.That(record.PersonalityType, Is.Null);
            Assert.That(record.PersonalityTraits, Is.Null);
            Assert.That(record.SkillTier, Is.Null);
        }

        [Test]
        public void TheColumnsRoundTripAndAnOldRowLoads()
        {
            string path = TemporarySqlite.NewDatabasePath("daoc-roster-profile-test");
            string connection = $"Data Source={path};Version=3;Pooling=False;";
            try
            {
                // A world from before #1084: the table as today, without the three columns, holding one bot.
                var first = new SqliteObjectDatabase(connection);
                first.RegisterDataObject(typeof(OfflineWorldBotRecord));
                Assert.That(first.AddObject(new OfflineWorldBotRecord { Name = "Oldbot", Realm = 2, Level = 20 }), Is.True);
                using (var raw = new SQLiteConnection(connection))
                {
                    raw.Open();
                    string create;
                    using (var cmd = new SQLiteCommand("SELECT sql FROM sqlite_master WHERE type='table' AND name='offline_world_bots'", raw))
                        create = (string)cmd.ExecuteScalar();
                    string old = Regex.Replace(create, @",\s*`?(PersonalityType|PersonalityTraits|SkillTier)`?[^,)]*", "");
                    Assert.That(old, Does.Not.Contain("PersonalityType").And.Not.Contain("SkillTier"));
                    old = old.Replace("`offline_world_bots`", "`old_bots`").Replace("offline_world_bots", "old_bots");
                    string columns;
                    using (var cmd = new SQLiteCommand("SELECT group_concat('`' || name || '`') FROM pragma_table_info('offline_world_bots') " +
                                                       "WHERE name NOT IN ('PersonalityType','PersonalityTraits','SkillTier')", raw))
                        columns = (string)cmd.ExecuteScalar();
                    foreach (string sql in new[]
                             {
                                 old, $"INSERT INTO old_bots ({columns}) SELECT {columns} FROM offline_world_bots",
                                 "DROP TABLE offline_world_bots", "ALTER TABLE old_bots RENAME TO offline_world_bots",
                             })
                        using (var cmd = new SQLiteCommand(sql, raw))
                            cmd.ExecuteNonQuery();
                    using (var cmd = new SQLiteCommand("SELECT count(*) FROM pragma_table_info('offline_world_bots') WHERE name='SkillTier'", raw))
                        Assert.That(Convert.ToInt32(cmd.ExecuteScalar()), Is.Zero, "the old table has no SkillTier");
                }

                // This build starts on it: the reconciler adds the columns, and the old row loads with them empty.
                var second = new SqliteObjectDatabase(connection);
                second.RegisterDataObject(typeof(OfflineWorldBotRecord));
                OfflineWorldBotRecord loaded = second.SelectAllObjects<OfflineWorldBotRecord>().Single();
                Assert.That(loaded.Name, Is.EqualTo("Oldbot"));
                Assert.That(loaded.Level, Is.EqualTo(20));
                Assert.That(loaded.PersonalityType, Is.Null);
                Assert.That(loaded.PersonalityTraits, Is.Null);
                Assert.That(loaded.SkillTier, Is.Null);

                // Saved with values, read back by a fresh database object.
                BotRosterProfile.Write(loaded, AutonomousBotPersonality.For(loaded.BotId), RvrSkillTier.Veteran);
                loaded.Dirty = true;
                Assert.That(second.SaveObject(loaded), Is.True);
                var third = new SqliteObjectDatabase(connection);
                third.RegisterDataObject(typeof(OfflineWorldBotRecord));
                OfflineWorldBotRecord again = third.SelectAllObjects<OfflineWorldBotRecord>().Single();
                BotPersonality p = AutonomousBotPersonality.For(loaded.BotId);
                Assert.That(again.PersonalityType, Is.EqualTo(AutonomousBotPersonality.DisplayName(p.Type)));
                Assert.That(again.PersonalityTraits, Is.EqualTo(BotRosterProfile.TraitsText(p.Traits)));
                Assert.That(again.SkillTier, Is.EqualTo("Veteran"));
            }
            finally
            {
                TemporarySqlite.DeleteDatabase(path);
            }
        }
    }
}
