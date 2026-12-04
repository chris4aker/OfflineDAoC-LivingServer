using System.Data.SQLite;
using System.Globalization;

namespace DAoCLivingServer.Launcher;

/// <summary>
/// The settings the old Options tab saved (XP rates, Make Me a GM, the two announcement switches, lean server memory) and the
/// loot rates of #1083 (item drops, coin drops). The Settings tab (#1084) edits them beside the Living Server settings and
/// saves them with one SAVE SETTINGS; each one is written to the same table, key and value format as before.
/// </summary>
public sealed record LauncherOptions
{
    public double PlayerXpRate { get; init; } = 1;
    public double BotXpRate { get; init; } = 1;
    public bool MakeMeGm { get; init; }
    public bool RvrAnnouncements { get; init; } = true;
    public bool PveAnnouncements { get; init; } = true;
    public bool LeanMemory { get; init; }
    /// <summary>item_drop_rate (#1083): multiplies each random item roll on kills whose loot goes to a player or the player's group.</summary>
    public double ItemDropRate { get; init; } = 1;
    /// <summary>money_drop: the server's existing coin multiplier (ServerProperties.MONEY_DROP).</summary>
    public double CoinDropRate { get; init; } = 1;

    public static LauncherOptions Defaults { get; } = new();

    public const string PlayerXpKey = "xp_rate", BotXpKey = "bot_xp_rate";
    public const string RvrAnnouncementsKey = "rvr_battleground_announcements", PveAnnouncementsKey = "pve_realm_event_announcements";
    public const string MakeMeGmKey = "MakeMeGM";
    public const string ItemDropRateKey = "item_drop_rate", CoinDropRateKey = "money_drop";

    /// <summary>The XP multipliers the launcher offers (MainForm.PersistXpRate accepts only these).</summary>
    public static readonly double[] XpRates = [1, 2, 3, 5, 10];
    /// <summary>Item drops (#1083, owner decision 1A): quarter steps up to 1, then 1.5 and 2.</summary>
    public static readonly double[] ItemDropRates = [0.25, 0.5, 0.75, 1, 1.5, 2];
    public static readonly double[] CoinDropRates = [0.5, 1, 1.5, 2];

    /// <summary>A rate as the launcher stores it ("0.###", invariant), as the XP rates always were.</summary>
    public static string Rate(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static LauncherOptions Load(string database)
    {
        if (!File.Exists(database)) throw new InvalidOperationException("The world database is missing: " + database);
        using var connection = new SQLiteConnection($"Data Source={database};Version=3;Read Only=True;Pooling=False;Default Timeout=5");
        connection.Open();
        return Read(connection);
    }

    public static LauncherOptions Read(SQLiteConnection connection)
    {
        bool gm = false;
        if (TableExists(connection, "offline_local_options"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'";
            gm = string.Equals(command.ExecuteScalar()?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        return new LauncherOptions
        {
            PlayerXpRate = ReadRate(connection, PlayerXpKey),
            BotXpRate = ReadRate(connection, BotXpKey),
            MakeMeGm = gm,
            RvrAnnouncements = ReadSwitch(connection, RvrAnnouncementsKey),
            PveAnnouncements = ReadSwitch(connection, PveAnnouncementsKey),
            LeanMemory = LeanServerMemory.Read(connection),
            ItemDropRate = ReadRate(connection, ItemDropRateKey),
            CoinDropRate = ReadRate(connection, CoinDropRateKey),
        };
    }

    /// <summary>
    /// Writes what differs from <paramref name="previous"/> (everything when it is null), each the way the Options tab did:
    /// the XP rates and announcements to ServerProperty, GM and lean memory to offline_local_options (GM also sets the
    /// account's PrivLevel). The loot rates go to ServerProperty in the XP rates' form (category rates, value "0.###").
    /// </summary>
    public void Save(SQLiteConnection connection, LauncherOptions? previous, Func<string> account)
    {
        if (previous is null || previous.PlayerXpRate != PlayerXpRate) WriteXpRate(connection, PlayerXpKey, PlayerXpRate);
        if (previous is null || previous.BotXpRate != BotXpRate) WriteXpRate(connection, BotXpKey, BotXpRate);
        if (previous is null || previous.RvrAnnouncements != RvrAnnouncements || previous.PveAnnouncements != PveAnnouncements)
            WriteAnnouncements(connection, RvrAnnouncements, PveAnnouncements);
        if (previous is null || previous.MakeMeGm != MakeMeGm) GmAccess.Persist(connection, account(), MakeMeGm);
        if (previous is null || previous.LeanMemory != LeanMemory) LeanServerMemory.Persist(connection, LeanMemory);
        if (previous is null || previous.ItemDropRate != ItemDropRate)
            WriteLootRate(connection, ItemDropRateKey, ItemDropRate,
                "Item drop rate (#1083): multiplies the chance of each random item roll on kills whose loot goes to a real player or their group. Named, boss and guaranteed drops and gamebots' own kills are unchanged. Set in the launcher.");
        if (previous is null || previous.CoinDropRate != CoinDropRate)
            WriteLootRate(connection, CoinDropRateKey, CoinDropRate,
                "Money Drop Modifier - Edit this to change the amount of money which is dropped e.g 1.5 is 50% more 2.0 is twice the amount (100%) 0.5 is half the amount (50%)");
    }

    /// <summary>The Options tab's XP rate write (MainForm.PersistXpRate), unchanged: category rates, DefaultValue 1.</summary>
    internal static void WriteXpRate(SQLiteConnection connection, string key, double multiplier)
    {
        if (key is not (PlayerXpKey or BotXpKey) || !XpRates.Contains(multiplier))
            throw new InvalidOperationException("Unsupported experience-rate selection.");
        string description = key == PlayerXpKey
            ? "Real player character experience rate selected in the launcher."
            : "Autonomous player-bot experience rate selected in the launcher.";
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID)
            VALUES ('rates', @key, @description, '1', @value, @updated, '')
            ON CONFLICT(`Key`) DO UPDATE SET
                Value=excluded.Value,
                LastTimeRowUpdated=excluded.LastTimeRowUpdated
            """;
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@description", description);
        command.Parameters.AddWithValue("@value", Rate(multiplier));
        command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>The Options tab's two announcement switches (owner 2026-10-07), unchanged; the retired game_wide_announcements row is removed.</summary>
    internal static void WriteAnnouncements(SQLiteConnection connection, bool rvr, bool pve)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID)
            VALUES ('autonomous', @key, @description, 'True', @value, @updated, '')
            ON CONFLICT(`Key`) DO UPDATE SET
                Value=excluded.Value,
                LastTimeRowUpdated=excluded.LastTimeRowUpdated
            """;
        var key = command.Parameters.AddWithValue("@key", "");
        var description = command.Parameters.AddWithValue("@description", "");
        var value = command.Parameters.AddWithValue("@value", "");
        command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("O"));
        foreach (var (name, text, on) in new[]
        {
            (RvrAnnouncementsKey, "RvR and battleground announcements (keeps, relics, sieges), set in the launcher.", rvr),
            (PveAnnouncementsKey, "PvE realm event announcements (raids forming, raid final bosses), set in the launcher.", pve),
        })
        {
            key.Value = name;
            description.Value = text;
            value.Value = on ? "True" : "False";
            command.ExecuteNonQuery();
        }
        using var retire = connection.CreateCommand();
        retire.Transaction = transaction;
        retire.CommandText = "DELETE FROM ServerProperty WHERE `Key`='game_wide_announcements'";
        retire.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// item_drop_rate and money_drop (#1083), written as the XP rates are (category rates, DefaultValue 1, value "0.###").
    /// A new row's ServerProperty_ID is its key, as the server's own rows and the Living Server settings use, so it can't
    /// collide with another launcher row.
    /// </summary>
    internal static void WriteLootRate(SQLiteConnection connection, string key, double rate, string description)
    {
        if (key is not (ItemDropRateKey or CoinDropRateKey) || double.IsNaN(rate) || rate <= 0 || rate > 10)
            throw new InvalidOperationException("Unsupported drop rate.");
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID)
            VALUES ('rates', @key, @description, '1', @value, @updated, @key)
            ON CONFLICT(`Key`) DO UPDATE SET
                Value=excluded.Value,
                LastTimeRowUpdated=excluded.LastTimeRowUpdated
            """;
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@description", description);
        command.Parameters.AddWithValue("@value", Rate(rate));
        command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    // As MainForm.ReadServerRate: a missing, unreadable or non-positive value is 1.
    private static double ReadRate(SQLiteConnection connection, string key)
    {
        if (!TableExists(connection, "ServerProperty")) return 1;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key LIMIT 1";
        command.Parameters.AddWithValue("@key", key);
        object? value = command.ExecuteScalar();
        return value != null && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out double parsed) && parsed > 0 ? parsed : 1;
    }

    // As MainForm.ReadSwitch: anything but an explicit "false" (a missing row included) is on.
    private static bool ReadSwitch(SQLiteConnection connection, string key)
    {
        if (!TableExists(connection, "ServerProperty")) return true;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key LIMIT 1";
        command.Parameters.AddWithValue("@key", key);
        return !string.Equals(command.ExecuteScalar()?.ToString(), "false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TableExists(SQLiteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=@name";
        command.Parameters.AddWithValue("@name", table);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }
}
