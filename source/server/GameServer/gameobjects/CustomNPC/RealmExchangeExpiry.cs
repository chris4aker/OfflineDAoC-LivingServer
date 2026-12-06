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

    /// <summary>
    /// The world's Realm Exchange clock (#1118, owner decision 1A, 2026-12-04: a listing's 24 h counts only while the server
    /// runs; stopping the server pauses it). A <c>ServerProperty</c> row the server writes at start and once a minute while
    /// it runs: the last moment the world was running. The launcher reads it to show a stopped world's time left.
    /// </summary>
    public const string ClockKey = "realm_exchange_clock_utc";

    /// <summary>How long the world was stopped: from the clock's last running moment to now (zero without a clock, or for a
    /// clock ahead of now, e.g. after the computer's clock was set back).</summary>
    public static TimeSpan Downtime(DateTime? lastRunningUtc, DateTime utcNow) =>
        lastRunningUtc is DateTime last && utcNow > last ? utcNow - last : TimeSpan.Zero;

    /// <summary>
    /// Pauses a bot listing over <paramref name="downtime"/> (#1118, owner decision 1A): a listing still running at the
    /// clock's last write (not yet expired) has its listing time moved on by the downtime, so it keeps the time it had left.
    /// A listing posted after the last write (the clock is written once a minute, so up to a minute before an unclean stop)
    /// is paused too: it moves on by the downtime, never past the start, so it has its full time or a little more. A listing
    /// that had already expired at the last write is left as it is (the sweep removes it), and so is any other item.
    /// Returns whether the listing moved.
    /// </summary>
    public static bool PauseOverDowntime(DbInventoryItem item, DateTime lastRunningUtc, TimeSpan downtime)
    {
        if (downtime <= TimeSpan.Zero || item == null || !RealmExchangeBroker.IsExchangeOwnerLot(item.OwnerLot) ||
            !AutonomousBotEconomy.TryParseOwnerId(item.OwnerID, out _) ||
            !DateTime.TryParse(item.RealmExchangeListedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime listed))
            return false;
        listed = listed.ToUniversalTime();
        if (listed.Add(BotListingLifetime) <= lastRunningUtc) return false;
        DateTime start = lastRunningUtc.Add(downtime);
        DateTime moved = listed.Add(downtime);
        item.RealmExchangeListedUtc = (moved > start ? start : moved).ToString("O");
        return true;
    }

    /// <summary>The clock's last running moment (null when the world has none yet: a world from before #1118).</summary>
    public static DateTime? ReadClock()
    {
        string value = GameServer.Database.FindObjectByKey<DbServerProperty>(ClockKey)?.Value;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime clock)
            ? clock.ToUniversalTime() : null;
    }

    /// <summary>Writes the clock under the database write lock (the minute timer, the start and a clean stop).</summary>
    public static void WriteClockLocked(DateTime utcNow)
    {
        using (AiProfile.Lock(AutonomousBotStatusPersistence.DatabaseWriteLock, AiSystem.LockDatabaseWrite))
            WriteClock(utcNow);
    }

    /// <summary>A clean stop writes the clock (#1118): the downtime then starts at the stop, not at the last minute's write.</summary>
    [DOL.Events.GameServerStoppedEvent]
    public static void OnServerStopped(DOL.Events.DOLEvent e, object sender, EventArgs args)
    {
        _timer?.Dispose();
        _timer = null;
        try { WriteClockLocked(DateTime.UtcNow); }
        catch (Exception error) { Logging.LoggerManager.Create(typeof(RealmExchangeExpiry)).Error("Realm Exchange clock not written at stop.", error); }
    }

    /// <summary>Writes the clock: the world is running at <paramref name="utcNow"/>.</summary>
    public static void WriteClock(DateTime utcNow)
    {
        DbServerProperty row = GameServer.Database.FindObjectByKey<DbServerProperty>(ClockKey);
        string value = utcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        if (row == null)
        {
            GameServer.Database.AddObject(new DbServerProperty
            {
                Category = "system", Key = ClockKey, Value = value, DefaultValue = "",
                Description = "The Realm Exchange clock: the last moment this world's server was running (bot listings pause while it is stopped).",
            });
            return;
        }
        row.Value = value;
        GameServer.Database.SaveObject(row);
    }

    /// <summary>
    /// At start (#1118): every bot listing still running when the world stopped is moved on by the downtime, then the clock
    /// is set to now. Returns how many listings moved. A world without a clock (from before #1118) has nothing to pause.
    /// </summary>
    public static int PauseForDowntime(DateTime utcNow)
    {
        int moved = 0;
        if (ReadClock() is DateTime last && Downtime(last, utcNow) is { } downtime && downtime > TimeSpan.Zero)
        {
            foreach (DbInventoryItem item in MarketCache.SearchItems(new ItemQuery()))
            {
                if (!PauseOverDowntime(item, last, downtime)) continue;
                GameServer.Database.SaveObject(item);
                moved++;
            }
        }
        WriteClockLocked(utcNow);
        return moved;
    }

    internal static void Start()
    {
        // #1118 (owner decision 1A): the 24 h counts only while the server runs.
        try { PauseForDowntime(DateTime.UtcNow); }
        catch (Exception error) { Logging.LoggerManager.Create(typeof(RealmExchangeExpiry)).Error("Realm Exchange pause over downtime failed; listings keep their times.", error); }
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
        try
        {
            DateTime now = DateTime.UtcNow;
            // The clock and the sweep each have their own try: a failed clock write never skips the sweep, nor the reverse.
            try { WriteClockLocked(now); }
            catch (Exception error) { Logging.LoggerManager.Create(typeof(RealmExchangeExpiry)).Error("Realm Exchange clock write failed; it is written again next minute.", error); }
            try { SweepOnce(now); }
            catch (Exception error) { Logging.LoggerManager.Create(typeof(RealmExchangeExpiry)).Error("Realm Exchange expiry sweep failed; retained remaining items.", error); }
        }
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
