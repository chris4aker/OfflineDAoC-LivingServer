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

    /// <summary>The parts of a save, as <see cref="SettingsSaveResult"/> names them.</summary>
    public const string XpRatesPart = "XP rates", AnnouncementsPart = "announcements", MakeMeGmPart = "Make me a GM",
        LeanMemoryPart = "lean server memory", LootRatesPart = "loot rates";

    private const string ItemDropDescription =
        "Item drop rate (#1083): multiplies the chance of each random item roll on kills whose loot goes to a real player or their group. Named, boss and guaranteed drops and gamebots' own kills are unchanged. Set in the launcher.";
    private const string CoinDropDescription =
        "Money Drop Modifier - Edit this to change the amount of money which is dropped e.g 1.5 is 50% more 2.0 is twice the amount (100%) 0.5 is half the amount (50%)";

    /// <summary>The parts that differ from <paramref name="previous"/> (every part when it is null), in the order they are written.</summary>
    public IReadOnlyList<string> ChangedParts(LauncherOptions? previous)
    {
        var parts = new List<string>();
        if (previous is null || previous.PlayerXpRate != PlayerXpRate || previous.BotXpRate != BotXpRate) parts.Add(XpRatesPart);
        if (previous is null || previous.RvrAnnouncements != RvrAnnouncements || previous.PveAnnouncements != PveAnnouncements)
            parts.Add(AnnouncementsPart);
        if (previous is null || previous.MakeMeGm != MakeMeGm) parts.Add(MakeMeGmPart);
        if (previous is null || previous.LeanMemory != LeanMemory) parts.Add(LeanMemoryPart);
        if (previous is null || previous.ItemDropRate != ItemDropRate || previous.CoinDropRate != CoinDropRate) parts.Add(LootRatesPart);
        return parts;
    }

    /// <summary>
    /// #1123: why these options can't be saved, checked before anything is written: the part and the reason, or null. Make
    /// me a GM needs this PC's account in account.txt and in the world (GmAccess); <paramref name="account"/> is read only
    /// when GM access changes.
    /// </summary>
    public (string Part, string Error)? Problem(SQLiteConnection connection, LauncherOptions? previous, Func<string> account, out string accountName)
    {
        accountName = "";
        var parts = ChangedParts(previous);
        if (parts.Contains(XpRatesPart) && (!XpRates.Contains(PlayerXpRate) || !XpRates.Contains(BotXpRate)))
            return (XpRatesPart, "Unsupported experience-rate selection.");
        if (parts.Contains(LootRatesPart) && (!ValidDropRate(ItemDropRate) || !ValidDropRate(CoinDropRate)))
            return (LootRatesPart, "Unsupported drop rate.");
        if (parts.Contains(MakeMeGmPart))
        {
            try { accountName = account() ?? ""; }
            catch (Exception e) { return (MakeMeGmPart, "This PC's account couldn't be read: " + e.Message); }
            if (GmAccess.Problem(connection, accountName) is { } gm) return (MakeMeGmPart, gm);
        }
        return null;
    }

    /// <summary>
    /// Writes what differs from <paramref name="previous"/> (everything when it is null), each to the same table, key and
    /// value format as the Options tab did: the XP rates and announcements to ServerProperty, GM and lean memory to
    /// offline_local_options (GM also sets the account's PrivLevel), the loot rates to ServerProperty in the XP rates' form.
    /// #1123: every check runs first and everything is written in one transaction, so a save writes all of it or nothing.
    /// </summary>
    public void Save(SQLiteConnection connection, LauncherOptions? previous, Func<string> account)
    {
        if (Problem(connection, previous, account, out string accountName) is { } problem)
            throw new InvalidOperationException(problem.Part + ": " + problem.Error);
        using var transaction = connection.BeginTransaction();
        Write(connection, transaction, previous, accountName);
        CheckReadBack(connection, previous);
        transaction.Commit();
    }

    /// <summary>The writes of <see cref="Save"/> inside the caller's transaction, after <see cref="Problem"/> passed.</summary>
    internal void Write(SQLiteConnection connection, SQLiteTransaction transaction, LauncherOptions? previous, string accountName)
    {
        if (previous is null || previous.PlayerXpRate != PlayerXpRate) XpRateRow(connection, transaction, PlayerXpKey, PlayerXpRate);
        if (previous is null || previous.BotXpRate != BotXpRate) XpRateRow(connection, transaction, BotXpKey, BotXpRate);
        if (previous is null || previous.RvrAnnouncements != RvrAnnouncements || previous.PveAnnouncements != PveAnnouncements)
            AnnouncementRows(connection, transaction, RvrAnnouncements, PveAnnouncements);
        if (previous is null || previous.MakeMeGm != MakeMeGm) GmAccess.Write(connection, transaction, accountName, MakeMeGm);
        if (previous is null || previous.LeanMemory != LeanMemory) LeanServerMemory.Persist(connection, LeanMemory, transaction);
        if (previous is null || previous.ItemDropRate != ItemDropRate)
            LootRateRow(connection, transaction, ItemDropRateKey, ItemDropRate, ItemDropDescription);
        if (previous is null || previous.CoinDropRate != CoinDropRate)
            LootRateRow(connection, transaction, CoinDropRateKey, CoinDropRate, CoinDropDescription);
    }

    /// <summary>
    /// #1123: reads the options back inside the caller's transaction and throws, naming the part, unless each part written
    /// (as <see cref="Write"/> chose it) reads back as this record holds it, so a mismatch rolls the whole save back.
    /// </summary>
    internal void CheckReadBack(SQLiteConnection connection, LauncherOptions? previous)
    {
        LauncherOptions after = Read(connection);
        foreach (string part in ChangedParts(previous))
        {
            bool same = part switch
            {
                XpRatesPart => after.PlayerXpRate == PlayerXpRate && after.BotXpRate == BotXpRate,
                AnnouncementsPart => after.RvrAnnouncements == RvrAnnouncements && after.PveAnnouncements == PveAnnouncements,
                MakeMeGmPart => after.MakeMeGm == MakeMeGm,
                LeanMemoryPart => after.LeanMemory == LeanMemory,
                LootRatesPart => after.ItemDropRate == ItemDropRate && after.CoinDropRate == CoinDropRate,
                _ => true,
            };
            if (!same) throw new InvalidOperationException($"the {part} didn't read back as written.");
        }
    }

    private static bool ValidDropRate(double rate) => !double.IsNaN(rate) && rate > 0 && rate <= 10;

    /// <summary>The Options tab's XP rate write (MainForm.PersistXpRate): category rates, DefaultValue 1, in its own transaction.</summary>
    internal static void WriteXpRate(SQLiteConnection connection, string key, double multiplier)
    {
        using var transaction = connection.BeginTransaction();
        XpRateRow(connection, transaction, key, multiplier);
        transaction.Commit();
    }

    // A new row's ServerProperty_ID is its key (#1123: it was '', and the column is unique, so a second new launcher row
    // failed), as the server's own rows, the loot rates and the Living Server settings use.
    private static void XpRateRow(SQLiteConnection connection, SQLiteTransaction transaction, string key, double multiplier)
    {
        if (key is not (PlayerXpKey or BotXpKey) || !XpRates.Contains(multiplier))
            throw new InvalidOperationException("Unsupported experience-rate selection.");
        string description = key == PlayerXpKey
            ? "Real player character experience rate selected in the launcher."
            : "Autonomous player-bot experience rate selected in the launcher.";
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
        command.Parameters.AddWithValue("@value", Rate(multiplier));
        command.Parameters.AddWithValue("@updated", DateTime.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>The Options tab's two announcement switches (owner 2026-10-07); the retired game_wide_announcements row is removed.</summary>
    internal static void WriteAnnouncements(SQLiteConnection connection, bool rvr, bool pve)
    {
        using var transaction = connection.BeginTransaction();
        AnnouncementRows(connection, transaction, rvr, pve);
        transaction.Commit();
    }

    private static void AnnouncementRows(SQLiteConnection connection, SQLiteTransaction transaction, bool rvr, bool pve)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID)
            VALUES ('autonomous', @key, @description, 'True', @value, @updated, @key)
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
    }

    /// <summary>
    /// item_drop_rate and money_drop (#1083), written as the XP rates are (category rates, DefaultValue 1, value "0.###").
    /// A new row's ServerProperty_ID is its key, as the server's own rows and the Living Server settings use, so it can't
    /// collide with another launcher row.
    /// </summary>
    internal static void WriteLootRate(SQLiteConnection connection, string key, double rate, string description)
    {
        using var transaction = connection.BeginTransaction();
        LootRateRow(connection, transaction, key, rate, description);
        transaction.Commit();
    }

    private static void LootRateRow(SQLiteConnection connection, SQLiteTransaction transaction, string key, double rate, string description)
    {
        if (key is not (ItemDropRateKey or CoinDropRateKey) || !ValidDropRate(rate))
            throw new InvalidOperationException("Unsupported drop rate.");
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

/// <summary>
/// #1123: what one SAVE SETTINGS wrote. <see cref="Saved"/> false means nothing in the world database was written (every
/// check runs first and the writes share one transaction); <see cref="FailedPart"/> and <see cref="Error"/> say what stopped
/// it. The Settings tab shows <see cref="Message"/> (or builds its own status from the parts).
///
/// API kept stable for the Settings tab's per-part status (#1116 / #1121):
/// - <see cref="Saved"/>, <see cref="SavedParts"/>, <see cref="FailedPart"/>, <see cref="Error"/>: the world database save
///   (parts named by <see cref="LivingServerPart"/> and LauncherOptions.*Part).
/// - <see cref="GoalsSaved"/> / <see cref="GoalsError"/>: the Bot Goals file (bot-goals.json), saved after the database
///   commit (<see cref="WithGoals"/>); null when it had nothing to save. A goals failure leaves the database parts saved.
/// - <see cref="Complete"/>: everything asked was saved. <see cref="Message"/>: one line naming both, truthfully.
/// </summary>
public sealed record SettingsSaveResult(bool Saved, IReadOnlyList<string> SavedParts, string? FailedPart, string? Error)
{
    public const string LivingServerPart = "Living Server settings", GoalsPart = "bot goals";

    /// <summary>The Bot Goals file: true saved, false not saved (<see cref="GoalsError"/> says why), null nothing to save.</summary>
    public bool? GoalsSaved { get; init; }
    public string? GoalsError { get; init; }

    /// <summary>Everything asked was saved: the database parts and, if it had edits, the Bot Goals file.</summary>
    public bool Complete => Saved && GoalsSaved != false;

    public static SettingsSaveResult Success(IReadOnlyList<string> parts) => new(true, parts, null, null);
    public static SettingsSaveResult Failure(string part, string error) => new(false, Array.Empty<string>(), part, error);

    /// <summary>The Bot Goals file's outcome, after a database save that succeeded.</summary>
    public SettingsSaveResult WithGoals(bool saved, string? error) => this with { GoalsSaved = saved, GoalsError = saved ? null : error };

    /// <summary>
    /// "Saved: XP rates, loot rates, bot goals." / "Nothing was saved (Make me a GM: ...)." /
    /// "Saved: Living Server settings. Not saved: bot goals (...)."
    /// </summary>
    public string Message
    {
        get
        {
            if (!Saved) return $"Nothing was saved ({FailedPart}: {Error?.TrimEnd('.')}).";
            var saved = SavedParts.Concat(GoalsSaved == true ? new[] { GoalsPart } : Array.Empty<string>()).ToList();
            string text = saved.Count == 0 ? (GoalsSaved == false ? "" : "Nothing needed saving.") : "Saved: " + string.Join(", ", saved) + ".";
            if (GoalsSaved == false) text = (text + $" Not saved: {GoalsPart} ({GoalsError?.TrimEnd('.')}).").Trim();
            return text;
        }
    }
}

/// <summary>
/// #1123: the Settings tab's database save. The Living Server settings and the launcher options (XP rates, announcements,
/// Make me a GM, lean memory, loot rates) are checked first, then written in one transaction and all read back before it
/// commits, so a failure leaves the world as it was. The Bot Goals file is not in the database; the tab saves it after.
/// </summary>
public static class LauncherSettingsSave
{
    public static SettingsSaveResult SaveDatabase(string database, SocialExpansionSettings social, SocialExpansionSettings? savedSocial,
        IEnumerable<string>? repairKeys, LauncherOptions options, LauncherOptions? savedOptions, Func<string> account, Func<bool> serverStopped)
    {
        if (social.Validate() is { } invalid) return SettingsSaveResult.Failure(SettingsSaveResult.LivingServerPart, invalid);
        if (!serverStopped()) return SettingsSaveResult.Failure("server", "Stop the server first. Settings can only change while it is stopped.");
        if (!File.Exists(database)) return SettingsSaveResult.Failure("world", "The world database is missing: " + database);
        var changed = social.ChangedValues(savedSocial, repairKeys);
        var optionParts = options.ChangedParts(savedOptions);
        var parts = new List<string>();
        if (changed.Count > 0) parts.Add(SettingsSaveResult.LivingServerPart);
        parts.AddRange(optionParts);
        if (parts.Count == 0) return SettingsSaveResult.Success(parts);

        string current = SettingsSaveResult.LivingServerPart;
        try
        {
            using var connection = SocialExpansionSettings.Open(database, readOnly: false);
            string accountName = "";
            if (optionParts.Count > 0 && options.Problem(connection, savedOptions, account, out accountName) is { } problem)
                return SettingsSaveResult.Failure(problem.Part, problem.Error);
            using var transaction = connection.BeginTransaction();
            if (changed.Count > 0)
            {
                SocialExpansionSettings.WriteRows(connection, transaction, changed);
                SocialExpansionSettings.CheckReadBack(connection, changed);
            }
            current = optionParts.Count > 0 ? string.Join(", ", optionParts) : current;
            if (optionParts.Count > 0)
            {
                options.Write(connection, transaction, savedOptions, accountName);
                options.CheckReadBack(connection, savedOptions);
            }
            transaction.Commit();
            return SettingsSaveResult.Success(parts);
        }
        catch (Exception e) when (e is SQLiteException or InvalidOperationException or IOException or ArgumentException)
        {
            return SettingsSaveResult.Failure(current, e.Message);
        }
    }
}
