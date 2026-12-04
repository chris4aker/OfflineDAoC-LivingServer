using System;
using System.Collections;
using System.Data.SQLite;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.Database;
using DOL.Database.Attributes;
using DOL.Database.Handlers;
using DOL.GS;
using DOL.GS.ServerProperties;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1084: each gamebot's personality type, traits and skill tier are kept in offline_bot_roster_profile (BotRosterProfile),
    /// written from its status save, for the launcher's roster. Companions have no row; offline_world_bots is unchanged.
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
            BotRosterProfile.ResetForTests();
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

        [Test]
        public void ItIsItsOwnTableNotColumnsOnOfflineWorldBots()
        {
            Assert.That(typeof(OfflineBotRosterProfileRecord).GetCustomAttribute<DataTable>()?.TableName, Is.EqualTo("offline_bot_roster_profile"));
            Assert.That(typeof(OfflineBotRosterProfileRecord).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(p => p.GetCustomAttribute<DataElement>() != null)
                .Select(p => p.Name), Is.EqualTo(new[] { "BotId", "PersonalityType", "PersonalityTraits", "SkillTier", "UpdatedUtc" }));
            Assert.That(typeof(OfflineWorldBotRecord).GetProperty("PersonalityType"), Is.Null, "the launcher's INSERT into offline_world_bots is unchanged");
            Assert.That(typeof(OfflineWorldBotRecord).GetProperty("SkillTier"), Is.Null);
        }

        [TestCase(1L, true)] [TestCase(7L, true)] [TestCase(42L, false)] [TestCase(1234L, true)] [TestCase(98765L, false)]
        [TestCase(5555L, true)]
        public void TheValuesMatchTheBotsPersonalityAndTier(long id, bool profiles)
        {
            Properties.BOT_SKILL_PROFILES = profiles;
            BotRosterProfile.ResetForTests();
            RosterBot bot = Bot(id);
            BotRosterProfile.Write(bot);
            Assert.That(BotRosterProfile.TryGet(id, out OfflineBotRosterProfileRecord record), Is.True);

            BotPersonality expected = AutonomousBotPersonality.For(id);
            BotPersonalityTraits t = expected.Traits;
            Assert.That(record.BotId, Is.EqualTo(id));
            Assert.That(record.PersonalityType, Is.EqualTo(AutonomousBotPersonality.DisplayName(AutonomousBotPersonality.TypeFor(id))));
            Assert.That(record.PersonalityType, Is.AnyOf("Leveler", "Socialite", "Daredevil", "Explorer", "Crafter", "No Lifer"));
            Assert.That(record.PersonalityTraits, Is.EqualTo($"{t.Curiosity},{t.Risk},{t.Sociability},{t.Patience},{t.Chattiness}"));
            Assert.That(record.PersonalityTraits, Does.Match(@"^[0-9],[0-9],[0-9],[0-9],[0-9]$"));
            Assert.That(record.SkillTier, Is.EqualTo(BotSkill.TierOf(bot).ToString()));
            Assert.That(record.SkillTier, Is.AnyOf("Casual", "Average", "Veteran"));
            Assert.That(DateTime.TryParse(record.UpdatedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out _), Is.True);
        }

        [Test]
        public void ACompanionHasNoRowAndLosesOneItHad()
        {
            BotRosterProfile.ResetForTests();
            BotRosterProfile.Write(77, AutonomousBotPersonality.For(77), RvrSkillTier.Casual);
            Assert.That(BotRosterProfile.TryGet(77, out _), Is.True, "a row from when it was a gamebot");
            BotRosterProfile.Write(Bot(77, helper: true));
            Assert.That(BotRosterProfile.TryGet(77, out _), Is.False, "a companion: no row");
            BotRosterProfile.Write(Bot(78, helper: true));
            Assert.That(BotRosterProfile.TryGet(78, out _), Is.False);
        }

        [Test]
        public void ARowChangesOnlyWhenAValueDoes()
        {
            var row = new OfflineBotRosterProfileRecord { BotId = 5 };
            BotPersonality p = AutonomousBotPersonality.For(5);
            Assert.That(BotRosterProfile.Fill(row, p, RvrSkillTier.Average, "t1"), Is.True);
            Assert.That(row.UpdatedUtc, Is.EqualTo("t1"));
            Assert.That(BotRosterProfile.Fill(row, p, RvrSkillTier.Average, "t2"), Is.False, "same values: no write");
            Assert.That(row.UpdatedUtc, Is.EqualTo("t1"));
            Assert.That(BotRosterProfile.Fill(row, p, RvrSkillTier.Veteran, "t3"), Is.True, "the tier grew");
            Assert.That((row.SkillTier, row.UpdatedUtc), Is.EqualTo(("Veteran", "t3")));
        }

        [Test]
        public void RowsAreSavedUpdatedAndLoadedBack()
        {
            string path = TemporarySqlite.NewDatabasePath("daoc-roster-profile-test");
            string connection = $"Data Source={path};Version=3;Pooling=False;";
            try
            {
                var first = new SqliteObjectDatabase(connection);
                first.RegisterDataObject(typeof(OfflineBotRosterProfileRecord));
                BotRosterProfile.ResetForTests(first);
                BotRosterProfile.Write(11, AutonomousBotPersonality.For(11), RvrSkillTier.Casual);
                BotRosterProfile.Write(12, AutonomousBotPersonality.For(12), RvrSkillTier.Average);
                BotRosterProfile.Flush(wait: true);

                // A restart: the rows load, a grown tier updates its row in place (no second row for the bot).
                var second = new SqliteObjectDatabase(connection);
                second.RegisterDataObject(typeof(OfflineBotRosterProfileRecord));
                BotRosterProfile.ResetForTests(second);
                BotRosterProfile.Load(second.SelectAllObjects<OfflineBotRosterProfileRecord>());
                BotRosterProfile.Write(11, AutonomousBotPersonality.For(11), RvrSkillTier.Veteran);
                BotRosterProfile.Flush(wait: true);

                var third = new SqliteObjectDatabase(connection);
                third.RegisterDataObject(typeof(OfflineBotRosterProfileRecord));
                OfflineBotRosterProfileRecord[] rows = third.SelectAllObjects<OfflineBotRosterProfileRecord>().OrderBy(r => r.BotId).ToArray();
                Assert.That(rows.Select(r => r.BotId), Is.EqualTo(new[] { 11L, 12L }));
                BotPersonality p = AutonomousBotPersonality.For(11);
                Assert.That(rows[0].PersonalityType, Is.EqualTo(AutonomousBotPersonality.DisplayName(p.Type)));
                Assert.That(rows[0].PersonalityTraits, Is.EqualTo(BotRosterProfile.TraitsText(p.Traits)));
                Assert.That(rows[0].SkillTier, Is.EqualTo("Veteran"));
                Assert.That(rows[1].SkillTier, Is.EqualTo("Average"));
            }
            finally
            {
                BotRosterProfile.ResetForTests();
                TemporarySqlite.DeleteDatabase(path);
            }
        }
    }
}
