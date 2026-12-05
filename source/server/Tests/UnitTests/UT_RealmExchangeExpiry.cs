using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.GS.Tests;

[TestFixture, NonParallelizable]
public sealed class UT_RealmExchangeExpiry
{
    private static readonly BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private GameServer _previousServer;
    private MarketSearchEngine _previousMarket;
    private IObjectDatabase _database;
    private DeleteDatabase _store;

    private sealed class InertServer : GameServer
    {
        public IObjectDatabase TestDatabase;
        protected override IServerRules ServerRulesImpl => new NormalServerRules();
        protected override IObjectDatabase DataBaseImpl => TestDatabase;
    }

    public class DeleteDatabase : DispatchProxy
    {
        public bool DeleteSucceeds = true;
        public readonly List<DbInventoryItem> Deleted = [];

        public DbServerProperty Clock;
        public readonly List<DataObject> Added = [];

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(IObjectDatabase.FindObjectByKey))
                return Clock != null && Equals(args[0], Clock.Key) && method.ReturnType.IsAssignableFrom(typeof(DbServerProperty)) ? Clock : null;
            if (method.Name == nameof(IObjectDatabase.AddObject) && args[0] is DataObject added)
            {
                Added.Add(added);
                if (added is DbServerProperty clock) Clock = clock;
                return true;
            }
            if (method.Name == nameof(IObjectDatabase.DeleteObject))
            {
                if (args[0] is DbInventoryItem item)
                    Deleted.Add(item);
                return DeleteSucceeds;
            }

            if (method.ReturnType == typeof(bool))
                return true;
            if (method.ReturnType == typeof(int))
                return 0;
            return null;
        }
    }

    [SetUp]
    public void SetUp()
    {
        _previousServer = GameServer.Instance;
        _database = DispatchProxy.Create<IObjectDatabase, DeleteDatabase>();
        _store = (DeleteDatabase)(object)_database;
        InertServer server = (InertServer)RuntimeHelpers.GetUninitializedObject(typeof(InertServer));
        server.TestDatabase = _database;
        GameServer.LoadTestDouble(server);

        _previousMarket = GetMarketEngine();
        SetMarketEngine(new MarketSearchEngine());
    }

    [TearDown]
    public void TearDown()
    {
        MarketSearchEngine testMarket = GetMarketEngine();
        testMarket.Dispose();
        SetMarketEngine(_previousMarket);
        GameServer.LoadTestDouble(_previousServer);
    }

    [Test]
    public void BotListing_ExpiresExactlyTwentyFourHoursAfterListing()
    {
        DateTime listedUtc = new(2026, 8, 30, 12, 0, 0, DateTimeKind.Utc);
        DbInventoryItem item = BotListing(listedUtc.ToString("O"));
        DateTime expiry = listedUtc.AddHours(24);

        Assert.That(RealmExchangeExpiry.ExpiresUtc(item), Is.EqualTo(expiry));
        Assert.That(RealmExchangeExpiry.IsExpired(item, expiry.AddTicks(-1)), Is.False);
        Assert.That(RealmExchangeExpiry.IsExpired(item, expiry), Is.True);
        Assert.That(RealmExchangeExpiry.Describe(item, listedUtc), Does.Contain("expires in 24h"));
    }

    [Test]
    public void HumanListing_NeverExpiresEvenWhenItsTimestampLooksLikeABotListing()
    {
        DbInventoryItem item = new()
        {
            OwnerLot = RealmExchangeBroker.HiberniaOwnerLot,
            OwnerID = "human-character-id",
            RealmExchangeListedUtc = DateTime.UtcNow.AddDays(-365).ToString("O"),
        };

        Assert.That(RealmExchangeExpiry.ExpiresUtc(item), Is.Null);
        Assert.That(RealmExchangeExpiry.IsExpired(item, DateTime.UtcNow), Is.False);
        Assert.That(RealmExchangeExpiry.Describe(item, DateTime.UtcNow), Is.EqualTo("Player listing: no expiration."));
    }

    [Test]
    public void BotListing_WithInvalidTimestampDoesNotExpire()
    {
        DbInventoryItem item = BotListing("not-a-date");

        Assert.That(RealmExchangeExpiry.ExpiresUtc(item), Is.Null);
        Assert.That(RealmExchangeExpiry.IsExpired(item, DateTime.UtcNow.AddYears(10)), Is.False);
        Assert.That(RealmExchangeExpiry.Describe(item, DateTime.UtcNow), Is.EqualTo("Player listing: no expiration."));
    }

    [Test]
    public void ExpireDue_DeletesOnlyDueBotsAndFreesTheirMarketIndexIdempotently()
    {
        DateTime now = new(2026, 8, 30, 12, 0, 0, DateTimeKind.Utc);
        DbInventoryItem dueBot = BotListing(now.AddHours(-24).ToString("O"));
        dueBot.OwnerID = AutonomousBotEconomy.GetOwnerId(101);
        DbInventoryItem youngerBot = BotListing(now.AddHours(-23).ToString("O"));
        youngerBot.OwnerID = AutonomousBotEconomy.GetOwnerId(102);
        DbInventoryItem human = new()
        {
            OwnerLot = RealmExchangeBroker.HiberniaOwnerLot,
            OwnerID = "human-owner",
            RealmExchangeListedUtc = now.AddDays(-30).ToString("O"),
        };
        Add(dueBot);
        Add(youngerBot);
        Add(human);

        Assert.That(RealmExchangeExpiry.ExpireDue(now), Is.EqualTo(1));
        Assert.That(_store.Deleted, Is.EqualTo(new[] { dueBot }));
        Assert.That(MarketCache.SearchItems(new ItemQuery { Owner = dueBot.OwnerID }), Is.Empty);
        Assert.That(MarketCache.SearchItems(new ItemQuery { Owner = youngerBot.OwnerID }), Does.Contain(youngerBot));
        Assert.That(MarketCache.SearchItems(new ItemQuery { Owner = human.OwnerID }), Does.Contain(human));
        Assert.That(RealmExchangeExpiry.ExpireDue(now), Is.Zero);
        Assert.That(_store.Deleted, Has.Count.EqualTo(1));
    }

    [Test]
    public void ExpireDue_WhenDatabaseDeleteFails_PreservesTheDueListingInCache()
    {
        DateTime now = new(2026, 8, 30, 12, 0, 0, DateTimeKind.Utc);
        DbInventoryItem dueBot = BotListing(now.AddHours(-24).ToString("O"));
        _store.DeleteSucceeds = false;
        Add(dueBot);

        Assert.That(RealmExchangeExpiry.ExpireDue(now), Is.Zero);
        Assert.That(_store.Deleted, Is.EqualTo(new[] { dueBot }));
        Assert.That(MarketCache.SearchItems(new ItemQuery { Owner = dueBot.OwnerID }), Does.Contain(dueBot));
    }

    /// <summary>#1118: a world stopped for a day held thousands of expired listings and the minute sweep removed 200 at a
    /// time. The first sweep after start removes all of them; the minute sweeps after it stay bounded.</summary>
    [Test]
    public void FirstSweepAfterStartRemovesEveryExpiredListingAndLaterSweepsStayBounded()
    {
        DateTime now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < RealmExchangeExpiry.MinuteSweepLimit + 150; i++)
        {
            DbInventoryItem expired = BotListing(now.AddHours(-30).ToString("O"));
            expired.OwnerID = AutonomousBotEconomy.GetOwnerId(1000 + i);
            Add(expired);
        }
        RealmExchangeExpiry.ResetFirstSweepForTests();
        try
        {
            Assert.That(RealmExchangeExpiry.NextSweepLimit(), Is.EqualTo(int.MaxValue), "the first sweep has no limit");
            Assert.That(RealmExchangeExpiry.SweepOnce(now), Is.EqualTo(RealmExchangeExpiry.MinuteSweepLimit + 150));
            Assert.That(RealmExchangeExpiry.NextSweepLimit(), Is.EqualTo(RealmExchangeExpiry.MinuteSweepLimit));

            for (int i = 0; i < RealmExchangeExpiry.MinuteSweepLimit + 50; i++)
            {
                DbInventoryItem later = BotListing(now.AddHours(-25).ToString("O"));
                later.OwnerID = AutonomousBotEconomy.GetOwnerId(5000 + i);
                Add(later);
            }
            Assert.That(RealmExchangeExpiry.SweepOnce(now), Is.EqualTo(RealmExchangeExpiry.MinuteSweepLimit), "a minute sweep stays bounded");
            Assert.That(RealmExchangeExpiry.SweepOnce(now), Is.EqualTo(50));
        }
        finally { RealmExchangeExpiry.ResetFirstSweepForTests(); }
    }

    /// <summary>#1118 (owner decision 1A, 2026-12-04): a listing's 24 h counts only while the server runs. A listing with
    /// 4 h left when the world stopped still has 4 h left after a two-day stop; one that had expired before the stop still
    /// goes.</summary>
    [Test]
    public void AStopLongerThanADayPausesARunningListingAndAnExpiredOneStillGoes()
    {
        DateTime stopped = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        DateTime now = stopped.AddHours(48);
        _store.Clock = new DbServerProperty { Category = "system", Key = RealmExchangeExpiry.ClockKey, Value = stopped.ToString("O"), Description = "", DefaultValue = "" };
        DbInventoryItem running = BotListing(stopped.AddHours(-20).ToString("O"));
        running.OwnerID = AutonomousBotEconomy.GetOwnerId(201);
        DbInventoryItem expired = BotListing(stopped.AddHours(-30).ToString("O"));
        expired.OwnerID = AutonomousBotEconomy.GetOwnerId(202);
        DbInventoryItem human = new()
        {
            OwnerLot = RealmExchangeBroker.HiberniaOwnerLot, OwnerID = "human-owner", RealmExchangeListedUtc = stopped.AddHours(-20).ToString("O"),
        };
        Add(running);
        Add(expired);
        Add(human);

        Assert.That(RealmExchangeExpiry.PauseForDowntime(now), Is.EqualTo(1), "only the listing running at the stop moves");
        Assert.That(RealmExchangeExpiry.ExpiresUtc(running), Is.EqualTo(now.AddHours(4)), "it keeps the 4 h it had left");
        Assert.That(RealmExchangeExpiry.IsExpired(running, now), Is.False);
        Assert.That(human.RealmExchangeListedUtc, Is.EqualTo(stopped.AddHours(-20).ToString("O")), "player listings never expire and are not moved");
        Assert.That(RealmExchangeExpiry.ReadClock(), Is.EqualTo(now), "the clock is set to the start");

        Assert.That(RealmExchangeExpiry.ExpireDue(now), Is.EqualTo(1), "the listing that expired before the stop still goes");
        Assert.That(_store.Deleted, Is.EqualTo(new[] { expired }));
        Assert.That(RealmExchangeExpiry.ExpireDue(now.AddHours(4)), Is.EqualTo(1), "the paused listing goes when its own time is up");
    }

    /// <summary>Review of #1120: a listing posted after the clock's last write (in the minute before an unclean stop) is
    /// paused too, never past the start, and is not removed at start.</summary>
    [Test]
    public void AListingPostedAfterTheLastClockWriteIsPausedToo()
    {
        DateTime lastWrite = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        DateTime now = lastWrite.AddHours(30);
        _store.Clock = new DbServerProperty { Category = "system", Key = RealmExchangeExpiry.ClockKey, Value = lastWrite.ToString("O"), Description = "", DefaultValue = "" };
        DbInventoryItem late = BotListing(lastWrite.AddSeconds(40).ToString("O"));
        late.OwnerID = AutonomousBotEconomy.GetOwnerId(301);
        Add(late);

        Assert.That(RealmExchangeExpiry.PauseForDowntime(now), Is.EqualTo(1), "the late listing is paused");
        Assert.That(RealmExchangeExpiry.ExpiresUtc(late), Is.EqualTo(now.AddHours(24)), "it has its full time from the start, never more");
        Assert.That(RealmExchangeExpiry.IsExpired(late, now), Is.False);
        Assert.That(RealmExchangeExpiry.ExpireDue(now), Is.Zero, "nothing is removed at start");
        Assert.That(_store.Deleted, Is.Empty);
    }

    [Test]
    public void AWorldWithoutAClockMovesNothingAndGetsOne()
    {
        DateTime now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        DbInventoryItem listing = BotListing(now.AddHours(-30).ToString("O"));
        Add(listing);
        Assert.That(RealmExchangeExpiry.PauseForDowntime(now), Is.Zero);
        Assert.That(listing.RealmExchangeListedUtc, Is.EqualTo(now.AddHours(-30).ToString("O")));
        Assert.That(_store.Added.OfType<DbServerProperty>().Single().Key, Is.EqualTo(RealmExchangeExpiry.ClockKey));
        Assert.That(RealmExchangeExpiry.ReadClock(), Is.EqualTo(now));
    }

    [TestCase(-1, 0)]
    [TestCase(0, 0)]
    [TestCase(90, 90)]
    public void DowntimeIsNeverNegative(int minutes, int expected)
    {
        DateTime last = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(RealmExchangeExpiry.Downtime(last, last.AddMinutes(minutes)), Is.EqualTo(TimeSpan.FromMinutes(expected)));
        Assert.That(RealmExchangeExpiry.Downtime(null, last), Is.EqualTo(TimeSpan.Zero));
    }

    private static DbInventoryItem BotListing(string listedUtc) => new()
    {
        OwnerLot = RealmExchangeBroker.HiberniaOwnerLot,
        OwnerID = AutonomousBotEconomy.GetOwnerId(42),
        RealmExchangeListedUtc = listedUtc,
    };

    private static void Add(DbInventoryItem item)
    {
        item.Template = new DbItemTemplate { Id_nb = Guid.NewGuid().ToString(), Name = "exchange expiry test", Item_Type = 25, Object_Type = (int)eObjectType.Cloth };
        Assert.That(MarketCache.AddItem(item), Is.True);
    }

    private static MarketSearchEngine GetMarketEngine() => (MarketSearchEngine)typeof(MarketCache)
        .GetField("_searchEngine", PrivateStatic)!
        .GetValue(null)!;

    private static void SetMarketEngine(MarketSearchEngine engine) => typeof(MarketCache)
        .GetField("_searchEngine", PrivateStatic)!
        .SetValue(null, engine);
}
