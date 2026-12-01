using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.GS.ServerProperties;
using DOL.Logging;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #848 (owner decision 2A): a world without the classes / enable_sluaghbinder row logs one WRN row at start,
    /// EDITION_SWITCH_DEFAULTED value=True, and the server behaves as before (the built-in default True is used and the row
    /// is saved). A world with the row, either value, logs nothing.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_EditionSwitchDefaulted848
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static IObjectDatabase _database;

        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => _database;
        }

        private string _folder;
        private GameServer _previous;
        private bool _switch;
        private Logger _logger;
        private object _previousQueue;
        private BlockingCollection<LogEntry> _entries;
        private FieldInfo _field;
        private ServerPropertyAttribute _attribute;

        [OneTimeSetUp]
        public void InitializeLogging() => LoggerManager.InitializeWithExplicitLibrary(null, LogLibrary.None);

        [SetUp]
        public void Open()
        {
            _folder = TemporarySqlite.NewFolder("edition848");
            _database = ObjectDatabase.GetObjectDatabase(DOL.Database.Connection.EConnectionType.DATABASE_SQLITE,
                $"Data Source={Path.Combine(_folder, "world.db")};Pooling=False");
            _database.RegisterDataObject(typeof(DbServerProperty));
            _previous = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
            _switch = Properties.ENABLE_SLUAGHBINDER;
            _field = typeof(Properties).GetField(nameof(Properties.ENABLE_SLUAGHBINDER), BindingFlags.Public | BindingFlags.Static)!;
            _attribute = (ServerPropertyAttribute)_field.GetCustomAttribute(typeof(ServerPropertyAttribute))!;

            // Capture the Properties logger (the pattern of TestLogCapture, for a type it can't find by name).
            _logger = (Logger)typeof(Properties).GetField("log", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
            FieldInfo queueField = typeof(Logger).GetField("_queueProcessor", Hidden)!;
            _previousQueue = queueField.GetValue(_logger);
            var queue = new LogEntryQueueProcessor();
            _entries = new BlockingCollection<LogEntry>();
            typeof(LogEntryQueueProcessor).GetField("_loggingQueue", Hidden)!.SetValue(queue, _entries);
            queueField.SetValue(_logger, queue);
        }

        [TearDown]
        public void Close()
        {
            typeof(Logger).GetField("_queueProcessor", Hidden)!.SetValue(_logger, _previousQueue);
            Properties.ENABLE_SLUAGHBINDER = _switch;
            GameServer.LoadTestDouble(_previous);
            _database = null;
            TemporarySqlite.DeleteFolder(_folder);
        }

        private IReadOnlyList<string> Lines => _entries.Select(e => e.Message ?? string.Empty).ToArray();

        private IList<DbServerProperty> Rows() =>
            _database.SelectAllObjects<DbServerProperty>().Where(p => p.Key.Equals(Properties.EditionSwitchKey, StringComparison.OrdinalIgnoreCase)).ToList();

        /// <summary>What InitProperties does for this one property: the world's row, or a new default row when it has none.</summary>
        private void LoadTheSwitch()
        {
            DbServerProperty row = Rows().FirstOrDefault() ?? Properties.NewDefaultRow(_attribute);
            Properties.Load(_attribute, _field, row);
        }

        private void SaveRow(string value)
        {
            DbServerProperty row = Properties.NewDefaultRow(_attribute);
            row.Value = value;
            Assert.That(_database.AddObject(row), Is.True);
        }

        [Test]
        public void TheBuiltInDefaultStaysTrue() =>
            Assert.That(_attribute.DefaultValue, Is.EqualTo(true), "owner decision 2A keeps ENABLE_SLUAGHBINDER's default");

        [Test]
        public void AWorldWithTheRowDeletedLogsOneWarningAndBehavesAsBefore()
        {
            SaveRow("False");
            _database.DeleteObject(Rows());
            Assert.That(Rows(), Is.Empty, "the test world's row is deleted");
            Properties.ENABLE_SLUAGHBINDER = false;

            LoadTheSwitch();

            Assert.Multiple(() =>
            {
                Assert.That(Lines.Count(l => l.StartsWith("EDITION_SWITCH_DEFAULTED ")), Is.EqualTo(1), string.Join("\n", Lines));
                Assert.That(Lines.Single(l => l.StartsWith("EDITION_SWITCH_DEFAULTED ")),
                    Does.StartWith("EDITION_SWITCH_DEFAULTED value=True key=enable_sluaghbinder "));
                Assert.That(Properties.ENABLE_SLUAGHBINDER, Is.True, "unchanged behaviour: the built-in default is used");
                Assert.That(Rows().Select(r => r.Value), Is.EqualTo(new[] { "True" }), "unchanged behaviour: the default row is saved");
            });

            // The next start finds the saved row: no second warning.
            LoadTheSwitch();
            Assert.That(Lines.Count(l => l.StartsWith("EDITION_SWITCH_DEFAULTED")), Is.EqualTo(1));
        }

        [TestCase("False", false)]
        [TestCase("True", true)]
        public void AWorldWithTheRowLogsNothing(string value, bool expected)
        {
            SaveRow(value);
            LoadTheSwitch();
            Assert.That(Lines.Where(l => l.StartsWith("EDITION_SWITCH_DEFAULTED")), Is.Empty);
            Assert.That(Properties.ENABLE_SLUAGHBINDER, Is.EqualTo(expected));
        }

        [Test]
        public void OnlyTheEditionSwitchWarns()
        {
            var other = new DbServerProperty { Key = "xp_rate", Value = "1" };
            Assert.That(Properties.EditionSwitchDefaultedRow("xp_rate", other), Is.Null);
            Assert.That(Properties.EditionSwitchDefaultedRow("ENABLE_SLUAGHBINDER", Properties.NewDefaultRow(_attribute)),
                Does.StartWith("EDITION_SWITCH_DEFAULTED value=True"));
            Assert.That(Properties.EditionSwitchDefaultedRow(Properties.EditionSwitchKey, null), Is.Null);
        }
    }
}
