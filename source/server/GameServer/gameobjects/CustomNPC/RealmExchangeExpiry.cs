using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using DOL.Database;

namespace DOL.GS;

public static class RealmExchangeExpiry
{
    public static readonly TimeSpan BotListingLifetime = TimeSpan.FromHours(24);
    /// <summary>The most listings one minute's sweep removes, after the first sweep.</summary>
    public const int MinuteSweepLimit = 200;
    /// <summary>How long after start the first sweep runs: that one removes every expired listing (#1118).</summary>
    public const int FirstSweepDelayMilliseconds = 10_000;
    private static Timer _timer;
    private static int _running;
    private static int _firstSweepDone;
    public static DateTime? ExpiresUtc(DbInventoryItem item) =>
        item != null && RealmExchangeBroker.IsExchangeOwnerLot(item.OwnerLot) &&
        AutonomousBotEconomy.TryParseOwnerId(item.OwnerID, out _) &&
        DateTime.TryParse(item.RealmExchangeListedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime listed)
            ? listed.ToUniversalTime().Add(BotListingLifetime) : null;

    public static bool IsExpired(DbInventoryItem item, DateTime utcNow) => ExpiresUtc(item) is DateTime expiry && expiry <= utcNow;

    public static string Describe(DbInventoryItem item, DateTime utcNow)
    {
        if (ExpiresUtc(item) is not DateTime expiry) return "Player listing: no expiration.";
        TimeSpan remaining = expiry - utcNow;
        return remaining <= TimeSpan.Zero ? "Bot listing expired; awaiting removal." :
            $"Bot listing expires in {(int)remaining.TotalHours}h {remaining.Minutes}m ({expiry:yyyy-MM-dd HH:mm} UTC).";
    }

    internal static void Start()
    {
        // Old listings predate the timestamp column: give those bots one full
        // bot-listing lifetime from migration, never expire an item on an unknown age.
        foreach (DbInventoryItem item in MarketCache.SearchItems(new ItemQuery()))
        {
            if (!RealmExchangeBroker.IsExchangeOwnerLot(item.OwnerLot) ||
                !AutonomousBotEconomy.TryParseOwnerId(item.OwnerID, out _) || ExpiresUtc(item) != null) continue;
            item.RealmExchangeListedUtc = DateTime.UtcNow.ToString("O");
            GameServer.Database.SaveObject(item);
        }
        // #1118: the first sweep, soon after start, removes every expired listing (a world stopped for a day kept
        // thousands of them, and 200 a minute took hours); later sweeps stay bounded.
        _timer ??= new Timer(_ => Sweep(), null, FirstSweepDelayMilliseconds, 60_000);
    }

    /// <summary>The limit of the next sweep: none for the first one after start, <see cref="MinuteSweepLimit"/> after it.</summary>
    public static int NextSweepLimit() => Volatile.Read(ref _firstSweepDone) == 0 ? int.MaxValue : MinuteSweepLimit;

    /// <summary>One timer sweep (#1118): the first after start removes every expired listing, later ones at most
    /// <see cref="MinuteSweepLimit"/>. Returns how many were removed.</summary>
    public static int SweepOnce(DateTime utcNow)
    {
        int removed = ExpireDue(utcNow, NextSweepLimit());
        Volatile.Write(ref _firstSweepDone, 1);
        return removed;
    }

    /// <summary>Tests only: the next <see cref="SweepOnce"/> counts as the first after start again.</summary>
    public static void ResetFirstSweepForTests() => Volatile.Write(ref _firstSweepDone, 0);

    private static void Sweep()
    {
        if (Interlocked.Exchange(ref _running, 1) != 0) return;
        try { SweepOnce(DateTime.UtcNow); }
        catch (Exception error) { Logging.LoggerManager.Create(typeof(RealmExchangeExpiry)).Error("Realm Exchange expiry sweep failed; retained remaining items.", error); }
        finally { Volatile.Write(ref _running, 0); }
    }

    public static int ExpireDue(DateTime utcNow) => ExpireDue(utcNow, MinuteSweepLimit);

    /// <summary>Removes up to <paramref name="limit"/> expired bot listings (the timer's sweep: once a minute, bounded
    /// writes, nothing in individual AI turns; the first sweep after start has no limit).</summary>
    public static int ExpireDue(DateTime utcNow, int limit)
    {
        int removed = 0;
        foreach (DbInventoryItem item in MarketCache.SearchItems(new ItemQuery()).Where(item => IsExpired(item, utcNow)).Take(Math.Max(0, limit)))
        {
            lock (RealmExchangeBroker.TransactionLock)
            using (AiProfile.Lock(AutonomousBotStatusPersistence.DatabaseWriteLock, AiSystem.LockDatabaseWrite))
            {
                if (!IsExpired(item, utcNow) || !AutonomousBotEconomy.TryParseOwnerId(item.OwnerID, out long id)) continue;
                // A seam (Crafting 2.0 WP0): a package may take an expired listing back (unsold crafted stock returns
                // to its crafter). Nothing does by default, so the listing is deleted as before.
                if (CraftingEconomy.EconomySeams.Reclaim(item, id))
                {
                    AutonomousBotEconomy.MarkEconomyChanged(id);
                    continue;
                }
                if (!GameServer.Database.DeleteObject(item)) continue;
                MarketCache.RemoveItem(item);
                AutonomousBotEconomy.MarkEconomyChanged(id);
                removed++;
            }
        }
        return removed;
    }
}
